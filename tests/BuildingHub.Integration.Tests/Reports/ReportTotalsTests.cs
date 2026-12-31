using System.Globalization;
using BuildingHub.Application.Common;
using BuildingHub.Application.Ledger;
using BuildingHub.Contracts.Building;
using BuildingHub.Contracts.Ledger;
using BuildingHub.Contracts.Reports;
using BuildingHub.Domain.Common;
using BuildingHub.Domain.Ledger;
using BuildingHub.Integration.Tests.Infrastructure;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using static BuildingHub.Integration.Tests.Charges.ChargeData;
using static BuildingHub.Integration.Tests.Ledger.LedgerData;
using static BuildingHub.Integration.Tests.People.PeopleData;
using AccountType = BuildingHub.Contracts.Ledger.AccountType;
using FundCode = BuildingHub.Domain.Ledger.FundCode;
using JournalEntryKind = BuildingHub.Domain.Ledger.JournalEntryKind;

namespace BuildingHub.Integration.Tests.Reports;

/// <summary>Every report adds up to the ledger (R-0014 FR-3, R-0007 FR-6): random entries of three years, with reversals, moves
/// between funds and two blocks, before and after years are closed, opened again and closed anew. What is expected is worked out
/// here from the lines alone. Runs on both engines.</summary>
public sealed class ReportTotalsTests(DatabaseFixture database) : IAsyncLifetime
{
    private static readonly string[] Yearly = ["4100", "4400", "4600", "5100", "5200", "6200", "6900"];
    private static readonly string[] Lasting = ["1100", "1110", "2900"];

    private readonly CancellationToken _token = TestContext.Current.CancellationToken;
    private readonly Random _random = new(5101);
    private AppHost _host = null!;
    private ApiClient _manager = null!;
    private long[] _blocks = [];

    public async ValueTask InitializeAsync()
    {
        _host = await StartAsync(database);
        _manager = await ManagerAsync(_host);
        await ApartmentAsync(_host, "1");
        var two = await ApartmentAsync(_host, "2");
        _blocks = [.. (await _manager.PostOkAsync<IReadOnlyList<BlockItem>>(BuildingRoot + "/blocks/divide", new DivideBuildingRequest("A", "B", [two]))).Select(b => b.Id)];
    }

    public async ValueTask DisposeAsync()
    {
        _manager.Dispose();
        await _host.DisposeAsync();
    }

    [Fact]
    public async Task Every_report_adds_up_to_the_ledger_whatever_was_reversed_closed_or_opened_again()
    {
        await PostRandomAsync(150, First1403, Last1405);
        await CheckAsync();

        await CloseAsync(_host, _manager, await YearIdAsync(_manager, "1403"));
        var year = await YearIdAsync(_manager, "1404");
        await CloseAsync(_host, _manager, year);
        await _manager.PostOkAsync<FiscalYearClosingResponse>(
            $"{Root}/fiscal-years/{year}/reopen", new ReopenFiscalYearRequest("Forgotten bill", StaffAccounts.TotpCode(_host, "manager")), Guid.NewGuid());
        await PostRandomAsync(15, First1404, Last1404);
        await CheckAsync();

        await CloseAsync(_host, _manager, year);
        await CheckAsync();
    }

