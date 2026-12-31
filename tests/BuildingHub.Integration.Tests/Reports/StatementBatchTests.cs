using System.Diagnostics;
using System.IO.Compression;
using System.Net;
using System.Text;
using BuildingHub.Application.Files;
using BuildingHub.Application.Jobs;
using BuildingHub.Application.Statements;
using BuildingHub.Contracts.Building;
using BuildingHub.Contracts.Charges;
using BuildingHub.Contracts.Common;
using BuildingHub.Contracts.Payments;
using BuildingHub.Contracts.People;
using BuildingHub.Contracts.Reports;
using BuildingHub.Contracts.Rules;
using BuildingHub.Contracts.System;
using BuildingHub.Domain.Statements;
using BuildingHub.Infrastructure.Files;
using BuildingHub.Integration.Tests.Access;
using BuildingHub.Integration.Tests.Infrastructure;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using SkiaSharp;
using static BuildingHub.Integration.Tests.Charges.ChargeData;
using static BuildingHub.Integration.Tests.Ledger.LedgerData;
using static BuildingHub.Integration.Tests.Payments.PaymentData;
using static BuildingHub.Integration.Tests.People.PeopleData;
using static BuildingHub.Integration.Tests.Treasury.TreasuryData;
using StatementBatchState = BuildingHub.Contracts.Reports.StatementBatchState;

namespace BuildingHub.Integration.Tests.Reports;

/// <summary>Statements of all tenures at once (R-0014 FR-7, R-0022 FR-5). Apartment 1 has an owner, a resident of today, one who
/// left with debts and one who left with nothing but a deactivated debt; apartment 2 has an owner and a resident.
/// Runs on both engines. Synthetic data only.</summary>
public sealed class StatementBatchTests(DatabaseFixture database) : IAsyncLifetime
{
    private const string BatchesPath = LedgerReports + "/statement-batches";
    private const string Phone = "09120000851";
    private static readonly DateOnly LastOfAban = new(2026, 11, 21);
    private readonly CancellationToken _token = TestContext.Current.CancellationToken;
    private readonly Storage _storage = new();

    private AppHost _host = null!;
    private ApiClient _manager = null!;
    private ApiClient _admin = null!;
    private long _former;

    public async ValueTask InitializeAsync()
    {
        _host = await AppHost.StartAsync(database, new Dictionary<string, string?> { ["App:PublicBaseUrl"] = "https://hub.example/" }, services =>
        {
            services.AddSingleton(_storage);
            services.AddSingleton<IFileStore>(provider => new BreakableStore(new LocalFileStore(provider.GetRequiredService<FileStorageOptions>().LocalPath), _storage));
        });
        _host.Clock.Advance(new DateTimeOffset(Today, new TimeOnly(8, 0), TimeSpan.Zero) - _host.Clock.GetUtcNow());
        await SetupData.RunAsync(_host);
        await SetupData.StartBooksAsync(_host, First1403);
        await SetupData.AddBankAccountAsync(_host, First1403);
        _manager = await ManagerAsync(_host);
        _admin = await StaffAccounts.SignInAsync(_host, "admin", SetupData.AdminPassword);
        var (one, two) = (await ApartmentAsync(_host, "1"), await ApartmentAsync(_host, "2"));
        var owner = await PersonAsync(_manager, "Olga Sample");
        await TenureAsync(_manager, Ownership(one, First1403, new CoOwnerShare(owner, 100)));
        await TenureAsync(_manager, Ownership(two, First1403, new CoOwnerShare(owner, 100)));
        var deactivated = await TenureAsync(_manager, Residency(one, First1403, new DateOnly(2024, 6, 20)));
        _former = await TenureAsync(_manager, Residency(one, new DateOnly(2024, 6, 21), LastOfAban));
        await TenureAsync(_manager, Residency(one, FirstOfAzar));
        await TenureAsync(_manager, Residency(two, First1403));
        var water = await CategoryAsync(_manager, "Water");
        var old = (await ChargeAsync(_manager, "Khordad", new DateOnly(2024, 5, 21), new DateOnly(2024, 6, 20), Line(water, 200))).Charge.Id;
        await _manager.PostOkAsync<PayerAccount>($"{Debts}/{deactivated}/deactivate", new ChangeDebtStatusRequest("Lost cause", old), Guid.NewGuid());
        await ChargeAsync(_manager, "Aban", new DateOnly(2026, 10, 23), LastOfAban, Line(water, 1_000));
    }

