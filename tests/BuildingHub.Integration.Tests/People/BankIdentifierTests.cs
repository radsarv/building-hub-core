using System.Diagnostics;
using System.Globalization;
using System.Net;
using System.Net.Http.Json;
using BuildingHub.Application.Common;
using BuildingHub.Application.People;
using BuildingHub.Contracts.People;
using BuildingHub.Domain.Access;
using BuildingHub.Domain.People;
using BuildingHub.Integration.Tests.Access;
using BuildingHub.Integration.Tests.Infrastructure;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using static BuildingHub.Integration.Tests.People.PeopleData;
using BankIdentifierKind = BuildingHub.Contracts.People.BankIdentifierKind;
using BankNumberKind = BuildingHub.Contracts.People.BankNumberKind;

namespace BuildingHub.Integration.Tests.People;

/// <summary>Bank identifiers of people, who sees them, and their import from Excel (R-0020). Synthetic values.</summary>
public sealed class BankIdentifierTests(DatabaseFixture database) : IAsyncLifetime
{
    private const string People = "buildings/sample-tower/people";
    private const string All = $"{People}/bank-identifiers";
    private const string Card = "6219860000000019";
    private const string Account = "0100201105";

    private AppHost _host = null!;
    private ApiClient _manager = null!;

    public async ValueTask InitializeAsync()
    {
        _host = await AppHost.StartAsync(database);
        await SetupData.RunAsync(_host);
        _manager = await StaffAccounts.SignInAsync(_host, "manager", SetupData.ManagerPassword);
    }

    public async ValueTask DisposeAsync()
    {
        _manager.Dispose();
        await _host.DisposeAsync();
    }

    [Fact]
    [Trait("AC", "R-0020.AC-1")]
    [Trait("AC", "R-0020.AC-5")]
    public async Task Identifiers_are_added_changed_and_deleted_in_their_normal_form()
    {
        var mina = await PersonAsync(_manager, "Mina Farzi");
        var card = Assert.Single(await AddAsync(mina, "۶۰۳۷ ۹۹۱۲ ۳۴۵۶ ۷۸۹۰."));
        Assert.Equal((BankIdentifierKind.Card, "6037991234567890", "7890"), (card.Kind, card.Value, card.Last4));

        var iban = (await AddAsync(mina, "IR000000000000000000000000"))[1];
        Assert.Equal((BankIdentifierKind.Iban, true), (iban.Kind, iban.CheckDigitsWrong));
        var alias = (await AddAsync(mina, "مينا  فرضي"))[2];
        Assert.Equal((BankIdentifierKind.NameAlias, "مینا فرضی", false), (alias.Kind, alias.Value, alias.CheckDigitsWrong));

        // The same again, in another spelling.
        await AssertFieldAsync(await PostAsync(Of(mina), new AddBankIdentifierRequest("مینا‌فرضی", MoveHere: true)), "validation.duplicate");
        await AssertFieldAsync(await PostAsync(Of(mina), new AddBankIdentifierRequest("12")), "validation.invalid_format");

        var changed = await _manager.PostOkAsync<List<BankIdentifierItem>>($"{Of(mina)}/{card.Id}/update", new UpdateBankIdentifierRequest(Card));
        Assert.Equal((card.Id, Card, false), (changed[0].Id, changed[0].Value, changed[0].CheckDigitsWrong));
        await AssertFieldAsync(await PostAsync($"{Of(mina)}/{iban.Id}/update", new UpdateBankIdentifierRequest(Card)), "validation.duplicate");

        var left = await _manager.PostOkAsync<List<BankIdentifierItem>>($"{Of(mina)}/{iban.Id}/delete", null);
        Assert.Equal([card.Id, alias.Id], left.Select(i => i.Id));
        await ApiClient.AssertProblemAsync(await PostAsync($"{Of(mina)}/{iban.Id}/delete", null), HttpStatusCode.NotFound, "http.not_found");
        await ApiClient.AssertProblemAsync(await PostAsync(Of(999_999), new AddBankIdentifierRequest(Account)), HttpStatusCode.NotFound, "http.not_found");
    }