    private async Task CheckAsync()
    {
        var lines = await LinesAsync();
        var periods = new (string Query, DateOnly From, DateOnly To, DateOnly YearStart)[]
        {
            ("", First1405, Today, First1405),
            ($"period=FiscalYear&on={Text(First1403)}", First1403, Last1403, First1403),
            ($"period=FiscalYear&on={Text(Last1404)}", First1404, Last1404, First1404),
            ($"period=Month&on={Text(Bahman10Of1403)}", new(2025, 1, 20), new(2025, 2, 18), First1403),
            ($"period=Season&on={Text(Last1404)}", new(2025, 12, 22), Last1404, First1404),
            ($"from={Text(Bahman10Of1403)}&to={Text(Last1405)}", Bahman10Of1403, Last1405, First1405),
            ($"from={Text(First1404)}&to={Text(First1404)}", First1404, First1404, First1404),
        };
        foreach (var (query, from, to, yearStart) in periods)
        {
            var sheet = await ReadAsync<BalanceSheet>("balance-sheet", query);
            Assert.Equal((from, to, to), (sheet.Period.From, sheet.Period.To, sheet.AsOf));
            CheckBalanceSheet(sheet, [.. lines.Where(l => l.Date <= to)], yearStart);
            CheckSummary(await ReadAsync<BuildingSummary>("summary", query), [.. lines.Where(l => l.Date <= to)], from);
            CheckBlocks(await ReadAsync<BlockSummary>("blocks", query), [.. lines.Where(l => l.Date >= from && l.Date <= to && !l.IsClosing)]);
            foreach (var (filter, counts) in new (string, Func<Line, bool>)[]
            {
                ("", _ => true),
                ("fund=Reserve", l => l.Fund == FundCode.Reserve),
                ($"blockId={_blocks[1]}", l => l.Block == _blocks[1]),
                ("wholeBuilding=true&fund=ResidentOperating", l => l.Block is null && l.Fund == FundCode.ResidentOperating),
            })
            {
                var all = lines.Where(l => counts(l) && l.Date <= to).ToList();
                CheckTrialBalance(await ReadAsync<TrialBalanceResponse>("trial-balance", query, filter), all, from, isWhole: !filter.Contains("lock", StringComparison.Ordinal) && !filter.Contains("whole", StringComparison.Ordinal));
                CheckGeneralLedger(await ReadAsync<GeneralLedger>("general-ledger", query, filter), all, from);
                CheckIncome(await ReadAsync<IncomeStatement>("income-statement", query, filter), [.. all.Where(l => l.Date >= from && !l.IsClosing)]);
                await CheckAccountAsync("1100", query, filter, all, from);
            }

            await CheckAccountAsync("5200", query, "", [.. lines.Where(l => l.Date <= to)], from);
        }
    }

    private static void CheckTrialBalance(TrialBalanceResponse report, List<Line> lines, DateOnly from, bool isWhole)
    {
        var expected = lines.GroupBy(l => (l.Account, l.Fund)).OrderBy(g => g.Key.Account, StringComparer.Ordinal).ThenBy(g => g.Key.Fund)
            .Select(g => (g.Key.Account, (Contracts.Ledger.FundCode)(int)g.Key.Fund, Before(g, from), Debits(g, from), Credits(g, from), g.Sum(l => l.Net)))
            .Where(r => (r.Item3, r.Item4, r.Item5) != (0, 0, 0));
        Assert.Equal(expected, report.Items.Select(i => (i.AccountCode, i.Fund, i.Opening, i.Debit, i.Credit, i.Closing)));
        if (isWhole)
        {
            Assert.All(report.Items.GroupBy(i => i.Fund), f => Assert.Equal((0, 0, 0), (f.Sum(i => i.Opening), f.Sum(i => i.Debit - i.Credit), f.Sum(i => i.Closing))));
        }
    }

    private static void CheckGeneralLedger(GeneralLedger report, List<Line> lines, DateOnly from) => Assert.Equal(
        lines.GroupBy(l => l.Account).OrderBy(g => g.Key, StringComparer.Ordinal).Where(g => g.Any(l => l.Date >= from))
            .Select(g => (g.Key, Before(g, from), Debits(g, from), Credits(g, from), g.Sum(l => l.Net))),
        report.Accounts.Select(a => (a.Account.Code, a.Opening, a.Debit, a.Credit, a.Closing)));

