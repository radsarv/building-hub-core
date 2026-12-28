using System.Text.Json.Serialization;
using BuildingHub.Contracts.Building;
using BuildingHub.Contracts.Files;
using BuildingHub.Contracts.Ledger;
using BuildingHub.Contracts.People;
using BuildingHub.Contracts.Treasury;

namespace BuildingHub.Contracts.Payments;

[JsonConverter(typeof(JsonStringEnumConverter<PaymentMethod>))]
public enum PaymentMethod
{
    BankTransfer,

    /// <summary>From card to card.</summary>
    Card,
    Cash,
}

[JsonConverter(typeof(JsonStringEnumConverter<DebtKind>))]
public enum DebtKind
{
    /// <summary>A share of a cost.</summary>
    Charge,

    /// <summary>The collection buffer on a share.</summary>
    Buffer,

    /// <summary>Owed since before the books started (R-0032 FR-8).</summary>
    Opening,
}

/// <summary>Which payers to list.</summary>
[JsonConverter(typeof(JsonStringEnumConverter<PayersShown>))]
public enum PayersShown
{
    /// <summary>Everyone who owes something or has credit.</summary>
    All,

    /// <summary>Who owes something after its due date.</summary>
    Overdue,
    WithCredit,

    /// <summary>Owners and residents whose tenure has ended and who still owe something or have credit: the tenures to settle
    /// (R-0002 FR-7).</summary>
    Former,

    /// <summary>Who has deactivated debts (R-0011 FR-10), also when they owe nothing else.</summary>
    Deactivated,
}

/// <summary>An owner's or resident's tenure as the money side names it. <c>Payers</c> are the owners, the largest share first,
/// or the contact of a residency, as far as they are recorded. <c>To</c> is null while it runs.</summary>
public sealed record PayerReference(
    long TenureId, long ApartmentId, string Apartment, TenureKind TenureKind, IReadOnlyList<string> Payers, DateOnly From, DateOnly? To);

/// <summary>What a tenure owes and has, in rials. <c>Overdue</c> is the part of <c>Owed</c> whose due date has passed.
/// <c>Deactivated</c> is not in <c>Owed</c>; it is 0 when payers ask for their own (R-0011 FR-10).</summary>
public sealed record PayerBalance(PayerReference Payer, long Owed, long Overdue, long Credit, long Deactivated);

/// <summary>A page of balances, and the sums of all that match.</summary>
public sealed record PayerBalanceList(
    IReadOnlyList<PayerBalance> Items, int Page, int PageSize, int Total, long TotalOwed, long TotalOverdue, long TotalCredit, long TotalDeactivated);

/// <summary>A debt as its payer knows it: a charge, all its lines together, or an opening debt, which has no name. Exactly one
/// of the two ids is set. <c>MoveId</c> is set too for debts of a charge that were moved to the payer (R-0011 FR-8), because they
/// may owe a share of their own of the same charge.</summary>
public sealed record DebtReference(long? ChargeId, long? OpeningDebtId, string? Name, long? MoveId = null);

/// <summary>A cost line of a debt, in the order they are paid. <c>Category</c> is null for an opening debt.</summary>
public sealed record DebtLine(
    DebtKind Kind, CostCategoryReference? Category, FundCode Fund, BlockReference? Block, long Amount, long Paid, long WrittenOff, long Moved);

/// <summary>When, by whom and why a debt was deactivated.</summary>
public sealed record DebtDeactivation(DateTimeOffset At, string? By, string Reason);

/// <summary>Where a moved debt came from (R-0011 FR-8): when it moved, the days of the charge the resident who left lived there,
/// both null for an opening debt, and their last day. It does not say who they are, nor what they paid.</summary>
public sealed record DebtOrigin(DateOnly MovedOn, DateOnly? From, DateOnly? To, DateOnly LeftOn);

/// <summary>A debt with what was paid of it, written off and moved to another tenure; the rest is owed, unless it is deactivated.
/// <c>From</c> and <c>To</c> are the period of the charge. <c>Origin</c> is set for one that was moved here.</summary>
public sealed record DebtItem(
    DebtReference Debt, DateOnly? From, DateOnly? To, DateOnly DueDate, long Amount, long Paid, long WrittenOff, long Moved, bool IsOverdue,
    DebtDeactivation? Deactivation, DebtOrigin? Origin, IReadOnlyList<DebtLine> Lines);

/// <summary>The debts of a tenure, paid ones included, in the order a payment settles them, and its credit by
/// fund.</summary>
public sealed record PayerAccount(PayerBalance Balance, IReadOnlyList<FundAmount> CreditByFund, IReadOnlyList<DebtItem> Debts);

/// <summary>What a payment is to pay of one charge or one opening debt; <c>MoveId</c> as the debt has it.</summary>
public sealed record PaymentSplit(long Amount, long? ChargeId = null, long? OpeningDebtId = null, long? MoveId = null);

/// <summary>
/// Money received from a tenure (R-0011 FR-1). Without <c>Split</c> it pays the oldest debts first; with it exactly what it
/// says, and what is left becomes credit. <c>ReceivedIn</c> is by default the cash box for cash and the bank for anything
/// else. <c>EntryDate</c> is the day of the journal entry when the year of <c>PaidOn</c> is closed.
/// </summary>
public sealed record RecordPaymentRequest(
    long TenureId,
    DateOnly PaidOn,
    long Amount,
    PaymentMethod Method,
    MoneyAccountKind? ReceivedIn = null,
    IReadOnlyList<PaymentSplit>? Split = null,
    string? Reference = null,
    string? Note = null,
    DateOnly? EntryDate = null,
    long? ReceiptFileId = null);

/// <summary>A payment in the list. <c>For</c> are the debts it paid; <c>Credit</c> is the part that became credit.</summary>
public sealed record PaymentItem(
    long Id,
    PayerReference Payer,
    DateOnly PaidOn,
    PaymentMethod Method,
    MoneyAccountKind ReceivedIn,
    long Amount,
    long Credit,
    IReadOnlyList<DebtReference> For,
    long JournalEntryId,
    bool IsReversed);

/// <summary>A page of payments. <c>TotalAmount</c> is of all payments that match, without the reversed ones.</summary>
public sealed record PaymentList(IReadOnlyList<PaymentItem> Items, int Page, int PageSize, int Total, long TotalAmount);

/// <summary>What a payment paid of one cost line.</summary>
public sealed record PaidLine(DebtReference Debt, DebtKind Kind, CostCategoryReference? Category, FundCode Fund, BlockReference? Block, long Amount);

/// <summary>A payment with what it paid. <c>EntryDate</c> differs from the day of payment when that year was closed.
/// <c>CreditFund</c> holds the credit. One approved from a claim names it and shows its receipt.</summary>
public sealed record PaymentDetails(
    PaymentItem Payment,
    DateOnly EntryDate,
    string? Reference,
    string Note,
    FileItem? Receipt,
    IReadOnlyList<PaidLine> Paid,
    FundCode? CreditFund,
    string? RecordedBy,
    RecordReversal? Reversal,
    string? ReversedBy,
    long? ClaimId);
