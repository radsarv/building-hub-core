using BuildingHub.Domain.Common;
using BuildingHub.Domain.Ledger;
using BuildingHub.Domain.Payments;
using BuildingHub.Domain.People;
using static BuildingHub.Domain.Tests.Payments.CreditTests;

namespace BuildingHub.Domain.Tests.Payments;

/// <summary>Debts moved to the owner or offered to the new resident, without the database (R-0011 FR-8, FR-9).</summary>
public sealed class DebtMoveTests
{
    private const long MoveId = 9;

    private static readonly DateOnly Today = new(2026, 12, 21);
    private static readonly Tenure Left = Residency(Holder);
    private static readonly Tenure Owner = Ownership(1, 10);
    private static readonly Tenure Next = Residency(2);

    [Fact]
    [Trait("AC", "R-0011.AC-4")]
    public void The_owner_owes_what_was_open_with_its_origin_and_no_fund_changes()
    {
        TenureDebt[] debts = [Debt(1, 300, Today, block: 3), Debt(2, 200, Today.AddDays(-1), FundCode.ShortfallCoverage)];
        debts[0].Debt.Pay(Rials(100));
        var move = Start(null, debts).Value;

        var (received, draft) = move.MoveTo(Left, Owner, debts, Today).Value;

        Assert.Equal((DebtMoveStatus.ToOwner, 1, Today), (move.Status, move.ToTenureId, move.MovedOn));
        Assert.Equal(
            [(1, 200, FundCode.ShortfallCoverage, Today.AddDays(-1), 2, Holder), (1, 200, FundCode.ResidentOperating, Today, 1, Holder)],
            received.Select(d => (d.TenureId, d.AmountRials, d.Fund, d.DueDate, d.MovedFromId!.Value, d.FirstTenureId!.Value)));
        Assert.All(debts, d => Assert.True(d.Debt.Open.IsZero));
        Assert.Equal((300, 100, 200), (debts[0].Debt.AmountRials, debts[0].Debt.PaidRials, debts[0].Debt.MovedRials));
        Assert.Equal((JournalEntryKind.DebtMove, "Left"), (draft.Kind, draft.Description));
        Assert.Equal(
            [
                "D 1210 ResidentOperating 200 t1 b3", "D 1210 ShortfallCoverage 200 t1", "C 1200 ResidentOperating 200 t5 b3", "C 1200 ShortfallCoverage 200 t5",
            ],
            draft.Lines.Select(Text));
        Assert.Empty(draft.Validate());
    }

    [Fact]
    public void A_moved_debt_is_not_the_receivers_own_share_of_the_same_charge()
    {
        var debt = Debt(1, 300, Today);
        var received = Start(null, debt).Value.MoveTo(Left, Owner, [debt], Today).Value.Received[0];

        Assert.Equal(new DebtKey(1, null, MoveId), new TenureDebt(received, 1, 1, null).Key);
        Assert.NotEqual(debt.Key, new TenureDebt(received, 1, 1, null).Key);
    }

    [Fact]
    [Trait("AC", "R-0011.AC-6")]
    public void An_offer_changes_nothing_until_it_is_answered_once()
    {
        var debt = Debt(1, 300, Today);
        var move = Start(Next.Id, debt).Value;

        Assert.Equal((DebtMoveStatus.Offered, 300), (move.Status, debt.Debt.Open.Rials));
        Assert.Throws<InvalidOperationException>(() => move.MoveTo(Left, Next, [debt], Today));
        Assert.Null(move.Answer(accepted: true, 7, DateTimeOffset.UnixEpoch));
        Assert.Equal(PaymentErrors.MoveAnswered, move.Answer(accepted: false, 7, DateTimeOffset.UnixEpoch)?.Code);
        Assert.Equal([PaymentErrors.MoveAnswered], move.Withdraw("Late", 7, DateTimeOffset.UnixEpoch).Select(e => e.Code));
        var (received, draft) = move.MoveTo(Left, Next, [debt], Today).Value;
        Assert.Equal((Next.Id, 300), (Assert.Single(received).TenureId, received[0].AmountRials));
        Assert.Equal(["D 1200 ResidentOperating 300 t2", "C 1200 ResidentOperating 300 t5"], draft.Lines.Select(Text));
        Assert.Throws<InvalidOperationException>(() => move.MoveTo(Left, Next, [debt], Today));
    }

