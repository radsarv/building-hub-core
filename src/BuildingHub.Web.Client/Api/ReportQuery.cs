using System.Globalization;
using BuildingHub.Contracts.Ledger;
using BuildingHub.Contracts.Reports;

namespace BuildingHub.Web.Client.Api;

/// <summary>What a report shows: its period (R-0014 FR-4) and the lines it counts. The names in the address of a report's page
/// are those of the API, so a link, a bookmark and the browser's back button all keep the choice. Without a period it is the
/// current fiscal year.</summary>
public sealed record ReportQuery(
    ReportPeriodKind? Period = null,
    DateOnly? On = null,
    DateOnly? From = null,
    DateOnly? To = null,
    FundCode? Fund = null,
    long? BlockId = null,
    bool WholeBuilding = false,
    long? CategoryId = null,
    int Page = 1)
{
    /// <summary>The same period without the filters, for a link to another report.</summary>
    public ReportQuery PeriodOnly => new(Period, On, From, To);

    public bool HasPeriod => Period is not null || From is not null || To is not null;

    /// <summary>The same filters for the period of <paramref name="kind"/> around a day.</summary>
    public ReportQuery Around(ReportPeriodKind kind, DateOnly on) => this with { Period = kind, On = on, From = null, To = null, Page = 1 };

    public ReportQuery Between(DateOnly from, DateOnly to) => this with { Period = null, On = null, From = from, To = to, Page = 1 };

    /// <summary>Reads the values of an address. What it cannot read is left out: the report then shows more, and says what.</summary>
    public static ReportQuery Parse(
        string? period, string? on, string? from, string? to, string? fund, string? blockId, string? wholeBuilding, string? categoryId, string? page) => new(
            Enum<ReportPeriodKind>(period),
            Date(on),
            Date(from),
            Date(to),
            Enum<FundCode>(fund),
            Id(blockId),
            string.Equals(wholeBuilding, "true", StringComparison.OrdinalIgnoreCase),
            Id(categoryId),
            int.TryParse(page, NumberStyles.None, CultureInfo.InvariantCulture, out var number) && number > 0 ? number : 1);

    /// <summary>The query string, with its question mark; empty when everything is as usual.</summary>
    public override string ToString() => ApiClient.Query(
        ("period", Period?.ToString()), ("on", On), ("from", From), ("to", To), ("fund", Fund?.ToString()), ("blockId", BlockId),
        ("wholeBuilding", WholeBuilding ? true : null), ("categoryId", CategoryId), ("page", Page > 1 ? Page : null));

    private static T? Enum<T>(string? value)
        where T : struct, Enum => System.Enum.TryParse<T>(value, ignoreCase: true, out var parsed) && System.Enum.IsDefined(parsed) ? parsed : null;

    private static DateOnly? Date(string? value) =>
        DateOnly.TryParseExact(value, "yyyy-MM-dd", CultureInfo.InvariantCulture, DateTimeStyles.None, out var date) ? date : null;

    private static long? Id(string? value) => long.TryParse(value, NumberStyles.None, CultureInfo.InvariantCulture, out var id) && id > 0 ? id : null;
}
