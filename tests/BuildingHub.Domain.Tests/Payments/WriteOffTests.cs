using BuildingHub.Domain.Common;
using BuildingHub.Domain.Ledger;
using BuildingHub.Domain.Payments;
using BuildingHub.Domain.People;
using BuildingHub.Domain.Treasury;
using static BuildingHub.Domain.Tests.Payments.CreditTests;

namespace BuildingHub.Domain.Tests.Payments;

/// <summary>Debts the reserve bears and debts that are deactivated, without the database (R-0011 FR-7, FR-10).</summary>
public sealed class WriteOffTests
{
    private const FundCode Reserve = FundCode.ShortfallCoverage;

    private static readonly DateOnly Today = new(2026, 12, 21);

    [Fact]
    public void The_reserve_pays_the_oldest_debts_first_to_the_funds_they_belong_to()
    {
        TenureDebt[] debts = [Debt(1, 200, Today), Debt(2, 300, Today.AddDays(-1), FundCode.Owner, block: 3)];

        var (writeOff, draft) = Of(debts, 400, bank: 350, cash: 100).Value;

        Assert.Equal([(2, 300), (1, 100)], writeOff.Parts.Select(p => (p.ObligationId, p.AmountRials)));
        Assert.Equal((100, 0, 100), (debts[0].Debt.Open.Rials, debts[0].Debt.PaidRials, debts[0].Debt.WrittenOffRials));
        Assert.Equal((JournalEntryKind.WriteOff, "Left"), (draft.Kind, draft.Description));
        Assert.Equal(
            [
                "D 1100 Owner 300 b3", "D 1100 ResidentOperating 50", "D 1110 ResidentOperating 50", "D 6900 ShortfallCoverage 100", "D 6900 ShortfallCoverage 300 b3",
                "C 1100 ShortfallCoverage 350", "C 1110 ShortfallCoverage 50", "C 1200 Owner 300 t5 b3", "C 1200 ResidentOperating 100 t5",
            ],
            draft.Lines.Select(Text));
        Assert.Empty(draft.Validate());
    }

    [Fact]
    public void A_debt_to_the_reserve_itself_needs_no_money()
    {
        var debt = Debt(1, 200, Today, Reserve);

        var (_, draft) = Of([debt], 200).Value;

        Assert.Equal(["D 6900 ShortfallCoverage 200", "C 1200 ShortfallCoverage 200 t5"], draft.Lines.Select(Text));
        Assert.True(debt.Debt.Open.IsZero);
    }

    [Fact]
    public void A_refused_write_off_changes_nothing()
    {
        var debt = Debt(1, 200, Today);

        Assert.Equal((PaymentErrors.MoreThanOpen, "amount"), Error(Of([debt], 201, bank: 500)));
        Assert.Equal((TreasuryErrors.BalanceTooLow, "amount"), Error(Of([debt], 101, bank: 100)));
        Assert.Equal(200, debt.Debt.Open.Rials);
        Assert.Throws<InvalidOperationException>(() => Of([debt], 0));
    }

    [Fact]
    public void Taking_a_write_off_back_opens_its_debts()
    {
        TenureDebt[] debts = [Debt(1, 100, Today), Debt(2, 100, Today)];
        var (writeOff, _) = Of(debts, 150, bank: 150).Value;

        writeOff.ReopenDebts(debts.Select(d => d.Debt));

        Assert.All(debts, d => Assert.Equal((100, 0), (d.Debt.Open.Rials, d.Debt.WrittenOffRials)));
    }

    [Fact]
    [Trait("AC", "R-0011.AC-7")]
    public void A_deactivated_debt_has_nothing_open_until_it_is_effective_again()
    {
        TenureDebt[] lines = [Debt(1, 100, new DateOnly(2023, 3, 30)), Debt(2, 50, new DateOnly(2023, 3, 30), Reserve)];
        var today = new DateOnly(2025, 4, 21);

        var change = Change(DebtStatusAction.Deactivated, today, lines).Value;

        Assert.Equal((Holder, new DebtKey(1, null), "Gone"), (change.TenureId, change.Key, change.Reason));
        Assert.All(lines, l => Assert.True(l.Debt.Open.IsZero));
        Assert.Equal([100, 50], lines.Select(l => l.Debt.Unsettled.Rials));
        Assert.Equal(PaymentErrors.MoreThanOpen, Error(Of(lines, 1, bank: 1)).Code);
        Assert.Equal(PaymentErrors.DebtDeactivated, Error(Change(DebtStatusAction.Deactivated, today, lines)).Code);
        Assert.True(Change(DebtStatusAction.Reactivated, today, lines).IsSuccess);
        Assert.Equal([100, 50], lines.Select(l => l.Debt.Open.Rials));
        Assert.Equal(PaymentErrors.DebtNotDeactivated, Error(Change(DebtStatusAction.Reactivated, today, lines)).Code);
    }

    [Fact]
    [Trait("AC", "R-0011.AC-8")]
    public void Two_years_are_counted_in_the_calendar_people_use()
    {
        // Due 1402/12/29: two years later is 1404/12/29, a day after the same Gregorian day.
        var due = new DateOnly(2024, 3, 19);
        var debt = Debt(1, 100, due);

        Assert.Equal(PaymentErrors.DebtTooRecent, Error(Change(DebtStatusAction.Deactivated, due.AddYears(1), debt)).Code);
        Assert.Equal(PaymentErrors.DebtTooRecent, Error(Change(DebtStatusAction.Deactivated, new DateOnly(2026, 3, 20), debt)).Code);
        Assert.True(Change(DebtStatusAction.Deactivated, new DateOnly(2026, 3, 21), debt).IsSuccess);
    }

    [Fact]
    public void A_debt_with_nothing_left_is_not_deactivated()
    {
        var debt = Debt(1, 100, Today.AddYears(-3));
        Of([debt], 100, bank: 100);

        Assert.Equal(PaymentErrors.DebtSettled, Error(Change(DebtStatusAction.Deactivated, Today, debt)).Code);
    }

    private static Result<(WriteOff WriteOff, JournalEntryDraft Draft)> Of(TenureDebt[] debts, long rials, long bank = 0, long cash = 0) => WriteOff.Of(
        TenureKind.Residency, Holder, Today, "Left", debts, Rials(rials),
        new MoneyAtHand(new Dictionary<FundCode, long> { [Reserve] = bank }, new Dictionary<FundCode, long> { [Reserve] = cash }));

    private static Result<DebtStatusChange> Change(DebtStatusAction action, DateOnly today, params TenureDebt[] lines) =>
        DebtStatusChange.Make(action, lines, today, "Gone", 7, DateTimeOffset.UnixEpoch);

    private static (string Code, string? Field) Error<T>(Result<T> result) => (Assert.Single(result.Errors).Code, result.Errors[0].Field);
}