    [Fact]
    [Trait("AC", "R-0020.AC-3")]
    public async Task An_identifier_has_one_person_and_moves_only_when_told_to()
    {
        var mina = await PersonAsync(_manager, "Mina Farzi");
        var leila = await PersonAsync(_manager, "Leila Azmayeshi");
        var card = Assert.Single(await AddAsync(mina, Card));

        await ApiClient.AssertProblemAsync(await PostAsync(Of(leila), new AddBankIdentifierRequest(Card)), HttpStatusCode.Conflict, "people.identifier_taken");
        var account = Assert.Single(await AddAsync(leila, Account));
        await ApiClient.AssertProblemAsync(
            await PostAsync($"{Of(leila)}/{account.Id}/update", new UpdateBankIdentifierRequest(Card)), HttpStatusCode.Conflict, "people.identifier_taken");
        var found = await LookUpAsync("6219 8600 0000 0019");
        Assert.Equal(new BankIdentifierOwner(BankIdentifierSource.Identifier, mina, "Mina Farzi"), Assert.Single(found.Owners));

        var moved = await _manager.PostOkAsync<List<BankIdentifierItem>>(Of(leila), new AddBankIdentifierRequest(Card, MoveHere: true));
        Assert.Contains(moved, i => i.Id == card.Id);
        Assert.Empty(await ListAsync(_manager, mina));
        var left = await _manager.PostOkAsync<List<BankIdentifierItem>>($"{Of(leila)}/{account.Id}/move", new MoveBankIdentifierRequest(mina));
        Assert.Equal([card.Id], left.Select(i => i.Id));
        Assert.Equal(account.Id, Assert.Single(await ListAsync(_manager, mina)).Id);
        foreach (var target in new[] { mina, 999_999 })
        {
            await AssertFieldAsync(await PostAsync($"{Of(mina)}/{account.Id}/move", new MoveBankIdentifierRequest(target)), "validation.unknown_reference");
        }

        // Every change is in the trail, and no whole number is (NFR-1).
        var trail = await _host.WithDbAsync(db => db.AuditEvents.AsNoTracking().Where(e => e.EntityType == nameof(PartyBankIdentifier)).OrderBy(e => e.Id).ToListAsync());
        Assert.Equal(["added", "added", "moved", "moved"], trail.Select(e => e.Action["bank_identifiers.".Length..]));
        Assert.Contains($"\"fromPartyId\":{mina}", trail[2].Changes, StringComparison.Ordinal);
        Assert.All(trail, e => Assert.DoesNotContain(Card, e.Changes, StringComparison.Ordinal));
        Assert.All(trail, e => Assert.DoesNotContain(Account, e.Changes, StringComparison.Ordinal));
    }

    [Fact]
    public async Task Payment_details_recognise_people_too_and_stay_in_their_place()
    {
        var provider = await ProviderAsync("Sample Cleaner", Card);
        var mina = await PersonAsync(_manager, "Mina Farzi");

        var detail = Assert.Single(await ListAsync(_manager, provider));
        Assert.Equal((null, BankIdentifierSource.PaymentDetail, Card), (detail.Id, detail.Source, detail.Value));
        Assert.Equal(new BankIdentifierOwner(BankIdentifierSource.PaymentDetail, provider, "Sample Cleaner"), Assert.Single((await LookUpAsync(Card)).Owners));
        await AssertFieldAsync(await PostAsync(Of(provider), new AddBankIdentifierRequest(Card)), "validation.duplicate");

        // The manager's own details are known by the manager's name.
        await _manager.PostOkAsync<List<PaymentDetailItem>>($"{People}/manager-payment-details", Detail(Card));
        await AddAsync(mina, Card);
        var owners = (await LookUpAsync(Card)).Owners;
        Assert.Equal([BankIdentifierSource.Identifier, BankIdentifierSource.PaymentDetail, BankIdentifierSource.ManagerPaymentDetail], owners.Select(o => o.Source));
        Assert.Equal((null, "Sample Manager"), (owners[2].PartyId, owners[2].DisplayName));
    }

