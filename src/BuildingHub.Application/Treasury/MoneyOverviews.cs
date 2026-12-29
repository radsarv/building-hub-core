using BuildingHub.Application.Buildings;
using BuildingHub.Application.Common;
using BuildingHub.Contracts.Treasury;
using BuildingHub.Domain.Ledger;
using Microsoft.EntityFrameworkCore;

namespace BuildingHub.Application.Treasury;

/// <summary>The building's money as the ledger has it now: per account, per fund, and per block for what was recorded for one
/// block (R-0012 FR-4, R-0028 FR-7, ADR 0023).</summary>
public sealed class MoneyOverviews(IAppDb db, BankAccounts accounts, TreasuryPosting treasury)
{
    public async Task<MoneyOverview> GetAsync(CancellationToken cancellationToken)
    {
        var funds = await FundsAsync(cancellationToken);
        return new MoneyOverview(
            (await accounts.ListAsync(cancellationToken)).FirstOrDefault(a => a.ActiveTo is null),
            funds.Sum(f => f.Bank),
            funds.Sum(f => f.Cash),
            funds.Sum(f => f.OwedToManagers),
            funds,
            await BlocksAsync(cancellationToken));
    }

    /// <summary>What every member may know of the whole building's money (R-0014 FR-6): what each fund holds, and what was spent
    /// per cost category in the fiscal year of today. Null before the books start.</summary>
    internal async Task<MemberTotals?> ForMembersAsync(CancellationToken cancellationToken)
    {
        var today = await treasury.TodayAsync(cancellationToken);
        if (await db.FiscalYears.AsNoTracking().Where(y => y.StartDate <= today).OrderByDescending(y => y.StartDate).FirstOrDefaultAsync(cancellationToken) is not { } year)
        {
            return null;
        }

        var spent = await db.Expenses.AsNoTracking()
            .Where(e => e.Date >= year.StartDate && e.Date <= year.EndDate && !db.JournalEntries.Any(r => r.ReversesEntryId == e.JournalEntryId))
            .Select(e => new { e.CategoryId, e.Amount })
            .ToListAsync(cancellationToken);
        var ids = spent.Select(e => e.CategoryId).Distinct().ToList();
        var categories = await db.CostCategories.AsNoTracking().Where(c => ids.Contains(c.Id)).ToDictionaryAsync(c => c.Id, cancellationToken);
        return new MemberTotals(
            [.. (await FundsAsync(cancellationToken)).Select(f => new FundAmount(f.Fund, f.Bank + f.Cash))],
            year.Label,
            [.. spent.GroupBy(e => e.CategoryId)
                .Select(g => new CategorySpending(categories[g.Key].NameFa, categories[g.Key].NameEn, g.Sum(e => e.Amount.Rials)))
                .OrderByDescending(s => s.Amount)]);
    }

    /// <summary>Every fund, also one without money.</summary>
    internal async Task<IReadOnlyList<FundMoney>> FundsAsync(CancellationToken cancellationToken)
    {
        var bank = await treasury.BalancesAsync(ChartOfAccounts.Bank, null, cancellationToken);
        var cash = await treasury.BalancesAsync(ChartOfAccounts.CashBox, null, cancellationToken);
        var owed = await treasury.BalancesAsync(ChartOfAccounts.PayableToManager, null, cancellationToken);
        return [.. Enum.GetValues<FundCode>().Select(f => new FundMoney(
            (Contracts.Ledger.FundCode)(int)f, bank.GetValueOrDefault(f), cash.GetValueOrDefault(f), -owed.GetValueOrDefault(f)))];
    }

    /// <summary>The lines that name a block, over all years. Closing entries name none, so they do not count. What is still
    /// owed on receivables of the block was charged and not collected, and neither was what was written off, although the reserve
    /// paid it (R-0011 FR-7).</summary>
    internal async Task<IReadOnlyList<BlockMoney>> BlocksAsync(CancellationToken cancellationToken)
    {
        var blocks = await ShownBlocks.ListAsync(db, cancellationToken);
        if (blocks.Count == 0)
        {
            return [];
        }

        var sums = await db.JournalLines.AsNoTracking().Where(l => l.BlockId != null)
            .Join(db.Accounts, l => l.AccountId, a => a.Id, (l, a) => new { l.BlockId, l.FundId, a.Type, IsReceivable = a.Code == "1200" || a.Code == "1210", Net = l.DebitRials - l.CreditRials })
            .Join(db.Funds, l => l.FundId, f => f.Id, (l, f) => new { l.BlockId, Fund = f.Code, l.Type, l.IsReceivable, l.Net })
            .GroupBy(l => new { l.BlockId, l.Fund, l.Type, l.IsReceivable })
            .Select(g => new { g.Key, Net = g.Sum(l => l.Net) })
            .ToListAsync(cancellationToken);
        var writtenOff = await db.Obligations.AsNoTracking().Where(o => o.WrittenOffRials > 0)
            .Join(db.ChargeLines.Where(l => l.BlockId != null), o => o.ChargeLineId, l => (long?)l.Id, (o, l) => new { BlockId = l.BlockId!.Value, o.Fund, o.WrittenOffRials })
            .GroupBy(o => new { o.BlockId, o.Fund })
            .Select(g => new { g.Key, Rials = g.Sum(o => o.WrittenOffRials) })
            .ToDictionaryAsync(g => (g.Key.BlockId, g.Key.Fund), g => g.Rials, cancellationToken);
        var byFund = sums.ToLookup(s => (Block: s.Key.BlockId!.Value, s.Key.Fund));
        return [.. blocks.SelectMany(block => Enum.GetValues<FundCode>().Select(fund =>
            {
                var rows = byFund[(block.Id, fund)].ToList();
                var charged = -rows.Where(r => r.Key.Type == AccountType.Income).Sum(r => r.Net);
                var spent = rows.Where(r => Account.IsYearly(r.Key.Type) && r.Key.Type != AccountType.Income).Sum(r => r.Net);
                var open = rows.Where(r => r.Key.IsReceivable).Sum(r => r.Net);
                return new BlockMoney(block, (Contracts.Ledger.FundCode)(int)fund, charged, charged - open - writtenOff.GetValueOrDefault((block.Id, fund)), spent, charged - spent);
            }))
            .Where(b => (b.Charged, b.Collected, b.Spent) != (0, 0, 0))];
    }
}

/// <summary>The totals of the building for its members.</summary>
internal sealed record MemberTotals(IReadOnlyList<FundAmount> Funds, string FiscalYear, IReadOnlyList<CategorySpending> Spent);

internal sealed record CategorySpending(string NameFa, string NameEn, long Amount);
