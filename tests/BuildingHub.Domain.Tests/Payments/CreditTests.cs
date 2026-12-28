using BuildingHub.Domain.Charges;
using BuildingHub.Domain.Common;
using BuildingHub.Domain.Ledger;
using BuildingHub.Domain.Payments;
using BuildingHub.Domain.People;
using BuildingHub.Domain.Treasury;

namespace BuildingHub.Domain.Tests.Payments;

/// <summary>What credit pays, and the entries of its uses, without the database (R-0011 FR-3 to FR-5).</summary>
public sealed class CreditTests
{
    internal const long Holder = 5;
    private const FundCode Operating = FundCode.ResidentOperating;
    private const FundCode Buffer = FundCode.ShortfallCoverage;

    private static readonly DateOnly Today = new(2026, 12, 21);

    [Fact]
    [Trait("AC", "R-0011.AC-1")]
    public void Credit_pays_part_of_a_larger_debt()
    {
        var debt = Debt(1, 800_000, Today);

        var (application, draft) = Use([debt], Credit((Operating, 500_000)), Money())!.Value;

        Assert.Equal((500_000, 300_000), (application.Amount.Rials, debt.Debt.Open.Rials));
        Assert.Equal((JournalEntryKind.CreditApplication, Today), (draft.Kind, draft.Date));
        Assert.Equal(["D 2100 ResidentOperating 500000 t5", "C 1200 ResidentOperating 500000 t5"], draft.Lines.Select(Text));
        Assert.Empty(draft.Validate());
    }

    [Fact]
    public void Debts_of_the_fund_that_holds_the_credit_come_first_and_the_money_goes_along_for_the_others()
    {
        // The buffer debt is the oldest, but belongs to another fund.
        TenureDebt[] debts = [Debt(1, 100, Today.AddDays(-9), Buffer, block: 3), Debt(2, 200, Today), Debt(3, 200, Today.AddDays(-1))];

        var (application, draft) = Use(debts, Credit((Operating, 450)), Money(bank: 30, cash: 1_000))!.Value;

        Assert.Equal([(3, 200), (2, 200), (1, 50)], application.Parts.Select(p => (p.ObligationId, p.AmountRials)));
        Assert.Equal(
            [
                "D 1100 ShortfallCoverage 30 b3", "D 1110 ShortfallCoverage 20 b3", "D 2100 ResidentOperating 450 t5",
                "C 1100 ResidentOperating 30", "C 1110 ResidentOperating 20", "C 1200 ResidentOperating 400 t5", "C 1200 ShortfallCoverage 50 t5 b3",
            ],
            draft.Lines.Select(Text));
        Assert.Empty(draft.Validate());
    }

    [Fact]
    public void Credit_of_several_funds_each_pays_its_own_fund_first()
    {
        TenureDebt[] debts = [Debt(1, 100, Today, Buffer), Debt(2, 100, Today)];

        var (application, _) = Use(debts, Credit((Operating, 60), (Buffer, 130)), Money(bank: 1_000))!.Value;

        Assert.Equal([(1, Buffer, 100), (2, Operating, 60)], application.Parts.Take(2).Select(p => (p.ObligationId, p.CreditFund, p.AmountRials)));
        Assert.Equal(160, application.Amount.Rials);
    }

    [Fact]
    public void Money_of_the_other_fund_of_credit_goes_along_only_as_far_as_it_is_there()
    {
        TenureDebt[] debts = [Debt(1, 100, Today, Buffer)];
        var few = new MoneyAtHand(new Dictionary<FundCode, long> { [Operating] = -500 }, new Dictionary<FundCode, long> { [Operating] = 40 });

        Assert.Equal(40, Use(debts, Credit((Operating, 100)), few)!.Value.Application.Amount.Rials);
        Assert.Equal((0, 40), (few.Of(Operating).Rials, few.Of(Buffer).Rials));
        Assert.Null(Use(debts, Credit((Operating, 60)), few));
    }

    [Fact]
    public void No_more_than_asked_is_used_and_nothing_without_credit_or_debts()
    {
        var debt = Debt(1, 100, Today);

        Assert.Equal(30, Use([debt], Credit((Operating, 90)), Money(), 30)!.Value.Application.Amount.Rials);
        Assert.Equal(70, debt.Debt.Open.Rials);
        Assert.Null(Use([debt], Credit(), Money()));
        Assert.Null(Use([debt], Credit((Operating, -10)), Money()));
        Assert.Null(Use([], Credit((Operating, 90)), Money()));
        Assert.Throws<InvalidOperationException>(() => CreditApplication.Use(TenureKind.Residency, Holder + 1, Today, [debt], Credit((Operating, 1)), Money()));
    }

    [Fact]
    public void Taking_a_use_back_opens_its_debts()
    {
        TenureDebt[] debts = [Debt(1, 100, Today), Debt(2, 100, Today)];
        var (application, _) = Use(debts, Credit((Operating, 150)), Money())!.Value;

        application.ReopenDebts(debts.Select(d => d.Debt));

        Assert.All(debts, d => Assert.Equal(100, d.Debt.Open.Rials));
    }