    [Fact]
    [Trait("AC", "R-0020.AC-6")]
    public async Task Whole_identifiers_are_for_the_manager_and_the_auditor()
    {
        var phone = StaffAccounts.NextPhone();
        var mina = await PersonAsync(_manager, "Mina Farzi", phone);
        var provider = await ProviderAsync("Sample Cleaner", "5022290000000026");
        await AddAsync(mina, Card);
        await AddAsync(mina, "Mina F");
        var apartment = await ApartmentAsync(_host, "7");
        await _manager.PostOkAsync<CreateTenureResponse>($"{People}/tenures", Residency(apartment, Farvardin1403, null, mina));
        await AccountForAsync(_host, mina, phone, StaffAccounts.Password);
        await StaffAccounts.CreateAsync(_host, "auditor", Role.Auditor);
        await PastManagerAsync("pastmanager");

        using var auditor = await StaffAccounts.SignInAsync(_host, "auditor", StaffAccounts.Password);
        Assert.Equal([Card, "Mina F"], (await ListAsync(auditor, mina)).Select(i => i.Value));
        using var past = await StaffAccounts.SignInAsync(_host, "pastmanager", StaffAccounts.Password);
        Assert.Equal([(null, "0019"), (null, "a F")], (await ListAsync(past, mina)).Select(i => (i.Value, i.Last4)));
        await ApiClient.AssertProblemAsync(await past.GetAsync(Of(provider)), HttpStatusCode.NotFound, "http.not_found");

        using var resident = await StaffAccounts.SignInAsync(_host, phone, StaffAccounts.Password);
        using var refused = await resident.GetAsync(Of(mina));
        Assert.Equal(HttpStatusCode.Forbidden, refused.StatusCode);
        foreach (var client in new[] { auditor, past, resident })
        {
            foreach (var (path, body) in new (string, object)[] { (Of(mina), new AddBankIdentifierRequest(Account)), ($"{All}/lookup", new BankIdentifierLookupRequest(Card)) })
            {
                using var write = await client.PostAsync(path, body);
                Assert.Equal(HttpStatusCode.Forbidden, write.StatusCode);
            }

            using var template = await client.GetAsync($"{All}/template");
            using var import = await client.UploadAsync([1], "a.xlsx", path: $"{All}/import");
            Assert.Equal((HttpStatusCode.Forbidden, HttpStatusCode.Forbidden), (template.StatusCode, import.StatusCode));
        }
    }

    [Fact]
    public async Task Merging_two_records_moves_the_identifiers_and_another_building_has_its_own()
    {
        var kept = await PersonAsync(_manager, "Mina Farzi");
        var duplicate = await PersonAsync(_manager, "Mina Farzy");
        await AddAsync(kept, Account);
        await AddAsync(duplicate, Card);
        await _manager.PostOkAsync<PartySummary>($"{PeopleData.Parties}/{duplicate}/merge", new MergePartiesRequest(kept));
        Assert.Equal([Account, Card], (await ListAsync(_manager, kept)).Select(i => i.Value));

        var id = await StaffAccounts.CreateAsync(_host, "othermanager", null);
        await SetupData.CreateBuildingAsync(_host, id, SetupData.Building("other-tower", "Other Tower"));
        using var other = await StaffAccounts.SignInAsync(_host, "othermanager", StaffAccounts.Password);
        const string OtherPeople = "buildings/other-tower/people";
        var person = (await other.PostOkAsync<SavePartyResponse>($"{OtherPeople}/parties", Real("Mina Farzi"))).Party.Id;
        Assert.Empty((await other.PostOkAsync<BankIdentifierLookupResponse>($"{OtherPeople}/bank-identifiers/lookup", new BankIdentifierLookupRequest(Card))).Owners);
        Assert.Single(await other.PostOkAsync<List<BankIdentifierItem>>($"{OtherPeople}/parties/{person}/bank-identifiers", new AddBankIdentifierRequest(Card)));
        await ApiClient.AssertProblemAsync(await other.GetAsync($"{OtherPeople}/parties/{kept}/bank-identifiers"), HttpStatusCode.NotFound, "http.not_found");
    }

