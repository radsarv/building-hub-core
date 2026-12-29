using System.Collections.Concurrent;
using System.Diagnostics;
using System.Globalization;
using BuildingHub.Application.Messaging;
using BuildingHub.Contracts.Charges;
using BuildingHub.Contracts.Rules;
using BuildingHub.Domain.Access;
using BuildingHub.Domain.Buildings;
using BuildingHub.Domain.Messaging;
using BuildingHub.Domain.Payments;
using BuildingHub.Domain.People;
using BuildingHub.Domain.Platform;
using BuildingHub.Integration.Tests.Access;
using BuildingHub.Integration.Tests.Infrastructure;
using BuildingHub.Integration.Tests.Ledger;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using static BuildingHub.Integration.Tests.Charges.ChargeData;
using static BuildingHub.Integration.Tests.Ledger.LedgerData;
using static BuildingHub.Integration.Tests.Treasury.TreasuryData;

namespace BuildingHub.Integration.Tests.Messaging;

/// <summary>
/// How fast the bot answers while 50 people use it at once in a building of 200 apartments with five years of data (R-0021
/// NFR-3 under the load of R-0019 NFR-2). The time is the bot's own work; the messenger is a fake. Synthetic data only.
/// </summary>
public sealed class BotVolumeTests(DatabaseFixture database) : IAsyncLifetime
{
    private const int Apartments = 200;
    private const int Users = 50;
    private const int Auditors = 5;
    private const int Rounds = 4;
    private const long FirstChat = 7_100_000;

    private readonly CancellationToken _token = TestContext.Current.CancellationToken;
    private readonly FakeMessenger _bale = new();
    private AppHost _host = null!;
    private ApiClient _manager = null!;
    private long _tenant;

    public async ValueTask InitializeAsync()
    {
        _host = await AppHost.StartAsync(
            database,
            new Dictionary<string, string?> { ["App:PublicBaseUrl"] = "https://hub.example/" },
            services =>
            {
                services.RemoveAll<IMessengerChannel>();
                services.AddSingleton<IMessengerChannel>(_bale);
            });
        _host.Clock.Advance(new DateTimeOffset(Today, new TimeOnly(8, 0), TimeSpan.Zero) - _host.Clock.GetUtcNow());
        await SetupData.RunAsync(_host);
        await SetupData.StartBooksAsync(_host, LedgerVolume.First1401);
        await SetupData.AddBankAccountAsync(_host, LedgerVolume.First1401);
        _manager = await ManagerAsync(_host);
        _tenant = await _host.WithDbAsync(db => db.Buildings.Select(b => b.TenantId).SingleAsync(_token));
    }

    public async ValueTask DisposeAsync()
    {
        _manager.Dispose();
        await _host.DisposeAsync();
    }

    [Fact]
    [Trait("NFR", "R-0021.NFR-3")]
    public async Task The_bot_answers_50_people_of_200_apartments_with_five_years_of_data_within_three_seconds()
    {
        await PostAsync(_manager, Expense(LedgerVolume.First1401, 1_000));
        var lines = await LedgerVolume.SeedAsync(_host, Apartments, _token);
        var tenures = await PeopleAsync();
        var debts = await DebtsAsync();
        await ClaimsAsync(tenures);
        Assert.True(lines >= 96_000 && debts == 60 * Apartments, $"{lines} lines, {debts} debts");

        // Each kind of screen once, so that no user waits for the first compilation of a query.
        var times = new ConcurrentBag<(string Command, TimeSpan Elapsed)>();
        foreach (var user in new[] { 0, Auditors })
        {
            await UseAsync(user, tenures, times);
        }

        times.Clear();
        _bale.Edited.Clear();
        await Task.WhenAll(Enumerable.Range(0, Users).Select(user => Task.Run(() => UseAsync(user, tenures, times), _token)));

        var sorted = times.Select(t => t.Elapsed).Order().ToList();
        var p95 = sorted[(int)Math.Ceiling(sorted.Count * 0.95) - 1];
        TestContext.Current.SendDiagnosticMessage(
            $"{sorted.Count} commands of {Users} people, {lines} journal lines: median {sorted[sorted.Count / 2].TotalMilliseconds:0} ms, p95 {p95.TotalMilliseconds:0} ms, "
            + $"slowest {sorted[^1].TotalMilliseconds:0} ms ({times.MaxBy(t => t.Elapsed).Command})");
        var refused = BotText.For(null)["NotAvailable"];
        Assert.DoesNotContain(_bale.Edited, e => e.Message.Text == refused);
        Assert.True(p95 < TimeSpan.FromSeconds(3), $"{p95}");

        // The copied debts have no journal lines of their own, which the check at the end of every test would report.
        await _host.WithDbAsync(db => db.Obligations.Where(o => o.DueDate < Today).ExecuteDeleteAsync(_token));
    }

