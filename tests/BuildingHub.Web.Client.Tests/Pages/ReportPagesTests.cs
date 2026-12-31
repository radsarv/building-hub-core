using System.Net;
using BuildingHub.Contracts.Access;
using BuildingHub.Contracts.Ledger;
using BuildingHub.Contracts.Reports;
using BuildingHub.Web.Client.Components;
using BuildingHub.Web.Client.Features.Reports;
using Bunit;
using Microsoft.AspNetCore.Components;
using static BuildingHub.Web.Client.Tests.PaymentSamples;
using static BuildingHub.Web.Client.Tests.TreasurySamples;

namespace BuildingHub.Web.Client.Tests.Pages;

/// <summary>The reports, their periods and what each role finds in them (R-0014 FR-3 to FR-6; R-0028 FR-7, FR-9, FR-10; from
/// prototypes/m5). Synthetic data only.</summary>
public sealed class ReportPagesTests : FormTestContext
{
    private const string Reports = $"{InBuilding}reports/";

    private static readonly DateOnly YearStart = new(2025, 3, 21);
    private static readonly DateOnly YearEnd = new(2026, 3, 20);
    private static readonly ReportPeriod Year = new(ReportPeriodKind.FiscalYear, YearStart, YearEnd, YearStart, YearEnd, "1404", false, new(2025, 3, 20), new(2026, 3, 21));
    private static readonly AccountReference Bank1 = new("1100", "بانک", "Bank", AccountType.Asset);
    private static readonly AccountReference Recovery = new("4210", "سهم آب", "Water recovery", AccountType.Income);
    private static readonly AccountReference WaterCost = new("5100", "آب", "Water", AccountType.OperationalExpense);
    private static readonly AccountReference RepairCost = new("6200", "تعمیر", "Major repairs", AccountType.CapitalExpense);

    private static readonly BuildingSummary Whole = new(
        Year, 9_000_000, 4_000_000,
        [new(WaterCategory, null, 8_000_000), new(null, new("4600", "دیگر", "Other income", AccountType.Income), 1_000_000)],
        [new(WaterCategory, null, 4_000_000)],
        [new(WaterCategory, 4_000_000, 3_000_000, 1_000_000)],
        [
            new(FundCode.ResidentOperating, 100, 8_900_000, 3_900_000, 0, 5_000_100, 2_500_000),
            new(FundCode.ShortfallCoverage, 0, 370_000, 100_000, 0, 270_000, 270_000),
        ],
        new(7_000_000, 2_000_000, 300_000, 150_000));

    private static readonly AccountLedger Movements = new(
        Year, Bank1, 1_000, 5_000, 2_000, 4_000,
        [
            new(91, 12, new(2025, 4, 1), JournalEntryKind.Payment, "Bank transfer", FundCode.Owner, 5_000, 0, 6_000, Sara),
            new(92, 13, new(2025, 4, 2), JournalEntryKind.Expense, "Pump repair", FundCode.Owner, 0, 2_000, 4_000, null),
        ],
        1, 50, 2);

    private IRenderedComponent<T> Page<T>(string address)
        where T : IComponent
    {
        Open("sample-tower/" + address);
        return Render<T>();
    }

    private string LastRequest(string report) => Api.Requests.Last(r => r.Path.StartsWith(Reports + report, StringComparison.Ordinal)).Path;

    private static string Text(IRenderedComponent<IComponent> cut) => string.Join(' ', cut.Nodes.OfType<AngleSharp.Dom.IElement>().Select(n => n.TextContent));

    [Fact]
    public async Task The_manager_finds_every_report()
    {
        await SignInAsync(1, Role.Manager);

        var links = Page<ReportsPage>("reports").FindAll(".report-list a").Select(a => a.GetAttribute("href"));

        Assert.Equal(
            [
                "sample-tower/reports/summary",
                "sample-tower/reports/income-statement",
                "sample-tower/reports/balance-sheet",
                "sample-tower/reports/unpaid",
                "sample-tower/reports/tenures",
                "sample-tower/statements",
                "sample-tower/reports/general-ledger",
                "sample-tower/reports/accounts",
                "sample-tower/reports/trial-balance",
                "sample-tower/journal",
            ],
            links);
    }

