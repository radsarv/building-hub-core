using BuildingHub.Application.Common;
using BuildingHub.Application.Payments;
using BuildingHub.Contracts.Errors;
using BuildingHub.Contracts.Payments;
using BuildingHub.Contracts.Reports;
using BuildingHub.Domain.Common;
using Microsoft.EntityFrameworkCore;

namespace BuildingHub.Application.Reports;

/// <summary>The trial balance, the general ledger and the ledger of one account (R-0014 FR-3), for whoever reads the building's
/// books. They show the ledger as it was posted: every balance is the sum of all entries up to a day, and the closing entries of a
/// year are entries like any other, so the end of one period is always the start of the next.</summary>
public sealed class LedgerBooks(IAppDb db, ReportPeriods periods, LedgerSums ledger, TenureDebts debts)
{
    public async Task<Result<TrialBalanceResponse>> TrialBalanceAsync(PeriodChoice choice, LineFilter filter, CancellationToken cancellationToken)
    {
        var read = await ReadAsync(choice, filter, cancellationToken);
        return read.IsSuccess
            ? new TrialBalanceResponse(
                read.Value.Period,
                [
                    .. read.Value.Sums.GroupBy(s => (s.Account, s.Fund))
                        .Select(g => (g.Key.Account, g.Key.Fund, Amounts: Amounts.Of(g)))
                        .Where(r => r.Amounts != default)
                        .Select(r => new TrialBalanceItem(
                            r.Account.Code,
                            r.Account.NameFa,
                            r.Account.NameEn,
                            (Contracts.Ledger.AccountType)(int)r.Account.Type,
                            (Contracts.Ledger.FundCode)(int)r.Fund,
                            r.Amounts.Opening,
                            r.Amounts.Debit,
                            r.Amounts.Credit,
                            r.Amounts.Closing)),
                ])
            : Result.Failure<TrialBalanceResponse>(read.Errors);
    }

    public async Task<Result<GeneralLedger>> GeneralLedgerAsync(PeriodChoice choice, LineFilter filter, CancellationToken cancellationToken)
    {
        var read = await ReadAsync(choice, filter, cancellationToken);
        return read.IsSuccess
            ? new GeneralLedger(
                read.Value.Period,
                [
                    .. read.Value.Sums.GroupBy(s => s.Account)
                        .Where(g => g.Any(s => s.InPeriod))
                        .Select(g => (Account: g.Key, Amounts: Amounts.Of(g)))
                        .Select(r => new GeneralLedgerAccount(
                            LedgerSums.Reference(r.Account), r.Amounts.Opening, r.Amounts.Debit, r.Amounts.Credit, r.Amounts.Closing)),
                ])
            : Result.Failure<GeneralLedger>(read.Errors);
    }

