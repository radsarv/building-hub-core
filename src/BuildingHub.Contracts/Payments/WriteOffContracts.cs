using BuildingHub.Contracts.Treasury;

namespace BuildingHub.Contracts.Payments;

/// <summary>Writes off <c>Amount</c> of the open debts of a tenure that has ended (R-0011 FR-7), the oldest first, or only of
/// the debts <c>For</c> names. The shortfall coverage reserve pays for it.</summary>
public sealed record WriteOffRequest(long TenureId, DateOnly Date, long Amount, string? Reason, IReadOnlyList<ClaimedDebt>? For = null);

/// <summary>A write-off with what it took of which cost line.</summary>
public sealed record WriteOffDetails(
    long Id,
    PayerReference Payer,
    DateOnly Date,
    long Amount,
    IReadOnlyList<PaidLine> Lines,
    string Reason,
    long JournalEntryId,
    string? RecordedBy,
    RecordReversal? Reversal,
    string? ReversedBy);

/// <summary>Deactivates a debt or makes it effective again (R-0011 FR-10), with a reason: a charge or an opening debt, exactly
/// one of the two ids, and <c>MoveId</c> as the debt has it.</summary>
public sealed record ChangeDebtStatusRequest(string? Reason, long? ChargeId = null, long? OpeningDebtId = null, long? MoveId = null);