    private static void CheckIncome(IncomeStatement report, List<Line> lines)
    {
        Assert.Equal(
            Amounts(lines.Where(l => Yearly.Contains(l.Account))),
            report.Funds.SelectMany(f => f.Income.Select(a => (f.Fund, a)).Concat(f.RunningCosts.Select(a => (f.Fund, a))).Concat(f.MajorCosts.Select(a => (f.Fund, a))))
                .Select(a => ((FundCode)(int)a.Fund, a.a.Account.Code, a.a.Account.Type == AccountType.Income ? -a.a.Amount : a.a.Amount)));
        foreach (var fund in report.Funds)
        {
            var own = lines.Where(l => (int)l.Fund == (int)fund.Fund).ToList();
            var (income, running, major) = (-Net(own, '4'), Net(own, '5'), Net(own, '6'));
            Assert.Equal(new IncomeTotals(income, running, major, income - running - major), fund.Totals);
        }

        var (allIncome, allRunning, allMajor) = (-Net(lines, '4'), Net(lines, '5'), Net(lines, '6'));
        Assert.Equal(new IncomeTotals(allIncome, allRunning, allMajor, allIncome - allRunning - allMajor), report.Totals);
    }

    /// <summary>Nothing here has a charge or an expense behind it, so every amount is told by its account.</summary>
    private static void CheckSummary(BuildingSummary report, List<Line> lines, DateOnly from)
    {
        var inPeriod = lines.Where(l => l.Date >= from && !l.IsClosing).ToList();
        Assert.Equal((-Net(inPeriod, '4'), Net(inPeriod, '5', '6')), (report.CameIn, report.WentOut));
        Assert.Equal(
            inPeriod.Where(l => l.Account[0] is '4' or '5' or '6').GroupBy(l => l.Account).Select(g => (g.Key, Net: g.Sum(l => l.Net))).Where(a => a.Net != 0).OrderBy(a => a.Key, StringComparer.Ordinal),
            report.Income.Select(l => (l.Account!.Code, -l.Amount)).Concat(report.Spending.Select(l => (l.Account!.Code, l.Amount))).OrderBy(a => a.Code, StringComparer.Ordinal));
        Assert.Empty(report.Uncharged);
        foreach (var fund in report.Funds!)
        {
            var own = lines.Where(l => (int)l.Fund == (int)fund.Fund).ToList();
            var now = own.Where(l => l.Date >= from && !l.IsClosing).ToList();
            Assert.Equal(
                new FundSummary(
                    fund.Fund,
                    -Net(own.Where(l => l.Date < from), '3', '4', '5', '6'),
                    -Net(now, '4'),
                    Net(now, '5', '6'),
                    -Net(now.Where(l => l.IsMove), '3'),
                    -Net(own, '3', '4', '5', '6'),
                    own.Where(l => l.Account is "1100" or "1110").Sum(l => l.Net)),
                fund);
            Assert.Equal(fund.End, fund.Start + fund.CameIn - fund.WentOut + fund.Moved);
        }
    }

    private void CheckBlocks(BlockSummary report, List<Line> lines)
    {
        Assert.Equal(_blocks, report.Blocks.Select(b => b.Block.Id));
        foreach (var (block, funds) in report.Blocks.Select(b => ((long?)b.Block.Id, b.Funds!)).Append((null, report.WholeBuilding!)))
        {
            Assert.Equal(
                lines.Where(l => l.Block == block && l.Account[0] is '4' or '5' or '6').Where(l => l.Block == block).GroupBy(l => l.Fund).OrderBy(g => g.Key)
                    .Select(g => ((int)g.Key, -Net(g, '4'), Net(g, '5', '6'))).Where(f => (f.Item2, f.Item3) != (0, 0)),
                funds.Select(f => ((int)f.Fund, f.Charged, f.Spent)));
        }
    }

