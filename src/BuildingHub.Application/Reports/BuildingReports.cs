using BuildingHub.Application.Buildings;
using BuildingHub.Application.Common;
using BuildingHub.Application.Payments;
using BuildingHub.Contracts.Building;
using BuildingHub.Contracts.Reports;
using BuildingHub.Domain.Common;
using BuildingHub.Domain.Ledger;

namespace BuildingHub.Application.Reports;

/// <summary>The summaries of the building and of its blocks (R-0014 FR-3, R-0028 FR-7, FR-10), for everyone who reads
/// reports.</summary>
public sealed class BuildingReports(IAppDb db, ReportReaders readers, ReportPeriods periods, LedgerSums ledger, CostFigureReader costs, TenureDebts debts)
{
    /// <summary>What came in, what went out and what is left. With a block it leaves out what the blocks share: the funds and the
    /// debts (ADR 0023).</summary>
    public async Task<Result<BuildingSummary>> SummaryAsync(PeriodChoice choice, long? blockId, bool wholeBuilding, CancellationToken cancellationToken)
    {
        if (await ledger.CheckAsync(new LineFilter(BlockId: blockId), cancellationToken) is { } unknown)
        {
            return unknown;
        }

        var reader = await readers.GetAsync(cancellationToken);
        var found = await periods.ForReportsAsync(choice, reader, cancellationToken);
        if (!found.IsSuccess)
        {
            return Result.Failure<BuildingSummary>(found.Errors);
        }

        var period = found.Value;
        if (reader.Check(blockId, period) is { } hidden)
        {
            return hidden;
        }

        var figures = await costs.ReadAsync(period, cancellationToken);
        var ofAll = blockId is null && !wholeBuilding;
        Func<long?, bool> counts = ofAll ? _ => true : b => b == blockId && (blockId is null || !wholeBuilding);
        var (income, spending) = (figures.Income(counts), figures.Spending(counts));
        return new BuildingSummary(
            period.Period,
            income.Sum(l => l.Amount),
            spending.Sum(l => l.Amount),
            income,
            spending,
            figures.Uncharged(counts),
            ofAll ? await FundsAsync(period, figures, cancellationToken) : null,
            ofAll && reader.IsCurrent ? await debts.TotalsAsync(cancellationToken) : null);
    }

    /// <summary>What was recorded for each block in the period. Members get other blocks as totals per cost category; the records of
    /// the whole building are for who reads the books, others find them in the summary.</summary>
    public async Task<Result<BlockSummary>> BlocksAsync(PeriodChoice choice, CancellationToken cancellationToken)
    {
        var reader = await readers.GetAsync(cancellationToken);
        var found = await periods.ForReportsAsync(choice, reader, cancellationToken);
        if (!found.IsSuccess)
        {
            return Result.Failure<BlockSummary>(found.Errors);
        }

        var period = found.Value;
        var blocks = await ShownBlocks.ListAsync(db, cancellationToken);
        if (blocks.Count == 0)
        {
            return new BlockSummary(period.Period, [], null);
        }

        var figures = await costs.ReadAsync(period, cancellationToken);
        var entries = ledger.UpTo(period.To).Where(e => e.EntryDate >= period.From);

        // These change what is owed, but nobody paid and nothing was charged.
        IReadOnlyList<BlockSum> notPaid =
        [
            .. await ledger.SumByBlockAsync(ledger.OfKind(entries, JournalEntryKind.WriteOff), cancellationToken),
            .. await ledger.SumByBlockAsync(ledger.OfKind(entries, JournalEntryKind.Opening), cancellationToken),
        ];
        return new BlockSummary(
            period.Period,
            [.. blocks.Select(b => new BlockFigures(
                b, reader.IsOwn(b.Id), reader.SeesBlock(b.Id, period.From, period.To) ? Funds(figures, notPaid, b.Id) : null, Categories(figures, b)))],
            reader.ReadsBooks(period.From, period.To) ? Funds(figures, notPaid, null) : null);
    }

    private async Task<IReadOnlyList<FundSummary>> FundsAsync(FoundPeriod period, CostFigures figures, CancellationToken cancellationToken)
    {
        var from = period.From;
        var upTo = ledger.UpTo(period.To);
        var sums = await ledger.SumAsync(upTo, new LineFilter(), from, cancellationToken);
        var openings = await ledger.SumByBlockAsync(ledger.OfKind(upTo.Where(e => e.EntryDate >= from), JournalEntryKind.Opening), cancellationToken);
        return
        [
            .. Enum.GetValues<FundCode>().Select(fund =>
            {
                var ofFund = sums.Where(s => s.Fund == fund).ToList();
                var inPeriod = figures.Entries.Where(s => s.Fund == fund).ToList();
                var opened = -openings.Where(s => s.Fund == fund && s.Account.Type == AccountType.FundBalance).Sum(s => s.Net);
                return new FundSummary(
                    (Contracts.Ledger.FundCode)(int)fund,
                    opened - ofFund.Where(s => !s.InPeriod && IsWorth(s.Account)).Sum(s => s.Net),
                    -inPeriod.Where(s => s.Account.Type == AccountType.Income).Sum(s => s.Net),
                    inPeriod.Where(s => CostFigures.IsCost(s.Account)).Sum(s => s.Net),
                    -inPeriod.Where(s => s.Account.Type == AccountType.FundBalance).Sum(s => s.Net) - opened,
                    -ofFund.Where(s => IsWorth(s.Account)).Sum(s => s.Net),
                    ofFund.Where(s => ChartOfAccounts.HoldsMoney(s.Account.Code)).Sum(s => s.Net));
            }),
        ];

        // Income and costs belong to the fund before closing the year moves them to its balance.
        static bool IsWorth(Account account) => account.Type == AccountType.FundBalance || account.CountsWithinYear;
    }

    private static IReadOnlyList<BlockFund> Funds(CostFigures figures, IReadOnlyList<BlockSum> notPaid, long? blockId) =>
    [
        .. Enum.GetValues<FundCode>()
            .Select(fund =>
            {
                var rows = figures.Entries.Where(s => s.BlockId == blockId && s.Fund == fund).ToList();
                var charged = -rows.Where(s => s.Account.Type == AccountType.Income).Sum(s => s.Net);
                var spent = rows.Where(s => CostFigures.IsCost(s.Account)).Sum(s => s.Net);
                var stillOwed = Owed(rows) - Owed(notPaid.Where(s => s.BlockId == blockId && s.Fund == fund));
                return new BlockFund((Contracts.Ledger.FundCode)(int)fund, charged, charged - stillOwed, spent, charged - spent);
            })
            .Where(f => (f.Charged, f.Collected, f.Spent) != (0, 0, 0)),
    ];

    private static long Owed(IEnumerable<BlockSum> sums) =>
        sums.Where(s => s.Account.Code is ChartOfAccounts.ReceivableFromResidents or ChartOfAccounts.ReceivableFromOwners).Sum(s => s.Net);

    private static IReadOnlyList<BlockCategory> Categories(CostFigures figures, BlockReference block)
    {
        var charged = figures.Income(b => b == block.Id).Select(l => (l.Category, l.Account, Charged: l.Amount, Spent: 0L));
        var spent = figures.Spending(b => b == block.Id).Select(l => (l.Category, l.Account, Charged: 0L, Spent: l.Amount));
        return
        [
            .. charged.Concat(spent).GroupBy(l => (l.Category, l.Account))
                .Select(g => new BlockCategory(g.Key.Category, g.Key.Account, g.Sum(l => l.Charged), g.Sum(l => l.Spent))),
        ];
    }
}
