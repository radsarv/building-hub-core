using BuildingHub.Contracts.Charges;
using BuildingHub.Contracts.Ledger;
using BuildingHub.Contracts.Payments;
using BuildingHub.Contracts.People;
using BuildingHub.Contracts.Reports;
using BuildingHub.Contracts.Rules;
using BuildingHub.Integration.Tests.Infrastructure;
using static BuildingHub.Integration.Tests.Charges.ChargeData;
using static BuildingHub.Integration.Tests.Ledger.LedgerData;
using static BuildingHub.Integration.Tests.Payments.PaymentData;
using static BuildingHub.Integration.Tests.People.PeopleData;
using static BuildingHub.Integration.Tests.Treasury.TreasuryData;

namespace BuildingHub.Integration.Tests.Reports;

/// <summary>What the reports say about a building whose figures are known (R-0014 FR-3, FR-4). Runs on both engines. Synthetic
/// data only.</summary>
public sealed class ReportTests(DatabaseFixture database) : IAsyncLifetime
{
    private const string Phone = "09120000801";
    private static readonly DateOnly FirstOfKhordad1403 = new(2024, 5, 21);
    private static readonly DateOnly LastOfKhordad1403 = new(2024, 6, 20);
    private static readonly DateOnly FirstOfAban = new(2026, 10, 23);
    private static readonly DateOnly LastOfAban = new(2026, 11, 21);
    private static readonly string[] AllTime = ["from=2024-03-20&to=2026-12-21"];

    private AppHost _host = null!;
    private ApiClient _manager = null!;

    public async ValueTask InitializeAsync()
    {
        _host = await StartAsync(database);
        _manager = await ManagerAsync(_host);
    }

    public async ValueTask DisposeAsync()
    {
        _manager.Dispose();
        await _host.DisposeAsync();
    }

    [Fact]
    [Trait("AC", "R-0012.AC-3")]
    public async Task The_income_statement_shows_running_and_major_costs_apart_also_after_the_year_is_closed()
    {
        await PostAsync(_manager, Income(First1404, 10_000));
        await PostAsync(_manager, Expense(First1404.AddDays(40), 700, "5100"));
        await PostAsync(_manager, Expense(First1404.AddDays(50), 300));
        await PostAsync(_manager, Expense(First1404.AddDays(60), 5_000, "6200", FundCode.Reserve));
        await PostAsync(_manager, Expense(Last1404, 40, "6900", FundCode.Reserve));
        await PostAsync(_manager, Expense(First1405, 9));
        const string Of1404 = LedgerReports + "/income-statement?period=FiscalYear&on=2025-06-01";

        var open = await _manager.GetOkAsync<IncomeStatement>(Of1404);

        Assert.Equal(("1404", First1404, Last1404, false), (open.Period.Label, open.Period.From, open.Period.To, open.Period.IsGap));
        Assert.Equal([FundCode.ResidentOperating, FundCode.Reserve], open.Funds.Select(f => f.Fund));
        var (operating, reserve) = (open.Funds[0], open.Funds[1]);
        Assert.Equal([("4600", 10_000L)], operating.Income.Select(Short));
        Assert.Equal([("5100", 700L), ("5200", 300L)], operating.RunningCosts.Select(Short));
        Assert.Empty(operating.MajorCosts);
        Assert.Equal([("6200", 5_000L), ("6900", 40L)], reserve.MajorCosts.Select(Short));
        Assert.Empty(reserve.RunningCosts);
        Assert.Equal(new IncomeTotals(10_000, 1_000, 5_040, 3_960), open.Totals);
        var sheet = await SheetAsync();
        Assert.Equal(new FundWorth(0, 0, 9_000, 9_000), sheet.Funds.Single(f => f.Fund == FundCode.ResidentOperating).Totals.Worth);
        Assert.Equal(new FundWorth(0, 0, -5_040, -5_040), sheet.Funds.Single(f => f.Fund == FundCode.Reserve).Totals.Worth);

        await CloseAsync(_host, _manager, await YearIdAsync(_manager, "1403"));
        await CloseAsync(_host, _manager, await YearIdAsync(_manager, "1404"));

        // The statement says the same; the result is now in the funds.
        var closed = await _manager.GetOkAsync<IncomeStatement>(Of1404);
        Assert.Equal(open.Totals, closed.Totals);
        Assert.Equal(open.Funds.Select(f => f.Totals), closed.Funds.Select(f => f.Totals));
        sheet = await SheetAsync();
        Assert.Equal(new FundWorth(9_000, 0, 0, 9_000), sheet.Funds.Single(f => f.Fund == FundCode.ResidentOperating).Totals.Worth);
        Assert.Equal((3_960, 0, 3_960), (sheet.Totals.Assets, sheet.Totals.Liabilities, sheet.Totals.Worth.Total));

        static (string, long) Short(ReportAmount line) => (line.Account.Code, line.Amount);
        Task<BalanceSheet> SheetAsync() => _manager.GetOkAsync<BalanceSheet>(LedgerReports + "/balance-sheet?period=FiscalYear&on=2025-06-01");
    }

