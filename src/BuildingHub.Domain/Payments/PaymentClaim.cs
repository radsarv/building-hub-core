using BuildingHub.Domain.Common;
using BuildingHub.Domain.People;
using BuildingHub.Domain.Treasury;

namespace BuildingHub.Domain.Payments;

/// <summary>Where a claim stands (R-0010 FR-3, FR-7).</summary>
public enum ClaimStatus
{
    /// <summary>Waits for the manager.</summary>
    Submitted,
    Withdrawn,

    /// <summary>In the books, by the payment that names the claim.</summary>
    Approved,
    Rejected,
}

/// <summary>What ended the wait of a claim.</summary>
public enum ClaimAction
{
    Approved,
    Rejected,
    Withdrawn,
}

/// <summary>What a payer says they paid (<c>Payments.PaymentClaim</c>, R-0010 FR-1): sent by one of the tenure's people, or
/// recorded by the manager for them (FR-2). What was sent never changes, and a claim is never deleted (FR-6). It is reviewed
/// or withdrawn once.</summary>
public sealed class PaymentClaim : TrackedEntity, ITenantOwned
{
    /// <summary>Room for a few messages of a bank.</summary>
    public const int ReceiptTextMaxLength = 2000;

    private readonly List<ClaimedDebt> _debts = [];

    private PaymentClaim()
    {
    }

    /// <inheritdoc/>
    public long TenantId { get; private set; }

    public long TenureId { get; private set; }

    public DateOnly PaidOn { get; private set; }

    /// <summary>Stored as a plain number so the database can sum it; use <see cref="Amount"/> in code.</summary>
    public long AmountRials { get; private set; }

    public PaymentMethod Method { get; private set; }

    public string? Reference { get; private set; }

    /// <summary>The bank's message as the payer pasted it.</summary>
    public string? ReceiptText { get; private set; }

    public long? ReceiptFileId { get; private set; }

    public ClaimStatus Status { get; private set; }

    public long SentByUserId { get; private set; }

    public DateTimeOffset SentAt { get; private set; }

    /// <summary>True when the manager recorded it for the payer (R-0010 FR-2).</summary>
    public bool IsRecordedByManager { get; private set; }

    /// <summary>The debts the payer meant it for; empty for the oldest first.</summary>
    public IReadOnlyCollection<ClaimedDebt> Debts => _debts;

    public Money Amount => Money.FromRials(AmountRials);

    public static Result<PaymentClaim> Create(PaymentClaimInput input, DateOnly today, long userId, bool byManager, DateTimeOffset now)
    {
        ArgumentNullException.ThrowIfNull(input);
        var errors = Payment.CheckReceived(input.PaidOn, today, input.Rials, input.Method);
        var reference = TextRules.OptionalText(input.Reference, Payment.ReferenceMaxLength, "reference", errors);
        var text = TextRules.OptionalText(input.ReceiptText, ReceiptTextMaxLength, "receiptText", errors);
        return errors.Count > 0
            ? Result.Failure<PaymentClaim>(errors)
            : new PaymentClaim
            {
                TenureId = input.TenureId,
                PaidOn = input.PaidOn,
                AmountRials = input.Rials,
                Method = input.Method,
                Reference = reference,
                ReceiptText = text,
                SentByUserId = userId,
                SentAt = now,
                IsRecordedByManager = byManager,
            };
    }

    /// <summary>Names the debts it is meant for (R-0010 FR-1). <paramref name="open"/> are the tenure's debts with something
    /// left to pay.</summary>
    public IReadOnlyList<DomainError> MeantFor(IReadOnlyList<DebtKey> debts, IEnumerable<TenureDebt> open)
    {
        ArgumentNullException.ThrowIfNull(debts);
        var known = open.Select(d => d.Key).ToHashSet();
        var seen = new HashSet<DebtKey>();
        var errors = new List<DomainError>();
        foreach (var (i, debt) in debts.Index())
        {
            if (!known.Contains(debt))
            {
                errors.Add(new DomainError(PeopleErrors.UnknownReference, $"for[{i}]"));
            }
            else if (!seen.Add(debt))
            {
                errors.Add(new DomainError(PeopleErrors.Duplicate, $"for[{i}]"));
            }
        }

        if (errors.Count == 0)
        {
            _debts.AddRange(debts.Select(ClaimedDebt.Of));
        }

        return errors;
    }

    public void Attach(long receiptFileId) => ReceiptFileId = receiptFileId;

