using BuildingHub.Application.Access;
using BuildingHub.Application.Buildings;
using BuildingHub.Application.Common;
using BuildingHub.Application.People;
using BuildingHub.Application.Treasury;
using BuildingHub.Contracts.Building;
using BuildingHub.Contracts.Errors;
using BuildingHub.Contracts.Payments;
using BuildingHub.Contracts.Reports;
using BuildingHub.Contracts.Treasury;
using BuildingHub.Domain.Charges;
using BuildingHub.Domain.Common;
using BuildingHub.Domain.Ledger;
using BuildingHub.Domain.Payments;
using BuildingHub.Domain.People;
using Microsoft.EntityFrameworkCore;

namespace BuildingHub.Application.Payments;

/// <summary>A debt with the charge, line and category behind it, which are empty for an opening debt.</summary>
internal sealed record DebtRow(TenureDebt Debt, string? ChargeName, DateOnly? From, DateOnly? To, long? CategoryId)
{
    public DebtReference Reference => new(Debt.ChargeId, Debt.ChargeId is null ? Debt.Debt.Id : null, ChargeName, Debt.Key.MoveId);
}

/// <summary>What tenures owe and have (R-0011 FR-2, FR-11). Debts are the records behind the receivables of the ledger; credit
/// is what the ledger's advances hold.</summary>
public sealed class TenureDebts(IAppDb db, TreasuryPosting treasury, IUserAccounts users)
{
    /// <summary>The tenures that owe something or have credit, by apartment, or sorted by <c>owed</c>, <c>overdue</c> or
    /// <c>credit</c>.</summary>
    public async Task<Result<PayerBalanceList>> ListAsync(
        PayersShown show, long? blockId, string? search, string? sort, string? dir, int? page, int? pageSize, CancellationToken cancellationToken)
    {
        // A balance has no time of its own, so the list is by apartment and not by the newest change.
        const string Apartment = "apartment";
        var parsed = ListQuery.Parse(sort ?? Apartment, dir, page, pageSize, Apartment, "owed", "overdue", "credit");
        if (!parsed.IsSuccess)
        {
            return Result.Failure<PayerBalanceList>(parsed.Errors);
        }

        var query = parsed.Value;
        var balances = await BalancesAsync(null, cancellationToken);
        var payers = await PayersAsync(balances.Keys, cancellationToken);
        var today = await treasury.TodayAsync(cancellationToken);
        var key = PersianText.SearchKey(search);
        var found = payers
            .Where(p => (blockId is null || p.BlockId == blockId)
                && (key.Length == 0 || p.Reference.Payers.Append(p.Reference.Apartment).Any(text => PersianText.SearchKey(text).Contains(key, StringComparison.Ordinal))))
            .Select(p => balances[p.Reference.TenureId].Of(p.Reference))
            .Where(b => show switch
            {
                PayersShown.Overdue => b.Overdue > 0,
                PayersShown.WithCredit => b.Credit > 0,
                PayersShown.Former => b.Payer.To < today && (b.Owed != 0 || b.Credit != 0),
                PayersShown.Deactivated => b.Deactivated > 0,
                _ => b.Owed != 0 || b.Credit != 0,
            })
            .ToList();

        // The payers come by apartment, and sorting keeps that order among equals.
        Func<PayerBalance, long>? amount = query.Sort switch
        {
            "owed" => b => b.Owed,
            "overdue" => b => b.Overdue,
            "credit" => b => b.Credit,
            _ => null,
        };
        IEnumerable<PayerBalance> sorted = (amount, query.Descending) switch
        {
            (null, false) => found,
            (null, true) => found.AsEnumerable().Reverse(),
            ({ } by, false) => found.OrderBy(by),
            ({ } by, true) => found.OrderByDescending(by),
        };
        return new PayerBalanceList(
            [.. sorted.Skip(query.Skip).Take(query.PageSize)],
            query.Page,
            query.PageSize,
            found.Count,
            found.Sum(b => b.Owed),
            found.Sum(b => b.Overdue),
            found.Sum(b => b.Credit),
            found.Sum(b => b.Deactivated));
    }

    /// <summary>What all payers together owe and have.</summary>
    internal async Task<OwedTotals> TotalsAsync(CancellationToken cancellationToken)
    {
        var balances = (await BalancesAsync(null, cancellationToken)).Values;
        return new OwedTotals(balances.Sum(b => b.Owed), balances.Sum(b => b.Overdue), balances.Sum(b => b.Deactivated), balances.Sum(b => b.Credits.Sum(c => c.Rials)));
    }

