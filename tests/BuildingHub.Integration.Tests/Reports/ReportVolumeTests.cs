using System.Collections.Concurrent;
using System.Diagnostics;
using BuildingHub.Domain.Access;
using BuildingHub.Integration.Tests.Infrastructure;
using BuildingHub.Integration.Tests.Ledger;
using static BuildingHub.Integration.Tests.Ledger.LedgerData;

namespace BuildingHub.Integration.Tests.Reports;

/// <summary>How fast the reports of a building of 200 apartments with five years of data are while 50 people use them at once
/// (R-0019 NFR-2). Each reads what they opened for five seconds before the next: ten of the heaviest pages a second. Synthetic data
/// only.</summary>
[Collection(nameof(MeasuredAlone))]
public sealed class ReportVolumeTests(DatabaseFixture database)
{
    private const int Apartments = 200;
    private const int Users = 50;
    private const int Reads = 6;
    private const int FirstReads = 2;
    private static readonly TimeSpan Reading = TimeSpan.FromSeconds(5);

    private static readonly string[] Reports =
    [
        "trial-balance", "general-ledger", "accounts/1100", "income-statement", "balance-sheet",
        "trial-balance?from=2022-03-21&to=2026-12-21", "accounts/1200?period=Month", "income-statement?period=Season", "summary", "blocks",
    ];

    private readonly CancellationToken _token = TestContext.Current.CancellationToken;

    [Fact]
    [Trait("NFR", "R-0019.NFR-2")]
    public async Task Fifty_people_read_the_reports_of_five_years_and_200_apartments_within_half_a_second()
    {
        await using var host = await StartAsync(database, from: LedgerVolume.First1401);
        using var manager = await ManagerAsync(host);
        await PostAsync(manager, Expense(LedgerVolume.First1401, 1_000));
        var lines = await LedgerVolume.SeedAsync(host, Apartments, _token);
        Assert.True(lines >= 96_000, $"{lines} lines");
        await StaffAccounts.CreateAsync(host, "auditor", Role.Auditor);
        using var auditor = await StaffAccounts.SignInAsync(host, "auditor", StaffAccounts.Password);

        var times = new ConcurrentBag<(string Report, TimeSpan Elapsed)>();
        await Task.WhenAll(Enumerable.Range(0, Users).Select(user => Task.Run(() => UseAsync(user), _token)));

        var sorted = times.Select(t => t.Elapsed).Order().ToList();
        var p95 = sorted[(int)Math.Ceiling(sorted.Count * 0.95) - 1];
        TestContext.Current.SendDiagnosticMessage(
            $"{sorted.Count} reports for {Users} people, {lines} journal lines: median {sorted[sorted.Count / 2].TotalMilliseconds:0} ms, "
            + $"p95 {p95.TotalMilliseconds:0} ms, slowest {sorted[^1].TotalMilliseconds:0} ms ({times.MaxBy(t => t.Elapsed).Report})");
        Assert.True(p95 < TimeSpan.FromMilliseconds(500), $"{p95}");

        async Task UseAsync(int user)
        {
            // The first reads are not measured: they find a server that has just started, without connections and compiled queries.
            // People do not open their first page at the same moment.
            await Task.Delay(Reading * user / Users, _token);
            for (var read = 0; read < Reads; read++)
            {
                var elapsed = await ReadAsync(Reports[(user + read) % Reports.Length]);
                if (read >= FirstReads)
                {
                    times.Add(elapsed);
                }

                await Task.Delay(Reading, _token);
            }
        }

        async Task<(string, TimeSpan)> ReadAsync(string report)
        {
            var watch = Stopwatch.StartNew();
            using var response = await auditor.GetAsync($"{LedgerReports}/{report}");
            await response.Content.ReadAsByteArrayAsync(_token);
            var elapsed = watch.Elapsed;
            Assert.True(response.IsSuccessStatusCode, $"{report}: {(int)response.StatusCode}");
            return (report, elapsed);
        }
    }
}

/// <summary>Tests with a limit of milliseconds: they run after the others, one by one.</summary>
[CollectionDefinition(nameof(MeasuredAlone), DisableParallelization = true)]
public sealed class MeasuredAlone;
