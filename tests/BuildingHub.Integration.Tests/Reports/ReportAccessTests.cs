using System.Net;
using BuildingHub.Contracts.Reports;
using BuildingHub.Domain.Access;
using BuildingHub.Integration.Tests.Access;
using BuildingHub.Integration.Tests.Infrastructure;
using Microsoft.EntityFrameworkCore;
using static BuildingHub.Integration.Tests.Charges.ChargeData;
using static BuildingHub.Integration.Tests.Ledger.LedgerData;
using static BuildingHub.Integration.Tests.Payments.PaymentData;
using static BuildingHub.Integration.Tests.People.PeopleData;

namespace BuildingHub.Integration.Tests.Reports;

/// <summary>Who reads which report, per role, and what a past manager sees of it (R-0004 FR-3 to FR-5). The past manager had two
/// terms in 1403: until 31 Shahrivar, and Aban and Azar. Runs on both engines.</summary>
public sealed class ReportAccessTests(DatabaseFixture database) : IAsyncLifetime
{
    private const string Phone = "09120000801";
    private static readonly DateOnly FirstTermEnd = new(2024, 9, 21);
    private static readonly DateOnly SecondTermStart = new(2024, 10, 22);
    private static readonly DateOnly SecondTermEnd = new(2024, 12, 20);
    private static readonly string[] BookReports = ["trial-balance", "general-ledger", "accounts/1100"];
    private static readonly string[] SharedReports = ["income-statement", "balance-sheet", "summary", "blocks", "expenses"];

    private AppHost _host = null!;
    private ApiClient _manager = null!;
    private long _person;
    private long _tenure;
    private long _later;

    public async ValueTask InitializeAsync()
    {
        _host = await StartAsync(database);
        _manager = await ManagerAsync(_host);
        await StaffAccounts.CreateAsync(_host, "auditor", Role.Auditor);
        await StaffAccounts.CreateAsync(_host, "plainuser", null);
        var past = await StaffAccounts.CreateAsync(_host, "pastmanager", null);
        // The first term is stored last and in two parts, as when a manager is chosen again.
        foreach (var (start, end) in new[] { (SecondTermStart, SecondTermEnd), (FirstTermEnd.AddDays(-30), FirstTermEnd), (First1403, FirstTermEnd.AddDays(-31)) })
        {
            await _host.WithDbAsync(db => db.Database.ExecuteSqlInterpolatedAsync($"""
                INSERT INTO "Access"."ManagementTerm" ("TenantId", "UserId", "StartedAt", "EndedAt", "CreatedAt")
                VALUES ((SELECT "Id" FROM "Tenancy"."Tenant"), {past}, {new DateTimeOffset(start, new TimeOnly(8, 0), TimeSpan.Zero)}, {new DateTimeOffset(end, new TimeOnly(12, 0), TimeSpan.Zero)}, {DateTimeOffset.UtcNow})
                """));
        }

        await _host.WithDbAsync(async db =>
        {
            await StaffAccounts.ActivateAsync(db, past);
            return 0;
        });

        _person = await PersonAsync(_manager, "Sample Resident", Phone);
        var apartment = await ApartmentAsync(_host, "1");
        _tenure = await TenureAsync(_manager, Residency(apartment, First1403, First1404, _person));
        _later = await TenureAsync(_manager, Residency(apartment, First1404.AddDays(1)));

        // One expense in the first term, one between the two, one in the second and one after it.
        foreach (var (date, rials) in new[] { (FirstTermEnd, 1L), (SecondTermStart.AddDays(-1), 20L), (SecondTermStart, 300L), (SecondTermEnd.AddDays(1), 4_000L) })
        {
            await PostAsync(_manager, Expense(date, rials));
        }
    }

    public async ValueTask DisposeAsync()
    {
        _manager.Dispose();
        await _host.DisposeAsync();
    }

    [Fact]
    public async Task Each_role_reads_its_own_reports()
    {
        using var auditor = await StaffAccounts.SignInAsync(_host, "auditor", StaffAccounts.Password);
        using var admin = await StaffAccounts.SignInAsync(_host, "admin", SetupData.AdminPassword);
        using var plain = await StaffAccounts.SignInAsync(_host, "plainuser", StaffAccounts.Password);
        using var past = await StaffAccounts.SignInAsync(_host, "pastmanager", StaffAccounts.Password);
        using var resident = await PayerAsync(_host, _person, Phone);
        using var anonymous = _host.CreateClient();
        const HttpStatusCode Ok = HttpStatusCode.OK, Forbidden = HttpStatusCode.Forbidden, NotFound = HttpStatusCode.NotFound, Unknown = HttpStatusCode.Unauthorized;
        foreach (var (name, client, books, shared, unpaid, own) in new[]
        {
            ("manager", _manager, Ok, Ok, Ok, Forbidden), ("auditor", auditor, Ok, Ok, Ok, Forbidden), ("admin", admin, Ok, Ok, Ok, Forbidden),
            ("past", past, Ok, Ok, Forbidden, Forbidden), ("resident", resident, Forbidden, Ok, Forbidden, Ok),
            ("plain", plain, NotFound, NotFound, NotFound, NotFound), ("anonymous", anonymous, Unknown, Unknown, Unknown, Unknown),
        })
        {
            // No rule allows the list of apartments here, so members are refused like everyone else.
            foreach (var (report, status) in BookReports.Append($"tenures/{_tenure}").Select(r => (r, books)).Concat(SharedReports.Select(r => (r, shared)))
                .Append(("unpaid", unpaid)).Append(("unpaid/apartments", own == Ok ? Forbidden : own)).Append(($"own/tenures/{_tenure}", own)))
            {
                using var response = await client.GetAsync($"{LedgerReports}/{report}");
                Assert.True(status == response.StatusCode, $"{name} {report}: {(int)response.StatusCode}");
            }
        }

        // A tenure of someone else, and what does not exist, look the same.
        await AssertRefusedAsync(await resident.GetAsync($"{LedgerReports}/own/tenures/{_later}"), NotFound, "http.not_found");
        await AssertRefusedAsync(await _manager.GetAsync($"{LedgerReports}/tenures/0"), NotFound, "http.not_found");
        await AssertRefusedAsync(await _manager.GetAsync($"{LedgerReports}/accounts/9999"), NotFound, "http.not_found");
    }

