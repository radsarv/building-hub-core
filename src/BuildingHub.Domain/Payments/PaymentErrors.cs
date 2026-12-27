namespace BuildingHub.Domain.Payments;

public static class PaymentErrors
{
    /// <summary>A part of a payment is more than what is open of the debt it is for (R-0010 FR-4).</summary>
    public const string MoreThanOpen = "payments.more_than_open";

    /// <summary>The parts of a payment are more than the payment together.</summary>
    public const string SplitExceedsAmount = "payments.split_exceeds_amount";
}
