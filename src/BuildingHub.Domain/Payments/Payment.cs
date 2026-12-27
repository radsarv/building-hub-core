using BuildingHub.Domain.Common;
using BuildingHub.Domain.Ledger;
using BuildingHub.Domain.People;
using BuildingHub.Domain.Treasury;

namespace BuildingHub.Domain.Payments;

public enum PaymentMethod
{
    BankTransfer,

    /// <summary>From card to card.</summary>
    Card,
    Cash,
}

/// <summary>Money received from a tenure (<c>Payments.Payment</c>, R-0011 FR-1): every rial settles a debt or is held as the
/// tenure's credit. It is posted in the transaction that records it and never changes; a wrong one is reversed, which its
/// journal entry shows, and its allocations stay as they were (R-0010 FR-8).</summary>
public sealed class Payment : TrackedEntity, ITenantOwned, ITreasuryRecord
{
    public const int ReferenceMaxLength = 100;

    private readonly List<PaymentAllocation> _allocations = [];

    private Payment()
    {
    }

    /// <inheritdoc/>
    public long TenantId { get; private set; }

    public long TenureId { get; private set; }

    /// <summary>The day it was paid. Its entry has a later one when that year was closed.</summary>
    public DateOnly PaidOn { get; private set; }

    public PaymentMethod Method { get; private set; }

    /// <summary>Where the money came in.</summary>
    public MoneyAccountKind ReceivedIn { get; private set; }

    /// <summary>Stored as a plain number so the database can sum it; use <see cref="Amount"/> in code.</summary>
    public long AmountRials { get; private set; }

    /// <summary>What was left after the debts and became credit; see <see cref="AmountRials"/>.</summary>
    public long CreditRials { get; private set; }

    /// <summary>The fund that holds the credit (R-0011 FR-2); null without one.</summary>
    public FundCode? CreditFund { get; private set; }

    /// <summary>The bank's reference, as the payer or the statement has it.</summary>
    public string? Reference { get; private set; }

    public long? ReceiptFileId { get; private set; }

    /// <summary>The claim it was approved from, which has the receipt; null for one the manager recorded.</summary>
    public long? ClaimId { get; private set; }

    /// <summary>Its entry; null only while the record is being saved, because the entry names the record.</summary>
    public long? JournalEntryId { get; private set; }

    public IReadOnlyCollection<PaymentAllocation> Allocations => _allocations;

    public Money Amount => Money.FromRials(AmountRials);

    public Money Credit => Money.FromRials(CreditRials);

    /// <summary>Checks what does not need the database. Cash goes to the cash box and everything else to the bank, unless
    /// <paramref name="receivedIn"/> says otherwise.</summary>
    public static Result<Payment> Create(
        long tenureId, DateOnly paidOn, DateOnly today, long rials, PaymentMethod method, MoneyAccountKind? receivedIn, string? reference)
    {
        var errors = CheckReceived(paidOn, today, rials, method);
        var into = receivedIn ?? (method == PaymentMethod.Cash ? MoneyAccountKind.CashBox : MoneyAccountKind.Bank);
        if (!Enum.IsDefined(into))
        {
            errors.Add(new DomainError(TextRules.InvalidFormat, "receivedIn"));
        }

        var text = TextRules.OptionalText(reference, ReferenceMaxLength, "reference", errors);
        return errors.Count > 0
            ? Result.Failure<Payment>(errors)
            : new Payment
            {
                TenureId = tenureId,
                PaidOn = paidOn,
                AmountRials = rials,
                Method = method,
                ReceivedIn = into,
                Reference = text,
            };
    }

    /// <summary>What a payment and a claim check alike.</summary>
    internal static List<DomainError> CheckReceived(DateOnly paidOn, DateOnly today, long rials, PaymentMethod method)
    {
        var errors = new List<DomainError>();
        if (paidOn > today)
        {
            errors.Add(new DomainError(PeopleErrors.OutOfRange, "paidOn"));
        }

        TreasuryRules.CheckAmount(rials, "amount", errors);
        if (!Enum.IsDefined(method))
        {
            errors.Add(new DomainError(TextRules.InvalidFormat, "method"));
        }

        return errors;
    }

    /// <summary>
    /// Pays the tenure's <paramref name="debts"/> (R-0010 FR-4) and keeps the rest as credit. Without
    /// <paramref name="parts"/> the debts <paramref name="first"/> names come first and then the oldest; with them each names
    /// what it pays, and an empty list makes all of it credit. Changes nothing when there are errors.
    /// </summary>
    public IReadOnlyList<DomainError> Settle(TenureKind payer, IEnumerable<TenureDebt> debts, IReadOnlyList<PaymentPart>? parts, IEnumerable<DebtKey>? first = null)
    {
        var ordered = TenureDebt.InOrder(debts);
        if (_allocations.Count > 0 || ordered.Any(d => d.Debt.TenureId != TenureId))
        {
            throw new InvalidOperationException("A payment settles debts of its own tenure, once.");
        }

        if (parts is null)
        {
            var meant = first?.ToHashSet() ?? [];
            Pay(Amount, ordered.OrderByDescending(d => meant.Contains(d.Key)));
        }
        else
        {
            var errors = Check(ordered, parts);
            if (errors.Count > 0)
            {
                return errors;
            }

            foreach (var part in parts)
            {
                Pay(Money.FromRials(part.Rials), ordered.Where(part.IsFor));
            }
        }

        CreditRials = (Amount - Money.Sum(_allocations.Select(a => a.Amount))).Rials;
        CreditFund = Credit.IsPositive ? ChartOfAccounts.FundOf(payer) : null;
        return [];
    }