    [Fact]
    [Trait("AC", "R-0004.AC-2")]
    public async Task A_past_manager_gets_every_report_for_their_terms_only()
    {
        using var past = await StaffAccounts.SignInAsync(_host, "pastmanager", StaffAccounts.Password);
        const string First = "from=2024-03-20&to=2024-10-01", Second = "from=2024-10-01&to=2026-12-21";
        foreach (var (query, from, to, spent, before) in new[]
        {
            ("", SecondTermStart, SecondTermEnd, 300L, 21L), (Second, SecondTermStart, SecondTermEnd, 300L, 21L), (First, First1403, FirstTermEnd, 1L, 0L),
        })
        {
            var trial = await ReadAsync<TrialBalanceResponse>("trial-balance", query);
            Assert.Equal((from, to), (trial.Period.From, trial.Period.To));
            Assert.Equal(
                [("1100", -before, 0, spent, -before - spent), ("5200", before, spent, 0, before + spent)],
                trial.Items.Select(i => (i.AccountCode, i.Opening, i.Debit, i.Credit, i.Closing)));
            var general = await ReadAsync<GeneralLedger>("general-ledger", query);
            Assert.Equal((from, to, 2), (general.Period.From, general.Period.To, general.Accounts.Count));
            var account = await ReadAsync<AccountLedger>("accounts/5200", query);
            Assert.Equal((from, to, spent), (account.Period.From, account.Period.To, Assert.Single(account.Items).Debit));
            var income = await ReadAsync<IncomeStatement>("income-statement", query);
            Assert.Equal((from, to, new IncomeTotals(0, spent, 0, -spent)), (income.Period.From, income.Period.To, income.Totals));
            var sheet = await ReadAsync<BalanceSheet>("balance-sheet", query);
            Assert.Equal((to, -before - spent), (sheet.AsOf, sheet.Totals.Assets));
            var tenure = await ReadAsync<TenureLedger>($"tenures/{_tenure}", query);
            Assert.Equal((from, to), (tenure.Period.From, tenure.Period.To));
            var summary = await ReadAsync<BuildingSummary>("summary", query);
            Assert.Equal((from, to, spent, -before - spent, true), (summary.Period.From, summary.Period.To, summary.WentOut, summary.Funds!.Sum(f => f.End), summary.Owed is null));
            Assert.Equal((from, to), await ReadAsync<BlockSummary>("blocks", query) is var blocks ? (blocks.Period.From, blocks.Period.To) : default);
            Assert.Equal((from, to), await ReadAsync<ExpenseReport>("expenses", query) is var expenses ? (expenses.Period.From, expenses.Period.To) : default);
        }

        foreach (var report in BookReports.Concat(SharedReports).Append($"tenures/{_tenure}"))
        {
            await AssertRefusedAsync(await past.GetAsync($"{LedgerReports}/{report}?from=2024-12-21&to=2026-12-21"), HttpStatusCode.Forbidden, "ledger.outside_term");
            await AssertRefusedAsync(await past.GetAsync($"{LedgerReports}/{report}?period=Month&on=2024-10-01"), HttpStatusCode.Forbidden, "ledger.outside_term");
        }

        // Someone who moved in after their terms is not theirs to see.
        await AssertRefusedAsync(await past.GetAsync($"{LedgerReports}/tenures/{_later}"), HttpStatusCode.NotFound, "http.not_found");

        Task<T> ReadAsync<T>(string report, string query) => past.GetOkAsync<T>($"{LedgerReports}/{report}?{query}");
    }

    [Fact]
    public async Task Every_report_refuses_a_wrong_choice_the_same_way()
    {
        foreach (var report in BookReports.Concat(SharedReports).Append($"tenures/{_tenure}"))
        {
            await RefusedAsync("from=2024-05-01", "to: validation.required");
            await RefusedAsync("period=Custom", "from: validation.required", "to: validation.required");
            await RefusedAsync("from=2024-05-02&to=2024-05-01", "to: validation.end_before_start");
            await RefusedAsync("period=Month&from=2024-05-02", "from: validation.not_applicable");
            await RefusedAsync("from=2024-05-01&to=2024-05-02&on=2024-05-01", "on: validation.not_applicable");
            await RefusedAsync("period=Month&on=2020-01-01", "on: ledger.no_fiscal_year");

            Task RefusedAsync(string query, params string[] errors) => CheckAsync($"{LedgerReports}/{report}?{query}", errors);
        }

        foreach (var report in new[] { "trial-balance", "general-ledger", "accounts/1100", "income-statement", "summary", "expenses" })
        {
            await CheckAsync($"{LedgerReports}/{report}?blockId=0", "blockId: validation.unknown_reference");
        }

        async Task CheckAsync(string path, params string[] errors) => await AssertFieldsAsync(await _manager.GetAsync(path), errors);
    }
}
