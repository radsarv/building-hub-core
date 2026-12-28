using System.Text.Json.Serialization;
using BuildingHub.Contracts.Files;
using BuildingHub.Contracts.Treasury;

namespace BuildingHub.Contracts.Payments;

[JsonConverter(typeof(JsonStringEnumConverter<ClaimStatus>))]
public enum ClaimStatus
{
    /// <summary>Waits for the manager.</summary>
    Submitted,
    Withdrawn,
    Approved,
    Rejected,
}

[JsonConverter(typeof(JsonStringEnumConverter<ClaimEventKind>))]
public enum ClaimEventKind
{
    Sent,
    Approved,
    Rejected,
    Withdrawn,

    /// <summary>The payment it became was reversed (R-0010 FR-8).</summary>
    Reversed,
}

/// <summary>Who did something with a claim, seen by the reader.</summary>
[JsonConverter(typeof(JsonStringEnumConverter<ClaimActor>))]
public enum ClaimActor
{
    You,
    Payer,
    Manager,
}

/// <summary>A debt a claim is meant for: exactly one of <c>ChargeId</c> and <c>OpeningDebtId</c> is set, and <c>MoveId</c> as the
/// debt has it (<see cref="DebtReference"/>).</summary>
public sealed record ClaimedDebt(long? ChargeId = null, long? OpeningDebtId = null, long? MoveId = null);

/// <summary>What a payer says they paid (R-0010 FR-1), or the manager for them (FR-2). <c>For</c> names the debts it is meant
/// for; without it, and for what is left, the oldest are paid first. A receipt file or the bank's message in
/// <c>ReceiptText</c> is expected but not required.</summary>
public sealed record SendClaimRequest(
    long TenureId,
    DateOnly PaidOn,
    long Amount,
    PaymentMethod Method,
    IReadOnlyList<ClaimedDebt>? For = null,
    string? Reference = null,
    string? ReceiptText = null,
    long? ReceiptFileId = null);

/// <summary>Approves a claim (R-0010 FR-3, FR-4). <c>Amount</c> is what was really received, by default what the payer wrote;
/// another one needs a <c>Reason</c>, which the payer sees. The rest is as in <see cref="RecordPaymentRequest"/>.</summary>
public sealed record ApproveClaimRequest(
    long? Amount = null,
    string? Reason = null,
    MoneyAccountKind? ReceivedIn = null,
    IReadOnlyList<PaymentSplit>? Split = null,
    string? Note = null,
    DateOnly? EntryDate = null);

/// <summary>Rejects a claim. The payer sees the reason.</summary>
public sealed record RejectClaimRequest(string? Reason);

/// <summary>A claim in the list. <c>ApprovedAmount</c> and <c>PaymentId</c> are set once it is approved. <c>IsOwn</c> marks a
/// claim of the manager's own tenure.</summary>
public sealed record ClaimItem(
    long Id,
    PayerReference Payer,
    ClaimStatus Status,
    long Amount,
    long? ApprovedAmount,
    DateOnly PaidOn,
    PaymentMethod Method,
    DateTimeOffset SentAt,
    bool HasReceipt,
    bool IsRecordedByManager,
    bool IsOwn,
    long? PaymentId,
    bool IsReversed);

/// <summary>A page of claims. <c>TotalAmount</c> is what the payers wrote, of all that match.</summary>
public sealed record ClaimList(IReadOnlyList<ClaimItem> Items, int Page, int PageSize, int Total, long TotalAmount);

/// <summary>What happened to a claim. <c>Name</c> is for the manager, the auditor and the administrator only. <c>Amount</c> is
/// what was sent or approved.</summary>
public sealed record ClaimEvent(ClaimEventKind Kind, DateTimeOffset At, ClaimActor By, string? Name, long? Amount, string? Reason);

/// <summary>Another claim of the tenure, or a payment recorded without one, that may be the same money: it has the same
/// reference, or the same amount and day. Exactly one of the ids is set.</summary>
public sealed record SimilarPayment(long? ClaimId, long? PaymentId, DateOnly PaidOn, long Amount, string? Reference);

/// <summary>A claim as the manager reviews it.</summary>
public sealed record ClaimDetails(
    ClaimItem Claim,
    string? Reference,
    FileItem? Receipt,
    string? ReceiptText,
    IReadOnlyList<DebtReference> For,
    IReadOnlyList<SimilarPayment> Similar,
    bool CanWithdraw,
    IReadOnlyList<ClaimEvent> History);

/// <summary>What a payment paid of one debt.</summary>
public sealed record PaidDebt(DebtReference Debt, long Amount);

/// <summary>A payment of the user's own tenure. <c>ReversedOn</c> and <c>ReversalReason</c> are set when it was taken
/// back.</summary>
public sealed record OwnPayment(
    long Id,
    long TenureId,
    long? ClaimId,
    DateOnly PaidOn,
    PaymentMethod Method,
    string? Reference,
    long Amount,
    long Credit,
    IReadOnlyList<PaidDebt> Paid,
    DateOnly? ReversedOn,
    string? ReversalReason);

/// <summary>A claim of the user's own tenure, sent by them, by another payer of it or by the manager.</summary>
public sealed record OwnClaim(
    long Id,
    long TenureId,
    ClaimStatus Status,
    long Amount,
    DateOnly PaidOn,
    PaymentMethod Method,
    string? Reference,
    FileItem? Receipt,
    string? ReceiptText,
    IReadOnlyList<DebtReference> For,
    OwnPayment? Payment,
    bool CanWithdraw,
    IReadOnlyList<ClaimEvent> History);

/// <summary>The building's bank account to pay into (R-0029 FR-20). A number that is not recorded is null.</summary>
public sealed record AccountToPayInto(string BankNameFa, string BankNameEn, IReadOnlyList<string> HolderNames, string? AccountNumber, string? Iban, string? CardNumber);

/// <summary>What the form of a claim shows. <c>Account</c> is null while the building has none.
/// <c>WarnWithoutReceipt</c> is the building's setting for missing attachments.</summary>
public sealed record ClaimForm(AccountToPayInto? Account, bool WarnWithoutReceipt);
