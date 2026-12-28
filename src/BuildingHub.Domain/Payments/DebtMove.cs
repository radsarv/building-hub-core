using BuildingHub.Domain.Charges;
using BuildingHub.Domain.Common;
using BuildingHub.Domain.Ledger;
using BuildingHub.Domain.People;
using BuildingHub.Domain.Treasury;

namespace BuildingHub.Domain.Payments;

public enum DebtMoveStatus
{
    /// <summary>The new resident was asked and has not answered; the debts are still owed by who left.</summary>
    Offered,

    /// <summary>The new resident took them over.</summary>
    Accepted,

    /// <summary>The new resident did not, so they went to the owner.</summary>
    Denied,

    /// <summary>The manager took the offer back before the answer.</summary>
    Withdrawn,

    /// <summary>The manager moved them to the owner without asking anyone.</summary>
    ToOwner,
}

/// <summary>
/// The unpaid debts of a residency that ended, moved to the owner or offered to the new resident (<c>Payments.DebtMove</c>,
/// R-0011 FR-8, FR-9). What moves is owed by the receiver as debts of their own that name this move; the first ones keep their
/// history. An offer ends once. A move is taken back by reversing its entry.
/// </summary>
public sealed class DebtMove : TrackedEntity, ITenantOwned, ITreasuryRecord
{
    public const int NoteMaxLength = 500;

    private readonly List<DebtMovePart> _parts = [];

    private DebtMove()
    {
        Reason = "";
    }

    /// <inheritdoc/>
    public long TenantId { get; private set; }

    /// <summary>The residency that ended.</summary>
    public long FromTenureId { get; private set; }

    /// <summary>The residency that was asked; null when nobody was.</summary>
    public long? AskedTenureId { get; private set; }

    /// <summary>Who owes the debts by it; null until they moved.</summary>
    public long? ToTenureId { get; private set; }

    public DebtMoveStatus Status { get; private set; }

    /// <summary>The manager's; neither side sees it.</summary>
    public string Reason { get; private set; }

    public long MadeByUserId { get; private set; }

    public DateTimeOffset MadeAt { get; private set; }

    /// <summary>Who answered or withdrew the offer.</summary>
    public long? EndedByUserId { get; private set; }

    public DateTimeOffset? EndedAt { get; private set; }

    /// <summary>True when the manager recorded the answer for the resident.</summary>
    public bool IsAnswerRecorded { get; private set; }

    /// <summary>What the manager noted on the answer they recorded, or why they withdrew the offer.</summary>
    public string? EndNote { get; private set; }

    /// <summary>The signed answer.</summary>
    public long? AnswerFileId { get; private set; }

    /// <summary>The day the debts moved.</summary>
    public DateOnly? MovedOn { get; private set; }

    /// <summary>Its entry; null until the debts moved.</summary>
    public long? JournalEntryId { get; private set; }

    /// <summary>What was open when it was made. No more than that moves, whatever is opened again later.</summary>
    public IReadOnlyCollection<DebtMovePart> Parts => _parts;

    /// <summary>Starts a move of everything open of <paramref name="debts"/>: to the owner, or as an offer to the residency
    /// <paramref name="askedTenureId"/>.</summary>
    public static Result<DebtMove> Start(
        long fromTenureId, long? askedTenureId, IEnumerable<TenureDebt> debts, string reason, long userId, DateTimeOffset now)
    {
        var open = TenureDebt.InOrder(debts).Where(d => d.Debt.Open.IsPositive).ToList();
        if (open.Any(d => d.Debt.TenureId != fromTenureId) || askedTenureId == fromTenureId)
        {
            throw new InvalidOperationException("The debts of one tenure move to another.");
        }

        if (open.Count == 0)
        {
            return new DomainError(PaymentErrors.DebtSettled);
        }

        var move = new DebtMove
        {
            FromTenureId = fromTenureId,
            AskedTenureId = askedTenureId,
            Status = askedTenureId is null ? DebtMoveStatus.ToOwner : DebtMoveStatus.Offered,
            Reason = reason,
            MadeByUserId = userId,
            MadeAt = now,
        };
        move._parts.AddRange(open.Select(d => DebtMovePart.Of(d.Debt.Id, d.Debt.Open)));
        return move;
    }

    /// <summary>What would move now, by debt: what was open when it was made, as far as it still is.</summary>
    public IReadOnlyDictionary<long, Money> StillOpen(IEnumerable<Obligation> debts)
    {
        var offered = _parts.ToDictionary(p => p.ObligationId, p => p.Amount);
        return debts.Where(d => offered.ContainsKey(d.Id))
            .Select(d => (d.Id, Amount: Money.Min(offered[d.Id], d.Open)))
            .Where(d => d.Amount.IsPositive)
            .ToDictionary(d => d.Id, d => d.Amount);
    }

    /// <summary>Records the answer, once. The debts move with <see cref="MoveTo"/>.</summary>
    public DomainError? Answer(bool accepted, long userId, DateTimeOffset now) => End(accepted ? DebtMoveStatus.Accepted : DebtMoveStatus.Denied, userId, now);