    public async ValueTask DisposeAsync()
    {
        _manager.Dispose();
        _admin.Dispose();
        await _host.DisposeAsync();
    }

    [Fact]
    [Trait("Requirement", "R-0014.FR-7")]
    public async Task The_manager_gets_a_picture_of_every_statement_and_one_pdf_for_seven_days()
    {
        Assert.Equal(new StatementBatchPayers(6 - 1, 2, 4, 1, 1), await _manager.GetOkAsync<StatementBatchPayers>(BatchesPath + "/payers"));

        var asked = await StartAsync();
        Assert.Equal((StatementBatchState.Running, 5, 0, null, false, Today), (asked.State, asked.Total, asked.Made, asked.KeptUntil, asked.HasFiles, asked.AsOf));
        await AssertRefusedAsync(await _manager.PostAsync(BatchesPath, new StartStatementBatchRequest()), HttpStatusCode.Conflict, "reports.batch_running");
        await AssertRefusedAsync(await _manager.GetAsync($"{BatchesPath}/{asked.Id}/pdf"), HttpStatusCode.Conflict, "reports.batch_without_files");
        Assert.Equal(5, (await RunAsync()).Processed);

        var ready = await GetAsync(asked.Id);
        Assert.Equal((StatementBatchState.Ready, 5, true, null, false), (ready.State, ready.Made, ready.HasFiles, ready.Block, ready.OnlyOwing));
        Assert.Equal(asked.RequestedAt.AddDays(7), ready.KeptUntil!.Value, TimeSpan.FromSeconds(1));
        await AssertRefusedAsync(await _manager.PostAsync($"{BatchesPath}/{asked.Id}/stop", null), HttpStatusCode.Conflict, "reports.batch_ended");

        using var zipped = await _manager.GetAsync($"{BatchesPath}/{asked.Id}/pictures");
        Assert.Equal((HttpStatusCode.OK, "application/zip", "statements-20261221.zip"), Described(zipped));
        await using (var zip = new ZipArchive(await zipped.Content.ReadAsStreamAsync(_token)))
        {
            Assert.Equal(["1-resident.png", "1-former-resident.png", "1-owner.png", "2-resident.png", "2-owner.png"], zip.Entries.Select(e => e.FullName).Order(ReadingOrder.Instance));
            Assert.Equal(ready.PicturesSize, zip.Entries.Sum(e => e.Length));
            foreach (var entry in zip.Entries)
            {
                await using var content = await entry.OpenAsync(_token);
                using var copy = new MemoryStream();
                await content.CopyToAsync(copy, _token);
                using var picture = SKBitmap.Decode(copy.ToArray());
                Assert.Equal(1080, picture.Width);
            }
        }

        using var pdf = await _manager.GetAsync($"{BatchesPath}/{asked.Id}/pdf");
        Assert.Equal((HttpStatusCode.OK, "application/pdf", "statements-20261221.pdf"), Described(pdf));
        var bytes = await pdf.Content.ReadAsByteArrayAsync(_token);
        Assert.Equal((ready.PdfSize, 5), (bytes.Length, CountPages(bytes)));

        // What the PDF was drawn from is not kept.
        Assert.Equal(0, await _host.WithDbAsync(db => db.StatementBatchItems.CountAsync(i => i.Document != null)));

        // Nothing goes too early, and then everything but the record that it was made.
        _host.Clock.Advance(TimeSpan.FromDays(7) - TimeSpan.FromMinutes(1));
        Assert.Equal(0, (await CleanUpAsync()).Processed);
        Assert.Equal(6, StoredFiles().Count);
        _host.Clock.Advance(TimeSpan.FromMinutes(2));
        using var manager = await ManagerAsync(_host);
        await AssertRefusedAsync(await manager.GetAsync($"{BatchesPath}/{asked.Id}/pictures"), HttpStatusCode.Conflict, "reports.batch_without_files");
        Assert.Equal(5, (await CleanUpAsync()).Processed);
        Assert.Empty(StoredFiles());
        Assert.Equal(0, await _host.WithDbAsync(db => db.StatementBatchItems.CountAsync()));
        var listed = Assert.Single((await manager.GetOkAsync<PagedList<StatementBatchSummary>>(BatchesPath)).Items);
        Assert.Equal((asked.Id, StatementBatchState.Ready, 5, false), (listed.Id, listed.State, listed.Made, listed.HasFiles));
        Assert.True(await AuditedAsync(_host, "reports.statements_started"));

        (HttpStatusCode, string?, string?) Described(HttpResponseMessage response)
        {
            Assert.True(response.Headers.CacheControl!.NoStore);
            return (response.StatusCode, response.Content.Headers.ContentType?.MediaType, response.Content.Headers.ContentDisposition?.FileName);
        }
    }

