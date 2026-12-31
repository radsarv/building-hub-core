using BuildingHub.Domain.Common;
using BuildingHub.Domain.Files;

namespace BuildingHub.Domain.Statements;

public enum StatementBatchState
{
    /// <summary>Waiting for the job, or being made by it.</summary>
    Running,

    /// <summary>Everything is made and can be downloaded.</summary>
    Ready,

    /// <summary>The manager stopped it.</summary>
    Stopped,

    /// <summary>Something went wrong; the manager may continue it.</summary>
    Failed,
}

/// <summary>
/// The statements of many tenures made at once (<c>Files.StatementBatch</c>, R-0014 FR-7): a picture for each and one PDF with
/// all of them. A job makes them one by one, so a batch stopped halfway goes on where it was (R-0022 FR-5). The files are deleted
/// after <see cref="KeptFor"/>; the batch stays, as a record of what was made.
/// </summary>
public sealed class StatementBatch : TrackedEntity, ITenantOwned
{
    /// <summary>The most batches of a building whose files are kept; a new one lets go of the oldest.</summary>
    public const int MaxKept = 5;

    /// <summary>How long the files can be downloaded.</summary>
    public static readonly TimeSpan KeptFor = TimeSpan.FromDays(7);

    /// <summary>How long the files of a batch that was let go stay, so that nobody deletes them while the job still writes or
    /// somebody still downloads.</summary>
    public static readonly TimeSpan LetGoAfter = TimeSpan.FromMinutes(5);

    private StatementBatch()
    {
        PdfKey = "";
    }

    /// <inheritdoc/>
    public long TenantId { get; private set; }

    /// <summary>The block it was made for, as it was called then; null for the whole building.</summary>
    public string? BlockName { get; private set; }

    /// <summary>True when only those who owe something are in it.</summary>
    public bool OnlyOwing { get; private set; }

    /// <summary>The day its statements are about.</summary>
    public DateOnly AsOf { get; private set; }

    public StatementBatchState State { get; private set; }

    /// <summary>How many statements it has.</summary>
    public int Total { get; private set; }

    public long RequestedByUserId { get; private set; }

    public DateTimeOffset RequestedAt { get; private set; }

    /// <summary>When it became ready, was stopped or failed.</summary>
    public DateTimeOffset? EndedAt { get; private set; }

    /// <summary>Until when its files are kept; null while it runs.</summary>
    public DateTimeOffset? KeptUntil { get; private set; }

    public DateTimeOffset? FilesDeletedAt { get; private set; }

    /// <summary>Where the PDF is or will be in the file storage.</summary>
    public string PdfKey { get; private set; }

    /// <summary>Set with <see cref="PicturesSize"/> once it is ready.</summary>
    public long? PdfSize { get; private set; }

    /// <summary>The size of all pictures together.</summary>
    public long? PicturesSize { get; private set; }

    public static StatementBatch Start(string? blockName, bool onlyOwing, DateOnly today, int total, long userId, DateTimeOffset now) => new()
    {
        BlockName = blockName,
        OnlyOwing = onlyOwing,
        AsOf = today,
        Total = total,
        RequestedByUserId = userId,
        RequestedAt = now,
        PdfKey = StoredFile.NewStorageKey(),
    };

    /// <summary>True while its files can be downloaded.</summary>
    public bool HasFiles(DateTimeOffset now) => State == StatementBatchState.Ready && FilesDeletedAt is null && KeptUntil > now;

    /// <summary>Its statements are made again, because they are about today and the day has changed.</summary>
    public void StartAgain(DateOnly today) => AsOf = today;

    public void Finish(long picturesSize, long pdfSize, DateTimeOffset now)
    {
        Require(StatementBatchState.Running);
        (PicturesSize, PdfSize) = (picturesSize, pdfSize);
        End(StatementBatchState.Ready, now, now + KeptFor);
    }

    public void Fail(DateTimeOffset now)
    {
        Require(StatementBatchState.Running);
        End(StatementBatchState.Failed, now, now + KeptFor);
    }

    /// <summary>Gives up what is running or has failed.</summary>
    public Result<StatementBatch> Stop(DateTimeOffset now)
    {
        if (State is not (StatementBatchState.Running or StatementBatchState.Failed) || FilesDeletedAt is not null)
        {
            return new DomainError(StatementErrors.BatchEnded);
        }

        End(StatementBatchState.Stopped, now, now + LetGoAfter);
        return this;
    }

    /// <summary>Goes on with one that failed, from where it was.</summary>
    public Result<StatementBatch> Continue(DateTimeOffset now)
    {
        if (State != StatementBatchState.Failed || FilesDeletedAt is not null || KeptUntil <= now)
        {
            return new DomainError(StatementErrors.BatchEnded);
        }

        (State, EndedAt, KeptUntil) = (StatementBatchState.Running, null, null);
        return this;
    }

    /// <summary>Lets go of the files before their time.</summary>
    public void LetGo(DateTimeOffset now)
    {
        if (KeptUntil > now + LetGoAfter)
        {
            KeptUntil = now + LetGoAfter;
        }
    }

    public void FilesDeleted(DateTimeOffset now) => FilesDeletedAt = now;

    private void End(StatementBatchState state, DateTimeOffset now, DateTimeOffset keptUntil) => (State, EndedAt, KeptUntil) = (state, now, keptUntil);

    private void Require(StatementBatchState state)
    {
        if (State != state)
        {
            throw new InvalidOperationException($"The batch is {State}, not {state}.");
        }
    }
}

/// <summary>One statement of a batch (<c>Files.StatementBatchItem</c>). It is deleted with its picture.</summary>
public sealed class StatementBatchItem : TrackedEntity, ITenantOwned
{
    public const int FileNameMaxLength = 100;

    private StatementBatchItem()
    {
        FileName = "";
        PictureKey = "";
    }

    /// <inheritdoc/>
    public long TenantId { get; private set; }

    public long BatchId { get; private set; }

    /// <summary>Its place in the PDF, from 1.</summary>
    public int Position { get; private set; }

    public long TenureId { get; private set; }

    /// <summary>The name of the picture in the download: the apartment and the role, never a person.</summary>
    public string FileName { get; private set; }

    /// <summary>Where the picture is or will be in the file storage. It is chosen before the picture is drawn, so that one stored
    /// just before a crash is found again, and replaced.</summary>
    public string PictureKey { get; private set; }

    /// <summary>The size of the picture; null until it is made.</summary>
    public long? PictureSize { get; private set; }

    /// <summary>The statement as it will be drawn in the PDF, so that the PDF tells the same as the pictures; null until the
    /// picture is made, and again once the PDF is.</summary>
    public string? Document { get; private set; }

    public static StatementBatchItem Create(long batchId, int position, long tenureId, string fileName) => new()
    {
        BatchId = batchId,
        Position = position,
        TenureId = tenureId,
        FileName = fileName,
        PictureKey = StoredFile.NewStorageKey(),
    };

    public void Made(long pictureSize, string document) => (PictureSize, Document) = (pictureSize, document);
}

public static class StatementErrors
{
    /// <summary>The building has a batch that is being made.</summary>
    public const string BatchRunning = "reports.batch_running";

    /// <summary>The batch has ended, so it can be neither stopped nor continued.</summary>
    public const string BatchEnded = "reports.batch_ended";

    /// <summary>Nobody in the building or block gets a statement.</summary>
    public const string BatchEmpty = "reports.batch_empty";

    /// <summary>The batch has no files: it is not ready, or they were deleted.</summary>
    public const string BatchWithoutFiles = "reports.batch_without_files";
}
