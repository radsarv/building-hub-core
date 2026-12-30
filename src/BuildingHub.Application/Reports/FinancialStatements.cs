using BuildingHub.Contracts.Reports;
using BuildingHub.Domain.Common;
using BuildingHub.Domain.Ledger;

namespace BuildingHub.Application.Reports;

/// <summary>The income statement and the balance sheet, per fund (R-0014 FR-3), for everyone who reads reports: they name accounts,
/// not payers (FR-5).</summary>
public sealed class FinancialStatements(ReportReaders readers, ReportPeriods periods, LedgerSums ledger)
{
    /// <summary>Income, running costs and major costs of the period, apart (R-0012 AC-3). The closing entries of a year are left
    /// out, so a closed year shows what it earned and spent.</summary>
    public async Task<Result<IncomeStatement>> IncomeAsync(PeriodChoice choice, LineFilter filter, CancellationToken cancellationToken)
    {
        if (await ledger.CheckAsync(filter, cancellationToken) is { } refused)
        {
            return refused;
        }

        var reader = await readers.GetAsync(cancellationToken);
        var found = await periods.ForReportsAsync(choice, reader, cancellationToken);
        if (!found.IsSuccess)
        {
            return Result.Failure<IncomeStatement>(found.Errors);
        }

        if (reader.Check(filter.BlockId, found.Value) is { } hidden)
        {
            return hidden;
        }

        var from = found.Value.From;
        var entries = ledger.WithoutClosing(ledger.UpTo(found.Value.To).Where(e => e.EntryDate >= from));
        var sums = await ledger.SumAsync(entries, filter, from, cancellationToken);
        var funds = sums.Where(s => s.Account.CountsWithinYear && s.Net != 0).GroupBy(s => s.Fund).OrderBy(g => g.Key).Select(g =>
        {
            var income = Lines(g, AccountType.Income);
            var running = Lines(g, AccountType.OperationalExpense);
            var major = Lines(g, AccountType.CapitalExpense, AccountType.ExceptionalExpense);
            return new FundIncome((Contracts.Ledger.FundCode)(int)g.Key, income, running, major, Total(Sum(income), Sum(running), Sum(major)));
        }).ToList();
        return new IncomeStatement(
            found.Value.Period,
            funds,
            Total(funds.Sum(f => f.Totals.Income), funds.Sum(f => f.Totals.RunningCosts), funds.Sum(f => f.Totals.MajorCosts)));

        static IncomeTotals Total(long income, long running, long major) => new(income, running, major, income - running - major);
    }

    /// <summary>What every fund has, owes and is worth at the end of the period. It has no block: the bank and the funds are
    /// shared (ADR 0023).</summary>
    public async Task<Result<BalanceSheet>> BalanceAsync(PeriodChoice choice, CancellationToken cancellationToken)
    {
        var found = await periods.ForReportsAsync(choice, await readers.GetAsync(cancellationToken), cancellationToken);
        if (!found.IsSuccess)
        {
            return Result.Failure<BalanceSheet>(found.Errors);
        }

        var (asOf, yearStart) = (found.Value.To, found.Value.YearStart);
        var entries = ledger.UpTo(asOf);
        var sums = await ledger.SumAsync(entries, new LineFilter(), yearStart, cancellationToken);
        var moves = await ledger.SumAsync(
            ledger.OfKind(entries.Where(e => e.EntryDate >= yearStart), JournalEntryKind.FundTransfer), new LineFilter(), yearStart, cancellationToken);
        var funds = Enum.GetValues<FundCode>().Select(fund =>
        {
            var ofFund = sums.Where(s => s.Fund == fund).ToList();
            var assets = Lines(ofFund, AccountType.Asset);
            var liabilities = Lines(ofFund, AccountType.Liability);

            // Closing empties the income and expenses of its year, so what they still hold is not in the fund yet.
            var worth = -ofFund.Where(s => s.Account.Type == AccountType.FundBalance || s.Account.CountsWithinYear).Sum(s => s.Net);
            var result = -ofFund.Where(s => s.Account.CountsWithinYear && s.InPeriod).Sum(s => s.Net);
            var moved = -moves.Where(s => s.Fund == fund && s.Account.Type == AccountType.FundBalance).Sum(s => s.Net);
            return new FundBalanceSheet(
                (Contracts.Ledger.FundCode)(int)fund,
                assets,
                liabilities,
                new BalanceSheetTotals(Sum(assets), Sum(liabilities), new FundWorth(worth - moved - result, moved, result, worth)));
        }).ToList();
        return new BalanceSheet(
            found.Value.Period,
            asOf,
            funds,
            new BalanceSheetTotals(
                funds.Sum(f => f.Totals.Assets),
                funds.Sum(f => f.Totals.Liabilities),
                new FundWorth(
                    funds.Sum(f => f.Totals.Worth.EarlierYears),
                    funds.Sum(f => f.Totals.Worth.MovedThisYear),
                    funds.Sum(f => f.Totals.Worth.ResultThisYear),
                    funds.Sum(f => f.Totals.Worth.Total))));
    }

    /// <summary>The accounts of some groups that have an amount, by code.</summary>
    private static IReadOnlyList<ReportAmount> Lines(IEnumerable<AccountSum> sums, params AccountType[] types) =>
    [
        .. sums.Where(s => types.Contains(s.Account.Type))
            .GroupBy(s => s.Account)
            .Select(g => new ReportAmount(LedgerSums.Reference(g.Key), LedgerSums.OnNormalSide(g.Key, g.Sum(s => s.Net))))
            .Where(a => a.Amount != 0),
    ];

    private static long Sum(IReadOnlyList<ReportAmount> lines) => lines.Sum(l => l.Amount);
}