    /// <summary>The entry of the standard table: the money by fund and block of the debts it paid against the tenure's
    /// receivables, and the credit against its advances. <paramref name="debts"/> are the ones it settled.</summary>
    public JournalEntryDraft Draft(TenureKind payer, IEnumerable<TenureDebt> debts, DateOnly entryDate, string? note)
    {
        var blocks = debts.ToDictionary(d => d.Debt.Id);
        var paid = _allocations.Select(a => (Debt: blocks[a.ObligationId], a.Amount))
            .GroupBy(a => (a.Debt.Debt.Fund, a.Debt.BlockId), a => a.Amount)
            .Select(g => (g.Key.Fund, g.Key.BlockId, Amount: Money.Sum(g)))
            .OrderBy(g => g.Fund).ThenBy(g => g.BlockId)
            .ToList();
        var received = CreditFund is { } fund ? paid.Append((Fund: fund, BlockId: null, Amount: Credit)) : paid;
        var debits = received
            .GroupBy(r => (r.Fund, r.BlockId), r => r.Amount)
            .Select(g => JournalLineDraft.Debit(ReceivedIn.LedgerAccount(), g.Key.Fund, Money.Sum(g), blockId: g.Key.BlockId));
        var credits = paid.Select(p => JournalLineDraft.Credit(ChartOfAccounts.ReceivableFrom(payer), p.Fund, p.Amount, TenureId, blockId: p.BlockId));
        if (CreditFund is { } holder)
        {
            credits = credits.Append(JournalLineDraft.Credit(ChartOfAccounts.AdvancesFrom(payer), holder, Credit, TenureId));
        }

        return new JournalEntryDraft(entryDate, JournalEntryKind.Payment, note ?? "", [.. debits, .. credits]);
    }

    /// <summary>Opens the debts it had paid again, when it is reversed (R-0010 FR-8). The caller posts the reversing
    /// entry.</summary>
    public void ReopenDebts(IEnumerable<Charges.Obligation> debts)
    {
        var byId = debts.ToDictionary(d => d.Id);
        foreach (var allocation in _allocations)
        {
            byId[allocation.ObligationId].Reopen(allocation.Amount);
        }
    }

    public void Attach(long receiptFileId) => ReceiptFileId = receiptFileId;

    public void ApprovedFrom(long claimId) => ClaimId = claimId;

    public void PostedAs(long journalEntryId) => JournalEntryId = journalEntryId;

    private void Pay(Money amount, IEnumerable<TenureDebt> debts)
    {
        foreach (var debt in debts.Select(d => d.Debt).Where(d => d.Open.IsPositive))
        {
            if (!amount.IsPositive)
            {
                return;
            }

            var part = Money.Min(amount, debt.Open);
            debt.Pay(part);
            _allocations.Add(PaymentAllocation.Of(debt.Id, part));
            amount -= part;
        }
    }

    private List<DomainError> Check(IReadOnlyList<TenureDebt> debts, IReadOnlyList<PaymentPart> parts)
    {
        var errors = new List<DomainError>();
        var seen = new HashSet<(long?, long?)>();
        foreach (var (i, part) in parts.Index())
        {
            var before = errors.Count;
            TreasuryRules.CheckAmount(part.Rials, $"split[{i}].amount", errors);
            var named = debts.Where(part.IsFor).ToList();
            if (named.Count == 0)
            {
                errors.Add(new DomainError(PeopleErrors.UnknownReference, $"split[{i}]"));
            }
            else if (!seen.Add((part.ChargeId, part.OpeningDebtId)))
            {
                errors.Add(new DomainError(PeopleErrors.Duplicate, $"split[{i}]"));
            }
            else if (errors.Count == before && Money.FromRials(part.Rials) > Money.Sum(named.Select(d => d.Debt.Open)))
            {
                errors.Add(new DomainError(PaymentErrors.MoreThanOpen, $"split[{i}].amount"));
            }
        }

        if (errors.Count == 0 && Money.Sum(parts.Select(p => Money.FromRials(p.Rials))) > Amount)
        {
            errors.Add(new DomainError(PaymentErrors.SplitExceedsAmount, "split"));
        }

        return errors;
    }
}

/// <summary>What a payment paid of one debt (<c>Payments.PaymentAllocation</c>). It never changes.</summary>
public sealed class PaymentAllocation : TrackedEntity, ITenantOwned
{
    private PaymentAllocation()
    {
    }

    /// <inheritdoc/>
    public long TenantId { get; private set; }

    public long PaymentId { get; private set; }

    public long ObligationId { get; private set; }

    /// <summary>Stored as a plain number so the database can sum it; use <see cref="Amount"/> in code.</summary>
    public long AmountRials { get; private set; }

    public Money Amount => Money.FromRials(AmountRials);

    internal static PaymentAllocation Of(long obligationId, Money amount) => new() { ObligationId = obligationId, AmountRials = amount.Rials };
}