    /// <summary>Who can pay now, also in advance (<see cref="CurrentAsync"/>). An apartment with exactly this number comes
    /// first.</summary>
    internal async Task<IReadOnlyList<PayerBalance>> FindPayersAsync(string? search, int take, CancellationToken cancellationToken)
    {
        var key = PersianText.SearchKey(search);
        return [.. (await CurrentAsync(cancellationToken)).Select(p => p.Balance)
            .Where(b => key.Length == 0 || b.Payer.Payers.Append(b.Payer.Apartment).Any(text => PersianText.SearchKey(text).Contains(key, StringComparison.Ordinal)))
            .OrderByDescending(b => key.Length > 0 && PersianText.SearchKey(b.Payer.Apartment) == key)
            .Take(take)];
    }

    /// <summary>The tenures that run, and other ones that still owe something, deactivated debts included, or have credit; by
    /// apartment.</summary>
    internal async Task<IReadOnlyList<PlacedBalance>> CurrentAsync(CancellationToken cancellationToken)
    {
        var balances = await BalancesAsync(null, cancellationToken);
        var today = await treasury.TodayAsync(cancellationToken);
        var running = await db.Tenures.AsNoTracking().Where(t => t.FromDate <= today && (t.ToDate == null || t.ToDate >= today)).Select(t => t.Id).ToListAsync(cancellationToken);
        return [.. (await PayersAsync(running.Union(balances.Keys), cancellationToken))
            .Select(p => new PlacedBalance(p.BlockId, (balances.GetValueOrDefault(p.Reference.TenureId) ?? new Balance()).Of(p.Reference)))];
    }

    /// <summary>The debts and the credit of one tenure, also when it has none.</summary>
    public async Task<Result<PayerAccount>> GetAsync(long tenureId, CancellationToken cancellationToken) =>
        (await AccountsAsync([tenureId], cancellationToken)).SingleOrDefault() is { } account ? account : new DomainError(ErrorCodes.NotFound);

    /// <summary>The debts and the credit of tenures, by apartment. Payers see nothing of their deactivated debts (R-0011
    /// FR-10).</summary>
    internal async Task<IReadOnlyList<PayerAccount>> AccountsAsync(IReadOnlyCollection<long> tenureIds, CancellationToken cancellationToken, bool forPayers = false)
    {
        var payers = await PayersAsync(tenureIds, cancellationToken);
        var balances = await BalancesAsync(tenureIds, cancellationToken);
        var rows = await RowsAsync(db.Obligations.AsNoTracking().Where(o => tenureIds.Contains(o.TenureId) && !o.IsCancelled && !(forPayers && o.IsDeactivated)), cancellationToken);
        var line = await LinesAsync(rows, cancellationToken);
        var today = await treasury.TodayAsync(cancellationToken);
        var byTenure = rows.ToLookup(r => r.Debt.Debt.TenureId);
        var deactivations = await DeactivationsAsync(rows, cancellationToken);
        var origins = await OriginsAsync(rows, cancellationToken);
        return [.. payers.Select(p => Account(p.Reference, balances.GetValueOrDefault(p.Reference.TenureId) ?? new Balance()))];

        PayerAccount Account(PayerReference payer, Balance balance) => new(
            forPayers ? balance.Of(payer) with { Deactivated = 0 } : balance.Of(payer),
            [.. balance.Credits.OrderBy(c => c.Fund).Select(c => new FundAmount((Contracts.Ledger.FundCode)(int)c.Fund, c.Rials))],
            [.. byTenure[payer.TenureId].GroupBy(r => r.Reference).Select(g =>
            {
                var (first, lines) = (g.First(), g.Select(r => r.Debt.Debt).ToList());
                var due = first.Debt.Debt.DueDate;
                var isOverdue = due < today && g.Any(r => r.Debt.Debt.Open.IsPositive);
                return new DebtItem(
                    g.Key,
                    first.From,
                    first.To,
                    due,
                    lines.Sum(d => d.AmountRials),
                    lines.Sum(d => d.PaidRials),
                    lines.Sum(d => d.WrittenOffRials),
                    lines.Sum(d => d.MovedRials),
                    isOverdue,
                    deactivations.GetValueOrDefault((payer.TenureId, first.Debt.Key)),
                    origins([.. g]),
                    [.. g.Select(r =>
                {
                    var (category, block) = line(r);
                    var debt = r.Debt.Debt;
                    return new DebtLine((DebtKind)(int)debt.Kind, category, (Contracts.Ledger.FundCode)(int)debt.Fund, block, debt.AmountRials, debt.PaidRials, debt.WrittenOffRials, debt.MovedRials);
                })]);
            })]);
    }