    [Fact]
    [Trait("AC", "R-0020.AC-4")]
    public async Task A_filled_in_file_is_checked_and_then_saved()
    {
        var ali = await PersonAsync(_manager, "علی رضایی");
        var mina = await PersonAsync(_manager, "مینا فرضی");
        await AddAsync(mina, Account);
        using var template = await _manager.GetAsync($"{All}/template?language=fa");
        Assert.True(template.Headers.CacheControl?.NoStore);
        var empty = Read(await template.Content.ReadAsByteArrayAsync(TestContext.Current.CancellationToken));
        Assert.Equal(["کد شخص", "نام شخص", "شماره یا نام در بانک"], empty[0].Cells.Select(c => c.Text));
        Assert.Contains(empty, r => r[0].Text == ali.ToString(CultureInfo.InvariantCulture) && r[1].Text == "علی رضایی" && r[2].Text.Length == 0);

        var file = Write(
            ["", "علی رضایی", Card],
            ["", "علي رضايي", "۶۲۱۹-۸۶۰۰-۰۰۰۰-۰۰۱۹"],
            [Code(ali), "", "IR000000000000000000000000"],
            [Code(mina), "مینا فرضی", ""],
            [Code(mina), "مینا فرضی", Account],
            [Code(mina), "مینا فرضی", "مینا فرضی نمونه"]);
        var check = await ImportAsync(file, "/check");
        Assert.Equal((false, 5, 2, 3, 0, 3, 2), (check.Saved, check.Rows, check.FineRows, check.WarningRows, check.ErrorRows, check.Identifiers, check.People));
        Assert.Equal(["import.name_spelling", "import.duplicate_row"], Codes(check, 3));
        Assert.Equal((2, ali), (check.Findings[0].Findings[1].OtherRow, check.Findings[0].PartyId));
        Assert.Equal(["import.check_digits_wrong"], Codes(check, 4));
        Assert.Equal(["import.already_saved"], Codes(check, 6));
        Assert.Empty(await ListAsync(_manager, ali));

        var saved = await ImportAsync(file);
        Assert.Equal((true, 3), (saved.Saved, saved.Identifiers));
        Assert.Equal([Card, "IR000000000000000000000000"], (await ListAsync(_manager, ali)).Select(i => i.Value));
        Assert.Equal([Account, "مینا فرضی نمونه"], (await ListAsync(_manager, mina)).Select(i => i.Value));
        Assert.Equal((true, 0), ((await ImportAsync(file)).Saved, (await ImportAsync(file, "/check")).Identifiers));
        var audit = Assert.Single(await _host.WithDbAsync(db => db.AuditEvents.AsNoTracking().Where(e => e.Action == "bank_identifiers.imported").ToListAsync()));
        Assert.DoesNotContain("0019", audit.Changes, StringComparison.Ordinal);
    }

