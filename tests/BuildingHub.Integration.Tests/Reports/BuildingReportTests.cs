using System.Net;
using BuildingHub.Contracts.Building;
using BuildingHub.Contracts.Charges;
using BuildingHub.Contracts.Ledger;
using BuildingHub.Contracts.Payments;
using BuildingHub.Contracts.People;
using BuildingHub.Contracts.Reports;
using BuildingHub.Contracts.Rules;
using BuildingHub.Contracts.Treasury;
using BuildingHub.Integration.Tests.Infrastructure;
using static BuildingHub.Integration.Tests.Charges.ChargeData;
using static BuildingHub.Integration.Tests.Ledger.LedgerData;
using static BuildingHub.Integration.Tests.Payments.PaymentData;
using static BuildingHub.Integration.Tests.People.PeopleData;
using static BuildingHub.Integration.Tests.Treasury.TreasuryData;

namespace BuildingHub.Integration.Tests.Reports;

/// <summary>The reports of the building that owners and residents read too: summary, blocks, expenses and overdue debts (R-0014
/// FR-3, FR-5, FR-6; R-0028 FR-7, FR-10). A building of the blocks A and B with an apartment each. Runs on both engines. Synthetic
/// data only.</summary>
public sealed class BuildingReportTests(DatabaseFixture database) : IAsyncLifetime
{
    private const string PhoneA = "09120000801";
    private const string PhoneB = "09120000802";
    private const string Rules = BuildingRoot + "/rules";
    private static readonly DateOnly FirstOfKhordad1403 = new(2024, 5, 21);
    private static readonly DateOnly LastOfKhordad1403 = new(2024, 6, 20);
    private static readonly DateOnly FirstOfAban = new(2026, 10, 23);
    private static readonly DateOnly MidAban = new(2026, 11, 6);
    private static readonly DateOnly LastOfAban = new(2026, 11, 21);
    private const string Aban = "period=Month&on=2026-11-06";
    private const string Azar = "period=Month&on=2026-12-01";
    private const string AllTime = "from=2024-03-20&to=2026-12-21";
    private static readonly string[] Names = ["Nadia", "Behnam", "Olga", "Omid", "Karim", "Secretpayee"];

    private AppHost _host = null!;
    private ApiClient _manager = null!;
    private long _a;
    private long _b;
    private long _personA;
    private long _personB;
    private long _residentA;
    private long _residentB;
    private long _ownerB;
    private long _apartmentB;

    public async ValueTask InitializeAsync()
    {
        _host = await StartAsync(database);
        _manager = await ManagerAsync(_host);
        var one = await ApartmentAsync(_host, "1");
        _apartmentB = await ApartmentAsync(_host, "2");
        var blocks = await _manager.PostOkAsync<IReadOnlyList<BlockItem>>(BuildingRoot + "/blocks/divide", new DivideBuildingRequest("A", "B", [_apartmentB]));
        (_a, _b) = (blocks[0].Id, blocks[1].Id);
        _personA = await PersonAsync(_manager, "Nadia Testi", PhoneA);
        _personB = await PersonAsync(_manager, "Behnam Testi", PhoneB);
        await TenureAsync(_manager, Ownership(one, First1403, new CoOwnerShare(await PersonAsync(_manager, "Olga Testi"), 100)));
        _ownerB = await TenureAsync(_manager, Ownership(_apartmentB, First1403, new CoOwnerShare(await PersonAsync(_manager, "Omid Testi"), 100)));
        _residentA = await TenureAsync(_manager, Residency(one, First1403, null, _personA));
        _residentB = await TenureAsync(_manager, Residency(_apartmentB, First1403, null, _personB));
    }

    public async ValueTask DisposeAsync()
    {
        _manager.Dispose();
        await _host.DisposeAsync();
    }