    /// <summary>Debts with what is behind them, in the order they are paid; tracked when the query is.</summary>
    internal async Task<IReadOnlyList<DebtRow>> RowsAsync(IQueryable<Obligation> debts, CancellationToken cancellationToken)
    {
        var rows = await (
            from debt in debts
            join l in db.ChargeLines on debt.ChargeLineId equals (long?)l.Id into itsLine
            from line in itsLine.DefaultIfEmpty()
            join b in db.ChargeBatches on line!.BatchId equals (long?)b.Id into itsCharge
            from charge in itsCharge.DefaultIfEmpty()
            select new
            {
                Debt = debt,
                line!.BatchId,
                Position = (int?)line.Position,
                line.BlockId,
                CategoryId = (long?)line.CategoryId,
                Name = (string?)charge!.Name,
                From = (DateOnly?)charge.PeriodFrom,
                To = (DateOnly?)charge.PeriodTo,
            }).ToListAsync(cancellationToken);
        var byId = rows.ToDictionary(r => r.Debt.Id);
        return
        [
            .. TenureDebt.InOrder(rows.Select(r => new TenureDebt(r.Debt, r.BatchId, r.Position ?? 0, r.BlockId))).Select(d =>
            {
                var row = byId[d.Debt.Id];
                return new DebtRow(d, row.Name, row.From, row.To, row.CategoryId);
            }),
        ];
    }

    /// <summary>Names the cost category and the block of each debt.</summary>
    internal async Task<Func<DebtRow, (CostCategoryReference? Category, BlockReference? Block)>> LinesAsync(IEnumerable<DebtRow> rows, CancellationToken cancellationToken)
    {
        var ids = rows.Select(r => r.CategoryId).OfType<long>().Distinct().ToList();
        var categories = await db.CostCategories.AsNoTracking().Where(c => ids.Contains(c.Id))
            .ToDictionaryAsync(c => c.Id, c => new CostCategoryReference(c.Id, c.NameFa, c.NameEn), cancellationToken);
        var blocks = await ShownBlocks.ByIdAsync(db, cancellationToken);
        return row => (row.CategoryId is { } id ? categories[id] : null, blocks.Find(row.Debt.BlockId));
    }

    /// <summary>Tenures with their apartments, by block and apartment, the resident before the owner.</summary>
    internal async Task<IReadOnlyList<PlacedPayer>> PayersAsync(IEnumerable<long> tenureIds, CancellationToken cancellationToken)
    {
        var tenures = await PayingTenure.FindAsync(db, tenureIds, cancellationToken);
        var apartmentIds = tenures.Values.Select(t => t.ApartmentId).Distinct().ToList();
        var apartments = await db.Apartments.AsNoTracking().Where(a => apartmentIds.Contains(a.Id))
            .Join(db.Blocks, a => a.BlockId, b => b.Id, (a, b) => new { a.Id, a.Number, a.BlockId, b.SortOrder })
            .ToDictionaryAsync(a => a.Id, cancellationToken);
        var blocks = await ShownBlocks.ByIdAsync(db, cancellationToken);
        return
        [
            .. tenures.Values.Select(t => (Tenure: t, Apartment: apartments[t.ApartmentId]))
                .OrderBy(t => t.Apartment.SortOrder).ThenBy(t => t.Apartment.BlockId)
                .ThenBy(t => t.Apartment.Number.Length).ThenBy(t => t.Apartment.Number, StringComparer.Ordinal)
                .ThenByDescending(t => t.Tenure.Kind).ThenBy(t => t.Tenure.From).ThenBy(t => t.Tenure.Id)
                .Select(t => new PlacedPayer(
                    t.Apartment.BlockId,
                    new PayerReference(
                        t.Tenure.Id,
                        t.Apartment.Id,
                        ApartmentLabel.Of(blocks.Find(t.Apartment.BlockId)?.Name, t.Apartment.Number),
                        (Contracts.People.TenureKind)(int)t.Tenure.Kind,
                        t.Tenure.Payers,
                        t.Tenure.From,
                        t.Tenure.To))),
        ];
    }