    [Fact]
    public async Task An_owner_finds_their_statement_and_no_books_and_the_period_goes_along()
    {
        await SignInWithBlocksAsync(Role.Owner);
        Api.WithOwn(SaraAccount).Json($"GET {Reports}unpaid/apartments", new UnpaidApartments(Day, [], [], []));

        var page = Page<ReportsPage>("reports?period=Month&on=2025-05-01");
        page.WaitForAssertion(() => Assert.Contains("statements/11", page.Markup, StringComparison.Ordinal));

        var links = page.FindAll(".report-list a").Select(a => a.GetAttribute("href")).ToArray();
        Assert.Contains("sample-tower/reports/summary?period=Month&on=2025-05-01", links);
        Assert.Contains(links, l => l!.StartsWith("sample-tower/reports/blocks", StringComparison.Ordinal));
        Assert.Contains(links, l => l!.StartsWith("sample-tower/reports/expenses", StringComparison.Ordinal));
        Assert.Contains("sample-tower/reports/unpaid", links);
        Assert.DoesNotContain(links, l => l!.Contains("ledger", StringComparison.Ordinal) || l.Contains("trial", StringComparison.Ordinal) || l.EndsWith("/statements", StringComparison.Ordinal));
    }

    [Fact]
    public async Task The_list_of_overdue_apartments_is_offered_only_while_a_rule_opens_it()
    {
        await SignInAsync(1, Role.Resident);
        Api.WithOwn(SaraAccount).Problem($"GET {Reports}unpaid/apartments", HttpStatusCode.Forbidden, "reports.unpaid_hidden");

        var page = Page<ReportsPage>("reports");
        page.WaitForAssertion(() => Assert.Contains("statements/11", page.Markup, StringComparison.Ordinal));

        Assert.DoesNotContain("reports/unpaid", page.Markup, StringComparison.Ordinal);
    }

