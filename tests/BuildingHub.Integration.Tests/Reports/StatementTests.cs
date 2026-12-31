using System.Net;
using System.Text;
using BuildingHub.Contracts.Access;
using BuildingHub.Contracts.Building;
using BuildingHub.Contracts.Charges;
using BuildingHub.Contracts.Payments;
using BuildingHub.Contracts.People;
using BuildingHub.Contracts.Reports;
using BuildingHub.Contracts.Rules;
using BuildingHub.Integration.Tests.Access;
using BuildingHub.Integration.Tests.Infrastructure;
using Microsoft.EntityFrameworkCore;
using static BuildingHub.Integration.Tests.Charges.ChargeData;
using static BuildingHub.Integration.Tests.Ledger.LedgerData;
using static BuildingHub.Integration.Tests.Payments.PaymentData;
using static BuildingHub.Integration.Tests.People.PeopleData;
using static BuildingHub.Integration.Tests.Treasury.TreasuryData;

namespace BuildingHub.Integration.Tests.Reports;

/// <summary>The statement of a tenure as data and as files, and who gets it (R-0014 FR-1, FR-2). A resident who moved from
/// apartment 1 to apartment 2 on the first of Azar 1405, and the owner of both. Runs on both engines. Synthetic data only.</summary>
public sealed class StatementTests(DatabaseFixture database) : IAsyncLifetime
{
    private const string Phone = "09120000801";
    private const string OwnerPhone = "09120000802";
    private const string Statements = LedgerReports + "/statements";
    private static readonly DateOnly FirstOfAban = new(2026, 10, 23);
    private static readonly DateOnly LastOfAban = new(2026, 11, 21);
    private readonly CancellationToken _token = TestContext.Current.CancellationToken;

    private AppHost _host = null!;
    private ApiClient _manager = null!;
    private long _person;
    private long _ownerPerson;
    private long _before;
    private long _now;
    private long _owner;

    public async ValueTask InitializeAsync()
    {
        _host = await AppHost.StartAsync(database, new Dictionary<string, string?> { ["App:PublicBaseUrl"] = "https://hub.example/" });
        _host.Clock.Advance(new DateTimeOffset(Today, new TimeOnly(8, 0), TimeSpan.Zero) - _host.Clock.GetUtcNow());
        await SetupData.RunAsync(_host);
        await SetupData.StartBooksAsync(_host, First1403);
        await SetupData.AddBankAccountAsync(_host, First1403);
        _manager = await ManagerAsync(_host);
        var (one, two) = (await ApartmentAsync(_host, "1"), await ApartmentAsync(_host, "2"));
        _person = await PersonAsync(_manager, "Sara Sample", Phone);
        _ownerPerson = await PersonAsync(_manager, "Olga Sample", OwnerPhone);
        _owner = await TenureAsync(_manager, Ownership(one, First1403, new CoOwnerShare(_ownerPerson, 100)));
        await TenureAsync(_manager, Ownership(two, First1403, new CoOwnerShare(_ownerPerson, 100)));
        _before = await TenureAsync(_manager, Residency(one, First1403, LastOfAban, _person));
        _now = await TenureAsync(_manager, Residency(two, FirstOfAzar, null, _person));
        await TenureAsync(_manager, Residency(two, First1403, LastOfAban));
    }

    public async ValueTask DisposeAsync()
    {
        _manager.Dispose();
        await _host.DisposeAsync();
    }

    [Fact]
    [Trait("AC", "R-0014.AC-1")]
    [Trait("AC", "R-0004.AC-3")]
    public async Task A_statement_tells_what_is_due_now_and_upcoming_for_each_apartment_lived_in()
    {
        // Aban was due on 10 Azar; the end of Azar is today, so its charge is due on 10 Dey.
        var water = await CategoryAsync(_manager, "Water");
        var aban = await ChargeAsync(_manager, "Aban", FirstOfAban, LastOfAban, Line(water, 1_000));
        var azar = await ChargeAsync(_manager, "Azar", FirstOfAzar, Today, Line(water, 600));
        using var resident = await PayerAsync(_host, _person, Phone);

        var before = await ReadAsync(resident, _before);
        Assert.Equal(("1", LastOfAban, Today), (before.Payer.Apartment, before.Payer.To, before.AsOf));
        Assert.Equal((500, LastOfAban.AddDays(10), 0, null, 0), (before.DueNow, before.DueSince, before.Upcoming, before.NextDue, before.Credit));
        Assert.Equal((aban.Charge.Id, 500), (Assert.Single(before.DueNowDebts).Debt.ChargeId!.Value, before.DueNowDebts[0].Left));
        Assert.Empty(before.UpcomingDebts);

        var now = await ReadAsync(resident, _now);
        Assert.Equal(("2", null), (now.Payer.Apartment, now.Payer.To));
        Assert.Equal((0, null, 300, Today.AddDays(10)), (now.DueNow, now.DueSince, now.Upcoming, now.NextDue));
        Assert.Equal(azar.Charge.Id, Assert.Single(now.UpcomingDebts).Debt.ChargeId);
        Assert.Empty(now.DueNowDebts);

        // On its last day a debt is due.
        _host.Clock.Advance(TimeSpan.FromDays(10));
        using var later = await PayerAgainAsync(Phone);
        now = await ReadAsync(later, _now);
        Assert.Equal((300, Today.AddDays(10), 0), (now.DueNow, now.DueSince, now.Upcoming));
    }

