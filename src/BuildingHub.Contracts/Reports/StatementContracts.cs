using System.Text.Json.Serialization;
using BuildingHub.Contracts.Building;
using BuildingHub.Contracts.Charges;
using BuildingHub.Contracts.Ledger;
using BuildingHub.Contracts.Payments;
using BuildingHub.Contracts.Rules;
using BuildingHub.Contracts.Treasury;

namespace BuildingHub.Contracts.Reports;

/// <summary>The files a statement is downloaded as (R-0014 FR-2).</summary>
[JsonConverter(typeof(JsonStringEnumConverter<StatementFormat>))]
public enum StatementFormat
{
    /// <summary>A picture 1080 pixels wide, for messengers.</summary>
    Png,

    /// <summary>A4 pages to print.</summary>
    Pdf,

    /// <summary>Plain text to paste into a message.</summary>
    Text,
    Csv,
}

/// <summary>
/// What an owner or resident owes and has today (R-0014 FR-1), in rials. <c>DueNow</c> is due on or before <c>AsOf</c>, since
/// <c>DueSince</c>; the first of what is <c>Upcoming</c> is due on <c>NextDue</c>. Deactivated debts are left out.
/// <c>Payments</c> are the latest that were not taken back. <c>Link</c> is the address of the statement's page, which the QR code
/// holds; null while the site or the building has no address.
/// </summary>
public sealed record TenureStatement(
    PayerReference Payer,
    DateOnly AsOf,
    long DueNow,
    DateOnly? DueSince,
    long Upcoming,
    DateOnly? NextDue,
    long Credit,
    IReadOnlyList<StatementDebt> DueNowDebts,
    IReadOnlyList<StatementDebt> UpcomingDebts,
    IReadOnlyList<StatementPayment> Payments,
    string? Link);

/// <summary>An open debt; <c>Left</c> is what is still to be paid. <c>From</c> and <c>To</c> are the period of its charge.
/// <c>Origin</c> is set for one that was moved here. Its lines include the paid ones.</summary>
public sealed record StatementDebt(
    DebtReference Debt, DateOnly? From, DateOnly? To, DateOnly DueDate, long Amount, long Paid, long WrittenOff, long Moved, long Left,
    DebtOrigin? Origin, IReadOnlyList<StatementLine> Lines);

/// <summary>A cost line with why it is owed. <c>Rule</c> has the version the line followed (R-0006 FR-7); null when the manager
/// decided the split, and for an opening debt, which also has no category. <c>Share</c> is null for an opening debt and for one
/// that was moved here, whose share was worked out for somebody else. <c>Note</c> is what the manager wrote for the
/// statement.</summary>
public sealed record StatementLine(
    DebtKind Kind, CostCategoryReference? Category, FundCode Fund, BlockReference? Block, long Amount, long Paid, long WrittenOff, long Moved, long Left,
    ChargeRuleReference? Rule, StatementShare? Share, string? Note);

/// <summary>How the share of a line was worked out: <c>Weight</c> of <c>TotalWeight</c>, from the values on <c>Days</c>.
/// <c>LineAmount</c> is the amount of the line, or of each apartment for a fixed one; null for a manual list.</summary>
public sealed record StatementShare(
    RuleSettings Settings, long? LineAmount, decimal Weight, decimal TotalWeight, IReadOnlyList<ShareDays> Days, long Rounding);

/// <summary>A payment with the debts it paid; <c>Credit</c> is the part that was paid in advance.</summary>
public sealed record StatementPayment(long Id, DateOnly PaidOn, PaymentMethod Method, long Amount, long Credit, IReadOnlyList<DebtReference> For);
