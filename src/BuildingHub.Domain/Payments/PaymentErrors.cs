namespace BuildingHub.Domain.Payments;

public static class PaymentErrors
{
    /// <summary>A part of a payment is more than what is open of the debt it is for (R-0010 FR-4).</summary>
    public const string MoreThanOpen = "payments.more_than_open";

    /// <summary>The parts of a payment are more than the payment together.</summary>
    public const string SplitExceedsAmount = "payments.split_exceeds_amount";

    /// <summary>More is paid back than the credit there is (R-0011 AC-2).</summary>
    public const string RefundExceedsCredit = "payments.refund_exceeds_credit";

    /// <summary>More is used or transferred than the credit there is.</summary>
    public const string MoreThanCredit = "payments.more_than_credit";

    /// <summary>There is no credit, no open debt, or no money in the credit's fund for debts of another.</summary>
    public const string NoUsableCredit = "payments.no_usable_credit";

    /// <summary>The credit goes to a tenure of other people (R-0011 FR-5).</summary>
    public const string OtherPeople = "payments.other_people";

    /// <summary>Credit that the record gave was used since: take those uses back first.</summary>
    public const string CreditUsed = "payments.credit_used";

    /// <summary>The claim was approved, rejected or withdrawn already (R-0010 AC-4).</summary>
    public const string ClaimAlreadyReviewed = "payments.claim_already_reviewed";

    /// <summary>Only who sent a claim withdraws it (R-0010 FR-7).</summary>
    public const string ClaimNotSender = "payments.claim_not_sender";
}
