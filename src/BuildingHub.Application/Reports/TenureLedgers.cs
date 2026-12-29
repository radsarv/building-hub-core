using BuildingHub.Application.Access;
using BuildingHub.Application.Common;
using BuildingHub.Application.Payments;
using BuildingHub.Contracts.Errors;
using BuildingHub.Contracts.Reports;
using BuildingHub.Domain.Common;
using BuildingHub.Domain.Ledger;
using Microsoft.EntityFrameworkCore;

namespace BuildingHub.Application.Reports;

/// <summary>What one owner or resident was charged and paid (R-0014 FR-3): the lines of the receivables that name the tenure.
/// </summary>
public sealed class TenureLedgers(IAppDb db, DataScopes scopes, ReportPeriods periods, TenureDebts debts)
{
    /// <summary>The ledger of any tenure for whoever reads the building's books; for a past manager, of the tenures and days of
    /// their terms.</summary>
    public async Task<Result<TenureLedger>> GetAsync(
        long tenureId, PeriodChoice choice, Contracts.Ledger.FundCode? fund, int? page, int? pageSize, CancellationToken cancellationToken)
    {
        // Someone who also lived there as a member reads their own tenures as one, below.
        var scope = await scopes.GetAsync(cancellationToken);
        var readable = scope.All ? scope : DataScope.Limited(scope.Terms, [], []);
        return await db.Tenures.AsNoTracking().Where(readable.TenureFilter()).AnyAsync(t => t.Id == tenureId, cancellationToken)
            ? await ReadAsync(tenureId, await periods.ForBooksAsync(choice, cancellationToken), fund, page, pageSize, forPayer: false, cancellationToken)
            : new DomainError(ErrorCodes.NotFound);
    }

    /// <summary>The ledger of one of the user's own tenures (R-0004 FR-5), also after they left, since debts stay with the
    /// tenure.</summary>
    public async Task<Result<TenureLedger>> GetOwnAsync(
        long tenureId, PeriodChoice choice, Contracts.Ledger.FundCode? fund, int? page, int? pageSize, CancellationToken cancellationToken) =>
        (await scopes.OwnTenuresAsync(cancellationToken)).Any(t => t.TenureId == tenureId)
            ? await ReadAsync(tenureId, await periods.ForOwnAsync(choice, cancellationToken), fund, page, pageSize, forPayer: true, cancellationToken)
            : new DomainError(ErrorCodes.NotFound);

    private async Task<Result<TenureLedger>> ReadAsync(
        long tenureId, Result<FoundPeriod> found, Contracts.Ledger.FundCode? fund, int? page, int? pageSize, bool forPayer, CancellationToken cancellationToken)
    {
        var parsed = ListQuery.Parse(null, null, page, pageSize);
        if (!parsed.IsSuccess || !found.IsSuccess)
        {
            return Result.Failure<TenureLedger>([.. parsed.Errors, .. found.Errors]);
        }

        var (query, from, to) = (parsed.Value, found.Value.From, found.Value.To);
        var wanted = (FundCode?)(int?)fund;

        // A tenure has a few entries a month, so all of them are read to know the balance before each.
        var entries = await db.JournalLines.AsNoTracking()
            .Where(l => l.TenureId == tenureId
                && db.Accounts.Any(a => a.Id == l.AccountId && (a.Code == ChartOfAccounts.ReceivableFromResidents || a.Code == ChartOfAccounts.ReceivableFromOwners))
                && (wanted == null || db.Funds.Any(f => f.Id == l.FundId && f.Code == wanted)))
            .Join(db.JournalEntries.Where(e => e.EntryDate <= to), l => l.JournalEntryId, e => e.Id, (l, e) => new { e.Id, l.DebitRials, l.CreditRials })
            .GroupBy(l => l.Id)
            .Select(g => new { EntryId = g.Key, Charged = g.Sum(l => l.DebitRials), Paid = g.Sum(l => l.CreditRials) })
            .Join(db.JournalEntries, s => s.EntryId, e => e.Id, (s, e) => new { e.Id, e.Number, e.EntryDate, e.Kind, e.Description, s.Charged, s.Paid })
            .OrderBy(e => e.EntryDate).ThenBy(e => e.Id)
            .ToListAsync(cancellationToken);
        var hidden = forPayer ? await HiddenAsync(tenureId, wanted, cancellationToken) : [];

        var (opening, owed, charged, paid) = (0L, 0L, 0L, 0L);
        var movements = new List<TenureMovement>();
        foreach (var entry in entries)
        {
            var shown = entry.Charged - hidden.GetValueOrDefault(entry.Id);
            owed += shown - entry.Paid;
            if (entry.EntryDate < from)
            {
                opening = owed;
            }
            else if (shown != 0 || entry.Paid != 0)
            {
                (charged, paid) = (charged + shown, paid + entry.Paid);
                movements.Add(new TenureMovement(
                    entry.Id,
                    entry.Number,
                    entry.EntryDate,
                    (Contracts.Ledger.JournalEntryKind)(int)entry.Kind,
                    forPayer && entry.Kind != JournalEntryKind.Charge ? "" : entry.Description,
                    shown,
                    entry.Paid,
                    owed));
            }
        }

        return new TenureLedger(
            found.Value.Period,
            (await debts.PayersAsync([tenureId], cancellationToken))[0].Reference,
            opening,
            charged,
            paid,
            owed,
            [.. movements.Skip(query.Skip).Take(query.PageSize)],
            query.Page,
            query.PageSize,
            movements.Count);
    }

    /// <summary>What is open of the tenure's deactivated debts, by the entry that charged it. The debtor does not see it (R-0011
    /// FR-10), and what they paid of such a debt stays.</summary>
    private async Task<Dictionary<long, long>> HiddenAsync(long tenureId, FundCode? fund, CancellationToken cancellationToken)
    {
        var deactivated = await db.Obligations.AsNoTracking()
            .Where(o => o.TenureId == tenureId && o.IsDeactivated && !o.IsCancelled && (fund == null || o.Fund == fund))
            .Select(o => new
            {
                Debt = o,
                EntryId = o.MoveId != null
                    ? db.DebtMoves.Where(m => m.Id == o.MoveId).Select(m => m.JournalEntryId).FirstOrDefault()
                    : db.ChargeLines.Where(l => l.Id == o.ChargeLineId)
                        .Join(db.ChargeBatches, l => l.BatchId, b => b.Id, (_, b) => b.JournalEntryId).FirstOrDefault(),
            })
            .ToListAsync(cancellationToken);
        if (deactivated.Count == 0)
        {
            return [];
        }

        // An opening debt names no entry: it is the one of its fund that no correction took back.
        var funds = await db.Funds.AsNoTracking().ToDictionaryAsync(f => f.Code, f => f.Id, cancellationToken);
        var openings = await db.JournalLines.AsNoTracking()
            .Where(l => l.TenureId == tenureId && l.DebitRials > 0)
            .Join(
                db.JournalEntries.Where(e => e.Kind == JournalEntryKind.Opening && !db.JournalEntries.Any(r => r.ReversesEntryId == e.Id)),
                l => l.JournalEntryId,
                e => e.Id,
                (l, _) => new { l.FundId, l.JournalEntryId })
            .ToDictionaryAsync(l => l.FundId, l => l.JournalEntryId, cancellationToken);
        return deactivated
            .GroupBy(d => d.EntryId ?? openings[funds[d.Debt.Fund]])
            .ToDictionary(g => g.Key, g => g.Sum(d => d.Debt.Unsettled.Rials));
    }
}