    private static void CheckBalanceSheet(BalanceSheet report, List<Line> lines, DateOnly yearStart)
    {
        Assert.Equal(4, report.Funds.Count);
        foreach (var fund in report.Funds)
        {
            var own = lines.Where(l => (int)l.Fund == (int)fund.Fund).ToList();
            var thisYear = own.Where(l => l.Date >= yearStart).ToList();
            var result = -Net(thisYear, '4', '5', '6');
            var moved = -thisYear.Where(l => l.IsMove && l.Account[0] == '3').Sum(l => l.Net);
            var worth = -Net(own, '3', '4', '5', '6');
            Assert.Equal(new BalanceSheetTotals(Net(own, '1'), -Net(own, '2'), new FundWorth(worth - moved - result, moved, result, worth)), fund.Totals);
            Assert.Equal(fund.Totals.Assets, fund.Totals.Liabilities + fund.Totals.Worth.Total);
            Assert.Equal(
                Amounts(own.Where(l => l.Account[0] is '1' or '2')).Select(a => (a.Account, a.Net)),
                fund.Assets.Select(a => (a.Account.Code, a.Amount)).Concat(fund.Liabilities.Select(a => (a.Account.Code, -a.Amount))));
        }

        Assert.Equal(0, report.Totals.Worth.MovedThisYear);
        Assert.Equal((Net(lines, '1'), report.Funds.Sum(f => f.Totals.Worth.Total)), (report.Totals.Assets, report.Totals.Worth.Total));
        Assert.Equal(report.Totals.Assets, report.Totals.Liabilities + report.Totals.Worth.Total);
    }

    /// <summary>Reads an account page by page: each entry and fund once, in order, with the balance after it.</summary>
    private async Task CheckAccountAsync(string code, string query, string filter, List<Line> lines, DateOnly from)
    {
        var own = lines.Where(l => l.Account == code).ToList();
        var balance = Before(own, from);
        var expected = new List<(long, FundCode, long, long, long)>();
        foreach (var movement in own.Where(l => l.Date >= from).GroupBy(l => (l.Date, l.Entry, l.Fund)).OrderBy(g => g.Key))
        {
            balance += movement.Sum(l => l.Net);
            expected.Add((movement.Key.Entry, movement.Key.Fund, movement.Sum(l => l.Debit), movement.Sum(l => l.Credit), balance));
        }

        var found = new List<AccountMovement>();
        AccountLedger page;
        var number = 1;
        do
        {
            page = await ReadAsync<AccountLedger>($"accounts/{code}", query, filter, $"pageSize=40&page={number++}");
            Assert.Equal(
                (Before(own, from), Debits(own, from), Credits(own, from), own.Sum(l => l.Net), expected.Count),
                (page.Opening, page.Debit, page.Credit, page.Closing, page.Total));
            found.AddRange(page.Items);
        }
        while (page.Items.Count == 40);
        Assert.Equal(expected, found.Select(m => (m.EntryId, (FundCode)(int)m.Fund, m.Debit, m.Credit, m.Balance)));
    }

    private async Task<T> ReadAsync<T>(string report, params string[] query) =>
        await _manager.GetOkAsync<T>($"{LedgerReports}/{report}?{string.Join('&', query.Where(q => q.Length > 0))}");

    private static IEnumerable<(FundCode Fund, string Account, long Net)> Amounts(IEnumerable<Line> lines) =>
        lines.GroupBy(l => (l.Fund, l.Account)).OrderBy(g => g.Key.Fund).ThenBy(g => g.Key.Account, StringComparer.Ordinal)
            .Select(g => (g.Key.Fund, g.Key.Account, Net: g.Sum(l => l.Net))).Where(a => a.Net != 0);

    private static long Net(IEnumerable<Line> lines, params char[] groups) => lines.Where(l => groups.Contains(l.Account[0])).Sum(l => l.Net);

    private static long Before(IEnumerable<Line> lines, DateOnly from) => lines.Where(l => l.Date < from).Sum(l => l.Net);

    private static long Debits(IEnumerable<Line> lines, DateOnly from) => lines.Where(l => l.Date >= from).Sum(l => l.Debit);

    private static long Credits(IEnumerable<Line> lines, DateOnly from) => lines.Where(l => l.Date >= from).Sum(l => l.Credit);