    [Fact]
    public async Task The_summary_equals_the_income_statement_the_balance_sheet_and_the_expense_list()
    {
        await SeedAsync();

        foreach (var query in new[] { Aban, Azar, "", AllTime, "period=FiscalYear&on=2024-06-01", "from=2024-03-20&to=2024-03-20" })
        {
            var summary = await ReadAsync<BuildingSummary>(_manager, "summary", query);
            var income = await ReadAsync<IncomeStatement>(_manager, "income-statement", query);
            var sheet = await ReadAsync<BalanceSheet>(_manager, "balance-sheet", query);
            Assert.Equal((income.Totals.Income, income.Totals.RunningCosts + income.Totals.MajorCosts), (summary.CameIn, summary.WentOut));
            Assert.Equal((summary.CameIn, summary.WentOut), (summary.Income.Sum(l => l.Amount), summary.Spending.Sum(l => l.Amount)));
            Assert.Equal(4, summary.Funds!.Count);
            foreach (var (fund, balance) in summary.Funds.Zip(sheet.Funds))
            {
                Assert.Equal((balance.Fund, balance.Totals.Worth.Total), (fund.Fund, fund.End));
                Assert.Equal(balance.Assets.Where(a => a.Account.Code is "1100" or "1110").Sum(a => a.Amount), fund.Money);
                Assert.Equal(fund.End, fund.Start + fund.CameIn - fund.WentOut + fund.Moved);
            }

            Assert.Equal((summary.CameIn, summary.WentOut, 0), (summary.Funds.Sum(f => f.CameIn), summary.Funds.Sum(f => f.WentOut), summary.Funds.Sum(f => f.Moved)));
            var expenses = await ReadAsync<ExpenseReport>(_manager, "expenses", query);
            Assert.Equal(summary.Spending.Where(l => l.Category is not null).Sum(l => l.Amount), expenses.Amount);
            Assert.Equal(expenses.Amount, expenses.Items.Sum(i => i.Amount));

            // The parts by block are the whole.
            var parts = new List<BuildingSummary>();
            foreach (var part in new[] { $"blockId={_a}", $"blockId={_b}", "wholeBuilding=true" })
            {
                parts.Add(await ReadAsync<BuildingSummary>(_manager, "summary", query, part));
            }

            Assert.All(parts, p => Assert.Equal((null, null), (p.Funds, p.Owed)));
            Assert.Equal((summary.CameIn, summary.WentOut), (parts.Sum(p => p.CameIn), parts.Sum(p => p.WentOut)));
            var blocks = await ReadAsync<BlockSummary>(_manager, "blocks", query);
            Assert.Equal(
                parts.Select(p => (p.CameIn, p.WentOut)),
                blocks.Blocks.Select(b => b.Funds!).Append(blocks.WholeBuilding!).Select(f => (f.Sum(x => x.Charged), f.Sum(x => x.Spent))));
            Assert.Equal(parts.Take(2).Select(p => (p.CameIn, p.WentOut)), blocks.Blocks.Select(b => (b.Categories.Sum(c => c.Charged), b.Categories.Sum(c => c.Spent))));
        }

        // Where one month ends the next one starts, and over all years the blocks have what the page of the money says.
        var (aban, azar) = (await ReadAsync<BuildingSummary>(_manager, "summary", Aban), await ReadAsync<BuildingSummary>(_manager, "summary", Azar));
        Assert.Equal(aban.Funds!.Select(f => f.End), azar.Funds!.Select(f => f.Start));
        var money = (await MoneyAsync(_manager)).Blocks;
        Assert.NotEmpty(money);
        Assert.Equal(
            money.Select(m => (m.Block.Id, m.Fund, m.Charged, m.Collected, m.Spent, m.Left)),
            (await ReadAsync<BlockSummary>(_manager, "blocks", AllTime)).Blocks.SelectMany(b => b.Funds!.Select(f => (b.Block.Id, f.Fund, f.Charged, f.Collected, f.Spent, f.Left))));
        var debts = await _manager.GetOkAsync<PayerBalanceList>(Debts);
        Assert.Equal(new OwedTotals(debts.TotalOwed, debts.TotalOverdue, debts.TotalDeactivated, debts.TotalCredit), azar.Owed);
        Assert.True(azar.Owed!.Overdue > 0);
    }

