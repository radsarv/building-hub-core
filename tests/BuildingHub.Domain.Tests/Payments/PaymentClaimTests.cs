using BuildingHub.Domain.Payments;
using BuildingHub.Domain.People;

namespace BuildingHub.Domain.Tests.Payments;

/// <summary>What a claim accepts and how it ends, without the database (R-0010 FR-1, FR-3, FR-6 and FR-7).</summary>
public sealed class PaymentClaimTests
{
    private const long Sender = 3;
    private const long Manager = 4;

    private static readonly DateOnly Today = new(2026, 12, 21);
    private static readonly DateTimeOffset Now = new(2026, 12, 21, 8, 0, 0, TimeSpan.Zero);

    [Fact]
    [Trait("AC", "R-0010.AC-1")]
    public void Another_amount_needs_a_reason_and_both_amounts_stay()
    {
        var claim = Claim(5_000_000);
        Assert.Equal([("reason", "validation.required")], claim.Approve(4_800_000, " ", Manager, false, Now).Errors.Select(e => (e.Field, e.Code)));
        Assert.Equal(ClaimStatus.Submitted, claim.Status);

        var review = claim.Approve(4_800_000, "bank shows 4.8M", Manager, false, Now).Value;

        Assert.Equal((ClaimStatus.Approved, 5_000_000), (claim.Status, claim.AmountRials));
        Assert.Equal((ClaimAction.Approved, 4_800_000, "bank shows 4.8M", Manager, Now), (review.Action, review.ApprovedRials, review.Reason, review.ByUserId, review.At));
    }

    [Fact]
    public void The_same_amount_takes_no_reason()
    {
        Assert.Equal([("reason", PeopleErrors.NotApplicable)], Claim(5).Approve(5, "Because", Manager, false, Now).Errors.Select(e => (e.Field, e.Code)));
        Assert.Null(Claim(5).Approve(5, "", Manager, false, Now).Value.Reason);
        Assert.Equal(["amount", "reason"], Claim(5).Approve(0, null, Manager, false, Now).Errors.Select(e => e.Field));
    }

    [Fact]
    public void A_claim_ends_once()
    {
        var ended = new[] { Claim(5), Claim(5), Claim(5) };
        Assert.True(ended[0].Approve(5, null, Manager, true, Now).Value.IsOwn);
        Assert.Equal((ClaimAction.Rejected, "Not in the bank", null), Ended(ended[1].Reject("Not in the bank", Manager, false, Now).Value));
        Assert.Equal((ClaimAction.Withdrawn, null, null), Ended(ended[2].Withdraw(Sender, Now).Value));
        Assert.Equal([ClaimStatus.Approved, ClaimStatus.Rejected, ClaimStatus.Withdrawn], ended.Select(c => c.Status));

        foreach (var claim in ended)
        {
            foreach (var again in new[] { claim.Approve(5, null, Manager, false, Now), claim.Reject("No", Manager, false, Now), claim.Withdraw(Sender, Now) })
            {
                Assert.Equal((PaymentErrors.ClaimAlreadyReviewed, null), (again.Errors.Single().Code, again.Errors.Single().Field));
            }
        }

        static (ClaimAction, string?, long?) Ended(ClaimReview review) => (review.Action, review.Reason, review.ApprovedRials);
    }

    [Fact]
    public void A_rejection_needs_a_reason() =>
        Assert.Equal([("reason", "validation.required")], Claim(5).Reject(null, Manager, false, Now).Errors.Select(e => (e.Field, e.Code)));

    [Fact]
    public void Wrong_values_are_told_by_field()
    {
        var input = new PaymentClaimInput(1, Today.AddDays(1), 0, (PaymentMethod)9, new string('1', 101), new string('a', 2_001));

        Assert.Equal(["paidOn", "amount", "method", "reference", "receiptText"], PaymentClaim.Create(input, Today, Sender, false, Now).Errors.Select(e => e.Field));
    }

    private static PaymentClaim Claim(long rials) =>
        PaymentClaim.Create(new PaymentClaimInput(1, Today, rials, PaymentMethod.Card, null, null), Today, Sender, false, Now).Value;
}