    private static string Text(DateOnly date) => date.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);

    private Task<List<Line>> LinesAsync() => _host.WithDbAsync(async db =>
    {
        var accounts = await db.Accounts.ToDictionaryAsync(a => a.Id, a => a.Code, _token);
        var funds = await db.Funds.ToDictionaryAsync(f => f.Id, f => f.Code, _token);
        var entries = await db.JournalEntries.AsNoTracking().Include(e => e.Lines).ToDictionaryAsync(e => e.Id, _token);
        return entries.Values.SelectMany(e =>
        {
            var kind = e.ReversesEntryId is { } id ? entries[id].Kind : e.Kind;
            return e.Lines.Select(l => new Line(
                e.Id, e.EntryDate, accounts[l.AccountId], funds[l.FundId], l.BlockId, l.DebitRials, l.CreditRials,
                kind == JournalEntryKind.YearClose, kind == JournalEntryKind.FundTransfer));
        }).ToList();
    });

    /// <summary>Posts entries of one to three pairs of lines each. About one in six moves money between funds, and one in six is
    /// taken back later.</summary>
    private async Task PostRandomAsync(int count, DateOnly from, DateOnly to)
    {
        await using var scope = _host.Factory.Services.CreateAsyncScope();
        await AppHost.EnterSampleBuildingAsync(scope.ServiceProvider);
        var db = scope.ServiceProvider.GetRequiredService<IAppDb>();
        var posting = scope.ServiceProvider.GetRequiredService<LedgerPostingService>();
        for (var i = 0; i < count; i++)
        {
            var date = Between(from, to);
            var isMove = _random.Next(6) == 0;
            var draft = isMove
                ? new JournalEntryDraft(date, JournalEntryKind.FundTransfer, "Move", Move(Amount()))
                : new JournalEntryDraft(date, JournalEntryKind.Adjusting, "Random", [.. Enumerable.Range(0, _random.Next(1, 4)).SelectMany(_ => Pair())]);
            var posted = await db.InTransactionAsync(token => posting.PostAsync(draft, token), _token);
            Assert.True(posted.IsSuccess, posted.IsSuccess ? "" : posted.Errors[0].Code);
            if (_random.Next(6) == 0)
            {
                var id = posted.Value.Id;
                Assert.True((await db.InTransactionAsync(token => posting.ReverseAsync(id, Between(date, to), "Wrong", token), _token)).IsSuccess);
            }
        }
    }

    private IEnumerable<JournalLineDraft> Pair()
    {
        var fund = (FundCode)_random.Next(4);
        var amount = Amount();
        var block = _random.Next(3) is var b and < 2 ? _blocks[b] : (long?)null;
        var (one, other) = (Pick(Yearly), Pick(Lasting));
        var isDebit = _random.Next(2) == 0;
        return
        [
            new JournalLineDraft(one, fund, isDebit, amount, BlockId: block),
            new JournalLineDraft(other, fund, !isDebit, amount, BlockId: _random.Next(4) == 0 ? null : block),
        ];
    }

    private JournalLineDraft[] Move(Money amount)
    {
        var from = _random.Next(4);
        var to = (from + _random.Next(1, 4)) % 4;
        return
        [
            JournalLineDraft.Debit(ChartOfAccounts.BalanceAccountOf((FundCode)from), (FundCode)from, amount), JournalLineDraft.Credit("1100", (FundCode)from, amount),
            JournalLineDraft.Debit("1100", (FundCode)to, amount), JournalLineDraft.Credit(ChartOfAccounts.BalanceAccountOf((FundCode)to), (FundCode)to, amount),
        ];
    }

    private Money Amount() => Money.FromRials(_random.Next(1, 1_000_000));

    private string Pick(string[] codes) => codes[_random.Next(codes.Length)];

    private DateOnly Between(DateOnly from, DateOnly to) => from.AddDays(_random.Next(to.DayNumber - from.DayNumber + 1));

    private sealed record Line(long Entry, DateOnly Date, string Account, FundCode Fund, long? Block, long Debit, long Credit, bool IsClosing, bool IsMove)
    {
        public long Net => Debit - Credit;
    }
}
