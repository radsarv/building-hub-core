using System.Linq.Expressions;
using BuildingHub.Domain.Charges.Allocation;
using BuildingHub.Domain.Common;
using BuildingHub.Domain.Ledger;

namespace BuildingHub.Domain.Charges;

public enum ObligationKind
{
    /// <summary>A tenure's share of a cost, rounding included.</summary>
    Charge,

    /// <summary>The collection buffer on a share, owed to the shortfall coverage reserve (R-0008 FR-7).</summary>
    Buffer,

    /// <summary>What the tenure owed a fund on the start day of the books (R-0032 FR-3).</summary>
    Opening,
}

/// <summary>A debt of one tenure (<c>Charges.Obligation</c>, ADR 0005). What is open on the receivables of the ledger is the
/// sum of the debts that are not cancelled, less what was paid, written off and moved to another tenure; deactivated debts stay in
/// it.</summary>
public sealed class Obligation : TrackedEntity, ITenantOwned
{
    /// <summary>The debts with something open, for queries; see <see cref="Open"/>.</summary>
    public static readonly Expression<Func<Obligation, bool>> HasOpen =
        o => !o.IsCancelled && !o.IsDeactivated && o.PaidRials + o.WrittenOffRials + o.MovedRials < o.AmountRials;

    private Obligation()
    {
    }

    /// <inheritdoc/>
    public long TenantId { get; private set; }

    public long TenureId { get; private set; }

    /// <summary>The line it comes from; null exactly for an opening debt.</summary>
    public long? ChargeLineId { get; private set; }

    public ObligationKind Kind { get; private set; }

    public FundCode Fund { get; private set; }

    /// <summary>Stored as a plain number so the database can sum it; use <see cref="Amount"/> in code.</summary>
    public long AmountRials { get; private set; }

    /// <summary>What payments and credit settled; see <see cref="AmountRials"/>.</summary>
    public long PaidRials { get; private set; }

    /// <summary>What the shortfall coverage reserve bore instead of the tenure (R-0011 FR-7), kept apart from what was paid;
    /// see <see cref="AmountRials"/>.</summary>
    public long WrittenOffRials { get; private set; }

    /// <summary>What another tenure owes instead (R-0011 FR-8); see <see cref="AmountRials"/>.</summary>
    public long MovedRials { get; private set; }

    /// <summary>The debt of another tenure it was moved from; null for one that began here. The next two go with it.</summary>
    public long? MovedFromId { get; private set; }

    /// <summary>The <see cref="Payments.DebtMove"/> that brought it.</summary>
    public long? MoveId { get; private set; }

    /// <summary>The tenure that owed it first, however often it moved since.</summary>
    public long? FirstTenureId { get; private set; }

    public DateOnly DueDate { get; private set; }

    /// <summary>True when its charge was reversed, a correction took the opening debt back, or its move was taken
    /// back.</summary>
    public bool IsCancelled { get; private set; }

    /// <summary>True while the manager does not count it as owed (R-0011 FR-10).</summary>
    public bool IsDeactivated { get; private set; }

    public Money Amount => Money.FromRials(AmountRials);

    public Money Paid => Money.FromRials(PaidRials);

    public Money WrittenOff => Money.FromRials(WrittenOffRials);

    public Money Moved => Money.FromRials(MovedRials);

    /// <summary>Whether something of it was paid, written off or moved on.</summary>
    public bool IsSettledInPart => PaidRials != 0 || WrittenOffRials != 0 || MovedRials != 0;

    /// <summary>What the ledger still has as owed, deactivated or not; nothing of a cancelled debt.</summary>
    public Money Unsettled => IsCancelled ? Money.Zero : Amount - Paid - WrittenOff - Moved;

    /// <summary>What is still to be paid; nothing of a deactivated debt.</summary>
    public Money Open => IsDeactivated ? Money.Zero : Unsettled;

    internal static IEnumerable<Obligation> Of(AllocatedLine line, TenureShare share, DateOnly dueDate)
    {
        // A share may be less than half a rial; nobody owes nothing.
        if (share.Charged.IsPositive)
        {
            yield return New(ObligationKind.Charge, line.Category.Fund, share.Charged);
        }

        if (share.Buffer.IsPositive)
        {
            yield return New(ObligationKind.Buffer, FundCode.ShortfallCoverage, share.Buffer);
        }

        Obligation New(ObligationKind kind, FundCode fund, Money amount) => new()
        {
            TenureId = share.TenureId,
            ChargeLineId = line.Line.Id,
            Kind = kind,
            Fund = fund,
            AmountRials = amount.Rials,
            DueDate = dueDate,
        };
    }

