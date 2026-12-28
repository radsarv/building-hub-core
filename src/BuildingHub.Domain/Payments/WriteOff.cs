using BuildingHub.Domain.Charges;
using BuildingHub.Domain.Common;
using BuildingHub.Domain.Ledger;
using BuildingHub.Domain.People;
using BuildingHub.Domain.Treasury;

namespace BuildingHub.Domain.Payments;

/// <summary>Debts of an ended tenure that the shortfall coverage reserve bears (<c>Payments.WriteOff</c>, R-0011 FR-7). The
/// reserve pays them to the funds they belong to, so only the reserve gets lower. It never changes; a wrong one is
/// reversed.</summary>
public sealed class WriteOff : TrackedEntity, ITenantOwned, ITreasuryRecord
{
    private const FundCode Reserve = FundCode.ShortfallCoverage;

    private readonly List<WriteOffPart> _parts = [];

    private WriteOff()
    {
    }

    /// <inheritdoc/>
    public long TenantId { get; private set; }

    public long TenureId { get; private set; }

    public DateOnly Date { get; private set; }

    /// <summary>Its entry; null only while the record is being saved, because the entry names the record.</summary>
    public long? JournalEntryId { get; private set; }

    public IReadOnlyCollection<WriteOffPart> Parts => _parts;

    public Money Amount => Money.Sum(_parts.Select(p => p.Amount));

    /// <summary>
    /// Writes <paramref name="amount"/> of the tenure's <paramref name="debts"/> off, the oldest first, and gives the entry. A
    /// debt the reserve is owed itself is simply lost to it; for any other its <paramref name="money"/> goes to the debt's fund,
    /// and no more than it has. Changes nothing when it is refused.
    /// </summary>
    public static Result<(WriteOff WriteOff, JournalEntryDraft Draft)> Of(
        TenureKind payer, long tenureId, DateOnly date, string reason, IEnumerable<TenureDebt> debts, Money amount, MoneyAtHand money)
    {
        ArgumentNullException.ThrowIfNull(money);
        var ordered = TenureDebt.InOrder(debts);
        if (!amount.IsPositive || ordered.Any(d => d.Debt.TenureId != tenureId))
        {
            throw new InvalidOperationException("An amount of debts of one tenure is written off.");
        }

        var parts = new List<(TenureDebt Owed, Money Amount)>();
        var left = amount;
        foreach (var owed in ordered.Where(d => d.Debt.Open.IsPositive))
        {
            var part = Money.Min(left, owed.Debt.Open);
            if (part.IsPositive)
            {
                parts.Add((owed, part));
                left -= part;
            }
        }

        if (left.IsPositive)
        {
            return new DomainError(PaymentErrors.MoreThanOpen, "amount");
        }

        if (Money.Sum(parts.Where(p => p.Owed.Debt.Fund != Reserve).Select(p => p.Amount)) > money.Of(Reserve))
        {
            return new DomainError(TreasuryErrors.BalanceTooLow, "amount");
        }

        var writeOff = new WriteOff { TenureId = tenureId, Date = date };
        var lines = new List<JournalLineDraft>();
        foreach (var (owed, part) in parts)
        {
            var debt = owed.Debt;
            debt.WriteOff(part);
            writeOff._parts.Add(WriteOffPart.Of(debt.Id, part));
            lines.Add(JournalLineDraft.Debit(ChartOfAccounts.WriteOffs, Reserve, part, blockId: owed.BlockId));
            lines.AddRange(money.Move(Reserve, debt.Fund, part, owed.BlockId));
            lines.Add(JournalLineDraft.Credit(ChartOfAccounts.ReceivableFrom(payer), debt.Fund, part, tenureId, blockId: owed.BlockId));
        }

        return Result.Success((writeOff, new JournalEntryDraft(date, JournalEntryKind.WriteOff, reason, JournalLineDraft.Merge(lines))));
    }

    /// <summary>Lets the tenure owe the debts again, when it is reversed. The caller posts the reversing entry.</summary>
    public void ReopenDebts(IEnumerable<Obligation> debts)
    {
        var byId = debts.ToDictionary(d => d.Id);
        foreach (var part in _parts)
        {
            byId[part.ObligationId].TakeBackWriteOff(part.Amount);
        }
    }

    public void PostedAs(long journalEntryId) => JournalEntryId = journalEntryId;
}

/// <summary>What was written off of one debt (<c>Payments.WriteOffPart</c>). It never changes.</summary>
public sealed class WriteOffPart : TrackedEntity, ITenantOwned
{
    private WriteOffPart()
    {
    }

    /// <inheritdoc/>
    public long TenantId { get; private set; }

    public long WriteOffId { get; private set; }

    public long ObligationId { get; private set; }

    /// <summary>Stored as a plain number so the database can sum it; use <see cref="Amount"/> in code.</summary>
    public long AmountRials { get; private set; }

    public Money Amount => Money.FromRials(AmountRials);

    internal static WriteOffPart Of(long obligationId, Money amount) => new() { ObligationId = obligationId, AmountRials = amount.Rials };
}