    [Fact]
    public async Task The_ledgers_of_an_account_and_of_a_payer_show_each_movement_and_the_balance_after_it()
    {
        var home = await HomeAsync(_manager, "1");
        await ChargeAsync(_manager, "Khordad", FirstOfKhordad1403, LastOfKhordad1403, await WaterAsync(400));
        await ChargeAsync(_manager, "Aban", FirstOfAban, LastOfAban, await WaterAsync(1_000));
        var payment = await PayAsync(_manager, home.Resident, 900);
        await TakeBackAsync(_manager, payment);

        var account = await _manager.GetOkAsync<AccountLedger>(LedgerReports + "/accounts/1200");
        Assert.Equal((400, 1_900, 900, 1_400, 3), (account.Opening, account.Debit, account.Credit, account.Closing, account.Total));
        Assert.Equal(
            [(LastOfAban, 1_000L, 0L, 1_400L), (Today, 0L, 900L, 500L), (Today, 900L, 0L, 1_400L)],
            account.Items.Select(i => (i.Date, i.Debit, i.Credit, i.Balance)));
        Assert.All(account.Items, i => Assert.Equal(home.Resident, i.Payer!.TenureId));

        var tenure = await _manager.GetOkAsync<TenureLedger>($"{LedgerReports}/tenures/{home.Resident}");
        Assert.Equal((home.Resident, 400, 1_900, 900, 1_400), (tenure.Payer.TenureId, tenure.Opening, tenure.Charged, tenure.Paid, tenure.Closing));
        Assert.Equal(account.Items.Select(i => (i.EntryId, i.Debit, i.Credit, i.Balance)), tenure.Items.Select(i => (i.EntryId, i.Charged, i.Paid, i.Owed)));
        var last = await _manager.GetOkAsync<TenureLedger>($"{LedgerReports}/tenures/{home.Resident}?page=3&pageSize=1");
        Assert.Equal((3, tenure.Items[2], 400), (last.Total, Assert.Single(last.Items), last.Opening));
        Assert.Empty((await _manager.GetOkAsync<TenureLedger>($"{LedgerReports}/tenures/{home.Owner}")).Items);
        Assert.Equal(0, (await _manager.GetOkAsync<TenureLedger>($"{LedgerReports}/tenures/{home.Resident}?fund=Reserve")).Total);
    }