    [Fact]
    [Trait("Requirement", "R-0022.FR-5")]
    public async Task A_batch_stopped_halfway_goes_on_where_it_was()
    {
        var batch = await StartAsync();

        // Every chunk is out of time at once, and still does one thing.
        for (var made = 1; made <= 5; made++)
        {
            Assert.Equal(new JobChunkResult(1, Checkpoint: "more"), await ChunkAsync(outOfTime: true));
            Assert.Equal((StatementBatchState.Running, made), (await GetAsync(batch.Id) is var now ? (now.State, now.Made) : default));
            if (made == 2)
            {
                // The application died between storing the third picture and recording it.
                var next = await _host.WithDbAsync(db => db.StatementBatchItems.Where(i => i.Position == 3).Select(i => i.PictureKey).SingleAsync());
                await _host.Factory.Services.GetRequiredService<IFileStore>().SaveAsync(next, new byte[1_000_000], "image/png", _token);
            }
        }

        var saved = _storage.Saved.ToList();
        Assert.Equal(new JobChunkResult(0), await ChunkAsync(outOfTime: true));

        // Nothing was drawn twice; only the PDF was left.
        Assert.Single(_storage.Saved.Except(saved));
        var ready = await GetAsync(batch.Id);
        Assert.Equal(StatementBatchState.Ready, ready.State);
        Assert.Equal(6, StoredFiles().Count);
        Assert.Equal(ready.PicturesSize + ready.PdfSize, StoredFiles().Sum(f => f.Length));
    }

    [Fact]
    public async Task A_batch_that_failed_goes_on_when_the_manager_says_so_and_a_stopped_one_does_not()
    {
        var batch = await StartAsync();
        _storage.FailsAfter = 2;
        var run = await RunAsync();
        Assert.Equal((2, 1, JobOutcome.Succeeded), (run.Processed, run.Failed, run.Outcome));
        var failed = await GetAsync(batch.Id);
        Assert.Equal((StatementBatchState.Failed, 2, false), (failed.State, failed.Made, failed.HasFiles));

        _storage.FailsAfter = null;
        Assert.Equal(StatementBatchState.Running, (await _manager.PostOkAsync<StatementBatchSummary>($"{BatchesPath}/{batch.Id}/continue", null)).State);
        await AssertRefusedAsync(await _manager.PostAsync($"{BatchesPath}/{batch.Id}/continue", null), HttpStatusCode.Conflict, "reports.batch_ended");
        await ChunkAsync(outOfTime: true);
        Assert.Equal(3, (await GetAsync(batch.Id)).Made);

        var stopped = await _manager.PostOkAsync<StatementBatchSummary>($"{BatchesPath}/{batch.Id}/stop", null);
        Assert.Equal((StatementBatchState.Stopped, 3), (stopped.State, stopped.Made));
        Assert.Equal(0, (await RunAsync()).Processed);
        await AssertRefusedAsync(await _manager.PostAsync($"{BatchesPath}/{batch.Id}/continue", null), HttpStatusCode.Conflict, "reports.batch_ended");
        await AssertRefusedAsync(await _manager.PostAsync(BatchesPath + "/0/stop", null), HttpStatusCode.NotFound, "http.not_found");

        // Its files go soon, and another batch can begin at once.
        _host.Clock.Advance(StatementBatch.LetGoAfter + TimeSpan.FromSeconds(1));
        await StartAsync();
        Assert.Equal(5, (await CleanUpAsync()).Processed);
        Assert.Empty(StoredFiles());
    }

    [Fact]
    public async Task A_batch_that_goes_on_another_day_tells_that_day_on_every_statement()
    {
        var batch = await StartAsync();
        await ChunkAsync(outOfTime: true);
        await ChunkAsync(outOfTime: true);
        _host.Clock.Advance(TimeSpan.FromDays(1));

        await ChunkAsync(outOfTime: true);
        using var manager = await ManagerAsync(_host);
        var again = await manager.GetOkAsync<StatementBatchSummary>($"{BatchesPath}/{batch.Id}");
        Assert.Equal((Today.AddDays(1), 1), (again.AsOf, again.Made));
        Assert.Equal(4, (await ChunkAsync()).Processed);
        Assert.Equal(6, StoredFiles().Count);
    }

