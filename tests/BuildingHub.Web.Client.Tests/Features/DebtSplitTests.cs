using BuildingHub.Contracts.Payments;
using BuildingHub.Web.Client.Features.Payments;
using static BuildingHub.Web.Client.Tests.PaymentSamples;

namespace BuildingHub.Web.Client.Tests.Features;

/// <summary>What a payment pays of each debt, as the form shows it before the server does it (R-0010 FR-4, R-0011 FR-2).</summary>
public sealed class DebtSplitTests
{
    [Fact]
    public void The_oldest_debts_are_paid_first_and_the_rest_is_credit()
    {
        var split = new DebtSplit([AzarDebt, DeyDebt]);

        Assert.Equal([5_000_000, 1_000_000], split.Parts(6_000_000));
        Assert.Equal(0, split.Remainder(6_000_000));
        Assert.Equal(1_500_000, split.Remainder(10_000_000));
        Assert.Null(split.ToRequest());
    }

    [Fact]
    public void Debts_the_payer_named_come_first()
    {
        var split = new DebtSplit([AzarDebt, DeyDebt], [Dey]);

        Assert.Equal([Dey, Azar], split.Rows.Select(r => r.Debt.Debt));
        Assert.Equal([3_500_000, 500_000], split.Parts(4_000_000));
    }

    [Fact]
    public void A_debt_with_nothing_left_or_deactivated_takes_nothing()
    {
        var split = new DebtSplit(
            [AzarDebt with { Paid = 1_000_000, WrittenOff = 1_500_000, Moved = 2_500_000 }, DeyDebt with { Deactivation = new(TreasurySamples.Moment, null, "Old") }]);

        Assert.Empty(split.Rows);
        Assert.Equal(100, split.Remainder(100));
    }

    [Fact]
    public void The_manager_starts_from_the_automatic_split_and_two_debts_of_one_charge_stay_apart()
    {
        var moved = AzarDebt with { Debt = Azar with { MoveId = 9 } };
        var split = new DebtSplit([AzarDebt, moved]);
        split.SplitManually(6_000_000);
        Assert.Equal([5_000_000L, 1_000_000L], split.Rows.Select(r => r.Part));

        split.Rows[0].Part = 0;
        split.Rows[1].Part = 4_000_000;

        Assert.True(split.IsValid(6_000_000));
        Assert.Equal([new PaymentSplit(4_000_000, 201, null, 9)], split.ToRequest());
        Assert.False(split.IsValid(3_000_000));
        split.Rows[1].Part = 5_000_001;
        Assert.False(split.IsValid(6_000_000));
        split.Rows[1].Part = -1;
        Assert.False(split.IsValid(6_000_000));

        split.OldestFirst();
        Assert.Equal([5_000_000, 1_000_000], split.Parts(6_000_000));
    }
}