    [Fact]
    [Trait("AC", "R-0020.AC-4b")]
    public async Task Nothing_is_saved_while_a_row_has_an_error()
    {
        var ali = await PersonAsync(_manager, "علی رضایی");
        var zahra = await PersonAsync(_manager, "زهرا احمدی");
        await PersonAsync(_manager, "رضا آزمایشی");
        await PersonAsync(_manager, "رضا آزمایشی");
        var provider = await ProviderAsync("Sample Cleaner", "5022290000000026");
        await AddAsync(zahra, Account);

        var file = Write(
            ["", "علی رضایی", Card],
            ["", "زهرا احمدی", Card],
            ["", "کاوه پیشین", "0100201610"],
            ["", "رضا آزمایشی", "0100201611"],
            [Code(ali), "زهرا احمدی", "0100201612"],
            ["", "", "0100201613"],
            ["", "علی رضایی", Account],
            ["", "علی رضایی", "12"],
            ["", "علی رضایی", "5022290000000026"]);
        var check = await ImportAsync(file, "/check");
        Assert.Equal(["import.identifier_conflict"], Codes(check, 2));
        Assert.Equal(["import.identifier_conflict"], Codes(check, 3));
        Assert.Equal([(3, "زهرا احمدی"), (2, "علی رضایی")], check.Findings.Take(2).Select(r => (r.Findings[0].OtherRow!.Value, r.Findings[0].OtherName!)));
        Assert.Equal(["import.person_unknown"], Codes(check, 4));
        Assert.Equal(["import.person_ambiguous"], Codes(check, 5));
        Assert.Equal(["import.person_mismatch"], Codes(check, 6));
        Assert.Equal(["validation.required"], Codes(check, 7));
        Assert.Equal(["people.identifier_taken"], Codes(check, 8));
        Assert.Equal(["validation.invalid_format"], Codes(check, 9));
        Assert.Equal(["import.others_payment_detail"], Codes(check, 10));
        Assert.Equal((9, 0, 1, 8, 1), (check.Rows, check.FineRows, check.WarningRows, check.ErrorRows, check.Identifiers));

        using var refused = await _manager.UploadAsync(file, "numbers.xlsx", path: $"{All}/import");
        await ApiClient.AssertProblemAsync(refused, HttpStatusCode.Conflict, "import.has_errors");
        Assert.Empty(await ListAsync(_manager, ali));
        Assert.Single(await ListAsync(_manager, provider));

        // Files that cannot be read at all.
        using var text = await _manager.UploadAsync("a,b"u8.ToArray(), "numbers.xlsx", path: $"{All}/import/check");
        await ApiClient.AssertProblemAsync(text, HttpStatusCode.BadRequest, "import.unreadable");
        var noColumns = Spreadsheets.Write(BankIdentifierImports.Sheet, false, ["a", "b"], []);
        using var columns = await _manager.UploadAsync(noColumns, "numbers.xlsx", path: $"{All}/import/check");
        await ApiClient.AssertProblemAsync(columns, HttpStatusCode.BadRequest, "import.sheet_missing");
    }

    [Fact]
    [Trait("NFR", "R-0020.NFR-3")]
    public async Task A_thousand_rows_are_matched_against_five_thousand_identifiers_within_two_seconds()
    {
        var person = await PersonAsync(_manager, "Mina Farzi");
        var numbers = Enumerable.Range(0, 5_000).Select(i => (6_000_000_000L + i).ToString(CultureInfo.InvariantCulture)).ToList();
        await _host.WithDbAsync(async db =>
        {
            db.PartyBankIdentifiers.AddRange(numbers.Select(n => PartyBankIdentifier.Of(person, CheckedBankIdentifier.Read(n).Value)));
            return await db.SaveChangesAsync();
        });

        await using var scope = _host.Factory.Services.CreateAsyncScope();
        await AppHost.EnterSampleBuildingAsync(scope.ServiceProvider);
        var owners = scope.ServiceProvider.GetRequiredService<BankIdentifierOwners>();
        var rows = numbers.Where((_, i) => i % 5 == 0).ToList();
        var watch = Stopwatch.StartNew();
        var found = await owners.FindAsync(rows, TestContext.Current.CancellationToken);
        Assert.True(watch.Elapsed < TimeSpan.FromSeconds(2), $"{watch.Elapsed}");
        Assert.Equal((1_000, 1_000), (rows.Count, found.Count));
    }

    private ISpreadsheets Spreadsheets => _host.Factory.Services.GetRequiredService<ISpreadsheets>();