    [Fact]
    public async Task A_batch_has_whom_the_manager_chose_in_the_unit_of_the_building()
    {
        await _manager.PostOkAsync<BuildingResponse>(
            BuildingRoot + "/settings", new UpdateBuildingSettingsRequest("Sample Tower", null, null, First1403, CurrencyUnit.Irt, DigitStyle.Persian));
        await AssertFieldsAsync(await _manager.PostAsync(BatchesPath, new StartStatementBatchRequest(9_999)), "blockId: validation.unknown_reference");
        await AssertFieldsAsync(await _manager.GetAsync(BatchesPath + "/payers?blockId=9999"), "blockId: validation.unknown_reference");

        var batch = await StartAsync(new StartStatementBatchRequest(OnlyOwing: true));
        Assert.Equal((2, true), (batch.Total, batch.OnlyOwing));
        for (var i = 0; i < 2; i++)
        {
            await ChunkAsync(outOfTime: true);
        }

        var items = await _host.WithDbAsync(db => db.StatementBatchItems.AsNoTracking().OrderBy(i => i.Position).ToListAsync());
        Assert.Equal(["1-former-resident.png", "2-resident.png"], items.Select(i => i.FileName));
        Assert.Equal(_former, items[0].TenureId);
        Assert.Contains("مبلغ‌ها به تومان", items[0].Document, StringComparison.Ordinal);
        Assert.Contains($"https://hub.example/sample-tower/statements/{_former}", items[0].Document, StringComparison.Ordinal);

        // With nobody who owes there is nothing to make.
        await RunAsync();
        foreach (var tenure in items.Select(i => i.TenureId))
        {
            await PayAsync(_manager, tenure, (await AccountOfAsync(_manager, tenure)).Balance.Owed);
        }

        await AssertRefusedAsync(await _manager.PostAsync(BatchesPath, new StartStatementBatchRequest(OnlyOwing: true)), HttpStatusCode.Conflict, "reports.batch_empty");
    }

    [Fact]
    public async Task Only_the_five_newest_batches_keep_their_files()
    {
        var batches = new List<long>();
        for (var i = 0; i <= StatementBatch.MaxKept; i++)
        {
            batches.Add((await StartAsync(new StartStatementBatchRequest(OnlyOwing: true))).Id);
            await RunAsync();
        }

        _host.Clock.Advance(StatementBatch.LetGoAfter + TimeSpan.FromSeconds(1));
        Assert.Equal(2, (await CleanUpAsync()).Processed);
        var listed = await _manager.GetOkAsync<PagedList<StatementBatchSummary>>(BatchesPath + "?pageSize=10");
        Assert.Equal(batches.AsEnumerable().Reverse().Select((id, i) => (id, i < StatementBatch.MaxKept)), listed.Items.Select(b => (b.Id, b.HasFiles)));
    }