    /// <summary>The credit of every tenure, or of some, by fund; tenures without any are left out.</summary>
    internal async Task<Dictionary<long, IReadOnlyDictionary<FundCode, Money>>> CreditsAsync(IReadOnlyCollection<long>? tenureIds, CancellationToken cancellationToken)
    {
        var all = tenureIds is null;
        var wanted = tenureIds ?? [];
        var credits = await db.JournalLines.AsNoTracking()
            .Where(l => l.TenureId != null && (all || wanted.Contains(l.TenureId.Value))
                && db.Accounts.Any(a => a.Id == l.AccountId && (a.Code == ChartOfAccounts.AdvancesFromResidents || a.Code == ChartOfAccounts.AdvancesFromOwners)))
            .Join(db.Funds, l => l.FundId, f => f.Id, (l, f) => new { l.TenureId, f.Code, Net = l.CreditRials - l.DebitRials })
            .GroupBy(l => new { l.TenureId, l.Code })
            .Select(g => new { TenureId = g.Key.TenureId!.Value, g.Key.Code, Rials = g.Sum(l => l.Net) })
            .Where(c => c.Rials != 0)
            .ToListAsync(cancellationToken);
        return credits.GroupBy(c => c.TenureId)
            .ToDictionary(g => g.Key, g => (IReadOnlyDictionary<FundCode, Money>)g.ToDictionary(c => c.Code, c => Money.FromRials(c.Rials)));
    }

    /// <summary>Refuses a reversal that took back more credit than the tenure still had. Called after the reversing entry was
    /// posted, under the building's lock.</summary>
    internal async Task<DomainError?> CheckCreditLeftAsync(long tenureId, FundCode fund, CancellationToken cancellationToken) =>
        (await CreditsAsync([tenureId], cancellationToken)).TryGetValue(tenureId, out var credit) && credit.GetValueOrDefault(fund).IsNegative
            ? new DomainError(PaymentErrors.CreditUsed)
            : null;

    /// <summary>Refuses what would change debts that a claim of the tenure could still pay (R-0011 FR-8, FR-10).</summary>
    internal async Task<DomainError?> CheckNoClaimAsync(long tenureId, IReadOnlyCollection<DebtKey> keys, CancellationToken cancellationToken)
    {
        var waiting = await db.PaymentClaims.AsNoTracking().Include(c => c.Debts)
            .Where(c => c.TenureId == tenureId && c.Status == Domain.Payments.ClaimStatus.Submitted).ToListAsync(cancellationToken);
        return waiting.Any(c => c.MayPay(keys)) ? new DomainError(PaymentErrors.ClaimPending) : null;
    }

    /// <summary>The tenures that owed the debts first.</summary>
    internal async Task<IReadOnlyDictionary<long, Tenure>> FirstTenuresAsync(IEnumerable<DebtRow> rows, CancellationToken cancellationToken)
    {
        var ids = rows.Select(r => FirstTenureOf(r)).Distinct().ToList();
        return await db.Tenures.AsNoTracking().Where(t => ids.Contains(t.Id)).ToDictionaryAsync(t => t.Id, cancellationToken);
    }

    /// <summary>The days of a charge on which those who owed its <paramref name="lines"/> first lived there; all its days when it
    /// was charged to them for others, and none for an opening debt.</summary>
    internal static (DateOnly? From, DateOnly? To) DaysOf(IReadOnlyList<DebtRow> lines, IReadOnlyDictionary<long, Tenure> first)
    {
        if (lines[0] is not { From: { } from, To: { } to })
        {
            return (null, null);
        }

        var days = lines.Select(l => first[FirstTenureOf(l)]).Distinct()
            .SelectMany(t => DateWindow.Clip(t.FromDate, t.ToDate, [new DateWindow(from, to)])).ToList();
        return days.Count == 0 ? (from, to) : (days.Min(d => d.From), days.Max(d => d.To));
    }

    private static long FirstTenureOf(DebtRow row) => row.Debt.Debt.FirstTenureId ?? row.Debt.Debt.TenureId;