    /// <summary>One person goes through their screens, one command after the other: auditors those of the manager, the others those
    /// of a resident.</summary>
    private async Task UseAsync(int user, List<long> tenures, ConcurrentBag<(string Command, TimeSpan Elapsed)> times)
    {
        string[] commands = user < Auditors
            ? [$"kl:{_tenant}:1", $"km:{_tenant}", $"ku:{_tenant}:{user + 1}", $"kj:{_tenant}:1"]
            : ["h", $"h:{_tenant}:{tenures[user]}", $"o:{_tenant}", $"l:{_tenant}:{tenures[user]}:1"];
        for (var round = 0; round < Rounds; round++)
        {
            foreach (var command in commands)
            {
                var update = _bale.Parse(_bale.Callback(FirstChat + user, command))!;
                var watch = Stopwatch.StartNew();
                await using var scope = _host.Factory.Services.CreateAsyncScope();
                await scope.ServiceProvider.GetRequiredService<PlatformBot>().HandleAsync(Messenger.Bale, update, _token);
                times.Add((command, watch.Elapsed));
            }
        }
    }

    /// <summary>The apartments with a resident each, and the chats: auditors, and residents of the apartments. Returns the
    /// residencies.</summary>
    private Task<List<long>> PeopleAsync() => _host.WithDbAsync(async db =>
    {
        var now = _host.Clock.GetUtcNow();
        var block = await db.Blocks.Select(b => b.Id).SingleAsync(_token);
        List<Apartment> apartments = [.. Enumerable.Range(1, Apartments).Select(i => Apartment.Create(
            block, i.ToString(CultureInfo.InvariantCulture), 1, null, new ApartmentAttributes(60 + (i % 90), 1, 0, 1m), LedgerVolume.First1401).Value)];
        db.Apartments.AddRange(apartments);
        await db.SaveChangesAsync(_token);

        var parties = new List<long>();
        for (var user = 0; user < Users; user++)
        {
            var account = await StaffAccounts.CreateAsync(_host, $"botuser{user}", null);
            var phone = await db.Users.Where(u => u.Id == account).Select(u => u.PhoneNumber!).SingleAsync(_token);
            var party = await StaffAccounts.MemberAsync(db, account, phone, "Sample", $"Person {user}", now);
            parties.Add(party.Id);
            var link = MessengerAccount.Link(Messenger.Bale, FirstChat + user, FirstChat + user, party.PersonId!.Value, phone, now);
            if (user < Auditors)
            {
                db.RoleAssignments.Add(RoleAssignment.ForParty(party.Id, Role.Auditor, new DateOnly(2000, 1, 1)).Value);
                link.NoteTotp(now);
            }

            db.MessengerAccounts.Add(link);
        }

        List<Tenure> tenures = [.. apartments.Select((a, i) => Tenure.CreateResidency(a.Id, LedgerVolume.First1401, null, i < parties.Count ? parties[i] : null).Value)];
        db.Tenures.AddRange(tenures);
        db.Headcounts.AddRange(apartments.Select(a => Headcount.Create(a.Id, LedgerVolume.First1401, null, 2).Value));
        await db.SaveChangesAsync(_token);
        return tenures.Select(t => t.Id).ToList();
    });

