using System.Globalization;
using System.IO.Compression;
using System.Text;
using BuildingHub.Application.Audit;
using BuildingHub.Application.Buildings;
using BuildingHub.Application.Common;
using BuildingHub.Application.Files;
using BuildingHub.Application.Jobs;
using BuildingHub.Application.Payments;
using BuildingHub.Application.Treasury;
using BuildingHub.Contracts.Common;
using BuildingHub.Contracts.Errors;
using BuildingHub.Contracts.Payments;
using BuildingHub.Contracts.Reports;
using BuildingHub.Domain.Common;
using BuildingHub.Domain.People;
using BuildingHub.Domain.Statements;
using Microsoft.EntityFrameworkCore;
using StatementBatchState = BuildingHub.Domain.Statements.StatementBatchState;
using TenureKind = BuildingHub.Contracts.People.TenureKind;

namespace BuildingHub.Application.Statements;

/// <summary>The PDF of a batch on its way to the manager, who disposes the content.</summary>
public sealed record StatementBatchPdf(Stream Content, string Name);

/// <summary>The pictures of a batch, written as a zip straight to who downloads them.</summary>
public sealed record StatementBatchPictures(string Name, Func<Stream, CancellationToken, Task> WriteAsync);

/// <summary>Statements of all tenures at once, for the active manager alone (R-0014 FR-7). They are made by
/// <see cref="StatementBatchesJob"/>.</summary>
public sealed class StatementBatches(
    IAppDb db, TenureDebts debts, TreasuryPosting treasury, IFileStore store, IJobStarter jobs, IRequestContext request, AuditLog audit, TimeProvider clock)
{
    private const string RunningIndex = "IX_StatementBatch_Running";

    /// <summary>How many statements a batch would have.</summary>
    public async Task<Result<StatementBatchPayers>> PayersAsync(long? blockId, CancellationToken cancellationToken)
    {
        if (!await BlockExistsAsync(blockId, cancellationToken))
        {
            return new DomainError(PeopleErrors.UnknownReference, "blockId");
        }

        var (payers, leftOut) = await FindAsync(blockId, cancellationToken);
        var today = await treasury.TodayAsync(cancellationToken);
        var former = payers.Count(b => b.Payer.To < today);
        return new StatementBatchPayers(payers.Count, payers.Count(b => b.Owed > 0), payers.Count - former, former, leftOut);
    }

    /// <summary>Asks for a batch. A building has one at a time.</summary>
    public async Task<Result<StatementBatchSummary>> StartAsync(StartStatementBatchRequest input, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(input);
        if (!await BlockExistsAsync(input.BlockId, cancellationToken))
        {
            return new DomainError(PeopleErrors.UnknownReference, "blockId");
        }

        return await SaveAsync(
            async token =>
            {
                var payers = (await FindAsync(input.BlockId, token)).Payers.Where(b => !input.OnlyOwing || b.Owed > 0).ToList();
                if (payers.Count == 0)
                {
                    return new DomainError(StatementErrors.BatchEmpty);
                }

                var now = clock.GetUtcNow();
                var older = await db.StatementBatches.Where(b => b.State != StatementBatchState.Running && b.FilesDeletedAt == null)
                    .OrderByDescending(b => b.Id).Skip(StatementBatch.MaxKept - 1).ToListAsync(token);
                older.ForEach(b => b.LetGo(now));

                var today = await treasury.TodayAsync(token);
                var block = (await ShownBlocks.ByIdAsync(db, token)).Find(input.BlockId)?.Name;
                var batch = StatementBatch.Start(block, input.OnlyOwing, today, payers.Count, request.UserId!.Value, now);
                db.StatementBatches.Add(batch);
                await db.SaveAsync(token);
                db.StatementBatchItems.AddRange(payers.Zip(FileNames(payers.Select(b => b.Payer), today))
                    .Select((p, i) => StatementBatchItem.Create(batch.Id, i + 1, p.First.Payer.TenureId, p.Second)));
                audit.Record("reports.statements_started", nameof(StatementBatch), batch.Id, new { batch.Total, input.BlockId, input.OnlyOwing });
                return batch;
            },
            startsJob: true,
            cancellationToken);
    }

    /// <summary>The batches of the building, the newest first, also those whose files are deleted.</summary>
    public async Task<Result<PagedList<StatementBatchSummary>>> ListAsync(int? page, int? pageSize, CancellationToken cancellationToken)
    {
        const string RequestedAt = "requestedAt";
        var parsed = ListQuery.Parse(RequestedAt, "desc", page, pageSize, RequestedAt);
        if (!parsed.IsSuccess)
        {
            return Result.Failure<PagedList<StatementBatchSummary>>(parsed.Errors);
        }

        var query = parsed.Value;
        var total = await db.StatementBatches.CountAsync(cancellationToken);
        var batches = await db.StatementBatches.AsNoTracking().OrderByDescending(b => b.Id).Skip(query.Skip).Take(query.PageSize).ToListAsync(cancellationToken);
        return new PagedList<StatementBatchSummary>(await DescribeAsync(batches, cancellationToken), query.Page, query.PageSize, total);
    }

    public async Task<Result<StatementBatchSummary>> GetAsync(long id, CancellationToken cancellationToken) =>
        await FindAsync(id, cancellationToken) is { } batch ? (await DescribeAsync([batch], cancellationToken))[0] : new DomainError(ErrorCodes.NotFound);

    /// <summary>Gives up a batch that is being made or has failed. The job stops before the next statement.</summary>
    public Task<Result<StatementBatchSummary>> StopAsync(long id, CancellationToken cancellationToken) =>
        ChangeAsync(id, "reports.statements_stopped", batch => batch.Stop(clock.GetUtcNow()), startsJob: false, cancellationToken);

    /// <summary>Goes on with a batch that failed. What is made already stays, unless it is from another day.</summary>
    public Task<Result<StatementBatchSummary>> ContinueAsync(long id, CancellationToken cancellationToken) =>
        ChangeAsync(id, "reports.statements_continued", batch => batch.Continue(clock.GetUtcNow()), startsJob: true, cancellationToken);

    public async Task<Result<StatementBatchPdf>> PdfAsync(long id, CancellationToken cancellationToken)
    {
        var batch = await FindWithFilesAsync(id, cancellationToken);
        return batch.IsSuccess
            ? new StatementBatchPdf(await store.OpenAsync(batch.Value.PdfKey, cancellationToken), NameOf(batch.Value, "pdf"))
            : Result.Failure<StatementBatchPdf>(batch.Errors);
    }

    /// <summary>The pictures as a zip, which is put together while it is sent: one picture is in memory at a time, and nothing is
    /// stored twice.</summary>
    public async Task<Result<StatementBatchPictures>> PicturesAsync(long id, CancellationToken cancellationToken)
    {
        var batch = await FindWithFilesAsync(id, cancellationToken);
        if (!batch.IsSuccess)
        {
            return Result.Failure<StatementBatchPictures>(batch.Errors);
        }

        var pictures = await db.StatementBatchItems.AsNoTracking().Where(i => i.BatchId == id).OrderBy(i => i.Position)
            .Select(i => new { i.FileName, i.PictureKey }).ToListAsync(cancellationToken);
        return new StatementBatchPictures(NameOf(batch.Value, "zip"), async (output, token) =>
        {
            using var buffer = new ZipBuffer();
            using (var zip = new ZipArchive(buffer, ZipArchiveMode.Create, leaveOpen: true))
            {
                foreach (var picture in pictures)
                {
                    await using (var content = await store.OpenAsync(picture.PictureKey, token))
                    using (var entry = zip.CreateEntry(picture.FileName, CompressionLevel.Fastest).Open())
                    {
                        await content.CopyToAsync(entry, token);
                    }

                    await buffer.SendAsync(output, token);
                }
            }

            await buffer.SendAsync(output, token);
        });
    }

    /// <summary>A name for the picture of each payer: the apartment and the role, never a person. No two are the same, also where
    /// upper and lower case are, and all are allowed on Windows.</summary>
    internal static IReadOnlyList<string> FileNames(IEnumerable<PayerReference> payers, DateOnly today)
    {
        const string NotAllowed = "\\/:*?\"<>|";
        var used = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        return [.. payers.Select(payer =>
        {
            var apartment = new StringBuilder();
            foreach (var c in payer.Apartment)
            {
                apartment.Append(char.IsWhiteSpace(c) || char.IsControl(c) || NotAllowed.Contains(c, StringComparison.Ordinal) ? '-' : c);
            }

            var name = $"{apartment}-{(payer.To < today ? "former-" : "")}{(payer.TenureKind == TenureKind.Ownership ? "owner" : "resident")}";
            var unique = name;
            for (var i = 2; !used.Add(unique); i++)
            {
                unique = string.Create(CultureInfo.InvariantCulture, $"{name}-{i}");
            }

            return unique + ".png";
        })];
    }

    private static string NameOf(StatementBatch batch, string extension) =>
        string.Create(CultureInfo.InvariantCulture, $"statements-{batch.AsOf:yyyyMMdd}.{extension}");

    /// <summary>Who gets a statement, by block and apartment, and how many have nothing but deactivated debts.</summary>
    private async Task<(IReadOnlyList<PayerBalance> Payers, int LeftOut)> FindAsync(long? blockId, CancellationToken cancellationToken)
    {
        var today = await treasury.TodayAsync(cancellationToken);
        var all = (await debts.CurrentAsync(cancellationToken)).Where(p => blockId is null || p.BlockId == blockId).Select(p => p.Balance).ToList();
        var payers = all.Where(b => b.Owed != 0 || b.Credit != 0 || (b.Payer.From <= today && (b.Payer.To is null || b.Payer.To >= today))).ToList();
        return (payers, all.Count - payers.Count);
    }

    private async Task<bool> BlockExistsAsync(long? blockId, CancellationToken cancellationToken) =>
        blockId is null || await db.Blocks.AnyAsync(b => b.Id == blockId, cancellationToken);

    private Task<StatementBatch?> FindAsync(long id, CancellationToken cancellationToken) =>
        db.StatementBatches.AsNoTracking().SingleOrDefaultAsync(b => b.Id == id, cancellationToken);

    private async Task<Result<StatementBatch>> FindWithFilesAsync(long id, CancellationToken cancellationToken) =>
        await FindAsync(id, cancellationToken) is not { } batch ? new DomainError(ErrorCodes.NotFound)
        : batch.HasFiles(clock.GetUtcNow()) ? batch
        : new DomainError(StatementErrors.BatchWithoutFiles);

    private Task<Result<StatementBatchSummary>> ChangeAsync(
        long id, string action, Func<StatementBatch, Result<StatementBatch>> change, bool startsJob, CancellationToken cancellationToken) => SaveAsync(
            async token =>
            {
                if (await db.StatementBatches.SingleOrDefaultAsync(b => b.Id == id, token) is not { } batch)
                {
                    return new DomainError(ErrorCodes.NotFound);
                }

                var changed = change(batch);
                if (changed.IsSuccess)
                {
                    audit.Record(action, nameof(StatementBatch), id);
                }

                return changed;
            },
            startsJob,
            cancellationToken);

    private async Task<Result<StatementBatchSummary>> SaveAsync(
        Func<CancellationToken, Task<Result<StatementBatch>>> work, bool startsJob, CancellationToken cancellationToken)
    {
        Result<StatementBatch> saved;
        try
        {
            saved = await db.InTransactionAsync(
                async token =>
                {
                    var result = await work(token);
                    if (result.IsSuccess)
                    {
                        await db.SaveAsync(token);
                    }

                    return result;
                },
                cancellationToken);
        }
        catch (DbUpdateException e) when (db.IsUniqueViolation(e, RunningIndex))
        {
            return new DomainError(StatementErrors.BatchRunning);
        }

        if (!saved.IsSuccess)
        {
            return Result.Failure<StatementBatchSummary>(saved.Errors);
        }

        if (startsJob)
        {
            await jobs.StartSoonAsync(StatementBatchesJob.JobName, cancellationToken);
        }

        return (await DescribeAsync([saved.Value], cancellationToken))[0];
    }

    private async Task<IReadOnlyList<StatementBatchSummary>> DescribeAsync(IReadOnlyList<StatementBatch> batches, CancellationToken cancellationToken)
    {
        var unfinished = batches.Where(b => b.State != StatementBatchState.Ready).Select(b => b.Id).ToList();
        var made = await db.StatementBatchItems.Where(i => unfinished.Contains(i.BatchId) && i.PictureSize != null)
            .GroupBy(i => i.BatchId).Select(g => new { g.Key, Count = g.Count() }).ToDictionaryAsync(g => g.Key, g => g.Count, cancellationToken);
        var now = clock.GetUtcNow();
        return [.. batches.Select(b => new StatementBatchSummary(
            b.Id,
            (Contracts.Reports.StatementBatchState)(int)b.State,
            b.RequestedAt,
            b.AsOf,
            b.BlockName,
            b.OnlyOwing,
            b.Total,
            b.State == StatementBatchState.Ready ? b.Total : made.GetValueOrDefault(b.Id),
            b.KeptUntil,
            b.HasFiles(now),
            b.PicturesSize,
            b.PdfSize))];
    }

    /// <summary>What the zip writes until it is sent: closing an entry writes synchronously, which a response does not allow. It
    /// cannot seek, so the zip never goes back to what was sent.</summary>
    private sealed class ZipBuffer : MemoryStream
    {
        public override bool CanSeek => false;

        public async Task SendAsync(Stream output, CancellationToken cancellationToken)
        {
            await output.WriteAsync(GetBuffer().AsMemory(0, (int)Length), cancellationToken);
            SetLength(0);
        }
    }
}