    [Fact]
    public async Task The_summary_names_categories_the_reserve_and_what_was_not_charged_yet()
    {
        await SeedAsync();

        var aban = await ReadAsync<BuildingSummary>(_manager, "summary", Aban);

        // Shares of 1,500 are rounded up to 2,000, and the reserve gets a tenth of each share. The wrong charge of Aban was taken back
        // in Azar only.
        Assert.Equal(
            [("Major repairs", 8_000L), ("Monthly charge", 4_000L), ("Water", 3_000L), ("Minor repairs", 900L), ("Gas", 600L), ("4500", Buffer(aban))],
            aban.Income.Select(Short));
        Assert.Equal([("Major repairs", 6_000L), ("Water", 5_000L), ("Cleaning", 2_000L), ("Minor repairs", 1_300L), ("Gas", 700L), ("5900", 77L)], aban.Spending.Select(Short));
        Assert.Equal([("Gas", -700L)], (await ReadAsync<BuildingSummary>(_manager, "summary", Azar)).Spending.Where(l => l.Category is not null).Select(Short));

        // Cleaning was never charged on its own, more was charged than spent for major repairs, and gas was taken back in Azar.
        Assert.Equal(
            [("Water", 5_000L, 3_000L, 2_000L), ("Minor repairs", 1_300L, 900L, 400L), ("Gas", 700L, 600L, 100L)],
            aban.Uncharged.Select(u => (u.Category.NameEn, u.Spent, u.Charged, u.Left)));
        var now = await ReadAsync<BuildingSummary>(_manager, "summary", "");
        Assert.Equal(["Water", "Minor repairs"], now.Uncharged.Select(u => u.Category.NameEn));
        Assert.Equal(["Minor repairs"], (await ReadAsync<BuildingSummary>(_manager, "summary", "", $"blockId={_b}")).Uncharged.Select(u => u.Category.NameEn));

        var reserve = now.Funds!.Single(f => f.Fund == FundCode.ShortfallCoverage);
        Assert.Equal((0, 5_000 + Buffer(aban), 500, 0), (reserve.Start, reserve.CameIn, reserve.WentOut, reserve.Moved));
        Assert.Equal([-1_000L, 1_000L], now.Funds!.Where(f => f.Moved != 0).Select(f => f.Moved));

        static long Buffer(BuildingSummary summary) => summary.Income.Single(l => l.Account?.Code == "4500").Amount;
        static (string, long) Short(CategoryAmount line) => (line.Category?.NameEn ?? line.Account!.Code, line.Amount);
    }

    [Fact]
    [Trait("AC", "R-0028.AC-6")]
    public async Task A_resident_sees_other_blocks_in_totals_until_the_manager_opens_them_and_never_a_name()
    {
        await SeedAsync();
        using var resident = await PayerAsync(_host, _personA, PhoneA);

        foreach (var report in new[] { "expenses", "summary", "income-statement" })
        {
            await AssertRefusedAsync(await resident.GetAsync($"{LedgerReports}/{report}?{Aban}&blockId={_b}"), HttpStatusCode.Forbidden, "reports.block_hidden");
            await NamelessAsync(report, $"{Aban}&blockId={_a}");
            await NamelessAsync(report, AllTime);
        }

        await NamelessAsync("blocks", AllTime);
        await NamelessAsync("balance-sheet", AllTime);
        var blocks = await ReadAsync<BlockSummary>(resident, "blocks", Aban);
        Assert.Null(blocks.WholeBuilding);
        Assert.Equal([("A", true, true), ("B", false, false)], blocks.Blocks.Select(b => (b.Block.Name, b.IsOwn, b.Funds is not null)));
        Assert.Equal([("Minor repairs", 900L, 1_300L)], blocks.Blocks[1].Categories.Select(c => (c.Category!.NameEn, c.Charged, c.Spent)));

        // The total is the building's, whatever is shown one by one.
        var expenses = await ReadAsync<ExpenseReport>(resident, "expenses", Aban);
        Assert.Equal((15_000, 4, 4), (expenses.Amount, expenses.Total, expenses.Items.Count));
        Assert.Equal([("B", 1_300L)], expenses.OtherBlocks.Select(b => (b.Block.Name, b.Amount)));
        Assert.DoesNotContain(expenses.Items, i => i.Block?.Id == _b);
        Assert.Equal("Water company", expenses.Items.Single(i => i.Category.NameEn == "Water").Company);
        Assert.Null(expenses.Items.Single(i => i.Category.NameEn == "Cleaning").Company);
        Assert.Contains(expenses.Categories, c => c.NameEn == "Minor repairs");
        Assert.Equal(
            (5_000, 1, 0L), await ReadAsync<ExpenseReport>(resident, "expenses", Aban, $"categoryId={await CategoryAsync(_manager, "Water")}") is var water
                ? (water.Amount, water.Total, water.OtherBlocks.Sum(b => b.Amount)) : default);

        // The gas bill of Aban was taken back in Azar, the electricity bill at once.
        var back = Assert.Single((await ReadAsync<ExpenseReport>(resident, "expenses", Azar)).Items);
        Assert.Equal(("Gas", -700, true), (back.Category.NameEn, back.Amount, back.IsTakenBack));

        await OpenBlocksAsync(true);
        blocks = await ReadAsync<BlockSummary>(resident, "blocks", Aban);
        Assert.All(blocks.Blocks, b => Assert.NotNull(b.Funds));
        Assert.Null(blocks.WholeBuilding);
        expenses = await ReadAsync<ExpenseReport>(resident, "expenses", Aban, $"blockId={_b}");
        Assert.Equal((1_300, 1, 0), (expenses.Amount, Assert.Single(expenses.Items).Company is null ? 1 : 0, expenses.OtherBlocks.Count));
        await NamelessAsync("expenses", AllTime);

        // Settings that a page does not send stay as they are.
        await OpenBlocksAsync(null);
        Assert.True((await _manager.GetOkAsync<BuildingResponse>(BuildingRoot)).MembersSeeAllBlocks);
        await OpenBlocksAsync(false);
        Assert.Null((await ReadAsync<BlockSummary>(resident, "blocks", Aban)).Blocks[1].Funds);

        async Task NamelessAsync(string report, string query)
        {
            using var response = await resident.GetAsync($"{LedgerReports}/{report}?{query}");
            var text = await response.Content.ReadAsStringAsync(TestContext.Current.CancellationToken);
            Assert.True(response.IsSuccessStatusCode, $"{report} {query}: {text}");
            Assert.All(Names, name => Assert.DoesNotContain(name, text, StringComparison.Ordinal));
        }
    }