    /// <summary>The manager records the answer for the resident, with a note or a signed file as its proof (FR-9).</summary>
    public IReadOnlyList<DomainError> RecordAnswer(bool accepted, string? note, long? fileId, long userId, DateTimeOffset now)
    {
        var errors = new List<DomainError>();
        var text = TextRules.OptionalText(note, NoteMaxLength, "note", errors);
        if (errors.Count == 0 && text is null && fileId is null)
        {
            errors.Add(new DomainError(PeopleErrors.Required, "note"));
        }

        if (errors.Count == 0 && Answer(accepted, userId, now) is { } refused)
        {
            errors.Add(refused);
        }

        if (errors.Count == 0)
        {
            (IsAnswerRecorded, EndNote, AnswerFileId) = (true, text, fileId);
        }

        return errors;
    }

    /// <summary>Takes the offer back before the answer; the debts stay where they are.</summary>
    public IReadOnlyList<DomainError> Withdraw(string? reason, long userId, DateTimeOffset now)
    {
        var errors = new List<DomainError>();
        var text = TextRules.RequiredText(reason, NoteMaxLength, "reason", errors);
        if (errors.Count == 0 && End(DebtMoveStatus.Withdrawn, userId, now) is { } refused)
        {
            errors.Add(refused);
        }

        if (errors.Count == 0)
        {
            EndNote = text;
        }

        return errors;
    }

    /// <summary>
    /// Lets the tenure <paramref name="to"/> owe what is still open of the debts, with their funds, cost lines and due dates, and
    /// gives its new debts and the entry. In every fund and block one tenure owes less and the other as much more. The move must
    /// have been saved, because the new debts name it.
    /// </summary>
    public Result<(IReadOnlyList<Obligation> Received, JournalEntryDraft Draft)> MoveTo(Tenure from, Tenure to, IEnumerable<TenureDebt> debts, DateOnly date)
    {
        ArgumentNullException.ThrowIfNull(from);
        ArgumentNullException.ThrowIfNull(to);
        if (Id == 0 || ToTenureId is not null || Status is DebtMoveStatus.Offered or DebtMoveStatus.Withdrawn || from.Id != FromTenureId || to.ApartmentId != from.ApartmentId)
        {
            throw new InvalidOperationException("Debts move once, within their apartment, after the answer.");
        }

        var ordered = TenureDebt.InOrder(debts);
        var amounts = StillOpen(ordered.Select(d => d.Debt));
        if (amounts.Count == 0)
        {
            return new DomainError(PaymentErrors.DebtSettled);
        }

        var received = new List<Obligation>();
        var lines = new List<JournalLineDraft>();
        foreach (var owed in ordered.Where(d => amounts.ContainsKey(d.Debt.Id)))
        {
            var (debt, amount) = (owed.Debt, amounts[owed.Debt.Id]);
            received.Add(debt.MoveTo(to.Id, Id, amount));
            lines.Add(JournalLineDraft.Debit(ChartOfAccounts.ReceivableFrom(to.Kind), debt.Fund, amount, to.Id, blockId: owed.BlockId));
            lines.Add(JournalLineDraft.Credit(ChartOfAccounts.ReceivableFrom(from.Kind), debt.Fund, amount, from.Id, blockId: owed.BlockId));
        }

        (ToTenureId, MovedOn) = (to.Id, date);
        return Result.Success<(IReadOnlyList<Obligation>, JournalEntryDraft)>(
            (received, new JournalEntryDraft(date, JournalEntryKind.DebtMove, Reason, JournalLineDraft.Merge(lines))));
    }

    /// <summary>Lets the first tenure owe the debts again, when the move is taken back: possible until something of what was
    /// <paramref name="received"/> is settled (FR-8). The caller posts the reversing entry.</summary>
    public DomainError? TakeBack(IReadOnlyCollection<Obligation> received, IEnumerable<Obligation> first)
    {
        ArgumentNullException.ThrowIfNull(received);
        if (received.Count == 0 || received.Any(d => d.MoveId != Id))
        {
            throw new InvalidOperationException("A move takes back what it moved.");
        }

        if (received.Any(d => d.IsSettledInPart))
        {
            return new DomainError(PaymentErrors.MovedDebtSettled);
        }

        var byId = first.ToDictionary(d => d.Id);
        foreach (var debt in received)
        {
            byId[debt.MovedFromId!.Value].TakeBackMove(debt.Amount);
            debt.Cancel();
        }

        return null;
    }

    public void PostedAs(long journalEntryId) => JournalEntryId = journalEntryId;

    private DomainError? End(DebtMoveStatus status, long userId, DateTimeOffset now)
    {
        if (Status != DebtMoveStatus.Offered)
        {
            return new DomainError(PaymentErrors.MoveAnswered);
        }

        (Status, EndedByUserId, EndedAt) = (status, userId, now);
        return null;
    }
}

/// <summary>What was open of one debt when it was moved or offered (<c>Payments.DebtMovePart</c>). It never changes.</summary>
public sealed class DebtMovePart : TrackedEntity, ITenantOwned
{
    private DebtMovePart()
    {
    }

    /// <inheritdoc/>
    public long TenantId { get; private set; }

    public long MoveId { get; private set; }

    public long ObligationId { get; private set; }

    /// <summary>Stored as a plain number so the database can sum it; use <see cref="Amount"/> in code.</summary>
    public long AmountRials { get; private set; }

    public Money Amount => Money.FromRials(AmountRials);

    internal static DebtMovePart Of(long obligationId, Money amount) => new() { ObligationId = obligationId, AmountRials = amount.Rials };
}