    [Fact]
    public async Task Nobody_but_the_active_manager_of_the_building_reaches_a_batch()
    {
        var batch = await StartAsync();
        await RunAsync();
        await StaffAccounts.CreateAsync(_host, "auditor", Domain.Access.Role.Auditor);
        var past = await StaffAccounts.CreateAsync(_host, "pastmanager", null);
        await _host.WithDbAsync(db => db.Database.ExecuteSqlInterpolatedAsync($"""
            INSERT INTO "Access"."ManagementTerm" ("TenantId", "UserId", "StartedAt", "EndedAt", "CreatedAt")
            VALUES ((SELECT "Id" FROM "Tenancy"."Tenant"), {past}, {new DateTimeOffset(First1403, new TimeOnly(8, 0), TimeSpan.Zero)}, {new DateTimeOffset(LastOfAban, new TimeOnly(8, 0), TimeSpan.Zero)}, {DateTimeOffset.UtcNow})
            """));
        await _host.WithDbAsync(async db =>
        {
            await StaffAccounts.ActivateAsync(db, past);
            return 0;
        });
        var other = await StaffAccounts.CreateAsync(_host, "othermanager", null);
        await SetupData.CreateBuildingAsync(_host, other, SetupData.Building("other-tower", "Other Tower"));
        using var auditor = await StaffAccounts.SignInAsync(_host, "auditor", StaffAccounts.Password);
        using var pastManager = await StaffAccounts.SignInAsync(_host, "pastmanager", StaffAccounts.Password);
        using var otherManager = await StaffAccounts.SignInAsync(_host, "othermanager", StaffAccounts.Password);
        using var resident = await PayerAsync(_host, await PersonOfFormerAsync(), Phone);
        using var anonymous = _host.CreateClient();

        foreach (var (name, client, status) in new[]
        {
            ("auditor", auditor, HttpStatusCode.Forbidden), ("admin", _admin, HttpStatusCode.Forbidden), ("past manager", pastManager, HttpStatusCode.Forbidden),
            ("resident", resident, HttpStatusCode.Forbidden), ("other manager", otherManager, HttpStatusCode.NotFound), ("anonymous", anonymous, HttpStatusCode.Unauthorized),
        })
        {
            foreach (var path in new[] { "", "/payers", $"/{batch.Id}", $"/{batch.Id}/pdf", $"/{batch.Id}/pictures" })
            {
                using var response = await client.GetAsync(BatchesPath + path);
                Assert.True(status == response.StatusCode, $"{name} {path}: {(int)response.StatusCode}");
            }

            foreach (var path in new[] { "", $"/{batch.Id}/stop", $"/{batch.Id}/continue" })
            {
                using var response = await client.PostAsync(BatchesPath + path, new { });
                Assert.True(status == response.StatusCode, $"{name} POST {path}: {(int)response.StatusCode}");
            }
        }

        // In a building of their own the batch does not exist.
        foreach (var path in new[] { "", "/pdf", "/pictures" })
        {
            await AssertRefusedAsync(
                await otherManager.GetAsync(BatchesPath.Replace("sample-tower", "other-tower", StringComparison.Ordinal) + $"/{batch.Id}{path}"), HttpStatusCode.NotFound, "http.not_found");
        }
    }

    private static SaveChargeLine Line(long category, long rials) => new(category, rials, Settings: Split(SplitMethod.Equal));

    private static int CountPages(byte[] pdf)
    {
        var text = Encoding.Latin1.GetString(pdf);
        return text.Split("/Type /Page").Length - text.Split("/Type /Pages").Length;
    }

    /// <summary>Someone with an account who lives here from today on.</summary>
    private async Task<long> PersonOfFormerAsync()
    {
        var person = await PersonAsync(_manager, "Sara Sample", Phone);
        await TenureAsync(_manager, Ownership(await ApartmentAsync(_host, "3"), First1403, new CoOwnerShare(person, 100)));
        return person;
    }

    private Task<StatementBatchSummary> StartAsync(StartStatementBatchRequest? request = null) =>
        _manager.PostOkAsync<StatementBatchSummary>(BatchesPath, request ?? new StartStatementBatchRequest());

    private Task<StatementBatchSummary> GetAsync(long id) => _manager.GetOkAsync<StatementBatchSummary>($"{BatchesPath}/{id}");

    private Task<JobRunItem> RunAsync() => _admin.PostOkAsync<JobRunItem>("system/jobs/StatementBatches/run", null);

    /// <summary>Runs the clean-up as its schedule does; the administrator's session may be over by then.</summary>
    private Task<JobChunkResult> CleanUpAsync() => ChunkAsync("StatementBatchesCleanup");

    private async Task<JobChunkResult> ChunkAsync(string job = StatementBatchesJob.JobName, bool outOfTime = false)
    {
        await using var scope = _host.Factory.Services.CreateAsyncScope();
        var now = _host.Clock.GetUtcNow();
        return await scope.ServiceProvider.GetServices<IJob>().Single(j => j.Name == job)
            .RunChunkAsync(new JobContext(null, outOfTime ? now : now.AddSeconds(25), _host.Clock, _token));
    }

    private Task<JobChunkResult> ChunkAsync(bool outOfTime) => ChunkAsync(StatementBatchesJob.JobName, outOfTime);

    private List<FileInfo> StoredFiles() => Directory.Exists(_host.Factory.FilesPath)
        ? [.. new DirectoryInfo(_host.Factory.FilesPath).GetFiles("*", SearchOption.AllDirectories)]
        : [];

    /// <summary>By apartment, then the resident, who left, and the owner; entries of a zip have no order to rely on.</summary>
    private sealed class ReadingOrder : IComparer<string>
    {
        public static readonly ReadingOrder Instance = new();

        public int Compare(string? x, string? y) => Rank(x!).CompareTo(Rank(y!));