    [Fact]
    public async Task Who_left_sees_the_days_they_lived_there_and_nothing_of_today()
    {
        // They leave at the end of Aban, in the middle of the fiscal year, and will come back, which gives them nothing yet.
        await SeedAsync(lastDayOfB: LastOfAban);
        await TenureAsync(_manager, Residency(_apartmentB, Today.AddDays(10), null, _personB));
        using var former = await PayerAsync(_host, _personB, PhoneB);

        foreach (var report in new[] { "summary", "blocks", "expenses", "income-statement", "balance-sheet" })
        {
            await AssertRefusedAsync(await former.GetAsync($"{LedgerReports}/{report}?{Azar}"), HttpStatusCode.Forbidden, "ledger.outside_term");
        }

        // The current year is cut to their last day.
        var summary = await ReadAsync<BuildingSummary>(former, "summary", "");
        Assert.Equal((First1405, LastOfAban, (OwedTotals?)null), (summary.Period.From, summary.Period.To, summary.Owed));
        Assert.Equal(summary.Funds!.Select(f => f.End), (await ReadAsync<BuildingSummary>(_manager, "summary", Aban)).Funds!.Select(f => f.End));
        Assert.Equal(LastOfAban, (await ReadAsync<BalanceSheet>(former, "balance-sheet", "")).AsOf);
        var blocks = await ReadAsync<BlockSummary>(former, "blocks", "");
        Assert.Equal([("A", false, false), ("B", true, true)], blocks.Blocks.Select(b => (b.Block.Name, b.IsOwn, b.Funds is not null)));
        Assert.Equal(1_300, (await ReadAsync<ExpenseReport>(former, "expenses", "", $"blockId={_b}")).Amount);
        await AssertRefusedAsync(await former.GetAsync($"{LedgerReports}/expenses?blockId={_a}"), HttpStatusCode.Forbidden, "reports.block_hidden");

        // A rule opens today's list to who lives there today.
        await AllowAsync(null);
        await AssertRefusedAsync(await former.GetAsync($"{LedgerReports}/unpaid/apartments"), HttpStatusCode.Forbidden, "reports.unpaid_hidden");
    }

