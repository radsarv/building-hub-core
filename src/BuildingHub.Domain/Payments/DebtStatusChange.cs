using BuildingHub.Domain.Calendar;
using BuildingHub.Domain.Common;

namespace BuildingHub.Domain.Payments;

public enum DebtStatusAction
{
    /// <summary>No longer counted as owed; it takes no payment and no credit.</summary>
    Deactivated,

    /// <summary>Owed again.</summary>
    Reactivated,
}

/// <summary>That the manager deactivated a debt, or made it effective again (<c>Payments.DebtStatusChange</c>, R-0011 FR-10).
/// A debt is a whole charge or an opening debt. Nothing is posted: the debt stays in the ledger. A change is never
/// changed itself.</summary>
public sealed class DebtStatusChange : TrackedEntity, ITenantOwned
{
    public const int ReasonMaxLength = 500;

    /// <summary>A debt can be deactivated when its due date is more than so many Solar Hijri years past.</summary>
    public const int YearsOverdue = 2;

    private DebtStatusChange()
    {
        Reason = "";
    }

    /// <inheritdoc/>
    public long TenantId { get; private set; }

    public long TenureId { get; private set; }

    public long? ChargeId { get; private set; }

    public long? OpeningDebtId { get; private set; }

    /// <summary>Set for debts of a charge that a move brought.</summary>
    public long? MoveId { get; private set; }

    public DebtStatusAction Action { get; private set; }

    /// <summary>The manager's; the debtor does not see it.</summary>
    public string Reason { get; private set; }

    public long ByUserId { get; private set; }

    public DateTimeOffset At { get; private set; }

    public DebtKey Key => new(ChargeId, OpeningDebtId, MoveId);

    /// <summary>Deactivates or reactivates one debt: <paramref name="lines"/> are all its cost lines, paid ones included, so a
    /// payment of it that is reversed later opens nothing.</summary>
    public static Result<DebtStatusChange> Make(
        DebtStatusAction action, IReadOnlyList<TenureDebt> lines, DateOnly today, string reason, long userId, DateTimeOffset now)
    {
        ArgumentNullException.ThrowIfNull(lines);
        var keys = lines.Select(l => (l.Debt.TenureId, l.Key)).Distinct().ToList();
        if (keys.Count != 1)
        {
            throw new InvalidOperationException("One debt of one tenure changes at a time.");
        }

        if (Refused() is { } error)
        {
            return new DomainError(error);
        }

        foreach (var debt in lines.Select(l => l.Debt))
        {
            if (action == DebtStatusAction.Deactivated)
            {
                debt.Deactivate();
            }
            else
            {
                debt.Reactivate();
            }
        }

        var (tenureId, key) = keys[0];
        return new DebtStatusChange
        {
            TenureId = tenureId,
            ChargeId = key.ChargeId,
            OpeningDebtId = key.OpeningDebtId,
            MoveId = key.MoveId,
            Action = action,
            Reason = reason,
            ByUserId = userId,
            At = now,
        };

        string? Refused()
        {
            var isDeactivated = lines.Any(l => l.Debt.IsDeactivated);
            if (action == DebtStatusAction.Reactivated)
            {
                return isDeactivated ? null : PaymentErrors.DebtNotDeactivated;
            }

            return isDeactivated ? PaymentErrors.DebtDeactivated
                : !lines.Any(l => l.Debt.Open.IsPositive) ? PaymentErrors.DebtSettled
                : today <= SolarHijriCalendar.AddYears(lines.Max(l => l.Debt.DueDate), YearsOverdue) ? PaymentErrors.DebtTooRecent
                : null;
        }
    }
}