    /// <summary>Approves it with what was really received (R-0010 FR-3). Another amount than the payer's needs a reason, which
    /// the payer sees; the same amount takes none.</summary>
    public Result<ClaimReview> Approve(long rials, string? reason, long userId, bool isOwn, DateTimeOffset now)
    {
        if (Reviewed() is { } refused)
        {
            return refused;
        }

        var errors = new List<DomainError>();
        TreasuryRules.CheckAmount(rials, "amount", errors);
        string? text = null;
        if (rials != AmountRials)
        {
            text = TextRules.RequiredText(reason, ClaimReview.ReasonMaxLength, "reason", errors);
        }
        else if (!string.IsNullOrWhiteSpace(reason))
        {
            errors.Add(new DomainError(PeopleErrors.NotApplicable, "reason"));
        }

        return errors.Count > 0 ? Result.Failure<ClaimReview>(errors) : End(ClaimStatus.Approved, ClaimAction.Approved, rials, text, userId, isOwn, now);
    }

    public Result<ClaimReview> Reject(string? reason, long userId, bool isOwn, DateTimeOffset now)
    {
        if (Reviewed() is { } refused)
        {
            return refused;
        }

        var errors = new List<DomainError>();
        var text = TextRules.RequiredText(reason, ClaimReview.ReasonMaxLength, "reason", errors);
        return errors.Count > 0 ? Result.Failure<ClaimReview>(errors) : End(ClaimStatus.Rejected, ClaimAction.Rejected, null, text, userId, isOwn, now);
    }

    /// <summary>Takes it back while it waits (R-0010 FR-7). The caller checked that <paramref name="userId"/> sent it.</summary>
    public Result<ClaimReview> Withdraw(long userId, DateTimeOffset now) =>
        Reviewed() is { } refused ? refused : End(ClaimStatus.Withdrawn, ClaimAction.Withdrawn, null, null, userId, false, now);

    private DomainError? Reviewed() => Status == ClaimStatus.Submitted ? null : new DomainError(PaymentErrors.ClaimAlreadyReviewed);

    private ClaimReview End(ClaimStatus status, ClaimAction action, long? approved, string? reason, long userId, bool isOwn, DateTimeOffset now)
    {
        Status = status;
        return ClaimReview.Of(Id, action, approved, reason, userId, isOwn, now);
    }
}

/// <summary>What a payer or the manager enters for a claim.</summary>
public sealed record PaymentClaimInput(long TenureId, DateOnly PaidOn, long Rials, PaymentMethod Method, string? Reference, string? ReceiptText);

/// <summary>A debt a claim is meant for (<c>Payments.ClaimedDebt</c>): a charge or an opening debt.</summary>
public sealed class ClaimedDebt : TrackedEntity, ITenantOwned
{
    private ClaimedDebt()
    {
    }

    /// <inheritdoc/>
    public long TenantId { get; private set; }

    public long ClaimId { get; private set; }

    public long? ChargeId { get; private set; }

    public long? OpeningDebtId { get; private set; }

    public DebtKey Key => new(ChargeId, OpeningDebtId);

    internal static ClaimedDebt Of(DebtKey debt) => new() { ChargeId = debt.ChargeId, OpeningDebtId = debt.OpeningDebtId };
}

/// <summary>How a claim ended (<c>Payments.ClaimReview</c>, R-0010 FR-6): one for each claim, and it never changes.</summary>
public sealed class ClaimReview : TrackedEntity, ITenantOwned
{
    public const int ReasonMaxLength = 500;

    private ClaimReview()
    {
    }

    /// <inheritdoc/>
    public long TenantId { get; private set; }

    public long ClaimId { get; private set; }

    public ClaimAction Action { get; private set; }

    /// <summary>What was received, in rials; set exactly for an approval.</summary>
    public long? ApprovedRials { get; private set; }

    /// <summary>Why it was rejected, or approved with another amount. The payer sees it.</summary>
    public string? Reason { get; private set; }

    public long ByUserId { get; private set; }

    /// <summary>True when the manager approved or rejected a claim of their own tenure, for the auditor.</summary>
    public bool IsOwn { get; private set; }

    public DateTimeOffset At { get; private set; }

    internal static ClaimReview Of(long claimId, ClaimAction action, long? approved, string? reason, long userId, bool isOwn, DateTimeOffset now) => new()
    {
        ClaimId = claimId,
        Action = action,
        ApprovedRials = approved,
        Reason = reason,
        ByUserId = userId,
        IsOwn = isOwn,
        At = now,
    };
}
