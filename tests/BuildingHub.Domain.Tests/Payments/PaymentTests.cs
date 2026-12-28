using BuildingHub.Domain.Charges;
using BuildingHub.Domain.Common;
using BuildingHub.Domain.Ledger;
using BuildingHub.Domain.Payments;
using BuildingHub.Domain.People;
using BuildingHub.Domain.Treasury;

namespace BuildingHub.Domain.Tests.Payments;

/// <summary>How a payment is divided over debts and what its entry is, without the database (R-0010 FR-4 and FR-8, R-0011).</summary>
public sealed class PaymentTests
{
    private const long Tenure = 5;

    private static readonly DateOnly Today = new(2026, 12, 21);

    [Fact]
    public void Debts_are_paid_by_due_date_then_opening_first_and_the_buffer_of_a_charge_last()
    {
        TenureDebt[] debts =
        [
            Debt(1, 100, Today.AddDays(9), charge: 1),
            Debt(2, 100, Today, charge: 8, position: 1),
            Debt(3, 100, Today, charge: 8, position: 1, kind: ObligationKind.Buffer),
            Debt(4, 100, Today, charge: 8, position: 2),
            Debt(5, 100, Today, charge: 7, position: 3),
            Debt(6, 100, Today),
            Debt(7, 100, Today.AddDays(-1), charge: 9),
        ];

        Assert.Equal([7, 6, 5, 2, 4, 3, 1], TenureDebt.InOrder(debts).Select(d => d.Debt.Id));
    }

    [Fact]
    [Trait("AC", "R-0010.AC-2")]
    public void Without_a_split_the_oldest_debts_are_paid_first()
    {
        TenureDebt[] debts = [Debt(1, 3_000_000, Today, charge: 2), Debt(2, 3_000_000, Today.AddDays(-30), charge: 1)];
        var payment = Payment(4_000_000);

        Assert.Empty(payment.Settle(TenureKind.Residency, debts, null));

        Assert.Equal([(2, 3_000_000), (1, 1_000_000)], payment.Allocations.Select(a => (a.ObligationId, a.AmountRials)));
        Assert.Equal((1_000_000, 3_000_000), (debts[0].Debt.PaidRials, debts[1].Debt.PaidRials));
        Assert.Equal((0, null), (payment.CreditRials, payment.CreditFund));
    }

    [Theory]
    [Trait("AC", "R-0010.AC-3")]
    [InlineData(TenureKind.Residency, FundCode.ResidentOperating)]
    [InlineData(TenureKind.Ownership, FundCode.Owner)]
    public void What_is_left_after_the_debts_is_credit_in_the_payers_fund(TenureKind payer, FundCode fund)
    {
        var payment = Payment(3_500_000);

        Assert.Empty(payment.Settle(payer, [Debt(1, 3_000_000, Today, charge: 1)], null));

        Assert.Equal((500_000, fund), (payment.CreditRials, payment.CreditFund));
    }

    [Fact]
    public void A_split_pays_what_it_names_and_an_empty_one_makes_all_of_it_credit()
    {
        TenureDebt[] debts = [Debt(1, 100, Today.AddDays(-9)), Debt(2, 100, Today, charge: 3, position: 1), Debt(3, 50, Today, charge: 3, position: 2)];
        var payment = Payment(200);
        var credit = Payment(70);

        Assert.Empty(payment.Settle(TenureKind.Residency, debts, [new(new(3, null), 120), new(new(null, 1), 40)]));
        Assert.Empty(credit.Settle(TenureKind.Residency, debts, []));

        Assert.Equal([(2, 100), (3, 20), (1, 40)], payment.Allocations.Select(a => (a.ObligationId, a.AmountRials)));
        Assert.Equal((40, 70, 0), (payment.CreditRials, credit.CreditRials, credit.Allocations.Count));
    }

    [Fact]
    public void Debts_a_claim_is_meant_for_are_paid_before_older_ones()
    {
        TenureDebt[] debts =
        [
            Debt(1, 100, Today.AddDays(-9)), Debt(2, 100, Today.AddDays(-5), charge: 2), Debt(3, 100, Today, charge: 3, position: 1), Debt(4, 50, Today, charge: 3, position: 2),
        ];
        var payment = Payment(220);

        Assert.Empty(payment.Settle(TenureKind.Residency, debts, null, [new DebtKey(3, null)]));

        Assert.Equal([(3, 100), (4, 50), (1, 70)], payment.Allocations.Select(a => (a.ObligationId, a.AmountRials)));
    }

    [Fact]
    public void A_wrong_split_is_told_by_part_and_pays_nothing()
    {
        var debts = new[] { Debt(1, 100, Today), Debt(2, 100, Today, charge: 3) };

        Assert.Equal(
            [
                ("split[0].amount", PaymentErrors.MoreThanOpen), ("split[1]", PeopleErrors.UnknownReference), ("split[2]", PeopleErrors.UnknownReference),
                ("split[3]", PeopleErrors.Duplicate), ("split[4]", PeopleErrors.UnknownReference), ("split[5].amount", "validation.must_be_positive"),
            ],
            Errors(Payment(1_000), new(new(3, null), 101), new(new(4, null), 1), new(new(null, null), 1), new(new(3, null), 1), new(new(3, 1), 1), new(new(null, 1), 0)));
        Assert.Equal([("split", PaymentErrors.SplitExceedsAmount)], Errors(Payment(150), new(new(3, null), 100), new(new(null, 1), 51)));
        Assert.All(debts, d => Assert.Equal(0, d.Debt.PaidRials));

        IEnumerable<(string?, string)> Errors(Payment payment, params PaymentPart[] parts) =>
            payment.Settle(TenureKind.Residency, debts, parts).Select(e => (e.Field, e.Code));
    }

