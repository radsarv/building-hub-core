using BuildingHub.Domain.Charges;
using BuildingHub.Domain.Common;
using BuildingHub.Domain.People;

namespace BuildingHub.Domain.Payments;

/// <summary>A debt of a tenure with what gives it its place among the others: the charge and the line it comes from. All three
/// are empty for an opening debt.</summary>
public sealed record TenureDebt(Obligation Debt, long? ChargeId, int Position, long? BlockId)
{
    /// <summary>The debt as its payer knows it.</summary>
    public DebtKey Key => ChargeId is { } charge ? new DebtKey(charge, null, Debt.MoveId) : new DebtKey(null, Debt.Id);

    /// <summary>The order debts are paid in (R-0010 FR-4): by due date over all funds; on one day opening debts first, then
    /// charge by charge its lines in their order and its collection buffer last.</summary>
    public static IReadOnlyList<TenureDebt> InOrder(IEnumerable<TenureDebt> debts) =>
    [
        .. debts.OrderBy(d => d.Debt.DueDate)
            .ThenBy(d => d.ChargeId ?? 0)
            .ThenBy(d => d.Debt.Kind == ObligationKind.Buffer)
            .ThenBy(d => d.Position)
            .ThenBy(d => d.Debt.Id),
    ];
}

/// <summary>A debt as its payer knows it: a charge, all its lines together, or an opening debt. Exactly one of the two is
/// set. <paramref name="MoveId"/> sets the debts of a charge that a move brought from another tenure (R-0011 FR-8) apart from the
/// payer's own share of that charge.</summary>
public sealed record DebtKey(long? ChargeId, long? OpeningDebtId, long? MoveId = null)
{
    /// <summary>Checks a list of debts a request names in <c>for</c>: each is one of <paramref name="open"/>, once.</summary>
    public static IReadOnlyList<DomainError> Check(IReadOnlyList<DebtKey> named, IEnumerable<TenureDebt> open)
    {
        ArgumentNullException.ThrowIfNull(named);
        var known = open.Select(d => d.Key).ToHashSet();
        var seen = new HashSet<DebtKey>();
        var errors = new List<DomainError>();
        foreach (var (i, debt) in named.Index())
        {
            if (!known.Contains(debt))
            {
                errors.Add(new DomainError(PeopleErrors.UnknownReference, $"for[{i}]"));
            }
            else if (!seen.Add(debt))
            {
                errors.Add(new DomainError(PeopleErrors.Duplicate, $"for[{i}]"));
            }
        }

        return errors;
    }
}

/// <summary>What a payment is to pay of one charge, or of one opening debt: exactly one of the two is named. The manager
/// splits a payment by charge, not by cost line.</summary>
public sealed record PaymentPart(DebtKey Debt, long Rials)
{
    internal bool IsFor(TenureDebt debt) => debt.Key == Debt;
}
