using BuildingHub.Domain.Common;
using BuildingHub.Domain.Ledger;
using BuildingHub.Domain.People;
using BuildingHub.Domain.Treasury;

namespace BuildingHub.Domain.Payments;

/// <summary>What the funds have in the bank and in the cash box. Credit that leaves its fund takes its money along, from the
/// bank first and then from the cash box, and no more than the fund has there.</summary>
public sealed class MoneyAtHand
{
    private static readonly string[] Accounts = [ChartOfAccounts.Bank, ChartOfAccounts.CashBox];

    private readonly Dictionary<(string Account, FundCode Fund), Money> _left;

    public MoneyAtHand(IReadOnlyDictionary<FundCode, long> bank, IReadOnlyDictionary<FundCode, long> cashBox) =>
        _left = bank.Select(b => (Key: (ChartOfAccounts.Bank, b.Key), b.Value))
            .Concat(cashBox.Select(c => (Key: (ChartOfAccounts.CashBox, c.Key), c.Value)))
            .ToDictionary(m => m.Key, m => Money.FromRials(m.Value));

    /// <summary>What <paramref name="fund"/> can give.</summary>
    public Money Of(FundCode fund) => Money.Sum(Accounts.Select(a => Left(a, fund)));

    /// <summary>Moves money between two funds and gives the lines; none within one fund.</summary>
    internal IEnumerable<JournalLineDraft> Move(FundCode from, FundCode to, Money amount, long? toBlockId = null)
    {
        var lines = new List<JournalLineDraft>();
        if (from == to)
        {
            return lines;
        }

        if (amount > Of(from))
        {
            throw new InvalidOperationException("A fund gives no more than it has.");
        }

        foreach (var account in Accounts)
        {
            var part = Money.Min(amount, Left(account, from));
            if (part.IsPositive)
            {
                _left[(account, from)] -= part;
                _left[(account, to)] = _left.GetValueOrDefault((account, to)) + part;
                amount -= part;
                lines.Add(JournalLineDraft.Debit(account, to, part, blockId: toBlockId));
                lines.Add(JournalLineDraft.Credit(account, from, part));
            }
        }

        return lines;
    }

    private Money Left(string account, FundCode fund) => Money.Max(Money.Zero, _left.GetValueOrDefault((account, fund)));
}

/// <summary>Credit of a tenure used for its open debts (<c>Payments.CreditApplication</c>, R-0011 FR-3). Like a payment it is
/// posted in the transaction that records it, never changes, and is taken back by a reversing entry.</summary>
public sealed class CreditApplication : TrackedEntity, ITenantOwned, ITreasuryRecord
{
    private readonly List<CreditApplicationPart> _parts = [];

    private CreditApplication()
    {
    }

    /// <inheritdoc/>
    public long TenantId { get; private set; }

    public long TenureId { get; private set; }

    public DateOnly Date { get; private set; }

    /// <summary>Its entry; null only while the record is being saved, because the entry names the record.</summary>
    public long? JournalEntryId { get; private set; }

    public IReadOnlyCollection<CreditApplicationPart> Parts => _parts;

    public Money Amount => Money.Sum(_parts.Select(p => p.Amount));