    [Fact]
    public async Task The_summary_says_where_the_money_came_from_went_and_is()
    {
        await SignInAsync(1, Role.Manager);
        Api.Json($"GET {Reports}summary", Whole);

        var text = Text(Page<SummaryPage>("reports/summary"));

        Assert.Contains("Fiscal year 1404", text, StringComparison.Ordinal);
        Assert.Contains("9,000,000", text, StringComparison.Ordinal);
        Assert.Contains("Paid but not charged yet", text, StringComparison.Ordinal);
        Assert.Contains("2,770,000", text, StringComparison.Ordinal); // the money of all funds
        Assert.Contains("7,000,000", text, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData(Role.Manager, "sample-tower/expenses?from=2025-03-21&to=2026-03-20", true)]
    [InlineData(Role.Resident, "sample-tower/reports/expenses", false)]
    public async Task A_sum_leads_to_its_expenses_as_the_reader_may_see_them(Role role, string expenses, bool names)
    {
        await SignInAsync(1, role);
        Api.Json($"GET {Reports}summary", Whole);

        var links = Page<SummaryPage>("reports/summary").FindAll("a").Select(a => a.GetAttribute("href")).ToArray();

        Assert.Contains(expenses, links);
        Assert.Equal(names, links.Contains("sample-tower/reports/unpaid"));
        Assert.Equal(names, links.Any(l => l!.StartsWith("sample-tower/reports/accounts/4600", StringComparison.Ordinal)));
    }

    [Fact]
    [Trait("AC", "R-0014.AC-2")]
    public async Task Another_period_is_one_step_or_one_choice_away()
    {
        await SignInAsync(1, Role.Manager);
        Api.WithTreasury().Json($"GET {Reports}summary", Whole);
        var page = Page<SummaryPage>("reports/summary");

        await ClickAsync(page, "Previous period");
        Assert.EndsWith("reports/summary?period=FiscalYear&on=2025-03-20", Uri, StringComparison.Ordinal);
        page.WaitForAssertion(() => Assert.EndsWith("?period=FiscalYear&on=2025-03-20", LastRequest("summary"), StringComparison.Ordinal));

        await ClickAsync(page, "Change period");
        await page.InvokeAsync(() => page.FindComponent<RadioField<ReportPeriodKind>>().Instance.ValueChanged.InvokeAsync(ReportPeriodKind.Custom));
        await DateAsync(page, "From", new(2026, 4, 1));
        await DateAsync(page, "To", new(2026, 3, 25));
        await ClickAsync(page, "Show");
        Assert.DoesNotContain("from=", Uri, StringComparison.Ordinal);

        await DateAsync(page, "To", new(2026, 4, 30));
        await ClickAsync(page, "Show");
        Assert.EndsWith("reports/summary?from=2026-04-01&to=2026-04-30", Uri, StringComparison.Ordinal);
    }

    [Fact]
    public async Task A_period_before_the_books_is_explained_and_not_shown()
    {
        await SignInAsync(1, Role.Manager);
        Api.WithTreasury().Json($"GET {Reports}summary", Whole);
        var page = Page<SummaryPage>("reports/summary");

        await ClickAsync(page, "Change period");
        await page.InvokeAsync(() => page.FindComponent<RadioField<ReportPeriodKind>>().Instance.ValueChanged.InvokeAsync(ReportPeriodKind.Custom));
        await DateAsync(page, "From", new(2020, 1, 1));
        await DateAsync(page, "To", new(2020, 2, 1));

        Assert.Contains("after this period", page.Markup, StringComparison.Ordinal);
        await ClickAsync(page, "Show");
        Assert.DoesNotContain("from=", Uri, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Members_choose_a_fiscal_year_without_reading_the_list_of_them()
    {
        await SignInAsync(1, Role.Owner);
        Api.Json($"GET {Reports}summary", Whole);
        var page = Page<SummaryPage>("reports/summary");

        await ClickAsync(page, "Change period");

        Assert.Contains("the current year", page.Find("#period-fiscal-year").ParentElement!.InnerHtml + page.Markup, StringComparison.Ordinal);
        Assert.DoesNotContain(Api.Requests, r => r.Path.Contains("fiscal-years", StringComparison.Ordinal));
    }

    [Fact]
    public async Task Who_moved_out_is_told_why_the_report_ends_early()
    {
        await SignInAsync(1, Role.Resident);
        Api.Json($"GET {Reports}summary", Whole with { Period = Year with { To = new(2025, 9, 1) } });

        Assert.Contains("You lived or owned here until", Page<SummaryPage>("reports/summary").Markup, StringComparison.Ordinal);
    }

    [Fact]
    [Trait("AC", "R-0028.AC-6")]
    public async Task An_owner_sees_their_block_in_full_and_the_categories_of_others()
    {
        await SignInWithBlocksAsync(Role.Owner);
        Api.Json($"GET {Reports}blocks", new BlockSummary(
            Year,
            [
                new(BlockA, true, [new(FundCode.Owner, 5_000, 4_000, 3_000, 2_000)], [new(WaterCategory, null, 5_000, 3_000)]),
                new(BlockB, false, null, [new(WaterCategory, null, 700, 600)]),
            ],
            null));

        var page = Page<BlocksReportPage>("reports/blocks");

        Assert.Contains("Your block", page.Markup, StringComparison.Ordinal);
        Assert.Contains("Of other blocks you see only the total", page.Markup, StringComparison.Ordinal);
        Assert.Contains("sample-tower/reports/expenses?blockId=1", page.FindAll("a").Select(a => a.GetAttribute("href")));
        Assert.DoesNotContain("sample-tower/reports/expenses?blockId=2", page.FindAll("a").Select(a => a.GetAttribute("href")));
    }

    [Fact]
    [Trait("AC", "R-0012.AC-3")]
    public async Task Running_costs_are_apart_from_major_ones()
    {
        await SignInAsync(1, Role.Manager);
        var totals = new IncomeTotals(8_000, 3_000, 2_000, 3_000);
        Api.Json($"GET {Reports}income-statement", new IncomeStatement(
            Year, [new(FundCode.Owner, [new(Recovery, 8_000)], [new(WaterCost, 3_000)], [new(RepairCost, 2_000)], totals)], totals));

        var page = Page<IncomeStatementPage>("reports/income-statement?period=Month&on=2025-05-01");

        Assert.Equal(
            ["Total income 8,000", "Total running costs 3,000", "Total major and exceptional costs 2,000"],
            page.FindAll("tr.total").Select(r => string.Join(' ', r.Children.Select(c => c.TextContent.Trim()))));
        Assert.Contains("sample-tower/reports/accounts/5100?period=Month&on=2025-05-01&fund=Owner", page.FindAll("a").Select(a => a.GetAttribute("href")));
    }

    [Fact]
    [Trait("AC", "R-0014.AC-2")]
    public async Task The_two_sides_of_the_balance_sheet_are_equal_and_the_open_year_has_its_own_line()
    {
        await SignInAsync(1, Role.Resident);
        var totals = new BalanceSheetTotals(10_000, 1_000, new(5_000, 0, 4_000, 9_000));
        Api.Json($"GET {Reports}balance-sheet", new BalanceSheet(
            Year, YearEnd, [new(FundCode.Owner, [new(Bank1, 10_000)], [new(new("2100", "پیش‌پرداخت", "Prepayments", AccountType.Liability), 1_000)], totals)], totals));

        var page = Page<BalanceSheetPage>("reports/balance-sheet");
        var rows = page.FindAll("tbody tr").Select(r => string.Join(' ', r.Children.Select(c => c.TextContent.Trim()))).ToArray();

        Assert.Contains("Total assets 10,000 10,000", rows);
        Assert.Contains("Result of this year 4,000 4,000", rows);
        Assert.Contains("Liabilities and fund balances 10,000 10,000", rows);
        Assert.DoesNotContain("Previous period", page.Markup, StringComparison.Ordinal);
        Assert.DoesNotContain("reports/accounts", page.Markup, StringComparison.Ordinal); // members do not read the ledger
    }

    [Fact]
    public async Task The_trial_balance_has_equal_sides_for_each_fund()
    {
        await SignInAsync(1, Role.Auditor);
        Api.Json($"GET {Reports}trial-balance", new TrialBalanceResponse(
            Year, [new("1100", "بانک", "Bank", AccountType.Asset, FundCode.Owner, 1_000, 500, 200, 1_300), new("3100", "مانده", "Fund", AccountType.FundBalance, FundCode.Owner, -1_000, 200, 500, -1_300)]));

        var total = Page<TrialBalancePage>("reports/trial-balance").Find("tr.total");

        Assert.Equal(["Total", "1,000", "1,000", "700", "700", "1,300", "1,300"], total.Children.Select(c => c.TextContent.Trim()));
    }

    [Fact]
    public async Task Members_do_not_open_the_books()
    {
        await SignInAsync(1, Role.Owner);

        Assert.Contains("Not available to you", Page<TrialBalancePage>("reports/trial-balance").Markup, StringComparison.Ordinal);
        Assert.Contains("Not available to you", Page<GeneralLedgerPage>("reports/general-ledger").Markup, StringComparison.Ordinal);
        Assert.DoesNotContain(Api.Requests, r => r.Path.Contains("/reports/", StringComparison.Ordinal));
    }

    [Fact]
    [Trait("AC", "R-0004.AC-2")]
    public async Task An_account_of_the_general_ledger_loads_its_movements_when_it_is_opened()
    {
        await SignInAsync(1, Role.PastManager);
        Api.Json($"GET {Reports}general-ledger", new GeneralLedger(Year, [new(Bank1, 1_000, 5_000, 2_000, 4_000)]))
           .Json($"GET {Reports}accounts/1100", Movements);
        var page = Page<GeneralLedgerPage>("reports/general-ledger?fund=Owner");
        Assert.DoesNotContain(Api.Requests, r => r.Path.Contains("accounts/1100", StringComparison.Ordinal));

        await page.Find("details").TriggerEventAsync("ontoggle", EventArgs.Empty);

        page.WaitForAssertion(() => Assert.Contains("sample-tower/journal/92", page.FindAll("a").Select(a => a.GetAttribute("href"))));
        Assert.Contains("fund=Owner", LastRequest("accounts/1100"), StringComparison.Ordinal);
    }

    [Fact]
    public async Task An_account_ledger_runs_from_the_opening_to_the_closing_balance()
    {
        await SignInAsync(1, Role.Manager);
        Api.WithTreasury().Json($"GET {Reports}accounts/1100", Movements);
        Open("sample-tower/reports/accounts/1100");

        var page = Render<AccountLedgerPage>(p => p.Add(c => c.Code, "1100"));

        Assert.Equal(["1,000", "6,000", "4,000", "4,000"], page.FindAll("tbody tr").Select(r => r.LastElementChild!.TextContent.Trim()));
        Assert.Empty(page.FindAll("tbody tr")[1].Children[4].TextContent.Trim());
        await ChooseAsync<string>(page, "Account", c => c == "5100");
        Assert.EndsWith("/reports/accounts/5100", Uri, StringComparison.Ordinal);
    }

    [Theory]
    [Trait("AC", "R-0004.AC-3")]
    [InlineData(Role.Manager, "reports/tenures/11", true)]
    [InlineData(Role.Resident, "my-home/ledger/11", false)]
    public async Task A_payers_ledger_leads_to_the_entries_only_for_who_reads_the_books(Role role, string address, bool entries)
    {
        await SignInAsync(1, role);
        var ledger = new TenureLedger(Year, Sara, 0, 5_000, 2_000, 3_000, [new(91, 12, new(2025, 4, 1), JournalEntryKind.Charge, "Costs of Azar", 5_000, 0, 5_000)], 1, 50, 1);
        Api.WithPayments().Json($"GET {Reports}tenures/11", ledger).Json($"GET {Reports}own/tenures/11", ledger);
        Open("sample-tower/" + address);
        var page = Render<TenureLedgerPage>(p => p.Add(c => c.TenureId, 11));

        Assert.Contains("Costs of Azar", page.Markup, StringComparison.Ordinal);
        Assert.Equal(entries, page.Markup.Contains("sample-tower/journal/91", StringComparison.Ordinal));
        Assert.Equal(!entries, page.Markup.Contains("href=\"sample-tower/statements/11\"", StringComparison.Ordinal));
    }

    [Fact]
    [Trait("AC", "R-0028.AC-6")]
    public async Task Members_read_the_expenses_without_people_and_other_blocks_as_one_sum()
    {
        await SignInWithBlocksAsync(Role.Resident);
        Api.Json($"GET {Reports}expenses", new ExpenseReport(
            Year,
            [new(new(2025, 5, 1), "Pump repair", WaterCategory, null, "Sample Elevator Co.", 9_000, false), new(new(2025, 5, 2), "Cleaning", WaterCategory, BlockA, null, 1_000, true)],
            1, 50, 2, 10_600, [new(BlockB, 600)], [WaterCategory]));

        var page = Page<ExpenseReportPage>("reports/expenses");

        Assert.Contains("A person", page.Markup, StringComparison.Ordinal);
        Assert.Contains("Block B, total of all categories", page.Markup, StringComparison.Ordinal);
        Assert.Equal("10,600", page.Find("tr.total").LastElementChild!.TextContent.Trim());
        await ChooseAsync<long>(page, "Category", c => c == WaterCategory.Id);
        Assert.EndsWith("reports/expenses?categoryId=1", Uri, StringComparison.Ordinal);
    }

    [Fact]
    public async Task The_expenses_of_a_closed_block_say_who_sees_them()
    {
        await SignInWithBlocksAsync(Role.Owner);
        Api.Problem($"GET {Reports}expenses", HttpStatusCode.Forbidden, "reports.block_hidden");

        var page = Page<ExpenseReportPage>("reports/expenses?blockId=2");

        Assert.Contains("Only members of block B see its expenses one by one.", page.Markup, StringComparison.Ordinal);
    }

    [Fact]
    public async Task The_manager_sees_who_owes_and_since_when_and_sorts_it()
    {
        await SignInAsync(1, Role.Manager);
        Api.Json($"GET {Reports}unpaid", new UnpaidList(Day, [new(Nima, new(2024, 8, 22), 831, 3_500_000), new(Sara, new(2026, 11, 22), 9, 5_000_000)], 1, 100, 2, 8_500_000, new(1, 200_000)));

        var page = Page<UnpaidPage>("reports/unpaid");

        Assert.Contains("831 days", page.Markup, StringComparison.Ordinal);
        Assert.Contains("Deactivated debts, not in the total", page.Markup, StringComparison.Ordinal);
        Assert.Contains("sample-tower/debts/41", page.Markup, StringComparison.Ordinal);
        await ChooseAsync<UnpaidShown>(page, "Who", s => s == UnpaidShown.Former);
        Assert.Contains("show=Former", LastRequest("unpaid"), StringComparison.Ordinal);
    }

    [Fact]
    [Trait("AC", "R-0014.AC-3")]
    public async Task Members_see_only_apartment_numbers_and_the_rule_that_opens_them()
    {
        await SignInAsync(1, Role.Resident);
        Api.Json($"GET {Reports}unpaid/apartments", new UnpaidApartments(Day, ["10", "4"], [new(5, "قاعده", "Notice rule")], []));

        var text = Text(Page<UnpaidPage>("reports/unpaid"));

        Assert.Contains("\u20684\u2069, \u206810\u2069", text, StringComparison.Ordinal);
        Assert.Contains("Notice rule", text, StringComparison.Ordinal);
        Assert.DoesNotContain(Api.Requests, r => r.Path.Split('?')[0] == Reports + "unpaid");
    }

    [Fact]
    [Trait("AC", "R-0014.AC-3")]
    public async Task Without_a_rule_members_are_told_that_the_list_is_closed()
    {
        await SignInAsync(1, Role.Owner);
        Api.Problem($"GET {Reports}unpaid/apartments", HttpStatusCode.Forbidden, "reports.unpaid_hidden");

        Assert.Contains("This list is not open to owners and residents", Page<UnpaidPage>("reports/unpaid").Markup, StringComparison.Ordinal);
    }
}