    private static string Of(long partyId) => $"{PeopleData.Parties}/{partyId}/bank-identifiers";

    private static string Code(long partyId) => partyId.ToString(CultureInfo.InvariantCulture);

    private static List<string> Codes(BankIdentifierImport import, int row) => [.. Assert.Single(import.Findings, f => f.Row == row).Findings.Select(f => f.Code)];

    private byte[] Write(params string[][] rows) =>
        Spreadsheets.Write(BankIdentifierImports.Sheet, true, ["کد شخص", "نام شخص", "شماره یا نام در بانک"], rows);

    private IReadOnlyList<SheetRow> Read(byte[] file) => Spreadsheets.Read(file, BankIdentifierImports.Sheet, 100).Value;

    private async Task<BankIdentifierImport> ImportAsync(byte[] file, string path = "")
    {
        using var response = await _manager.UploadAsync(file, "numbers.xlsx", path: $"{All}/import{path}");
        Assert.True(response.IsSuccessStatusCode, await response.Content.ReadAsStringAsync(TestContext.Current.CancellationToken));
        return (await response.Content.ReadFromJsonAsync<BankIdentifierImport>(TestContext.Current.CancellationToken))!;
    }

    private Task<HttpResponseMessage> PostAsync(string path, object? body) => _manager.PostAsync(path, body);

    private Task<List<BankIdentifierItem>> AddAsync(long partyId, string identifier) =>
        _manager.PostOkAsync<List<BankIdentifierItem>>(Of(partyId), new AddBankIdentifierRequest(identifier));

    private static Task<List<BankIdentifierItem>> ListAsync(ApiClient client, long partyId) => client.GetOkAsync<List<BankIdentifierItem>>(Of(partyId));

    private Task<BankIdentifierLookupResponse> LookUpAsync(string identifier) =>
        _manager.PostOkAsync<BankIdentifierLookupResponse>($"{All}/lookup", new BankIdentifierLookupRequest(identifier));

    private static async Task AssertFieldAsync(HttpResponseMessage response, string code)
    {
        var problem = await ApiClient.AssertProblemAsync(response, HttpStatusCode.BadRequest, "validation.invalid_request");
        Assert.Equal(code, Assert.Single(problem.GetProperty("errors").EnumerateArray()).GetProperty("code").GetString());
    }

    private SavePaymentDetailRequest Detail(string card) =>
        new(BankNumberKind.Card, card, null, "Sample Holder", true, StaffAccounts.TotpCode(_host, "manager"));

    private async Task<long> ProviderAsync(string name, string card)
    {
        var category = (await _manager.GetOkAsync<List<ServiceCategoryItem>>("service-categories"))[0].Id;
        var provider = (await _manager.PostOkAsync<SaveProviderResponse>($"{People}/providers", new SaveProviderRequest(Real(name), null, null, [category], null))).Provider.Party.Id;
        await _manager.PostOkAsync<List<PaymentDetailItem>>($"{People}/providers/{provider}/payment-details", Detail(card));
        return provider;
    }

    /// <summary>An account with a past term that began in 1402 and ended within 1403.</summary>
    private async Task PastManagerAsync(string userName)
    {
        var id = await StaffAccounts.CreateAsync(_host, userName, null);
        await _host.WithDbAsync(db => db.Database.ExecuteSqlInterpolatedAsync($"""
            INSERT INTO "Access"."ManagementTerm" ("TenantId", "UserId", "StartedAt", "EndedAt", "CreatedAt")
            VALUES ((SELECT "Id" FROM "Tenancy"."Tenant"), {id}, {new DateTimeOffset(2023, 3, 21, 8, 0, 0, TimeSpan.Zero)}, {new DateTimeOffset(2024, 9, 21, 12, 0, 0, TimeSpan.Zero)}, {DateTimeOffset.UtcNow})
            """));
        await _host.WithDbAsync(async db =>
        {
            await StaffAccounts.ActivateAsync(db, id);
            return 0;
        });
    }
}
