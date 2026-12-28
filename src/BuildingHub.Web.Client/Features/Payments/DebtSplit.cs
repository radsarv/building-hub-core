using BuildingHub.Contracts.Payments;

namespace BuildingHub.Web.Client.Features.Payments;

/// <summary>What a payment pays of each open debt (R-0011 FR-2, FR-3): as the server does it, the debts it is meant for and
/// then the oldest first, or as the manager splits it. What is left becomes credit.</summary>
public sealed class DebtSplit
{
    public DebtSplit(IEnumerable<DebtItem> debts, IReadOnlyList<DebtReference>? first = null)
    {
        ArgumentNullException.ThrowIfNull(debts);
        Rows = [.. debts.Where(d => PaymentsText.Left(d) > 0)
            .OrderByDescending(d => first?.Any(f => PaymentsText.IsSame(f, d.Debt)) == true)
            .Select(d => new Row(d, PaymentsText.Left(d)))];
    }

    /// <summary>An open debt, with the part the manager gives it.</summary>
    public sealed class Row(DebtItem debt, long left)
    {
        public DebtItem Debt { get; } = debt;

        public long Left { get; } = left;

        public long? Part { get; set; }

        public bool IsWrong => Part < 0 || Part > Left;
    }

    public IReadOnlyList<Row> Rows { get; }

    public bool IsManual { get; private set; }

    /// <summary>What the payment gives each row, in their order.</summary>
    public IReadOnlyList<long> Parts(long amount)
    {
        if (IsManual)
        {
            return [.. Rows.Select(r => r.Part ?? 0)];
        }

        var left = Math.Max(amount, 0);
        var parts = new List<long>(Rows.Count);
        foreach (var row in Rows)
        {
            var part = Math.Min(left, row.Left);
            parts.Add(part);
            left -= part;
        }

        return parts;
    }

    public long ToDebts(long amount) => Parts(amount).Sum();

    /// <summary>What is left of the payment after the debts; below zero when they get more than it.</summary>
    public long Remainder(long amount) => amount - ToDebts(amount);

    public bool IsValid(long amount) => !IsManual || (!Rows.Any(r => r.IsWrong) && Remainder(amount) >= 0);

    /// <summary>Lets the manager change the parts, starting from what the oldest debts would get.</summary>
    public void SplitManually(long amount)
    {
        var parts = Parts(amount);
        for (var i = 0; i < Rows.Count; i++)
        {
            Rows[i].Part = parts[i];
        }

        IsManual = true;
    }

    public void OldestFirst() => IsManual = false;

    /// <summary>The parts for the request; null leaves the split to the server.</summary>
    public IReadOnlyList<PaymentSplit>? ToRequest() => !IsManual
        ? null
        : [.. Rows.Where(r => r.Part > 0).Select(r => new PaymentSplit(r.Part!.Value, r.Debt.Debt.ChargeId, r.Debt.Debt.OpeningDebtId, r.Debt.Debt.MoveId))];
}