    /// <summary>Tells where the lines of a debt came from, when it was moved (R-0011 FR-8).</summary>
    internal async Task<Func<IReadOnlyList<DebtRow>, DebtOrigin?>> OriginsAsync(IReadOnlyList<DebtRow> rows, CancellationToken cancellationToken)
    {
        var moved = rows.Where(r => r.Debt.Debt.MoveId is not null).ToList();
        if (moved.Count == 0)
        {
            return _ => null;
        }

        var ids = moved.Select(r => r.Debt.Debt.MoveId!.Value).Distinct().ToList();
        var moves = await db.DebtMoves.AsNoTracking().Where(m => ids.Contains(m.Id))
            .Join(db.Tenures, m => m.FromTenureId, t => t.Id, (m, t) => new { m.Id, m.MovedOn, t.ToDate }).ToDictionaryAsync(m => m.Id, cancellationToken);
        var first = await FirstTenuresAsync(moved, cancellationToken);
        return lines =>
        {
            if (lines[0].Debt.Debt.MoveId is not { } id)
            {
                return null;
            }

            // An end date taken out since leaves the day of the move as the last one known.
            var (from, to) = DaysOf(lines, first);
            var move = moves[id];
            return new DebtOrigin(move.MovedOn!.Value, from, to, move.ToDate ?? move.MovedOn.Value);
        };
    }

    /// <summary>The last deactivation of each debt that is deactivated.</summary>
    private async Task<IReadOnlyDictionary<(long TenureId, DebtKey Key), DebtDeactivation>> DeactivationsAsync(IReadOnlyList<DebtRow> rows, CancellationToken cancellationToken)
    {
        var debts = rows.Where(r => r.Debt.Debt.IsDeactivated).Select(r => (r.Debt.Debt.TenureId, r.Debt.Key)).ToHashSet();
        if (debts.Count == 0)
        {
            return new Dictionary<(long, DebtKey), DebtDeactivation>();
        }

        var tenures = debts.Select(d => d.TenureId).Distinct().ToList();
        var changes = await db.DebtStatusChanges.AsNoTracking()
            .Where(c => tenures.Contains(c.TenureId) && c.Action == DebtStatusAction.Deactivated).OrderBy(c => c.Id).ToListAsync(cancellationToken);
        var last = changes.GroupBy(c => (c.TenureId, c.Key)).Where(g => debts.Contains(g.Key)).ToDictionary(g => g.Key, g => g.Last());
        var people = await users.FindManyAsync([.. last.Values.Select(c => c.ByUserId).Distinct()], cancellationToken);
        return last.ToDictionary(c => c.Key, c => new DebtDeactivation(c.Value.At, people.GetValueOrDefault(c.Value.ByUserId)?.DisplayName, c.Value.Reason));
    }

    /// <summary>What every tenure, or some, owe and have, and what is deactivated; tenures without any are left out.</summary>
    private async Task<Dictionary<long, Balance>> BalancesAsync(IReadOnlyCollection<long>? tenureIds, CancellationToken cancellationToken)
    {
        var all = tenureIds is null;
        var wanted = tenureIds ?? [];
        var today = await treasury.TodayAsync(cancellationToken);
        var owed = await db.Obligations.AsNoTracking()
            .Where(o => !o.IsCancelled && (all || wanted.Contains(o.TenureId)))
            .Select(o => new { o.TenureId, o.IsDeactivated, IsOverdue = o.DueDate < today, Rials = o.AmountRials - o.PaidRials - o.WrittenOffRials - o.MovedRials })
            .Where(o => o.Rials > 0)
            .GroupBy(o => o.TenureId)
            .Select(g => new
            {
                g.Key,
                Owed = g.Sum(o => o.IsDeactivated ? 0 : o.Rials),
                Overdue = g.Sum(o => o.IsOverdue && !o.IsDeactivated ? o.Rials : 0),
                Deactivated = g.Sum(o => o.IsDeactivated ? o.Rials : 0),
            })
            .ToListAsync(cancellationToken);
        var balances = owed.ToDictionary(o => o.Key, o => new Balance { Owed = o.Owed, Overdue = o.Overdue, Deactivated = o.Deactivated });
        foreach (var (tenure, credits) in await CreditsAsync(tenureIds, cancellationToken))
        {
            balances[tenure] = (balances.GetValueOrDefault(tenure) ?? new Balance()) with { Credits = [.. credits.Select(c => (c.Key, c.Value.Rials))] };
        }

        return balances;
    }

    /// <summary>A payer and the block they are listed under.</summary>
    internal sealed record PlacedPayer(long BlockId, PayerReference Reference);

    /// <summary>The same with what they owe and have.</summary>
    internal sealed record PlacedBalance(long BlockId, PayerBalance Balance);

    private sealed record Balance
    {
        public long Owed { get; init; }

        public long Overdue { get; init; }

        public long Deactivated { get; init; }

        public IReadOnlyList<(FundCode Fund, long Rials)> Credits { get; init; } = [];

        public PayerBalance Of(PayerReference payer) => new(payer, Owed, Overdue, Credits.Sum(c => c.Rials), Deactivated);
    }
}