    [Fact]
    public async Task A_payer_reads_their_own_ledger_without_deactivated_debts_and_reasons()
    {
        var apartment = await ApartmentAsync(_host, "1");
        var person = await PersonAsync(_manager, "Sample Resident", Phone);
        var tenure = await TenureAsync(_manager, Residency(apartment, First1403, null, person));
        var old = (await ChargeAsync(_manager, "Khordad", FirstOfKhordad1403, LastOfKhordad1403, await WaterAsync(400))).Charge.Id;
        await ChargeAsync(_manager, "Aban", FirstOfAban, LastOfAban, await WaterAsync(1_000));
        await PayAsync(_manager, tenure, 150);
        using var payer = await PayerAsync(_host, person, Phone);
        Assert.Equal((1_250, 1_400, 150), Sums(await OwnAsync()));

        await _manager.PostOkAsync<PayerAccount>($"{Debts}/{tenure}/deactivate", new ChangeDebtStatusRequest("Lost cause", old), Guid.NewGuid());

        // What was paid of the old debt stays; the 250 left of it is gone, for the payer alone.
        var own = await OwnAsync();
        Assert.Equal((1_000, 1_150, 150), Sums(own));
        Assert.Equal([(150L, 0L, 150L), (1_000L, 0L, 1_150L), (0L, 150L, 1_000L)], own.Items.Select(i => (i.Charged, i.Paid, i.Owed)));
        Assert.Equal((1_250, 1_400, 150), Sums(await _manager.GetOkAsync<TenureLedger>($"{LedgerReports}/tenures/{tenure}?{AllTime[0]}")));
        var year = await payer.GetOkAsync<TenureLedger>($"{LedgerReports}/own/tenures/{tenure}");
        Assert.Equal((150, 1_000), (year.Opening, year.Closing));

        // They leave and a move takes the rest to the owner: they read on, and the reason is not for them.
        var owner = await TenureAsync(_manager, Ownership(apartment, First1403, new CoOwnerShare(await PersonAsync(_manager, "Sample Owner"), 100)));
        await _manager.PostOkAsync<PayerAccount>($"{Debts}/{tenure}/reactivate", new ChangeDebtStatusRequest("Found", old), Guid.NewGuid());
        await EndAsync(_manager, tenure, Today.AddDays(-1));
        await _manager.PostOkAsync<DebtMoveDetails>(Moves, new MoveDebtsRequest(tenure, MoveReceiver.Owner, "Secret reason"), Guid.NewGuid());
        own = await OwnAsync();
        Assert.Equal(0, own.Closing);
        Assert.Equal(["", "Secret reason"], [own.Items[^1].Description, (await _manager.GetOkAsync<TenureLedger>($"{LedgerReports}/tenures/{tenure}")).Items[^1].Description]);
        Assert.All(own.Items.Where(i => i.Kind == JournalEntryKind.Charge), i => Assert.NotEqual("", i.Description));
        Assert.Equal(1_250, (await _manager.GetOkAsync<TenureLedger>($"{LedgerReports}/tenures/{owner}")).Closing);

        Task<TenureLedger> OwnAsync() => payer.GetOkAsync<TenureLedger>($"{LedgerReports}/own/tenures/{tenure}?{AllTime[0]}");
        static (long, long, long) Sums(TenureLedger ledger) => (ledger.Closing, ledger.Charged, ledger.Paid);
    }

    [Fact]
    public async Task A_deactivated_debt_that_was_moved_is_hidden_from_who_owes_it_now()
    {
        var apartment = await ApartmentAsync(_host, "1");
        var person = await PersonAsync(_manager, "Sample Owner", Phone);
        var owner = await TenureAsync(_manager, Ownership(apartment, First1403, new CoOwnerShare(person, 100)));
        var left = await TenureAsync(_manager, Residency(apartment, First1403));
        var charge = (await ChargeAsync(_manager, "Khordad", FirstOfKhordad1403, LastOfKhordad1403, await WaterAsync(400))).Charge.Id;
        await EndAsync(_manager, left, Today.AddDays(-1));
        var move = await _manager.PostOkAsync<DebtMoveDetails>(Moves, new MoveDebtsRequest(left, MoveReceiver.Owner, "Left"), Guid.NewGuid());
        using var payer = await PayerAsync(_host, person, Phone);
        Assert.Equal(400, (await OwnAsync()).Closing);

        await _manager.PostOkAsync<PayerAccount>($"{Debts}/{owner}/deactivate", new ChangeDebtStatusRequest("Lost cause", charge, MoveId: move.Id), Guid.NewGuid());

        var own = await OwnAsync();
        Assert.Equal((0, 0, 0), (own.Closing, own.Charged, own.Total));

        Task<TenureLedger> OwnAsync() => payer.GetOkAsync<TenureLedger>($"{LedgerReports}/own/tenures/{owner}");
    }

    private async Task<SaveChargeLine> WaterAsync(long rials) => new(await CategoryAsync(_manager, "Water"), rials, Settings: Split(SplitMethod.Equal));
}