    [Fact]
    [Trait("AC", "R-0014.AC-3")]
    [Trait("AC", "R-0011.AC-7")]
    public async Task Overdue_debts_are_for_who_reads_everything_and_for_members_only_by_a_rule()
    {
        var water = await CategoryAsync(_manager, "Water");
        var old = (await ChargeAsync(_manager, "Khordad", FirstOfKhordad1403, LastOfKhordad1403, Line(water, 400))).Charge.Id;
        await ChargeAsync(_manager, "Aban", FirstOfAban, LastOfAban, Line(water, 1_000), Line(await CategoryAsync(_manager, "Major repairs"), 60, _b));
        await _manager.PostOkAsync<PayerAccount>($"{Debts}/{_residentA}/deactivate", new ChangeDebtStatusRequest("Lost cause", old), Guid.NewGuid());
        await EndAsync(_manager, _residentB, Today.AddDays(-1));
        await TenureAsync(_manager, Residency(_apartmentB, Today));
        using var resident = await PayerAsync(_host, _personA, PhoneA);

        // The manager: the oldest first, with a line of its own for what is deactivated.
        var (june, december) = (LastOfKhordad1403.AddDays(10), LastOfAban.AddDays(10));
        var list = await UnpaidAsync("");
        Assert.Equal(
            [(_residentB, june, 700L), (_residentA, december, 500L), (_ownerB, december, 60L)],
            list.Items.Select(i => (i.Payer.TenureId, i.Since, i.Overdue)));
        Assert.Equal((Today, 3, 1_260, new DeactivatedDebts(1, 200)), (list.AsOf, list.Total, list.Overdue, list.Deactivated));
        Assert.Equal((20, 904), (list.Items[1].DaysLate, list.Items[0].DaysLate));
        foreach (var (query, expected) in new (string, long[])[]
        {
            ("sort=amount&dir=desc", [_residentB, _residentA, _ownerB]), ("sort=apartment", [_residentA, _residentB, _ownerB]), ("dir=desc&pageSize=1", [_residentA]),
            ("show=Residents", [_residentA]), ("show=Owners", [_ownerB]), ("show=Former", [_residentB]), ($"blockId={_b}&show=Owners", [_ownerB]), ($"blockId={_a}", [_residentA]),
        })
        {
            Assert.Equal(expected, (await UnpaidAsync(query)).Items.Select(i => i.Payer.TenureId));
        }

        Assert.Equal(new DeactivatedDebts(0, 0), (await UnpaidAsync($"blockId={_b}")).Deactivated);
        await AssertFieldsAsync(await _manager.GetAsync($"{LedgerReports}/unpaid?sort=name"), "sort: validation.invalid_format");
        await AssertFieldsAsync(await _manager.GetAsync($"{LedgerReports}/unpaid?blockId=0"), "blockId: validation.unknown_reference");

        // A resident: refused without a rule, and by a rule of the other block, an ended one or one to come.
        await AssertRefusedAsync(await resident.GetAsync(LedgerReports + "/unpaid"), HttpStatusCode.Forbidden, "access.forbidden_role");
        await HiddenAsync();
        await AllowAsync(_b);
        await AllowAsync(null, First1403, Last1403);
        await AllowAsync(null, Today.AddDays(1));
        await HiddenAsync();

        // Apartment 2 is not named: its block is not theirs.
        var rule = await AllowAsync(null);
        var shown = await ShownAsync();
        Assert.Equal(["A-1"], shown.Apartments);
        Assert.Equal(["A"], shown.Blocks.Select(b => b.Name));
        Assert.Equal([rule.Id], shown.Rules.Select(r => r.Id));

        // With all blocks open it is, for what its owner owes, and no longer once they paid: the rest is of who left.
        await OpenBlocksAsync(true);
        Assert.Equal(["A-1", "B-2"], (await ShownAsync()).Apartments);
        await PayAsync(_manager, _ownerB, 60);
        Assert.Equal(["A-1"], (await ShownAsync()).Apartments);

        // Paid up but for the deactivated debt.
        await PayAsync(_manager, _residentA, 500);
        Assert.Empty((await ShownAsync()).Apartments);
        Assert.True((await _manager.GetOkAsync<RulesInForceResponse>(Rules + "/in-force")).InForce.Single(r => r.Id == rule.Id).Current!.MembersSeeOverdue);

        Task<UnpaidList> UnpaidAsync(string query) => _manager.GetOkAsync<UnpaidList>($"{LedgerReports}/unpaid?{query}");
        Task<UnpaidApartments> ShownAsync() => resident.GetOkAsync<UnpaidApartments>(LedgerReports + "/unpaid/apartments");
        async Task HiddenAsync() => await AssertRefusedAsync(await resident.GetAsync(LedgerReports + "/unpaid/apartments"), HttpStatusCode.Forbidden, "reports.unpaid_hidden");
    }

