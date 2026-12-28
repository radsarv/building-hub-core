using System.Text.Json.Serialization;
using BuildingHub.Contracts.Files;
using BuildingHub.Contracts.Ledger;
using BuildingHub.Contracts.Treasury;

namespace BuildingHub.Contracts.Payments;

/// <summary>What was done with credit.</summary>
[JsonConverter(typeof(JsonStringEnumConverter<CreditUseKind>))]
public enum CreditUseKind
{
    /// <summary>It paid debts of its own tenure (R-0011 FR-3).</summary>
    Application,

    /// <summary>It was paid back (FR-4).</summary>
    Refund,

    /// <summary>It moved to another tenure of the same people (FR-5).</summary>
    Transfer,
}

/// <summary>Why the credit of a tenure changed.</summary>
[JsonConverter(typeof(JsonStringEnumConverter<CreditChangeKind>))]
public enum CreditChangeKind
{
    /// <summary>Paid in advance before the books started (R-0032).</summary>
    Opening,

    /// <summary>Left over from a payment.</summary>
    Payment,
    Application,
    Refund,
    TransferOut,
    TransferIn,
}

/// <summary>Uses credit for the open debts of its tenure: <c>Amount</c> of it, or without one as much as can be used.</summary>
public sealed record ApplyCreditRequest(long TenureId, long? Amount = null);

/// <summary>Records that credit was paid back. <c>Fund</c> is needed only when the tenure has credit in several.</summary>
public sealed record RefundCreditRequest(
    long TenureId, DateOnly Date, long Amount, MoneyAccountKind PaidFrom, FundCode? Fund = null, string? Note = null, long? FileId = null);

/// <summary>Moves credit to another tenure of exactly the same people, with a reason. <c>Fund</c> is needed only when the
/// tenure has credit in several.</summary>
public sealed record TransferCreditRequest(long FromTenureId, long ToTenureId, long Amount, string? Reason, FundCode? Fund = null);

/// <summary>What credit can pay: <c>Amount</c> of it goes to the debts <c>For</c>, and <c>StillOwed</c> is left of all debts
/// of the tenure.</summary>
public sealed record UsableCredit(PayerReference Payer, long Credit, long Amount, long StillOwed, IReadOnlyList<PaidDebt> For);

/// <summary>
/// Credit that was used, paid back or transferred. <c>From</c> is what each fund held of it. An application has what it
/// <c>Paid</c>, a refund <c>PaidFrom</c> and perhaps a <c>File</c>, and a transfer the payer who has it now and the fund it
/// is in. <c>Note</c> is the reason of a transfer.
/// </summary>
public sealed record CreditUse(
    CreditUseKind Kind,
    long Id,
    PayerReference Payer,
    DateOnly Date,
    long Amount,
    IReadOnlyList<FundAmount> From,
    IReadOnlyList<PaidLine> Paid,
    MoneyAccountKind? PaidFrom,
    FileItem? File,
    PayerReference? To,
    FundCode? ToFund,
    string Note,
    long JournalEntryId,
    string? RecordedBy,
    RecordReversal? Reversal,
    string? ReversedBy);

/// <summary>A change of a tenure's credit. <c>Amount</c> is below zero for credit that went away, and <c>Balance</c> is the
/// credit after it. <c>RecordId</c> is the payment, application, refund or transfer; an opening credit has none, nor an entry
/// of its own. <c>PaymentAmount</c> is the whole payment the credit is left from, <c>For</c> the debts it paid, and
/// <c>Other</c> whom it came from or went to. A reversed one does not count.</summary>
public sealed record CreditChange(
    CreditChangeKind Kind,
    long? RecordId,
    DateOnly Date,
    long Amount,
    long Balance,
    long? PaymentAmount,
    IReadOnlyList<DebtReference> For,
    PayerReference? Other,
    MoneyAccountKind? PaidFrom,
    long? JournalEntryId,
    bool IsReversed);

/// <summary>How the credit of a tenure came about, the latest change first.</summary>
public sealed record CreditHistory(PayerReference Payer, long Credit, IReadOnlyList<CreditChange> Changes);