    /// <summary>
    /// Pays the tenure's <paramref name="debts"/> from its <paramref name="credit"/>, up to <paramref name="most"/>: first the
    /// debts of the fund that holds the credit and then those of other funds, the oldest first each time. Credit pays a debt of
    /// another fund only as far as <paramref name="money"/> of its own fund goes along. Null when nothing could be paid.
    /// </summary>
    public static (CreditApplication Application, JournalEntryDraft Draft)? Use(
        TenureKind payer,
        long tenureId,
        DateOnly date,
        IEnumerable<TenureDebt> debts,
        IReadOnlyDictionary<FundCode, Money> credit,
        MoneyAtHand money,
        Money? most = null)
    {
        ArgumentNullException.ThrowIfNull(credit);
        ArgumentNullException.ThrowIfNull(money);
        var ordered = TenureDebt.InOrder(debts);
        if (ordered.Any(d => d.Debt.TenureId != tenureId))
        {
            throw new InvalidOperationException("Credit pays debts of its own tenure.");
        }

        var application = new CreditApplication { TenureId = tenureId, Date = date };
        var left = credit.ToDictionary();
        var budget = most ?? Money.Sum(credit.Values.Where(c => c.IsPositive));
        var lines = new List<JournalLineDraft>();
        foreach (var debt in ordered)
        {
            Pay(debt, debt.Debt.Fund);
        }

        foreach (var debt in ordered)
        {
            foreach (var fund in credit.Keys.Where(f => f != debt.Debt.Fund).Order())
            {
                Pay(debt, fund);
            }
        }

        return application._parts.Count == 0
            ? null
            : (application, new JournalEntryDraft(date, JournalEntryKind.CreditApplication, "", Merge(lines)));

        void Pay(TenureDebt owed, FundCode fund)
        {
            var debt = owed.Debt;
            var part = Money.Min(budget, Money.Min(left.GetValueOrDefault(fund), debt.Open));
            if (fund != debt.Fund)
            {
                part = Money.Min(part, money.Of(fund));
            }

            if (!part.IsPositive)
            {
                return;
            }

            debt.Pay(part);
            left[fund] -= part;
            budget -= part;
            application._parts.Add(CreditApplicationPart.Of(debt.Id, fund, part));
            lines.Add(JournalLineDraft.Debit(ChartOfAccounts.AdvancesFrom(payer), fund, part, tenureId));
            lines.AddRange(money.Move(fund, debt.Fund, part, owed.BlockId));
            lines.Add(JournalLineDraft.Credit(ChartOfAccounts.ReceivableFrom(payer), debt.Fund, part, tenureId, blockId: owed.BlockId));
        }
    }

    /// <summary>Opens the debts it had paid again, when it is reversed. The caller posts the reversing entry.</summary>
    public void ReopenDebts(IEnumerable<Charges.Obligation> debts)
    {
        var byId = debts.ToDictionary(d => d.Id);
        foreach (var part in _parts)
        {
            byId[part.ObligationId].Reopen(part.Amount);
        }
    }

    public void PostedAs(long journalEntryId) => JournalEntryId = journalEntryId;

    /// <summary>One line for each account, fund and block on each side, debits first.</summary>
    private static List<JournalLineDraft> Merge(List<JournalLineDraft> lines) =>
    [
        .. lines.GroupBy(l => l with { Amount = Money.Zero })
            .Select(g => g.Key with { Amount = Money.Sum(g.Select(l => l.Amount)) })
            .OrderByDescending(l => l.IsDebit).ThenBy(l => l.AccountCode, StringComparer.Ordinal).ThenBy(l => l.Fund).ThenBy(l => l.BlockId),
    ];
}

/// <summary>What credit of one fund paid of one debt (<c>Payments.CreditApplicationPart</c>). It never changes.</summary>
public sealed class CreditApplicationPart : TrackedEntity, ITenantOwned
{
    private CreditApplicationPart()
    {
    }

    /// <inheritdoc/>
    public long TenantId { get; private set; }

    public long ApplicationId { get; private set; }

    public long ObligationId { get; private set; }

    /// <summary>The fund that held the credit; the debt may belong to another.</summary>
    public FundCode CreditFund { get; private set; }

    /// <summary>Stored as a plain number so the database can sum it; use <see cref="Amount"/> in code.</summary>
    public long AmountRials { get; private set; }

    public Money Amount => Money.FromRials(AmountRials);

    internal static CreditApplicationPart Of(long obligationId, FundCode creditFund, Money amount) =>
        new() { ObligationId = obligationId, CreditFund = creditFund, AmountRials = amount.Rials };
}

/// <summary>Credit paid back to its payer (<c>Payments.Refund</c>, R-0011 FR-4), from one fund. The manager makes the transfer
/// themselves; its fee is an expense. It never changes; a wrong one is reversed.</summary>
public sealed class Refund : TrackedEntity, ITenantOwned, ITreasuryRecord
{
    private Refund()
    {
    }

    /// <inheritdoc/>
    public long TenantId { get; private set; }

    public long TenureId { get; private set; }

    public DateOnly Date { get; private set; }

    /// <summary>The fund that held the credit.</summary>
    public FundCode Fund { get; private set; }

    public MoneyAccountKind PaidFrom { get; private set; }

    /// <summary>Stored as a plain number so the database can sum it; use <see cref="Amount"/> in code.</summary>
    public long AmountRials { get; private set; }

