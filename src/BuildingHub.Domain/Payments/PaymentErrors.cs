namespace BuildingHub.Domain.Payments;

public static class PaymentErrors
{
    /// <summary>A part of a payment is more than what is open of the debt it is for (R-0010 FR-4).</summary>
    public const string MoreThanOpen = "payments.more_than_open";

    /// <summary>The parts of a payment are more than the payment together.</summary>
    public const string SplitExceedsAmount = "payments.split_exceeds_amount";

    /// <summary>The claim was approved, rejected or withdrawn already (R-0010 AC-4).</summary>
    public const string ClaimAlreadyReviewed = "payments.claim_already_reviewed";

    /// <summary>Only who sent a claim withdraws it (R-0010 FR-7).</summary>
    public const string ClaimNotSender = "payments.claim_not_sender";
}
