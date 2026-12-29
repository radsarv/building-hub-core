using System.Diagnostics;
using BuildingHub.Contracts.Reports;
using BuildingHub.Contracts.System;
using BuildingHub.Integration.Tests.Access;
using BuildingHub.Integration.Tests.Infrastructure;
using Microsoft.EntityFrameworkCore;
using static BuildingHub.Integration.Tests.Ledger.LedgerData;

namespace BuildingHub.Integration.Tests.Ledger;

/// <summary>The nightly consistency job, and the ledger of a large building (R-0007 NFR-1, NFR-2).</summary>
public sealed class LedgerVolumeTests(DatabaseFixture database) : IAsyncLifetime
{
    private readonly CancellationToken _token = TestContext.Current.CancellationToken;
    private AppHost _host = null!;
    private ApiClient _manager = null!;

    public async ValueTask InitializeAsync()
    {
        _host = await StartAsync(database, from: LedgerVolume.First1401);
        _manager = await ManagerAsync(_host);
    }

    public async ValueTask DisposeAsync()
    {
        _manager.Dispose();
        await _host.DisposeAsync();
    }

    [Fact]
    public async Task The_nightly_job_counts_a_building_whose_ledger_was_changed_around_the_rules()
    {
        await PostAsync(_manager, Expense(Today, 100));
        Assert.Equal((1, 0), await CheckAsync());

        await SkipNumberAsync(1);
        Assert.Equal((1, 1), await CheckAsync());
        await SkipNumberAsync(-1);

        // A bank account marked as replaced while it still holds money (R-0029 AC-8).
        await CloseBankAsync(Today);
        Assert.Equal((1, 1), await CheckAsync());
        await CloseBankAsync(null);

        async Task<(int Processed, int Failed)> CheckAsync()
        {
            using var admin = await StaffAccounts.SignInAsync(_host, "admin", SetupData.AdminPassword);
            var run = await admin.PostOkAsync<JobRunItem>("system/jobs/LedgerConsistency/run", null);
            return (run.Processed, run.Failed);
        }

        Task<int> CloseBankAsync(DateOnly? day) => _host.WithDbAsync(db =>
            db.Database.ExecuteSqlAsync($"""UPDATE "Treasury"."MoneyAccount" SET "ActiveTo" = {day} WHERE "Kind" = 'Bank'""", _token));

        Task<int> SkipNumberAsync(int by) => _host.WithDbAsync(db =>
            db.Database.ExecuteSqlAsync($"""UPDATE "Ledger"."EntryNumberCounter" SET "NextNumber" = "NextNumber" + {by}""", _token));
    }

    [Fact]
    [Trait("NFR", "R-0007.NFR-2")]
    public async Task The_trial_balance_of_five_years_and_a_hundred_apartments_takes_under_two_seconds()
    {
        await PostAsync(_manager, Expense(LedgerVolume.First1401, 1_000));
        var lines = await LedgerVolume.SeedAsync(_host, 100, _token);
        Assert.True(lines >= 48_000, $"{lines} lines");
        var path = $"{LedgerReports}/trial-balance?from={LedgerVolume.First1401:yyyy-MM-dd}&to={Last1405:yyyy-MM-dd}";
        await _manager.GetOkAsync<TrialBalanceResponse>(path);

        var watch = Stopwatch.StartNew();
        var balance = await _manager.GetOkAsync<TrialBalanceResponse>(path);
        watch.Stop();

        TestContext.Current.SendDiagnosticMessage($"Trial balance of {lines} lines: {watch.ElapsedMilliseconds} ms");
        Assert.Equal(balance.Items.Sum(i => i.Debit), balance.Items.Sum(i => i.Credit));
        Assert.True(watch.Elapsed < TimeSpan.FromSeconds(2), $"{watch.Elapsed}");
    }
}