    /// <summary>The transfer's receipt or a signed note.</summary>
    public long? FileId { get; private set; }

    /// <summary>Its entry; null only while the record is being saved, because the entry names the record.</summary>
    public long? JournalEntryId { get; private set; }

    public Money Amount => Money.FromRials(AmountRials);

    /// <summary>Checks what does not need the database.</summary>
    public static Result<Refund> Create(long tenureId, DateOnly date, DateOnly today, long rials, FundCode fund, MoneyAccountKind paidFrom)
    {
        var errors = new List<DomainError>();
        TreasuryRules.CheckDayAndAmount(date, today, rials, errors);
        if (!Enum.IsDefined(paidFrom))
        {
            errors.Add(new DomainError(TextRules.InvalidFormat, "paidFrom"));
        }

        return errors.Count > 0
            ? Result.Failure<Refund>(errors)
            : new Refund { TenureId = tenureId, Date = date, AmountRials = rials, Fund = fund, PaidFrom = paidFrom };
    }

    public JournalEntryDraft Draft(TenureKind payer, string? note) => new(
        Date,
        JournalEntryKind.Refund,
        note ?? "",
        [JournalLineDraft.Debit(ChartOfAccounts.AdvancesFrom(payer), Fund, Amount, TenureId), JournalLineDraft.Credit(PaidFrom.LedgerAccount(), Fund, Amount)]);

    public void Attach(long fileId) => FileId = fileId;

    public void PostedAs(long journalEntryId) => JournalEntryId = journalEntryId;
}

/// <summary>Credit moved to another tenure of the same people (<c>Payments.CreditTransfer</c>, R-0011 FR-5). Between an owner
/// and a resident it changes its fund too, and its money goes along. It never changes; a wrong one is reversed.</summary>
public sealed class CreditTransfer : TrackedEntity, ITenantOwned, ITreasuryRecord
{
    private CreditTransfer()
    {
    }

    /// <inheritdoc/>
    public long TenantId { get; private set; }

    public long FromTenureId { get; private set; }

    public long ToTenureId { get; private set; }

    public DateOnly Date { get; private set; }

    /// <summary>The fund that held the credit.</summary>
    public FundCode FromFund { get; private set; }

    /// <summary>The fund that holds it now.</summary>
    public FundCode ToFund { get; private set; }

    /// <summary>Stored as a plain number so the database can sum it; use <see cref="Amount"/> in code.</summary>
    public long AmountRials { get; private set; }

    /// <summary>Its entry; null only while the record is being saved, because the entry names the record.</summary>
    public long? JournalEntryId { get; private set; }

    public Money Amount => Money.FromRials(AmountRials);

    /// <summary>The transfer and its entry, or an error when the fund does not have the money that has to go along.</summary>
    public static Result<(CreditTransfer Transfer, JournalEntryDraft Draft)> Move(
        Tenure from, Tenure to, FundCode fund, Money amount, MoneyAtHand money, DateOnly date, string reason)
    {
        ArgumentNullException.ThrowIfNull(from);
        ArgumentNullException.ThrowIfNull(to);
        ArgumentNullException.ThrowIfNull(money);
        if (from.Id == to.Id || !from.HasSamePeople(to))
        {
            throw new InvalidOperationException("Credit moves between two tenures of the same people.");
        }

        var target = from.Kind == to.Kind ? fund : ChartOfAccounts.FundOf(to.Kind);
        if (target != fund && money.Of(fund) < amount)
        {
            return new DomainError(TreasuryErrors.BalanceTooLow, "amount");
        }

        return Result.Success((
            new CreditTransfer { FromTenureId = from.Id, ToTenureId = to.Id, Date = date, FromFund = fund, ToFund = target, AmountRials = amount.Rials },
            new JournalEntryDraft(date, JournalEntryKind.CreditTransfer, reason,
            [
                JournalLineDraft.Debit(ChartOfAccounts.AdvancesFrom(from.Kind), fund, amount, from.Id),
                .. money.Move(fund, target, amount),
                JournalLineDraft.Credit(ChartOfAccounts.AdvancesFrom(to.Kind), target, amount, to.Id),
            ])));
    }

    public void PostedAs(long journalEntryId) => JournalEntryId = journalEntryId;
}
