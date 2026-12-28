using BuildingHub.Contracts.Payments;
using BuildingHub.Web.Client.Resources;
using Microsoft.Extensions.Localization;

namespace BuildingHub.Web.Client.Features.Payments;

/// <summary>What became of a payment, as its payer sees it.</summary>
public enum OwnPaymentState
{
    /// <summary>The manager has not reviewed it.</summary>
    Waiting,
    InBooks,
    Rejected,
    Withdrawn,
    Reversed,
}

/// <summary>A line of one's own payments: a claim, with the payment it became, or a payment the manager recorded without one.
/// <c>Amount</c> is what is in the books, or what was claimed.</summary>
public sealed record OwnPaymentRow(OwnClaim? Claim, OwnPayment? Payment)
{
    public DateOnly PaidOn => Payment?.PaidOn ?? Claim!.PaidOn;

    public long Amount => Payment?.Amount ?? Claim!.Amount;

    public OwnPaymentState State => Payment is { } payment
        ? payment.ReversedOn is null ? OwnPaymentState.InBooks : OwnPaymentState.Reversed
        : Claim!.Status switch
        {
            ClaimStatus.Rejected => OwnPaymentState.Rejected,
            ClaimStatus.Withdrawn => OwnPaymentState.Withdrawn,
            _ => OwnPaymentState.Waiting,
        };

    /// <summary>Whether the manager approved another amount than was claimed (R-0010 FR-3).</summary>
    public bool IsCorrected => Payment is { } payment && Claim is { } claim && payment.Amount != claim.Amount;

    /// <summary>The claims and the payments without one, by the day they were paid, the latest first.</summary>
    public static IReadOnlyList<OwnPaymentRow> Of(IEnumerable<OwnClaim> claims, IEnumerable<OwnPayment> payments) =>
        [.. claims.Select(c => new OwnPaymentRow(c, c.Payment))
            .Concat(payments.Where(p => p.ClaimId is null).Select(p => new OwnPaymentRow(null, p)))
            .OrderByDescending(r => r.PaidOn)];

    /// <summary>What it paid, or what a claim is meant for.</summary>
    public string For(IStringLocalizer<Strings> text)
    {
        ArgumentNullException.ThrowIfNull(text);
        if (Payment is not { } payment)
        {
            return Claim!.For.Count == 0 ? text["OldestFirst"].Value : PaymentsText.Debts(Claim.For, text);
        }

        return payment.Paid.Count == 0 ? text["Prepayment"].Value
            : PaymentsText.Debts(payment.Paid.Select(p => p.Debt), text) + (payment.Credit > 0 ? " " + text["AndCredit"].Value : string.Empty);
    }
}
