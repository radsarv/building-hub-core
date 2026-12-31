using System.Text.Encodings.Web;
using System.Text.Json;
using BuildingHub.Application.Common;
using BuildingHub.Application.Files;
using BuildingHub.Application.Jobs;
using BuildingHub.Application.Tenancy;
using BuildingHub.Application.Treasury;
using BuildingHub.Domain.Buildings;
using BuildingHub.Domain.Common;
using BuildingHub.Domain.Statements;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;

namespace BuildingHub.Application.Statements;

/// <summary>
/// Makes the statements of the batches that managers asked for (R-0014 FR-7), the oldest batch first. Each picture is stored and
/// recorded on its own, and then the PDF is drawn from what the pictures told, so a chunk goes on where the last one stopped, also
/// after a crash (R-0022 FR-5). A batch with a problem fails alone, and its manager may continue it. Started when a batch is asked
/// for; the hourly run finds what a stopped application left.
/// </summary>
public sealed partial class StatementBatchesJob(
    IAppDb db, TenantScope scope, TenureStatements statements, TreasuryPosting treasury, IStatementRenderer renderer, IFileStore store, ILogger<StatementBatchesJob> logger) : IJob
{
    public const string JobName = "StatementBatches";

    /// <summary>The PDF cannot be drawn in parts, so after pictures it begins only with this much time left.</summary>
    public static readonly TimeSpan TimeForPdf = TimeSpan.FromSeconds(12);

    /// <summary>Persian text stays readable, and short; the JSON never becomes part of a page.</summary>
    private static readonly JsonSerializerOptions Json = new() { Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping };

    private int _made;

    public string Name => JobName;

    public TimeSpan DefaultPeriod => TimeSpan.FromHours(1);

    public async Task<JobChunkResult> RunChunkAsync(JobContext context)
    {
        ArgumentNullException.ThrowIfNull(context);

        // Every building's batches: the job itself works in none.
        var waiting = await db.StatementBatches.IgnoreQueryFilters().AsNoTracking()
            .Where(b => b.State == StatementBatchState.Running)
            .Join(db.Tenants, b => b.TenantId, t => t.Id, (b, t) => new { b.Id, b.TenantId, t.Route })
            .OrderBy(b => b.Id)
            .ToListAsync(context.CancellationToken);
        var failed = 0;
        foreach (var batch in waiting)
        {
            using var visit = scope.Visit(batch.TenantId, batch.Route);
            try
            {
                if (!await MakeAsync(batch.Id, context))
                {
                    return new JobChunkResult(_made, failed, Checkpoint: "more");
                }
            }
            catch (Exception e) when (!context.CancellationToken.IsCancellationRequested)
            {
                LogFailed(logger, e, batch.Id, batch.TenantId);
                failed++;
                await ChangeAsync(batch.Id, running => running.Fail(context.Clock.GetUtcNow()), context.CancellationToken);
            }
        }

        return new JobChunkResult(_made, failed);
    }

    /// <summary>Works on a batch; false when the time was up before it ended.</summary>
    private async Task<bool> MakeAsync(long id, JobContext context)
    {
        var token = context.CancellationToken;
        var building = await db.Buildings.AsNoTracking().SingleAsync(token);

        // In Persian, for whoever gets the picture; the unit and the digits are those of the building.
        var style = new StatementStyle(true, building.DefaultCurrencyUnit == CurrencyUnit.Irt, building.DefaultDigits == DigitStyle.Persian, Gregorian: false);
        await StartAgainOnAnotherDayAsync(id, token);

        while (await db.StatementBatches.AnyAsync(b => b.Id == id && b.State == StatementBatchState.Running, token))
        {
            var item = await db.StatementBatchItems.Where(i => i.BatchId == id && i.PictureSize == null).OrderBy(i => i.Position).FirstOrDefaultAsync(token);
            if (_made > 0 && (context.TimeIsUp || (item is null && context.Deadline - context.Clock.GetUtcNow() < TimeForPdf)))
            {
                return false;
            }

            if (item is null)
            {
                await FinishAsync(id, style, context);
                return true;
            }

            var statement = await statements.ReadAsync(item.TenureId, token);
            if (!statement.IsSuccess)
            {
                throw new InvalidOperationException($"Tenure {item.TenureId} has no statement: {statement.Errors[0].Code}.");
            }

            var writer = new StatementWriter(statement.Value, building.Name, style);
            var picture = renderer.RenderPng(writer.Picture());
            await store.SaveAsync(item.PictureKey, picture, "image/png", token);
            item.Made(picture.Length, JsonSerializer.Serialize(writer.Document(), Json));
            await db.SaveAsync(token);
            _made++;
        }

        return true;
    }

    /// <summary>A statement is about today, so a batch that goes on another day begins again: all of its statements tell the same
    /// day.</summary>
    private async Task StartAgainOnAnotherDayAsync(long id, CancellationToken cancellationToken)
    {
        var today = await treasury.TodayAsync(cancellationToken);
        if (await db.StatementBatches.AnyAsync(b => b.Id == id && b.AsOf != today, cancellationToken))
        {
            await ChangeAsync(
                id,
                batch => batch.StartAgain(today),
                cancellationToken,
                items => items.ExecuteUpdateAsync(s => s.SetProperty(i => i.PictureSize, (long?)null).SetProperty(i => i.Document, (string?)null), cancellationToken));
        }
    }

    private async Task FinishAsync(long id, StatementStyle style, JobContext context)
    {
        var token = context.CancellationToken;
        var items = await db.StatementBatchItems.AsNoTracking().Where(i => i.BatchId == id).OrderBy(i => i.Position)
            .Select(i => new { i.PictureSize, i.Document }).ToListAsync(token);
        var pdf = renderer.RenderPdf(
            new StatementText(style)["BatchTitle"], items.Select(i => JsonSerializer.Deserialize<StatementDocument>(i.Document!, Json)!));
        var key = await db.StatementBatches.Where(b => b.Id == id).Select(b => b.PdfKey).SingleAsync(token);
        await store.SaveAsync(key, pdf, "application/pdf", token);
        await ChangeAsync(
            id,
            batch => batch.Finish(items.Sum(i => i.PictureSize!.Value), pdf.Length, context.Clock.GetUtcNow()),
            token,
            made => made.ExecuteUpdateAsync(s => s.SetProperty(i => i.Document, (string?)null), token));
    }

    /// <summary>Changes a batch, and its items with it, unless the manager stopped it meanwhile.</summary>
    private Task<Result<bool>> ChangeAsync(
        long id, Action<StatementBatch> change, CancellationToken cancellationToken, Func<IQueryable<StatementBatchItem>, Task>? changeItems = null) => db.InTransactionAsync(
            async token =>
            {
                if (await db.StatementBatches.SingleOrDefaultAsync(b => b.Id == id && b.State == StatementBatchState.Running, token) is { } batch)
                {
                    change(batch);
                    await db.SaveAsync(token);
                    if (changeItems is not null)
                    {
                        await changeItems(db.StatementBatchItems.Where(i => i.BatchId == id));
                    }
                }

                return Result.Success(true);
            },
            cancellationToken);

    [LoggerMessage(Level = LogLevel.Error, Message = "Statement batch {Batch} of building {Building} failed.")]
    private static partial void LogFailed(ILogger logger, Exception exception, long batch, long building);
}

