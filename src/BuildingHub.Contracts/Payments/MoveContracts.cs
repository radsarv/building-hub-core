using System.Text.Json.Serialization;
using BuildingHub.Contracts.Building;
using BuildingHub.Contracts.Files;
using BuildingHub.Contracts.Ledger;
using BuildingHub.Contracts.People;
using BuildingHub.Contracts.Treasury;

namespace BuildingHub.Contracts.Payments;

/// <summary>Who is to owe the debts of a resident who left.</summary>
[JsonConverter(typeof(JsonStringEnumConverter<MoveReceiver>))]
public enum MoveReceiver
{
    /// <summary>At once.</summary>
    Owner,

    /// <summary>The new resident, who is asked first.</summary>
    Resident,
}

[JsonConverter(typeof(JsonStringEnumConverter<DebtMoveStatus>))]
public enum DebtMoveStatus
{
    /// <summary>The new resident has not answered; the debts are not theirs.</summary>
    Offered,
    Accepted,

    /// <summary>The debts went to the owner.</summary>
    Denied,
    Withdrawn,

    /// <summary>Moved to the owner without asking anyone.</summary>
    ToOwner,
}

/// <summary>Moves everything a residency that ended still owes (R-0011 FR-8), or offers it to the new resident (FR-9).</summary>
public sealed record MoveDebtsRequest(long TenureId, MoveReceiver To, string? Reason);

/// <summary>The answer of a resident as the manager records it, with a <c>Note</c> or a signed file.</summary>
public sealed record RecordMoveAnswerRequest(bool? Accept, string? Note = null, long? FileId = null);

public sealed record WithdrawMoveRequest(string? Reason);

/// <summary>What would move of a tenure's debts now, and to whom: the owner and the other resident of the apartment today, null
/// where there is none.</summary>
public sealed record MoveTargets(long Amount, PayerReference? Owner, PayerReference? Resident);

/// <summary>How an offer ended: who answered or withdrew it. <c>Note</c> and <c>File</c> are the manager's.</summary>
public sealed record DebtMoveEnd(DateTimeOffset At, string? By, bool IsRecordedByManager, string? Note, FileItem? File);

/// <summary>Debts moved or offered, with their cost lines. <c>Amount</c> is what moved; while an offer waits, what would move now;
/// and what was offered when nothing moved. <c>To</c> is who owes the debts by it.</summary>
public sealed record DebtMoveDetails(
    long Id,
    PayerReference From,
    PayerReference? Asked,
    PayerReference? To,
    DebtMoveStatus Status,
    long Amount,
    IReadOnlyList<PaidLine> Lines,
    string Reason,
    DateTimeOffset MadeAt,
    string? MadeBy,
    DebtMoveEnd? End,
    DateOnly? MovedOn,
    long? JournalEntryId,
    RecordReversal? Reversal,
    string? ReversedBy);

public sealed record OfferedLine(DebtKind Kind, CostCategoryReference? Category, FundCode Fund, BlockReference? Block, long Amount);

/// <summary>A debt offered to the new resident: its unpaid part and cost lines, the days of it the resident who left lived there,
/// and its due date. <c>Name</c>, <c>From</c> and <c>To</c> are null for an opening debt.</summary>
public sealed record OfferedDebt(string? Name, DateOnly? From, DateOnly? To, DateOnly DueDate, bool IsOverdue, long Amount, IReadOnlyList<OfferedLine> Lines);

/// <summary>Debts of the resident who left on <c>LeftOn</c>, offered to one's own residency <c>TenureId</c> (R-0011 FR-9). It says
/// neither who that was, nor what they paid, nor the manager's reason.</summary>
public sealed record OwnDebtOffer(long Id, long TenureId, DateOnly AskedOn, DateOnly LeftOn, long Amount, IReadOnlyList<OfferedDebt> Debts);

public sealed record AnswerDebtOfferRequest(bool? Accept);

/// <summary>An answer that was recorded. <c>Amount</c> is what one owes by it, 0 when it was not accepted.</summary>
public sealed record OwnDebtOfferAnswer(long Id, bool IsAccepted, long Amount);

/// <summary>What the other side of one's own tenure owes (R-0004 FR-10).</summary>
public sealed record OtherSide(long TenureId, IReadOnlyList<DebtStatus> Debts);

/// <summary>The debt status of an ownership or a residency, without names, payments or claims; deactivated debts are not counted.
/// <c>From</c> and <c>To</c> are the dates of a residency, null for the owner. <c>OldestDueDate</c> is null when nothing is
/// owed.</summary>
public sealed record DebtStatus(TenureKind Kind, DateOnly? From, DateOnly? To, long Owed, long Overdue, DateOnly? OldestDueDate);
