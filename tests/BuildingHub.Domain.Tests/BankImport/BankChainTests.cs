using BuildingHub.Domain.BankImport;
using BuildingHub.Domain.Common;

namespace BuildingHub.Domain.Tests.BankImport;

/// <summary>The order of bank transactions and the gaps between them (R-0013 FR-9), and what makes two of them the
/// same (FR-4).</summary>
public sealed class BankChainTests
{
    private static readonly DateOnly Day = new(2026, 12, 20);

    [Fact]
    public void Balances_that_follow_have_no_gap_whatever_order_they_come_in()
    {
        var chain = Of(1000, In(1, 9, 500, 1300), Out(0, 10, 200, 800), In(2, 8, 100, 1400));
        Assert.Equal([800, 1300, 1400], chain.Movements.Select(m => m.Balance.Rials));
        Assert.Empty(chain.Gaps);
    }

    [Fact]
    public void A_gap_tells_between_what_and_how_much()
    {
        var chain = Of(1000, In(0, 9, 500, 1500), In(3, 9, 100, 1900));
        var gap = Assert.Single(chain.Gaps);
        Assert.Equal((Day, Day.AddDays(3)), (gap.Earlier!.Value.Date, gap.Later.Date));
        Assert.Equal((1500, 300), (gap.Expected.Rials, gap.Change.Rials));

        // The account was added with another balance.
        var first = Assert.Single(Of(900, In(0, 9, 500, 1500)).Gaps);
        Assert.Equal((null, 900, 100), (first.Earlier, first.Expected.Rials, first.Change.Rials));
        Assert.Empty(Of(0).Gaps);
    }

    [Fact]
    public void Within_a_day_the_balances_decide_and_not_the_times()
    {
        // Booked in another order than made, and two in one minute.
        var chain = Of(1000, Out(0, 15, 100, 900), Out(0, 5, 200, 700), In(0, 5, 50, 750));
        Assert.Equal([900, 700, 750], chain.Movements.Select(m => m.Balance.Rials));
        Assert.Empty(chain.Gaps);
    }

    [Fact]
    public void Money_that_comes_and_goes_back_the_same_day_makes_no_gap()
    {
        // From 1000 the early withdrawal leads on, and the deposit and its return are a detour back to 1000.
        var chain = Of(1000, Out(0, 8, 300, 700), In(0, 9, 500, 1500), Out(0, 10, 500, 1000), In(0, 11, 50, 750));
        Assert.Equal([1500, 1000, 700, 750], chain.Movements.Select(m => m.Balance.Rials));
        Assert.Empty(chain.Gaps);
    }

    [Fact]
    public void After_a_gap_the_chain_goes_on_with_what_follows_from_nothing_else()
    {
        var chain = Of(1000, In(0, 8, 10, 5020), In(0, 9, 10, 5010), In(0, 10, 5, 1005));
        Assert.Equal([1005, 5010, 5020], chain.Movements.Select(m => m.Balance.Rials));
        Assert.Equal(5010, Assert.Single(chain.Gaps).Later.Balance.Rials);
    }

    [Fact]
    public void Any_order_of_a_whole_chain_is_put_right()
    {
        var random = new Random(20270101);
        for (var round = 0; round < 200; round++)
        {
            var balance = 10_000L;
            var day = new HashSet<BankMovement>();
            for (var i = 0; i < 40; i++)
            {
                // Few different amounts, so balances repeat often.
                var deposit = balance < 2_000 || random.Next(2) == 0;
                var amount = 500 * random.Next(1, 4);
                var next = deposit ? balance + amount : balance - amount;
                if (day.Add(Movement(0, random.Next(24), deposit ? BankDirection.Deposit : BankDirection.Withdrawal, amount, next)))
                {
                    balance = next;
                }
            }

            var chain = BankChain.Of(day.Select(m => (m, (int?)null)), Money.FromRials(10_000));
            Assert.Empty(chain.Gaps);
            Assert.Equal(day, chain.Movements.ToHashSet());
            Assert.Equal(day.Count, chain.Movements.Count);
        }
    }

