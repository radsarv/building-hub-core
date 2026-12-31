using System.Globalization;
using BuildingHub.Contracts.Access;
using BuildingHub.Contracts.Ledger;
using BuildingHub.Contracts.Payments;
using BuildingHub.Contracts.Reports;
using BuildingHub.Contracts.Treasury;
using BuildingHub.Domain.Calendar;
using BuildingHub.Web.Client.Features.Charges;
using BuildingHub.Web.Client.Formatting;
using BuildingHub.Web.Client.Resources;
using Microsoft.Extensions.Localization;

namespace BuildingHub.Web.Client.Features.Reports;

/// <summary>How the reports name periods, categories and movements (R-0014 FR-3, FR-4).</summary>
public static class ReportText
{
    /// <summary>Who reads the reports of the building as a whole (R-0014 FR-5); the server limits the days and the blocks.</summary>
    public static Role[] Everyone { get; } = [Role.Manager, Role.Auditor, Role.PastManager, Role.Owner, Role.Resident, Role.Administrator];

    /// <summary>The name of a period. Months and seasons are Solar Hijri in either calendar.</summary>
    /// <remarks>The first day of the books: the period that starts then is the initial one, however short.</remarks>
    public static string Name(ReportPeriod period, DateOnly? booksStart, IStringLocalizer<Strings> text)
    {
        ArgumentNullException.ThrowIfNull(period);
        ArgumentNullException.ThrowIfNull(text);
        return period.Kind switch
        {
            ReportPeriodKind.FiscalYear when period.IsGap && period.Start == booksStart => text["FiscalYearN", text["InitialPeriodOf", period.Label!].Value].Value,
            ReportPeriodKind.FiscalYear when period.IsGap => text["GapPeriod", period.Label!].Value,
            ReportPeriodKind.FiscalYear => text["FiscalYearN", period.Label!].Value,
            ReportPeriodKind.Month => ChargesText.Period(period.Start, period.End, text),
            ReportPeriodKind.Season => Season(period.Start, text),
            _ => text["PeriodChoice.Custom"].Value,
        };
    }

    /// <summary>The first and last day a report covers, and whether that is today.</summary>
    public static string Days(ReportPeriod period, DateOnly today, IStringLocalizer<Strings> text)
    {
        ArgumentNullException.ThrowIfNull(period);
        ArgumentNullException.ThrowIfNull(text);
        return text[period.To == today ? "PeriodDaysToday" : "PeriodDays", DateText.Format(period.From), DateText.Format(period.To)].Value;
    }

    /// <summary>What an amount belongs to: a cost category, or an account for what has none.</summary>
    public static string Category(CostCategoryReference? category, AccountReference? account) =>
        category is not null ? LocalText.Of(category.NameFa, category.NameEn)
        : account is not null ? LocalText.Of(account.NameFa, account.NameEn)
        : string.Empty;

    /// <summary>What an entry in an account or payer ledger is about. The reason of a reversal stands after its kind, because the
    /// ledger does not say here which entry it reverses.</summary>
    public static string Movement(JournalEntryKind kind, string description, PayerReference? payer, IStringLocalizer<Strings> text)
    {
        ArgumentNullException.ThrowIfNull(description);
        ArgumentNullException.ThrowIfNull(text);
        var name = kind switch
        {
            JournalEntryKind.YearClose when description.Length > 0 => text["CloseOfYear", description].Value,
            JournalEntryKind.Reversal when description.Length > 0 => text["EntryKind.Reversal"].Value + ": " + Isolated(description),
            _ when description.Length > 0 => Isolated(description),
            _ => text["EntryKind." + kind].Value,
        };
        return payer is null ? name : string.Join(" · ", name, Isolated(payer.Apartment), PaymentNames(payer, text));
    }

    private static string PaymentNames(PayerReference payer, IStringLocalizer<Strings> text) =>
        payer.Payers.Count > 0
            ? Isolated(string.Join(text["NameSeparator"], payer.Payers))
            : text[payer.TenureKind == Contracts.People.TenureKind.Ownership ? "PayerRole.Owner" : "PayerRole.Resident"].Value;

    private static string Season(DateOnly start, IStringLocalizer<Strings> text)
    {
        var first = SolarHijriCalendar.FromGregorian(start);
        return text["SeasonOfYear", text[$"Season{((first.Month - 1) / 3) + 1}"].Value, first.Year.ToString(CultureInfo.InvariantCulture)].Value;
    }

    private static string Isolated(string value) => "\u2068" + value + "\u2069";
}
