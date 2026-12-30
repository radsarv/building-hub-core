using BuildingHub.Application.Common;
using BuildingHub.Contracts.Reports;
using BuildingHub.Contracts.Treasury;
using BuildingHub.Domain.Charges;
using BuildingHub.Domain.Ledger;
using Microsoft.EntityFrameworkCore;

namespace BuildingHub.Application.Reports;

/// <summary>What was charged and spent for a cost category, in the period or before it.</summary>
internal sealed record CategorySum(CostCategory Category, long? BlockId, bool InPeriod, long Charged, long Spent);

/// <summary>
/// What came in and went out in a period, told by cost category (R-0014 FR-3, R-0028 FR-7). Several categories share an account
/// of the ledger, so the amounts of a category come from its charges and expenses; whatever else the ledger has on an account,
/// such as other income, is told by the account. Both together are always what the ledger has.
/// </summary>
internal sealed class CostFigures(IReadOnlyList<CategorySum> categories, IReadOnlyList<BlockSum> entries, IReadOnlyList<BlockSum> ofCharges)
{
    /// <summary>Everything posted in the period but the closing entries of a year.</summary>
    public IReadOnlyList<BlockSum> Entries => entries;

    /// <summary>The income of some blocks, the largest first. A category has its rounding with it, and the collection buffer is
    /// a line of its own.</summary>
    public IReadOnlyList<CategoryAmount> Income(Func<long?, bool> counts)
    {
        var charged = ofCharges.Where(s => s.Account.Code != ChartOfAccounts.BufferContributions);
        var others = entries.Concat(charged.Select(s => s with { Net = -s.Net }))
            .Where(s => s.Account.Type == AccountType.Income && counts(s.BlockId))
            .Select(s => (s.Account, Amount: -s.Net));
        return Lines(counts, c => c.Charged, others);
    }

    /// <summary>What some blocks cost, the largest first.</summary>
    public IReadOnlyList<CategoryAmount> Spending(Func<long?, bool> counts)
    {
        var costs = entries.Where(s => IsCost(s.Account) && counts(s.BlockId)).ToList();
        var accounts = costs.Select(s => s.Account).DistinctBy(a => a.Id).ToDictionary(a => a.Id);
        var others = costs.Select(s => (s.Account, Amount: s.Net))
            .Concat(categories.Where(c => c.InPeriod && c.Spent != 0 && counts(c.BlockId)).Select(c => (accounts[c.Category.ExpenseAccountId!.Value], -c.Spent)));
        return Lines(counts, c => c.Spent, others);
    }

    /// <summary>What was spent since the start of the books and not charged by the end of the period, for the categories that were
    /// charged on their own at least once: the others, such as cleaning, are paid by the monthly charge.</summary>
    public IReadOnlyList<UnchargedCosts> Uncharged(Func<long?, bool> counts) =>
    [
        .. categories.Where(c => counts(c.BlockId)).GroupBy(c => c.Category)
            .Select(g => (Category: g.Key, Spent: g.Sum(c => c.Spent), Charged: g.Sum(c => c.Charged)))
            .Where(c => c.Charged > 0 && c.Spent > c.Charged)
            .OrderByDescending(c => c.Spent - c.Charged).ThenBy(c => c.Category.Id)
            .Select(c => new UnchargedCosts(Reference(c.Category), c.Spent, c.Charged, c.Spent - c.Charged)),
    ];

    public static bool IsCost(Account account) => account.CountsWithinYear && account.Type != AccountType.Income;

    internal static CostCategoryReference Reference(CostCategory category) => new(category.Id, category.NameFa, category.NameEn);

    private IReadOnlyList<CategoryAmount> Lines(Func<long?, bool> counts, Func<CategorySum, long> amount, IEnumerable<(Account Account, long Amount)> others) =>
    [
        .. categories.Where(c => c.InPeriod && counts(c.BlockId)).GroupBy(c => c.Category).OrderBy(g => g.Key.Id)
            .Select(g => new CategoryAmount(Reference(g.Key), null, g.Sum(amount)))
            .Concat(others.GroupBy(o => o.Account.Id).Select(g => (g.First().Account, Amount: g.Sum(o => o.Amount)))
                .OrderBy(o => o.Account.Code, StringComparer.Ordinal)
                .Select(o => new CategoryAmount(null, LedgerSums.Reference(o.Account), o.Amount)))
            .Where(l => l.Amount != 0)
            .OrderByDescending(l => l.Amount),
    ];
}

/// <summary>Reads <see cref="CostFigures"/>.</summary>
public sealed class CostFigureReader(IAppDb db, LedgerSums ledger)
{
    internal async Task<CostFigures> ReadAsync(FoundPeriod period, CancellationToken cancellationToken)
    {
        var (first, last) = (period.From, period.To);
        var entries = ledger.UpTo(last).Where(e => e.EntryDate >= first);
        var categories = await db.CostCategories.AsNoTracking().ToDictionaryAsync(c => c.Id, cancellationToken);

        // The day a charge or an expense counts is the day of its entry; taking it back counts on the day of the reversing entry.
        // A debt that moved is counted with the tenure it was charged to.
        var charged = await (
            from entry in ledger.UpTo(last)
            join batch in db.ChargeBatches on (long?)(entry.ReversesEntryId ?? entry.Id) equals batch.JournalEntryId
            join line in db.ChargeLines on (long?)batch.Id equals line.BatchId
            join debt in db.Obligations on (long?)line.Id equals debt.ChargeLineId
            where debt.Kind == ObligationKind.Charge && debt.MovedFromId == null
            select new { line.CategoryId, line.BlockId, InPeriod = entry.EntryDate >= first, Rials = entry.ReversesEntryId == null ? debt.AmountRials : -debt.AmountRials })
            .GroupBy(d => new { d.CategoryId, d.BlockId, d.InPeriod })
            .Select(g => new { g.Key.CategoryId, g.Key.BlockId, g.Key.InPeriod, Rials = g.Sum(d => d.Rials) })
            .ToListAsync(cancellationToken);
        var spent = await ledger.ExpenseEntries(ledger.UpTo(last))
            .Select(e => new { e.Expense.CategoryId, e.Expense.BlockId, InPeriod = e.Date >= first, e.Rials })
            .GroupBy(e => new { e.CategoryId, e.BlockId, e.InPeriod })
            .Select(g => new { g.Key.CategoryId, g.Key.BlockId, g.Key.InPeriod, Rials = g.Sum(e => e.Rials) })
            .ToListAsync(cancellationToken);
        return new CostFigures(
            [
                .. charged.Select(c => new CategorySum(categories[c.CategoryId], c.BlockId, c.InPeriod, c.Rials, 0)),
                .. spent.Select(s => new CategorySum(categories[s.CategoryId], s.BlockId, s.InPeriod, 0, s.Rials)),
            ],
            await ledger.SumByBlockAsync(ledger.WithoutClosing(entries), cancellationToken),
            await ledger.SumByBlockAsync(ledger.OfKind(entries, JournalEntryKind.Charge), cancellationToken));
    }
}