        private static int Rank(string name) => (name[0] * 10) + (name.Contains("former", StringComparison.Ordinal) ? 1 : name.Contains("owner", StringComparison.Ordinal) ? 2 : 0);
    }

    private sealed class Storage
    {
        /// <summary>How many files it still takes before it breaks; null: all.</summary>
        public int? FailsAfter { get; set; }

        public List<string> Saved { get; } = [];
    }

    private sealed class BreakableStore(IFileStore store, Storage state) : IFileStore
    {
        public Task SaveAsync(string key, ReadOnlyMemory<byte> content, string contentType, CancellationToken cancellationToken)
        {
            if (state.FailsAfter is { } left)
            {
                state.FailsAfter = left > 0 ? left - 1 : throw new IOException("The disk is full.");
            }

            state.Saved.Add(key);
            return store.SaveAsync(key, content, contentType, cancellationToken);
        }

        public Task<Stream> OpenAsync(string key, CancellationToken cancellationToken) => store.OpenAsync(key, cancellationToken);

        public Task DeleteAsync(string key, CancellationToken cancellationToken) => store.DeleteAsync(key, cancellationToken);
    }
}

/// <summary>How long a hundred statements take, and how much memory (R-0014 NFR-1, R-0022 NFR-1). Synthetic data only.</summary>
[Collection(nameof(MeasuredAlone))]
public sealed class StatementBatchVolumeTests(DatabaseFixture database)
{
    private const string BatchesPath = LedgerReports + "/statement-batches";
    private readonly CancellationToken _token = TestContext.Current.CancellationToken;

    [Fact]
    [Trait("NFR", "R-0014.NFR-1")]
    [Trait("NFR", "R-0022.NFR-1")]
    public async Task A_hundred_statements_are_made_in_under_two_minutes()
    {
        await using var host = await StartAsync(database);
        using var manager = await ManagerAsync(host);
        for (var i = 1; i <= 50; i++)
        {
            await HomeAsync(manager, $"{100 + i}");
        }

        // Three charges of four cost lines each, all unpaid.
        var categories = new List<long>();
        foreach (var name in new[] { "Water", "Gas", "Electricity", "Cleaning" })
        {
            categories.Add(await CategoryAsync(manager, name));
        }

        foreach (var name in new[] { "Aban", "Azar", "Extra" })
        {
            await ChargeAsync(manager, name, FirstOfAzar, Today, [.. categories.Select(c => new SaveChargeLine(c, 5_000_000, Settings: Split(SplitMethod.Equal)))]);
        }

        var batch = await manager.PostOkAsync<StatementBatchSummary>(BatchesPath, new StartStatementBatchRequest());
        Assert.True(batch.Total >= 100, $"{batch.Total} statements");
        using var admin = await StaffAccounts.SignInAsync(host, "admin", SetupData.AdminPassword);

        GC.Collect();
        using var process = Process.GetCurrentProcess();
        var before = process.WorkingSet64;
        var most = before;
        using var done = new CancellationTokenSource();
        var watching = Task.Run(
            async () =>
            {
                while (!done.IsCancellationRequested)
                {
                    process.Refresh();
                    most = Math.Max(most, process.WorkingSet64);
                    await Task.Delay(50, CancellationToken.None);
                }
            },
            _token);
        var watch = Stopwatch.StartNew();
        await admin.PostOkAsync<JobRunItem>("system/jobs/StatementBatches/run", null);
        var elapsed = watch.Elapsed;
        var ready = await manager.GetOkAsync<StatementBatchSummary>($"{BatchesPath}/{batch.Id}");
        using var zip = await manager.GetAsync($"{BatchesPath}/{batch.Id}/pictures");
        await done.CancelAsync();
        await watching;

        TestContext.Current.SendDiagnosticMessage(
            $"{batch.Total} statements in {elapsed.TotalSeconds:0.0} s, pictures {ready.PicturesSize / 1024} KB, PDF {ready.PdfSize / 1024} KB, "
            + $"memory {before / 1048576} MB before and {most / 1048576} MB at most");
        Assert.Equal((StatementBatchState.Ready, HttpStatusCode.OK), (ready.State, zip.StatusCode));
        Assert.InRange(elapsed.TotalSeconds, 0, 120);

        // The process of the tests holds more than the application; what the batch adds has to leave room in 512 MB.
        Assert.InRange((most - before) / 1048576, 0, 200);
    }
}