    [Fact]
    public void A_refund_leaves_the_fund_that_held_the_credit()
    {
        var refund = Refund.Create(Holder, Today, Today, 700, FundCode.Owner, MoneyAccountKind.CashBox).Value;

        var draft = refund.Draft(TenureKind.Ownership, null);

        Assert.Equal((JournalEntryKind.Refund, ""), (draft.Kind, draft.Description));
        Assert.Equal(["D 2110 Owner 700 t5", "C 1110 Owner 700"], draft.Lines.Select(Text));
        Assert.Empty(draft.Validate());
        Assert.Equal(["date", "amount", "paidFrom"], Refund.Create(Holder, Today.AddDays(1), Today, 0, FundCode.Owner, (MoneyAccountKind)9).Errors.Select(e => e.Field));
    }

    [Fact]
    public void A_transfer_between_owner_and_resident_takes_the_money_to_the_other_fund()
    {
        var (owner, resident) = (Ownership(1, 10), Residency(2, 10));

        var (transfer, draft) = CreditTransfer.Move(owner, resident, FundCode.Owner, Rials(500), new MoneyAtHand(new Dictionary<FundCode, long> { [FundCode.Owner] = 500 }, new Dictionary<FundCode, long>()), Today, "Asked").Value;

        Assert.Equal((FundCode.Owner, Operating), (transfer.FromFund, transfer.ToFund));
        Assert.Equal(["D 2110 Owner 500 t1", "D 1100 ResidentOperating 500", "C 1100 Owner 500", "C 2100 ResidentOperating 500 t2"], draft.Lines.Select(Text));
        Assert.Empty(draft.Validate());
        var refused = CreditTransfer.Move(owner, resident, FundCode.Owner, Rials(500), Money(), Today, "Asked");
        Assert.Equal((TreasuryErrors.BalanceTooLow, "amount"), (refused.Errors[0].Code, refused.Errors[0].Field));
    }

    [Fact]
    public void A_transfer_between_tenures_of_one_kind_stays_in_its_fund_without_money()
    {
        var (transfer, draft) = CreditTransfer.Move(Residency(1, 10), Residency(2, 10), Buffer, Rials(500), Money(), Today, "Moved").Value;

        Assert.Equal((Buffer, Buffer), (transfer.FromFund, transfer.ToFund));
        Assert.Equal(["D 2100 ShortfallCoverage 500 t1", "C 2100 ShortfallCoverage 500 t2"], draft.Lines.Select(Text));
    }

    [Fact]
    public void Only_tenures_of_exactly_the_same_known_people_are_the_same()
    {
        Assert.True(Ownership(1, 10, 11).HasSamePeople(Ownership(2, 11, 10)));
        Assert.True(Ownership(1, 10).HasSamePeople(Residency(2, 10)));
        Assert.False(Ownership(1, 10, 11).HasSamePeople(Residency(2, 10)));
        Assert.False(Residency(1, 10).HasSamePeople(Ownership(2, 10, 11)));
        Assert.False(Residency(1, null).HasSamePeople(Residency(2, null)));
        Assert.Throws<InvalidOperationException>(() => CreditTransfer.Move(Residency(1, 10), Residency(2, 11), Operating, Rials(1), Money(), Today, "Asked"));
    }

    private static (CreditApplication Application, JournalEntryDraft Draft)? Use(
        IEnumerable<TenureDebt> debts, Dictionary<FundCode, Money> credit, MoneyAtHand money, long? most = null) =>
        CreditApplication.Use(TenureKind.Residency, Holder, Today, debts, credit, money, most is { } rials ? Rials(rials) : null);

    private static Dictionary<FundCode, Money> Credit(params (FundCode Fund, long Rials)[] credit) => credit.ToDictionary(c => c.Fund, c => Rials(c.Rials));

    /// <summary>What the resident operating fund has.</summary>
    private static MoneyAtHand Money(long bank = 0, long cash = 0) =>
        new(new Dictionary<FundCode, long> { [Operating] = bank }, new Dictionary<FundCode, long> { [Operating] = cash });

    internal static Money Rials(long rials) => BuildingHub.Domain.Common.Money.FromRials(rials);

    internal static string Text(JournalLineDraft line) =>
        $"{(line.IsDebit ? 'D' : 'C')} {line.AccountCode} {line.Fund} {line.Amount.Rials}{(line.TenureId is { } t ? $" t{t}" : "")}{(line.BlockId is { } b ? $" b{b}" : "")}";

    private static Tenure Ownership(long id, params long[] people) =>
        WithId(Tenure.CreateOwnership(id, Today, null, [.. people.Select(p => new CoOwnerShare(p, 100m / people.Length))]).Value, id);

    private static Tenure Residency(long id, long? contact) => WithId(Tenure.CreateResidency(id, Today, null, contact).Value, id);

    internal static TenureDebt Debt(long id, long rials, DateOnly due, FundCode fund = Operating, long? block = null)
    {
        var debt = WithId((Obligation)Activator.CreateInstance(typeof(Obligation), nonPublic: true)!, id);
        Set(debt, nameof(Obligation.TenureId), Holder);
        Set(debt, nameof(Obligation.Fund), fund);
        Set(debt, nameof(Obligation.AmountRials), rials);
        Set(debt, nameof(Obligation.DueDate), due);
        return new TenureDebt(debt, 1, (int)id, block);
    }

    internal static T WithId<T>(T entity, long id)
        where T : TrackedEntity
    {
        Set(entity, nameof(TrackedEntity.Id), id);
        return entity;
    }

    private static void Set<T>(T entity, string property, object value)
        where T : class => typeof(T).GetProperty(property)!.DeclaringType!.GetProperty(property)!.SetValue(entity, value);
}
