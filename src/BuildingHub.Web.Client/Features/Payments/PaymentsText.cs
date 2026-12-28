using BuildingHub.Contracts.Payments;
using BuildingHub.Contracts.People;
using BuildingHub.Contracts.Treasury;
using BuildingHub.Web.Client.Formatting;
using BuildingHub.Web.Client.Resources;
using Microsoft.Extensions.Localization;

namespace BuildingHub.Web.Client.Features.Payments;

/// <summary>How the pages of claims, payments, debts and credit name things (R-0010, R-0011).</summary>
public static class PaymentsText
{
    /// <summary>A debt can be deactivated when its due date is more than this many Solar Hijri years ago (R-0011 FR-10); the
    /// server decides.</summary>
    public const int YearsOverdue = 2;

    /// <summary>A debt as its payer knows it. One that was moved here says so, because its payer may owe a share of their own
    /// of the same charge (R-0011 FR-8).</summary>
    public static string Debt(DebtReference debt, IStringLocalizer<Strings> text)
    {
        ArgumentNullException.ThrowIfNull(debt);
        ArgumentNullException.ThrowIfNull(text);
        var name = debt.Name is null ? text["OwnOpening.Debt"].Value : "\u2068" + debt.Name + "\u2069";
        return debt.MoveId is null ? name : text["MovedHere", name].Value;
    }

    public static string Debts(IEnumerable<DebtReference> debts, IStringLocalizer<Strings> text)
    {
        ArgumentNullException.ThrowIfNull(text);
        return string.Join(text["ListSeparator"], debts.Select(d => Debt(d, text)));
    }

    /// <summary>A cost line of a debt: its category, or the collection buffer on it.</summary>
    public static string Line(DebtKind kind, CostCategoryReference? category, IStringLocalizer<Strings> text)
    {
        ArgumentNullException.ThrowIfNull(text);
        return category is null ? text["OwnOpening.Debt"].Value
            : kind == DebtKind.Buffer ? text["BufferOfLine", LocalText.Of(category.NameFa, category.NameEn)].Value
            : LocalText.Of(category.NameFa, category.NameEn);
    }

    /// <summary>Who pays, in one line: the names as far as they are recorded, otherwise the role and the apartment.</summary>
    public static string Names(PayerReference payer, IStringLocalizer<Strings> text)
    {
        ArgumentNullException.ThrowIfNull(payer);
        ArgumentNullException.ThrowIfNull(text);
        return payer.Payers.Count > 0
            ? "\u2068" + string.Join(text["NameSeparator"], payer.Payers) + "\u2069"
            : text[payer.TenureKind == TenureKind.Ownership ? "OwnerOfApartment" : "ResidentOfApartment", Isolated(payer.Apartment)].Value;
    }

    /// <summary>A payer in a drop-down: apartment, names and role.</summary>
    public static string Option(string apartment, IReadOnlyList<string> payers, TenureKind kind, IStringLocalizer<Strings> text)
    {
        ArgumentNullException.ThrowIfNull(payers);
        ArgumentNullException.ThrowIfNull(text);
        var role = text[kind == TenureKind.Ownership ? "PayerRole.Owner" : "PayerRole.Resident"].Value;
        string[] parts = payers.Count > 0 ? [Isolated(apartment), Isolated(string.Join(text["NameSeparator"], payers)), role] : [Isolated(apartment), role];
        return string.Join(" · ", parts);
    }

    /// <summary>What is left to pay of a debt; a deactivated one is not payable.</summary>
    public static long Left(DebtItem debt)
    {
        ArgumentNullException.ThrowIfNull(debt);
        return debt.Deactivation is null ? Unsettled(debt) : 0;
    }

    /// <summary>What was neither paid, written off nor moved of a debt, deactivated or not.</summary>
    public static long Unsettled(DebtItem debt)
    {
        ArgumentNullException.ThrowIfNull(debt);
        return debt.Amount - debt.Paid - debt.WrittenOff - debt.Moved;
    }

    public static bool HasLeft(PayerReference payer, DateOnly today)
    {
        ArgumentNullException.ThrowIfNull(payer);
        return payer.To < today;
    }

    /// <summary>The tenures of the user that a payment can be told for: the running ones, and the ended ones that still owe.</summary>
    public static IReadOnlyList<PayerAccount> Payable(IEnumerable<PayerAccount> own, DateOnly today)
    {
        ArgumentNullException.ThrowIfNull(own);
        return [.. own.Where(a => !HasLeft(a.Balance.Payer, today) || a.Balance.Owed > 0)];
    }

    /// <summary>Whether two references are to the same debt; the name says nothing about it.</summary>
    public static bool IsSame(DebtReference one, DebtReference other)
    {
        ArgumentNullException.ThrowIfNull(one);
        ArgumentNullException.ThrowIfNull(other);
        return (one.ChargeId, one.OpeningDebtId, one.MoveId) == (other.ChargeId, other.OpeningDebtId, other.MoveId);
    }

    private static string Isolated(string value) => "\u2068" + value + "\u2069";
}