    [Fact]
    public void The_entry_has_the_funds_and_blocks_of_the_debts_and_holds_the_credit()
    {
        TenureDebt[] debts =
        [
            Debt(1, 100, Today.AddDays(-9)),
            Debt(2, 200, Today, charge: 3, block: 7),
            Debt(3, 10, Today, charge: 3, kind: ObligationKind.Buffer, block: 7, fund: FundCode.ShortfallCoverage),
            Debt(4, 300, Today, charge: 4, fund: FundCode.Reserve),
        ];
        var payment = Payment(700, PaymentMethod.Cash);
        payment.Settle(TenureKind.Residency, debts, null);

        var entry = payment.Draft(TenureKind.Residency, debts, Today, null);

        Assert.Equal((Today, JournalEntryKind.Payment, ""), (entry.Date, entry.Kind, entry.Description));
        Assert.Equal(
            new (string, FundCode, long?, long?, long, long)[]
            {
                ("1110", FundCode.ResidentOperating, null, null, 190, 0), ("1110", FundCode.ResidentOperating, 7, null, 200, 0),
                ("1110", FundCode.Reserve, null, null, 300, 0), ("1110", FundCode.ShortfallCoverage, 7, null, 10, 0),
                ("1200", FundCode.ResidentOperating, null, Tenure, 0, 100), ("1200", FundCode.ResidentOperating, 7, Tenure, 0, 200),
                ("1200", FundCode.Reserve, null, Tenure, 0, 300), ("1200", FundCode.ShortfallCoverage, 7, Tenure, 0, 10),
                ("2100", FundCode.ResidentOperating, null, Tenure, 0, 90),
            }.Order(),
            entry.Lines.Select(l => (l.AccountCode, l.Fund, l.BlockId, l.TenureId, l.IsDebit ? l.Amount.Rials : 0, l.IsDebit ? 0 : l.Amount.Rials)).Order());
    }

    [Fact]
    public void Reopening_takes_back_only_what_the_payment_paid()
    {
        TenureDebt[] debts = [Debt(1, 100, Today, charge: 1)];
        var (first, second) = (Payment(30), Payment(50));
        first.Settle(TenureKind.Residency, debts, null);
        second.Settle(TenureKind.Residency, debts, null);

        first.ReopenDebts(debts.Select(d => d.Debt));

        Assert.Equal((50, 50), (debts[0].Debt.PaidRials, debts[0].Debt.Open.Rials));
        Assert.Throws<InvalidOperationException>(() => debts[0].Debt.Reopen(Money.FromRials(51)));
        Assert.Throws<InvalidOperationException>(() => debts[0].Debt.Pay(Money.FromRials(51)));
    }

    [Fact]
    public void Cash_goes_to_the_cash_box_and_the_rest_to_the_bank_unless_told_otherwise()
    {
        Assert.Equal(MoneyAccountKind.CashBox, Payment(1, PaymentMethod.Cash).ReceivedIn);
        Assert.Equal(MoneyAccountKind.Bank, Payment(1, PaymentMethod.Card).ReceivedIn);
        Assert.Equal(MoneyAccountKind.Bank, BuildingHub.Domain.Payments.Payment.Create(Tenure, Today, Today, 1, PaymentMethod.Cash, MoneyAccountKind.Bank, null).Value.ReceivedIn);
    }

    [Fact]
    public void Wrong_values_are_told_by_field()
    {
        var errors = BuildingHub.Domain.Payments.Payment.Create(Tenure, Today.AddDays(1), Today, 0, (PaymentMethod)9, (MoneyAccountKind)9, new string('1', 101)).Errors;

        Assert.Equal(["paidOn", "amount", "method", "receivedIn", "reference"], errors.Select(e => e.Field));
    }

    private static Payment Payment(long rials, PaymentMethod method = PaymentMethod.BankTransfer) =>
        BuildingHub.Domain.Payments.Payment.Create(Tenure, Today, Today, rials, method, null, null).Value;

    private static TenureDebt Debt(
        long id,
        long rials,
        DateOnly due,
        long? charge = null,
        int position = 0,
        ObligationKind kind = ObligationKind.Charge,
        long? block = null,
        FundCode fund = FundCode.ResidentOperating)
    {
        var debt = (Obligation)Activator.CreateInstance(typeof(Obligation), nonPublic: true)!;
        Set(nameof(Obligation.Id), id);
        Set(nameof(Obligation.TenureId), Tenure);
        Set(nameof(Obligation.Kind), charge is null ? ObligationKind.Opening : kind);
        Set(nameof(Obligation.Fund), fund);
        Set(nameof(Obligation.AmountRials), rials);
        Set(nameof(Obligation.DueDate), due);
        return new TenureDebt(debt, charge, position, block);

        void Set(string property, object value) => typeof(Obligation).GetProperty(property)!.DeclaringType!.GetProperty(property)!.SetValue(debt, value);
    }
}