/// <summary>Deletes the files of statement batches whose time is over (<see cref="StatementBatch.KeptUntil"/>), with the rows that
/// name them. A row goes after its file, so a failure leaves both for the next run. Hourly.</summary>
public sealed class StatementBatchesCleanupJob(IAppDb db, TenantScope scope, IFileStore store, TimeProvider clock) : IJob
{
    public string Name => "StatementBatchesCleanup";

    public TimeSpan DefaultPeriod => TimeSpan.FromHours(1);

    public async Task<JobChunkResult> RunChunkAsync(JobContext context)
    {
        ArgumentNullException.ThrowIfNull(context);
        var token = context.CancellationToken;
        var now = clock.GetUtcNow();

        // Every building's batches: the clean-up itself works in none.
        var over = await db.StatementBatches.IgnoreQueryFilters().AsNoTracking()
            .Where(b => b.FilesDeletedAt == null && b.KeptUntil < now).OrderBy(b => b.KeptUntil)
            .Select(b => new { b.Id, b.TenantId, b.PdfKey }).ToListAsync(token);
        var deleted = 0;
        foreach (var batch in over)
        {
            using var visit = scope.Visit(batch.TenantId);
            foreach (var item in await db.StatementBatchItems.AsNoTracking().Where(i => i.BatchId == batch.Id).Select(i => new { i.Id, i.PictureKey }).ToListAsync(token))
            {
                if (context.TimeIsUp && deleted > 0)
                {
                    // Batches are picked by time, so the next chunk needs no position; the checkpoint only says "more".
                    return new JobChunkResult(deleted, Checkpoint: "more");
                }

                await store.DeleteAsync(item.PictureKey, token);
                await db.StatementBatchItems.Where(i => i.Id == item.Id).ExecuteDeleteAsync(token);
                deleted++;
            }

            await store.DeleteAsync(batch.PdfKey, token);
            await db.InTransactionAsync(
                async inner =>
                {
                    (await db.StatementBatches.SingleAsync(b => b.Id == batch.Id, inner)).FilesDeleted(now);
                    await db.SaveAsync(inner);
                    return Result.Success(true);
                },
                token);
        }

        return new JobChunkResult(deleted);
    }
}
