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

    /// <summary>Only debts of a tenure that has ended are written off (R-0011 FR-7).</summary>
    public const string TenureNotEnded = "payments.tenure_not_ended";

    /// <summary>Only the debts of a residency that has ended are moved (R-0011 AC-5).</summary>
    public const string ResidencyNotEnded = "payments.residency_not_ended";

    /// <summary>The apartment has no owner, or no other resident, who could owe the debts now (R-0011 FR-8).</summary>
    public const string NoReceiver = "payments.no_receiver";

    /// <summary>The new resident was asked about these debts and has not answered (R-0011 FR-9).</summary>
    public const string MoveWaiting = "payments.move_waiting";

    /// <summary>The offer was answered or withdrawn already.</summary>
    public const string MoveAnswered = "payments.move_answered";

    /// <summary>No debt was moved, so there is nothing to take back.</summary>
    public const string MoveNotMade = "payments.move_not_made";

    /// <summary>Something of the moved debts was paid, written off or moved on (R-0011 FR-8).</summary>
    public const string MovedDebtSettled = "payments.moved_debt_settled";

    /// <summary>A claim that waits could pay the debt (R-0011 FR-8, FR-10).</summary>
    public const string ClaimPending = "payments.claim_pending";

    /// <summary>The due date of the debt is not more than two years past (R-0011 AC-8).</summary>
    public const string DebtTooRecent = "payments.debt_too_recent";

    /// <summary>Nothing of the debt is left to deactivate.</summary>
    public const string DebtSettled = "payments.debt_settled";

    /// <summary>The debt is deactivated already.</summary>
    public const string DebtDeactivated = "payments.debt_deactivated";

    /// <summary>The debt is not deactivated.</summary>
    public const string DebtNotDeactivated = "payments.debt_not_deactivated";

    /// <summary>The claim was approved, rejected or withdrawn already (R-0010 AC-4).</summary>
    public const string ClaimAlreadyReviewed = "payments.claim_already_reviewed";

    /// <summary>Only who sent a claim withdraws it (R-0010 FR-7).</summary>
    public const string ClaimNotSender = "payments.claim_not_sender";
}