    /// <summary>A month of everything that moves money, and what follows in Azar.</summary>
    private async Task SeedAsync(DateOnly? lastDayOfB = null)
    {
        var ids = (await _manager.GetOkAsync<IReadOnlyList<CostCategoryItem>>(Categories)).ToDictionary(c => c.NameEn, c => c.Id);
        await ChargeAsync(
            _manager,
            "Aban",
            FirstOfAban,
            LastOfAban,
            new SaveChargeLine(ids["Monthly charge"], 3_000, Settings: Split(SplitMethod.Equal, unit: 1_000, buffer: 10)),
            Line(ids["Water"], 3_000),
            Line(ids["Major repairs"], 8_000, _a),
            Line(ids["Minor repairs"], 900, _b));
        var wrong = await ChargeAsync(_manager, "Wrong", FirstOfAban, LastOfAban, Line(ids["Gas"], 600));
        await _manager.PostOkAsync<ChargeDetails>($"{Batches}/{wrong.Charge.Id}/reverse", new ReverseRecordRequest(Today, "Wrong"), Guid.NewGuid());

        var category = (await _manager.GetOkAsync<IReadOnlyList<ServiceCategoryItem>>("service-categories"))[0].Id;
        var company = await ProviderAsync(new SavePartyRequest(PartyKind.Legal, null, null, "Water company", null, null, null));
        var person = await ProviderAsync(Real("Karim Testi"));
        await SpendAsync("Water", 5_000, provider: company);
        await SpendAsync("Cleaning", 2_000);
        await SpendAsync("Major repairs", 6_000, _a, FundCode.Owner);
        await SpendAsync("Minor repairs", 1_300, _b, provider: person);
        await TakeBackExpenseAsync(await SpendAsync("Gas", 700), Today);
        await TakeBackExpenseAsync(await SpendAsync("Electricity", 90), LastOfAban);
        await PostAsync(_manager, Expense(MidAban, 77, "5900"));

        await ReceiveAsync(_manager, 50_000, MoneyAccountKind.CashBox);
        await ReceiveAsync(_manager, 300, MoneyAccountKind.Bank, block: _a);
        await FillReserveAsync(_manager, 5_000);
        var decision = await DecisionAsync();
        await _manager.PostOkAsync<TransferItem>(
            Transfers + "/between-funds", new MoveBetweenFundsRequest(Today, decision, FundCode.ResidentOperating, FundCode.Reserve, 1_000, MoneyAccountKind.CashBox), Guid.NewGuid());
        await PayAsync(_manager, _residentA, 2_500);
        await PayAsync(_manager, _ownerB, 40);
        await PayAsync(_manager, _residentB, 4_000);
        await EndAsync(_manager, _residentB, lastDayOfB ?? Today.AddDays(-1));
        await _manager.PostOkAsync<WriteOffDetails>(WriteOffs, new WriteOffRequest(_residentB, Today, 500, "Left"), Guid.NewGuid());

        async Task<long> ProviderAsync(SavePartyRequest party) =>
            (await _manager.PostOkAsync<SaveProviderResponse>(PeopleRoot + "/providers", new SaveProviderRequest(party, null, null, [category], null))).Provider.Party.Id;

        async Task<long> SpendAsync(string name, long rials, long? block = null, FundCode fund = FundCode.ResidentOperating, long? provider = null) =>
            (await RecordAsync(_manager, new RecordExpenseRequest(MidAban, ids[name], fund, rials, name + " bill", PaidFrom.Bank, block, provider, PayeeName: provider is null ? "Secretpayee" : null))).Expense.Id;

        Task TakeBackExpenseAsync(long id, DateOnly date) =>
            _manager.PostOkAsync<ExpenseDetails>($"{ExpensesPath}/{id}/reverse", new ReverseRecordRequest(date, "Wrong"), Guid.NewGuid());
    }

    private static SaveChargeLine Line(long category, long rials, long? block = null) => new(category, rials, Settings: Split(SplitMethod.Equal), BlockId: block);

    private async Task<long> DecisionAsync() => (await _manager.PostOkAsync<DecisionDetails>(
        BuildingRoot + "/decisions", new RecordDecisionRequest(First1403, DecisionSource.BuildingMeeting, "Meeting", null))).Id;

    /// <summary>A rule that lets members see which apartments have overdue debts.</summary>
    private async Task<RuleItem> AllowAsync(long? block, DateOnly? from = null, DateOnly? to = null) => await _manager.PostOkAsync<RuleItem>(
        Rules,
        new AddRuleRequest("آگاهی از بدهی‌ها", "Knowing about debts", RuleCategory.NonFinancial, new SaveRuleVersionRequest(await DecisionAsync(), from ?? First1405, to, "متن", null, null, true), block));

    private Task<BuildingResponse> OpenBlocksAsync(bool? open) => _manager.PostOkAsync<BuildingResponse>(
        BuildingRoot + "/settings", new UpdateBuildingSettingsRequest("Sample Tower", null, null, First1403, CurrencyUnit.Irt, DigitStyle.Western, MembersSeeAllBlocks: open));

    private static Task<T> ReadAsync<T>(ApiClient client, string report, params string[] query) =>
        client.GetOkAsync<T>($"{LedgerReports}/{report}?{string.Join('&', query.Where(q => q.Length > 0))}");
}
