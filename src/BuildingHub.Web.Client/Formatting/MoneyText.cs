using BuildingHub.Domain.Common;

namespace BuildingHub.Web.Client.Formatting;

/// <summary>Formats and parses whole-rial amounts with thousands separators (R-0018), as the bot does.</summary>
public static class MoneyText
{
    /// <summary>The Arabic thousands separator, accepted in input.</summary>
    public const char PersianGroupSeparator = RialText.PersianGroupSeparator;

    /// <summary>Western digits with comma separators in every language; Persian shapes come from the font (ADR 0019).</summary>
    public static string Format(long rials) => RialText.Format(rials);

    /// <inheritdoc cref="RialText.TryParse"/>
    public static bool TryParse(string? text, out long rials) => RialText.TryParse(text, out rials);
}