    /// <summary>A whole file of one day (NFR-1): nothing follows from anything; or every balance has a second way that leads far
    /// and does not come back.</summary>
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void A_hostile_day_takes_no_time(bool detours)
    {
        const int Third = 3_333;
        var day = detours
            ? Enumerable.Range(0, Third).SelectMany(i => new[]
            {
                Movement(0, 1, BankDirection.Deposit, 1, i + 1),
                Movement(0, 2, BankDirection.Deposit, 1_000_000 - i, 1_000_000),
                Movement(0, 3, BankDirection.Deposit, 1, 1_000_001 + i),
            })
            : Enumerable.Range(1, 3 * Third).Select(i => Movement(0, i % 24, BankDirection.Deposit, 1, 10L * i));
        var clock = System.Diagnostics.Stopwatch.StartNew();
        Assert.Equal(3 * Third, BankChain.Of(day.Select(m => (m, (int?)null)), Money.Zero).Movements.Count);
        Assert.True(clock.Elapsed < TimeSpan.FromSeconds(5), clock.Elapsed.ToString());
    }

    [Fact]
    public void The_same_minute_and_values_are_the_same_transaction()
    {
        var withSeconds = new BankMovement(Day, new TimeOnly(9, 41, 59), BankDirection.Deposit, Money.FromRials(5), Money.FromRials(9));
        Assert.Equal(new BankMovement(Day, new TimeOnly(9, 41), BankDirection.Deposit, Money.FromRials(5), Money.FromRials(9)), withSeconds);
        Assert.NotEqual(new BankMovement(Day, new TimeOnly(9, 42), BankDirection.Deposit, Money.FromRials(5), Money.FromRials(9)), withSeconds);
    }

    [Fact]
    public void What_a_statement_tells_is_normalised_and_fits()
    {
        var details = BankDetails.Of(7, "  كارت   به كارت ", "۶۰۳۷۹۹۱۲۳۴۵۶۷۸۹۰.", "123", " ");
        Assert.Equal(("کارت به کارت", "6037991234567890", "6037991234567890", "123", null), (details.Description, details.Counterparty, details.CounterpartyKey, details.SerialNumber, details.DepositId));

        // Neither a number nor a name; and longer than a field.
        var odd = BankDetails.Of(0, new string('آ', 500), "12", null, null);
        Assert.Equal((BankDetails.DescriptionMaxLength, "12", null), (odd.Description!.Length, odd.Counterparty, odd.CounterpartyKey));
        Assert.True(BankDetails.Of(0, null, " ", "", null).IsEmpty);
    }

    [Fact]
    public void What_the_manager_typed_is_checked()
    {
        var bad = new BankMovement(Day, new TimeOnly(9, 0), (BankDirection)9, Money.Zero, Money.FromRials(-1));
        Assert.Equal(["direction", "amount", "balance", "counterparty", "description"], BankTransaction.Typed(1, bad, "12", new string('a', 301)).Errors.Select(e => e.Field));
        var good = BankTransaction.Typed(1, In(0, 9, 5, 5), "مینا فرضی", " ").Value;
        Assert.Equal(("مینا فرضی", null, BankTransactionSource.Manual), (good.Counterparty, good.Description, good.Source));
        Assert.Throws<InvalidOperationException>(() => BankTransaction.FromStatement(1, In(0, 9, 5, 5), BankDetails.Of(0, "x", null, null, null), 1).Uncomplete());
    }

    private static BankChain Of(long opening, params BankMovement[] movements) =>
        BankChain.Of(movements.Select(m => (m, (int?)null)), Money.FromRials(opening));

    private static BankMovement In(int day, int hour, long amount, long balance) => Movement(day, hour, BankDirection.Deposit, amount, balance);

    private static BankMovement Out(int day, int hour, long amount, long balance) => Movement(day, hour, BankDirection.Withdrawal, amount, balance);

    private static BankMovement Movement(int day, int hour, BankDirection direction, long amount, long balance) =>
        new(Day.AddDays(day), new TimeOnly(hour, 0), direction, Money.FromRials(amount), Money.FromRials(balance));
}