    /// <summary>A charge of every month: the last is issued by the application, and copied to the 59 months before it. Those are
    /// paid but for the last three.</summary>
    private async Task<int> DebtsAsync()
    {
        await IssueAsync(_manager, new SaveChargeLine(await CategoryAsync(_manager, "Water"), 200_000_000, Settings: Split(SplitMethod.Equal)));
        return await _host.WithDbAsync(async db =>
        {
            for (var month = 1; month < 60; month++)
            {
                var (from, to, name, paid) = (FirstOfAzar.AddMonths(-month), Today.AddMonths(-month), $"Month {month}", month > 3 ? 1 : 0);
                await db.Database.ExecuteSqlAsync($"""
                    INSERT INTO "Charges"."ChargeBatch" ("TenantId", "Name", "PeriodFrom", "PeriodTo", "State", "IssueDate", "DueDate", "JournalEntryId", "Total", "CreatedAt")
                    SELECT "TenantId", {name}, {from}, {to}, "State", {to}, {to}, (SELECT MIN("Id") FROM "Ledger"."JournalEntry") + {month}, "Total", "CreatedAt"
                    FROM "Charges"."ChargeBatch" WHERE "Name" = 'Azar'
                    """, _token);
                await db.Database.ExecuteSqlAsync($"""
                    INSERT INTO "Charges"."ChargeLine" ("TenantId", "BatchId", "Position", "CategoryId", "Amount", "SplitMethod", "Vacancy", "Proration", "RoundingUnit", "BufferPercent", "CreatedAt")
                    SELECT l."TenantId", copy."Id", l."Position", l."CategoryId", l."Amount", l."SplitMethod", l."Vacancy", l."Proration", l."RoundingUnit", l."BufferPercent", l."CreatedAt"
                    FROM "Charges"."ChargeLine" l JOIN "Charges"."ChargeBatch" b ON b."Id" = l."BatchId" JOIN "Charges"."ChargeBatch" copy ON copy."Name" = {name}
                    WHERE b."Name" = 'Azar'
                    """, _token);
                await db.Database.ExecuteSqlAsync($"""
                    INSERT INTO "Charges"."Obligation" ("TenantId", "TenureId", "ChargeLineId", "Kind", "Fund", "Amount", "PaidAmount", "WrittenOffAmount", "MovedAmount", "DueDate", "IsCancelled", "IsDeactivated", "CreatedAt")
                    SELECT o."TenantId", o."TenureId", line."Id", o."Kind", o."Fund", o."Amount", o."Amount" * {paid}, 0, 0, {to}, o."IsCancelled", o."IsDeactivated", o."CreatedAt"
                    FROM "Charges"."Obligation" o
                    JOIN "Charges"."ChargeLine" l ON l."Id" = o."ChargeLineId" JOIN "Charges"."ChargeBatch" b ON b."Id" = l."BatchId" AND b."Name" = 'Azar'
                    JOIN "Charges"."ChargeBatch" copy ON copy."Name" = {name} JOIN "Charges"."ChargeLine" line ON line."BatchId" = copy."Id"
                    """, _token);
            }

            return await db.Obligations.CountAsync(_token);
        });
    }

    /// <summary>One waiting claim of every apartment.</summary>
    private Task<int> ClaimsAsync(List<long> tenures) => _host.WithDbAsync(async db =>
    {
        var user = await db.Users.Select(u => u.Id).FirstAsync(_token);
        db.PaymentClaims.AddRange(tenures.Select(t => PaymentClaim.Create(
            new PaymentClaimInput(t, Today, 1_000_000, PaymentMethod.Card, null, null), Today, user, false, _host.Clock.GetUtcNow()).Value));
        return await db.SaveChangesAsync(_token);
    });
}
