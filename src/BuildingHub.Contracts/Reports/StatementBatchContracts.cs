using System.Text.Json.Serialization;

namespace BuildingHub.Contracts.Reports;

[JsonConverter(typeof(JsonStringEnumConverter<StatementBatchState>))]
public enum StatementBatchState
{
    Running,

    /// <summary>Everything is made and can be downloaded until <c>KeptUntil</c>.</summary>
    Ready,
    Stopped,

    /// <summary>Something went wrong. It may be continued until <c>KeptUntil</c>, from where it was.</summary>
    Failed,
}

/// <summary>Who would get a statement (R-0014 FR-7), of one block or of all. <c>All</c> are the current owners and residents and the
/// <c>Former</c> ones who still owe or have credit; <c>Owing</c> of them owe something, due or not. <c>LeftOut</c> are former ones
/// with nothing but deactivated debts.</summary>
public sealed record StatementBatchPayers(int All, int Owing, int Current, int Former, int LeftOut);

/// <summary>Asks for a statement of every payer, or only of who owes, of one block or of all.</summary>
public sealed record StartStatementBatchRequest(long? BlockId = null, bool OnlyOwing = false);

/// <summary>
/// The statements of many tenures made at once: a picture for each, downloaded as one zip, and one PDF with all of them.
/// <c>Made</c> of <c>Total</c> pictures are drawn. The sizes in bytes are set once it is ready. <c>HasFiles</c> is true while they
/// can be downloaded. <c>Block</c> is the name of the block it was made for; null for the whole building.
/// </summary>
public sealed record StatementBatchSummary(
    long Id,
    StatementBatchState State,
    DateTimeOffset RequestedAt,
    DateOnly AsOf,
    string? Block,
    bool OnlyOwing,
    int Total,
    int Made,
    DateTimeOffset? KeptUntil,
    bool HasFiles,
    long? PicturesSize,
    long? PdfSize);