    /// <summary>An opening debt, due since the day it is owed.</summary>
    internal static Obligation OfOpening(OpeningFigure debt, DateOnly startDay) => new()
    {
        TenureId = debt.TenureId!.Value,
        Kind = ObligationKind.Opening,
        Fund = debt.Fund,
        AmountRials = debt.AmountRials,
        DueDate = debt.OwedSince ?? startDay,
    };

    /// <summary>Corrects an opening debt (R-0032 FR-9). The caller checked that no more than <paramref name="debt"/> was
    /// paid, written off and moved.</summary>
    internal void Correct(OpeningFigure debt, DateOnly startDay)
    {
        if (Kind != ObligationKind.Opening || MovedFromId is not null || debt.AmountRials < PaidRials + WrittenOffRials + MovedRials)
        {
            throw new InvalidOperationException("Only an opening debt is corrected, down to what was paid, written off and moved.");
        }

        (AmountRials, DueDate) = (debt.AmountRials, debt.OwedSince ?? startDay);
    }

    internal void Pay(Money amount)
    {
        if (!amount.IsPositive || amount > Open)
        {
            throw new InvalidOperationException("A debt is paid up to what is open of it.");
        }

        PaidRials += amount.Rials;
    }

    /// <summary>Takes a payment of the debt back.</summary>
    internal void Reopen(Money amount)
    {
        if (!amount.IsPositive || amount > Paid)
        {
            throw new InvalidOperationException("No more is taken back than was paid.");
        }

        PaidRials -= amount.Rials;
    }

    internal void WriteOff(Money amount)
    {
        if (!amount.IsPositive || amount > Open)
        {
            throw new InvalidOperationException("A debt is written off up to what is open of it.");
        }

        WrittenOffRials += amount.Rials;
    }

    /// <summary>Takes a write-off of the debt back.</summary>
    internal void TakeBackWriteOff(Money amount)
    {
        if (!amount.IsPositive || amount > WrittenOff)
        {
            throw new InvalidOperationException("No more is taken back than was written off.");
        }

        WrittenOffRials -= amount.Rials;
    }

    /// <summary>Lets the tenure <paramref name="tenureId"/> owe <paramref name="amount"/> of it instead, with the same fund, line
    /// and due date, and gives that new debt.</summary>
    internal Obligation MoveTo(long tenureId, long moveId, Money amount)
    {
        if (!amount.IsPositive || amount > Open)
        {
            throw new InvalidOperationException("A debt moves up to what is open of it.");
        }

        MovedRials += amount.Rials;
        return new Obligation
        {
            TenureId = tenureId,
            ChargeLineId = ChargeLineId,
            Kind = Kind,
            Fund = Fund,
            AmountRials = amount.Rials,
            DueDate = DueDate,
            MovedFromId = Id,
            MoveId = moveId,
            FirstTenureId = FirstTenureId ?? TenureId,
        };
    }

    /// <summary>Takes a move of the debt back.</summary>
    internal void TakeBackMove(Money amount)
    {
        if (!amount.IsPositive || amount > Moved)
        {
            throw new InvalidOperationException("No more is taken back than was moved.");
        }

        MovedRials -= amount.Rials;
    }

    internal void Deactivate() => IsDeactivated = true;

    internal void Reactivate() => IsDeactivated = false;

    internal void Cancel()
    {
        if (IsSettledInPart)
        {
            throw new InvalidOperationException("Something of the debt was paid, written off or moved.");
        }

        IsCancelled = true;
    }
}

/// <summary>A tenure's share of an issued line with what it was worked out from (<c>Charges.ChargeLineShare</c>, R-0008 FR-8),
/// so later corrections of areas, headcounts and moves do not change what was issued.</summary>
public sealed class ChargeLineShare : TrackedEntity, ITenantOwned
{
    private ChargeLineShare()
    {
        Basis = [];
    }

    /// <inheritdoc/>
    public long TenantId { get; private set; }

    public long ChargeLineId { get; private set; }

    public long ApartmentId { get; private set; }

    public long TenureId { get; private set; }

    public decimal Weight { get; private set; }

    public IReadOnlyList<ShareBasis> Basis { get; private set; }

    public Money Share { get; private set; }

    public Money Rounding { get; private set; }

    public Money Buffer { get; private set; }

    public static ChargeLineShare Of(ChargeLine line, TenureShare share)
    {
        ArgumentNullException.ThrowIfNull(line);
        ArgumentNullException.ThrowIfNull(share);
        return new ChargeLineShare
        {
            ChargeLineId = line.Id,
            ApartmentId = share.ApartmentId,
            TenureId = share.TenureId,
            Weight = share.Weight,
            Basis = share.Basis,
            Share = share.Share,
            Rounding = share.Rounding,
            Buffer = share.Buffer,
        };
    }
}