    /// <summary>The movements of an account, by date and then in the order they were posted. The lines of an entry are one
    /// movement per fund.</summary>
    public async Task<Result<AccountLedger>> AccountLedgerAsync(
        string code, PeriodChoice choice, LineFilter filter, int? page, int? pageSize, CancellationToken cancellationToken)
    {
        var parsed = ListQuery.Parse(null, null, page, pageSize);
        if (!parsed.IsSuccess)
        {
            return Result.Failure<AccountLedger>(parsed.Errors);
        }

        if (await db.Accounts.AsNoTracking().SingleOrDefaultAsync(a => a.Code == code, cancellationToken) is not { } account)
        {
            return new DomainError(ErrorCodes.NotFound);
        }

        var found = await FindAsync(choice, filter, cancellationToken);
        if (!found.IsSuccess)
        {
            return Result.Failure<AccountLedger>(found.Errors);
        }

        var (query, from) = (parsed.Value, found.Value.From);
        var lines = ledger.Lines(ledger.UpTo(found.Value.To), filter).Where(l => l.AccountId == account.Id);
        var sums = await lines.GroupBy(l => l.Date >= from)
            .Select(g => new { InPeriod = g.Key, Debit = g.Sum(l => l.Debit), Credit = g.Sum(l => l.Credit) })
            .ToListAsync(cancellationToken);
        var opening = sums.Where(s => !s.InPeriod).Sum(s => s.Debit - s.Credit);
        var (debit, credit) = (sums.Where(s => s.InPeriod).Sum(s => s.Debit), sums.Where(s => s.InPeriod).Sum(s => s.Credit));

        var movements = lines.Where(l => l.Date >= from)
            .GroupBy(l => new { l.Date, l.EntryId, l.FundId })
            .Select(g => new { g.Key.Date, g.Key.EntryId, g.Key.FundId, Debit = g.Sum(l => l.Debit), Credit = g.Sum(l => l.Credit) });
        var total = await movements.CountAsync(cancellationToken);
        var ordered = movements.OrderBy(m => m.Date).ThenBy(m => m.EntryId).ThenBy(m => m.FundId);
        var balance = opening + (query.Skip == 0 ? 0 : await ordered.Take(query.Skip).SumAsync(m => m.Debit - m.Credit, cancellationToken));
        var rows = await ordered.Skip(query.Skip).Take(query.PageSize).ToListAsync(cancellationToken);

        var ids = rows.Select(r => r.EntryId).Distinct().ToList();
        var entries = await db.JournalEntries.AsNoTracking().Where(e => ids.Contains(e.Id))
            .Select(e => new { e.Id, e.Number, e.Kind, e.Description })
            .ToDictionaryAsync(e => e.Id, cancellationToken);
        var payers = await PayersAsync(ids, cancellationToken);
        var funds = await ledger.FundsAsync(cancellationToken);
        var items = new List<AccountMovement>();
        foreach (var row in rows)
        {
            balance += row.Debit - row.Credit;
            var entry = entries[row.EntryId];
            items.Add(new AccountMovement(
                entry.Id,
                entry.Number,
                row.Date,
                (Contracts.Ledger.JournalEntryKind)(int)entry.Kind,
                entry.Description,
                (Contracts.Ledger.FundCode)(int)funds[row.FundId],
                row.Debit,
                row.Credit,
                balance,
                payers.GetValueOrDefault(entry.Id)));
        }

        return new AccountLedger(
            found.Value.Period, LedgerSums.Reference(account), opening, debit, credit, opening + debit - credit, items, query.Page, query.PageSize, total);
    }

    /// <summary>The payer of each entry that is about exactly one.</summary>
    private async Task<Dictionary<long, PayerReference>> PayersAsync(List<long> entryIds, CancellationToken cancellationToken)
    {
        var tenures = (await db.JournalLines.AsNoTracking()
                .Where(l => entryIds.Contains(l.JournalEntryId) && l.TenureId != null)
                .GroupBy(l => l.JournalEntryId)
                .Select(g => new { EntryId = g.Key, First = g.Min(l => l.TenureId!.Value), Last = g.Max(l => l.TenureId!.Value) })
                .ToListAsync(cancellationToken))
            .Where(t => t.First == t.Last)
            .ToDictionary(t => t.EntryId, t => t.First);
        var payers = (await debts.PayersAsync(tenures.Values, cancellationToken)).ToDictionary(p => p.Reference.TenureId, p => p.Reference);
        return tenures.ToDictionary(t => t.Key, t => payers[t.Value]);
    }

    private async Task<Result<(ReportPeriod Period, IReadOnlyList<AccountSum> Sums)>> ReadAsync(PeriodChoice choice, LineFilter filter, CancellationToken cancellationToken)
    {
        var found = await FindAsync(choice, filter, cancellationToken);
        return found.IsSuccess
            ? (found.Value.Period, await ledger.SumAsync(ledger.UpTo(found.Value.To), filter, found.Value.From, cancellationToken))
            : Result.Failure<(ReportPeriod, IReadOnlyList<AccountSum>)>(found.Errors);
    }

    private async Task<Result<FoundPeriod>> FindAsync(PeriodChoice choice, LineFilter filter, CancellationToken cancellationToken) =>
        await ledger.CheckAsync(filter, cancellationToken) is { } refused ? refused : await periods.ForBooksAsync(choice, cancellationToken);

    private readonly record struct Amounts(long Opening, long Debit, long Credit)
    {
        public long Closing => Opening + Debit - Credit;

        public static Amounts Of(IEnumerable<AccountSum> sums)
        {
            var amounts = default(Amounts);
            foreach (var sum in sums)
            {
                amounts = sum.InPeriod
                    ? amounts with { Debit = amounts.Debit + sum.Debit, Credit = amounts.Credit + sum.Credit }
                    : amounts with { Opening = amounts.Opening + sum.Net };
            }

            return amounts;
        }
    }
}