    [Fact]
    [Trait("AC", "R-0006.FR-7")]
    public async Task Each_line_has_its_share_and_the_rule_version_it_followed()
    {
        var decision = (await _manager.PostOkAsync<DecisionDetails>(
            BuildingRoot + "/decisions", new RecordDecisionRequest(First1403, DecisionSource.BuildingMeeting, "Meeting", null))).Id;
        var rule = await _manager.PostOkAsync<RuleItem>(BuildingRoot + "/rules", new AddRuleRequest(
            "قبض آب", "Water bill", RuleCategory.Financial, new SaveRuleVersionRequest(decision, First1403, null, "متن", null, Split(SplitMethod.Equal))));
        await _manager.PostOkAsync<RuleItem>($"{BuildingRoot}/rules/{rule.Id}/versions", new SaveRuleVersionRequest(
            decision, First1404, null, "متن", null, Split(SplitMethod.Equal, unit: 1_000, buffer: 10)));
        var (water, gas) = (await CategoryAsync(_manager, "Water"), await CategoryAsync(_manager, "Gas"));
        await ChargeAsync(_manager, "Aban", FirstOfAban, LastOfAban, new SaveChargeLine(water, 1_050, rule.Id, Note: "Meter 5"), Line(gas, 400));
        await PayAsync(_manager, _before, 1_050);

        var debt = Assert.Single((await ReadAsync(_manager, _before)).DueNowDebts);

        Assert.Equal((1_300, 1_050, 250), (debt.Amount, debt.Paid, debt.Left));
        Assert.Equal([(DebtKind.Charge, 1_000L, 0L), (DebtKind.Charge, 200L, 150L), (DebtKind.Buffer, 100L, 100L)], debt.Lines.Select(l => (l.Kind, l.Amount, l.Left)));
        Assert.All(debt.Lines.Where((_, i) => i != 1), l => Assert.Equal((rule.Id, "Water bill", 2, "Meter 5"), (l.Rule!.RuleId, l.Rule.NameEn, l.Rule.VersionNumber, l.Note)));
        Assert.Equal((null, null), (debt.Lines[1].Rule, debt.Lines[1].Note));
        var share = debt.Lines[0].Share!;
        Assert.Equal((1_050, 30, 60, 475), (share.LineAmount, share.Weight, share.TotalWeight, share.Rounding));
        Assert.Equal((SplitMethod.Equal, 10m), (share.Settings.SplitMethod, share.Settings.BufferPercent));
        Assert.Equal(new ShareDays(FirstOfAban, LastOfAban, 1, false), Assert.Single(share.Days));

        var text = await TextAsync(_manager, _before, "Csv&language=en");
        Assert.Contains("Equally among 2 apartments · Rounded up by 47.5 IRT · Rule “Water bill”, version 2 · Meter 5", text, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Payments_taken_back_deactivated_debts_and_other_peoples_shares_are_left_out()
    {
        var water = await CategoryAsync(_manager, "Water");
        var old = (await ChargeAsync(_manager, "Khordad", new DateOnly(2024, 5, 21), new DateOnly(2024, 6, 20), Line(water, 200))).Charge.Id;
        var aban = (await ChargeAsync(_manager, "Aban", FirstOfAban, LastOfAban, Line(water, 1_000))).Charge.Id;
        await _manager.PostOkAsync<PayerAccount>($"{Debts}/{_before}/deactivate", new ChangeDebtStatusRequest("Lost cause", old), Guid.NewGuid());
        await TakeBackAsync(_manager, await PayAsync(_manager, _before, 40));
        for (var i = 1; i <= 6; i++)
        {
            await PayAsync(_manager, Transfer(_before, i) with { PaidOn = Today.AddDays(-i) });
        }

        foreach (var client in new[] { _manager, await PayerAsync(_host, _person, Phone) })
        {
            var statement = await ReadAsync(client, _before);
            Assert.Equal((479, aban), (statement.DueNow, Assert.Single(statement.DueNowDebts).Debt.ChargeId!.Value));
            Assert.Equal([1L, 2, 3, 4, 5], statement.Payments.Select(p => p.Amount));
            Assert.All(statement.Payments, p => Assert.Equal((aban, 0), (Assert.Single(p.For).ChargeId!.Value, p.Credit)));
        }

        // What moved to the owner says where it came from, not how it was worked out for somebody else.
        await _manager.PostOkAsync<DebtMoveDetails>(Moves, new MoveDebtsRequest(_before, MoveReceiver.Owner, "Left without paying"), Guid.NewGuid());
        using var owner = await PayerAsync(_host, _ownerPerson, OwnerPhone);
        await PayAsync(_manager, _owner, 1_000);
        var paid = await ReadAsync(owner, _owner);
        Assert.Equal((0, 521), (paid.DueNow, paid.Credit));
        Assert.Equal((1_000, 521), (paid.Payments[0].Amount, paid.Payments[0].Credit));
        await TakeBackAsync(_manager, (await _manager.GetOkAsync<PaymentDetails>($"{PaymentsPath}/{paid.Payments[0].Id}")));
        var moved = Assert.Single((await ReadAsync(owner, _owner)).DueNowDebts);
        Assert.Equal((479, LastOfAban), (moved.Left, moved.Origin!.LeftOn));
        Assert.Null(Assert.Single(moved.Lines).Share);
        foreach (var format in new[] { "Text", "Csv" })
        {
            var text = await TextAsync(owner, _owner, format);
            Assert.DoesNotContain("Sara Sample", text, StringComparison.Ordinal);
            Assert.DoesNotContain("Left without paying", text, StringComparison.Ordinal);
        }
    }

    [Fact]
    [Trait("AC", "R-0014.AC-4")]
    public async Task The_link_of_a_statement_opens_it_for_who_has_access_only()
    {
        await StaffAccounts.CreateAsync(_host, "auditor", Domain.Access.Role.Auditor);
        await StaffAccounts.CreateAsync(_host, "plainuser", null);
        var past = await StaffAccounts.CreateAsync(_host, "pastmanager", null);
        await _host.WithDbAsync(db => db.Database.ExecuteSqlInterpolatedAsync($"""
            INSERT INTO "Access"."ManagementTerm" ("TenantId", "UserId", "StartedAt", "EndedAt", "CreatedAt")
            VALUES ((SELECT "Id" FROM "Tenancy"."Tenant"), {past}, {new DateTimeOffset(First1403, new TimeOnly(8, 0), TimeSpan.Zero)}, {new DateTimeOffset(FirstOfAban, new TimeOnly(8, 0), TimeSpan.Zero)}, {DateTimeOffset.UtcNow})
            """));
        await _host.WithDbAsync(async db =>
        {
            await StaffAccounts.ActivateAsync(db, past);
            return 0;
        });
        using var auditor = await StaffAccounts.SignInAsync(_host, "auditor", StaffAccounts.Password);
        using var admin = await StaffAccounts.SignInAsync(_host, "admin", SetupData.AdminPassword);
        using var plain = await StaffAccounts.SignInAsync(_host, "plainuser", StaffAccounts.Password);
        using var pastManager = await StaffAccounts.SignInAsync(_host, "pastmanager", StaffAccounts.Password);
        using var resident = await PayerAsync(_host, _person, Phone);
        using var owner = await PayerAsync(_host, _ownerPerson, OwnerPhone);
        using var anonymous = _host.CreateClient();

        Assert.Equal($"https://hub.example/sample-tower/statements/{_before}", (await ReadAsync(resident, _before)).Link);

        foreach (var (name, client, status) in new[]
        {
            ("manager", _manager, HttpStatusCode.OK), ("auditor", auditor, HttpStatusCode.OK), ("admin", admin, HttpStatusCode.OK), ("resident", resident, HttpStatusCode.OK),
            ("owner", owner, HttpStatusCode.NotFound), ("past", pastManager, HttpStatusCode.NotFound), ("plain", plain, HttpStatusCode.NotFound), ("anonymous", anonymous, HttpStatusCode.Unauthorized),
        })
        {
            foreach (var query in new[] { "", "?format=Png", "?format=Pdf", "?format=Text", "?format=Csv" })
            {
                using var response = await client.GetAsync($"{Statements}/{_before}{query}");
                Assert.True(status == response.StatusCode, $"{name} {query}: {(int)response.StatusCode}");
            }
        }

        await AssertRefusedAsync(await _manager.GetAsync(Statements + "/0"), HttpStatusCode.NotFound, "http.not_found");
        await AssertRefusedAsync(await _manager.GetAsync(Statements + "/0?format=Pdf"), HttpStatusCode.NotFound, "http.not_found");
        await AssertFieldsAsync(await _manager.GetAsync($"{Statements}/{_before}?format=Pdf&language=de"), "language: validation.invalid_format");
        await AssertFieldsAsync(await _manager.GetAsync($"{Statements}/{_before}?format=9"), "format: validation.invalid_format");
    }

    [Fact]
    [Trait("AC", "R-0014.AC-2")]
    public async Task Files_are_in_the_language_unit_and_calendar_of_who_downloads_them()
    {
        await ChargeAsync(_manager, "=Aban", FirstOfAban, LastOfAban, Line(await CategoryAsync(_manager, "Water"), 25_010));
        using var resident = await PayerAsync(_host, _person, Phone);

        // Without a choice of their own: Persian, the Solar Hijri calendar, and the unit of the building.
        await _manager.PostOkAsync<BuildingResponse>(
            BuildingRoot + "/settings", new UpdateBuildingSettingsRequest("Sample Tower", null, null, First1403, CurrencyUnit.Irt, DigitStyle.Persian));
        Assert.Contains("- =Aban: 1,250.5 تومان، مهلت 1405/09/10\n", await TextAsync(resident, _before, "Text"), StringComparison.Ordinal);
        await resident.PostOkAsync<UserPreferences>(
            "access/account/preferences", new UserPreferences(InterfaceLanguage.En, CurrencyUnit.Irr, DigitStyle.Western, CalendarSystem.Gregorian));
        Assert.Contains("- =Aban: 12,505 IRR, due 2026-12-01\n", await TextAsync(resident, _before, "Text"), StringComparison.Ordinal);
        Assert.Contains("- =Aban: 12,505 ریال، مهلت 2026-12-01\n", await TextAsync(resident, _before, "Text&language=fa"), StringComparison.Ordinal);

        foreach (var (format, type, extension, start) in new[]
        {
            ("Png", "image/png", "png", new byte[] { 0x89, (byte)'P', (byte)'N', (byte)'G' }), ("Pdf", "application/pdf", "pdf", "%PDF"u8.ToArray()),
            ("Csv", "text/csv", "csv", [0xEF, 0xBB, 0xBF, (byte)'D']),
        })
        {
            var watch = System.Diagnostics.Stopwatch.StartNew();
            using var response = await resident.GetAsync($"{Statements}/{_before}?format={format}");
            var content = await response.Content.ReadAsByteArrayAsync(_token);
            Assert.InRange(watch.Elapsed.TotalSeconds, 0, 2);
            Assert.Equal((HttpStatusCode.OK, type), (response.StatusCode, response.Content.Headers.ContentType!.MediaType));
            Assert.Equal($"statement-{_before}-20261221.{extension}", response.Content.Headers.ContentDisposition!.FileName);
            Assert.True(response.Headers.CacheControl!.NoStore);
            Assert.Equal(start, content[..4]);
            if (format == "Csv")
            {
                Assert.Contains("\r\n2026-12-21,Due now,'=Aban,2026-12-01,12505,0,12505,", Encoding.UTF8.GetString(content), StringComparison.Ordinal);
            }
        }
    }

    private static SaveChargeLine Line(long category, long rials) => new(category, rials, Settings: Split(SplitMethod.Equal));

    private static Task<TenureStatement> ReadAsync(ApiClient client, long tenure) => client.GetOkAsync<TenureStatement>($"{Statements}/{tenure}");

    private async Task<string> TextAsync(ApiClient client, long tenure, string format)
    {
        using var response = await client.GetAsync($"{Statements}/{tenure}?format={format}");
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        return await response.Content.ReadAsStringAsync(_token);
    }

    private async Task<ApiClient> PayerAgainAsync(string phone)
    {
        var client = _host.CreateClient();
        Assert.Equal(LoginOutcome.SignedIn, await client.LoginAsync(phone, StaffAccounts.Password));
        return client;
    }
}