    [Fact]
    public void No_more_moves_than_was_offered_and_less_when_some_was_paid()
    {
        TenureDebt[] debts = [Debt(1, 300, Today), Debt(2, 200, Today)];
        debts[1].Debt.Pay(Rials(150));
        var move = Start(Next.Id, debts).Value;
        debts[0].Debt.Pay(Rials(100));
        debts[1].Debt.Reopen(Rials(150));

        Assert.Equal([(1, 200), (2, 50)], move.StillOpen(debts.Select(d => d.Debt)).Select(d => (d.Key, d.Value.Rials)).Order());
        move.Answer(accepted: true, 7, DateTimeOffset.UnixEpoch);
        move.MoveTo(Left, Next, debts, Today);
        Assert.Equal([0, 150], debts.Select(d => d.Debt.Open.Rials));
    }

    [Fact]
    public void Nothing_open_does_not_move()
    {
        var debt = Debt(1, 100, Today);
        debt.Debt.Pay(Rials(100));

        Assert.Equal(PaymentErrors.DebtSettled, Assert.Single(Start(null, debt).Errors).Code);
        var other = Debt(2, 100, Today);
        var move = Start(null, other).Value;
        other.Debt.Pay(Rials(100));
        Assert.Equal(PaymentErrors.DebtSettled, Assert.Single(move.MoveTo(Left, Owner, [other], Today).Errors).Code);
    }

    [Fact]
    public void The_manager_records_an_answer_with_a_note_or_a_file()
    {
        var move = Start(Next.Id, Debt(1, 100, Today)).Value;

        Assert.Equal([(PeopleErrors.Required, "note")], move.RecordAnswer(true, " ", null, 7, DateTimeOffset.UnixEpoch).Select(e => (e.Code, e.Field)));
        Assert.Equal(DebtMoveStatus.Offered, move.Status);
        Assert.Empty(move.RecordAnswer(false, null, 4, 7, DateTimeOffset.UnixEpoch));
        Assert.Equal((DebtMoveStatus.Denied, true, 4), (move.Status, move.IsAnswerRecorded, move.AnswerFileId));
    }

    [Fact]
    public void A_move_is_taken_back_until_something_of_it_is_settled()
    {
        var debt = Debt(1, 300, Today);
        var move = Start(null, debt).Value;
        var received = move.MoveTo(Left, Owner, [debt], Today).Value.Received;
        received[0].Pay(Rials(1));

        Assert.Equal(PaymentErrors.MovedDebtSettled, move.TakeBack(received, [debt.Debt])?.Code);
        Assert.Equal((0, 299), (debt.Debt.Open.Rials, received[0].Open.Rials));
        received[0].Reopen(Rials(1));
        Assert.Null(move.TakeBack(received, [debt.Debt]));
        Assert.Equal((300, 0, true), (debt.Debt.Open.Rials, debt.Debt.MovedRials, received[0].IsCancelled));
    }

    [Fact]
    public void A_debt_that_moves_on_still_names_who_owed_it_first()
    {
        var debt = Debt(1, 300, Today);
        var offer = Start(Next.Id, debt).Value;
        offer.Answer(accepted: true, 7, DateTimeOffset.UnixEpoch);
        var taken = WithId(offer.MoveTo(Left, Next, [debt], Today).Value.Received[0], 20);
        var owed = new TenureDebt(taken, 1, 1, null);

        var again = WithId(DebtMove.Start(Next.Id, null, [owed], "Left too", 7, DateTimeOffset.UnixEpoch).Value, MoveId + 1);
        var last = again.MoveTo(Next, Owner, [owed], Today).Value.Received[0];

        Assert.Equal((Holder, 20, 300), (last.FirstTenureId, last.MovedFromId, taken.MovedRials));
        Assert.Equal(PaymentErrors.MovedDebtSettled, offer.TakeBack([taken], [debt.Debt])?.Code);
    }

    private static Result<DebtMove> Start(long? asked, params TenureDebt[] debts)
    {
        var move = DebtMove.Start(Holder, asked, debts, "Left", 7, DateTimeOffset.UnixEpoch);
        return move.IsSuccess ? WithId(move.Value, MoveId) : move;
    }

    private static Tenure Residency(long id) => WithId(Tenure.CreateResidency(1, Today, null, null).Value, id);

    private static Tenure Ownership(long id, long person) => WithId(Tenure.CreateOwnership(1, Today, null, [new CoOwnerShare(person, 100)]).Value, id);
}
