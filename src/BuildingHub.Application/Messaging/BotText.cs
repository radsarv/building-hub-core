using System.Globalization;
using System.Resources;
using System.Text.RegularExpressions;
using BuildingHub.Domain.Calendar;
using BuildingHub.Domain.Common;

namespace BuildingHub.Application.Messaging;

/// <summary>The bot's text in Persian and English, from <c>BotText.resx</c> and <c>BotText.fa.resx</c> (FE-19).</summary>
public sealed partial class BotText(bool persian)
{
    private static readonly ResourceManager Resources = new("BuildingHub.Application.Messaging.BotText", typeof(BotText).Assembly);
    private static readonly CultureInfo Persian = CultureInfo.GetCultureInfo("fa");

    public bool IsPersian => persian;

    /// <summary>Persian unless the messenger says the person uses English (Bale sends no language).</summary>
    public static BotText For(string? languageCode) =>
        new(languageCode is null || !languageCode.StartsWith("en", StringComparison.OrdinalIgnoreCase));

    public string this[string name] =>
        Resources.GetString(name, persian ? Persian : CultureInfo.InvariantCulture)
            ?? throw new InvalidOperationException($"Bot text {name} is missing.");

    public string Format(string name, params object[] values) =>
        string.Format(persian ? Persian : CultureInfo.InvariantCulture, this[name], values);

    /// <summary>An amount with its unit. Amounts are in rials in the bot, with Western digits (ADR 0019).</summary>
    public string Rials(long rials) => Format("Rials", RialText.Format(rials));

    /// <summary>What people wrote in both languages, or in Persian only.</summary>
    public string Pick(string persianText, string? englishText) => persian || string.IsNullOrEmpty(englishText) ? persianText : englishText;

    /// <summary>What someone wrote, without the long numbers that may be in it: cards, accounts, IBANs and phones keep their last
    /// four digits (docs/security). Amounts with separators and dates stay.</summary>
    public static string HideNumbers(string text) => LongNumber().Replace(text, m => "…" + string.Concat(m.Value.Where(char.IsDigit).TakeLast(4)));

    [GeneratedRegex(@"\d(?:[\s\-\u200C\u200E\u200F]?\d){9,}")]
    private static partial Regex LongNumber();

    /// <summary>A business date in a message, in the Solar Hijri calendar.</summary>
    public static string Day(DateOnly date) => SolarHijriCalendar.FromGregorian(date).ToString();

    /// <summary>A moment in a message: the Solar Hijri date and the time in <paramref name="timeZone"/>.</summary>
    public static string Moment(DateTimeOffset moment, string timeZone)
    {
        var local = TimeZoneInfo.ConvertTime(moment, TimeZoneInfo.FindSystemTimeZoneById(timeZone));
        return $"{SolarHijriCalendar.FromGregorian(DateOnly.FromDateTime(local.DateTime))} {local.ToString("HH:mm", CultureInfo.InvariantCulture)}";
    }
}
