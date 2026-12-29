using System.Globalization;
using System.Text;
using BuildingHub.Domain.Calendar;

namespace BuildingHub.Domain.Common;

/// <summary>Whole-rial amounts as people read and type them (R-0018), on the site and in the bot.</summary>
public static class RialText
{
    /// <summary>The Arabic thousands separator, accepted in input.</summary>
    public const char PersianGroupSeparator = '٬';

    /// <summary>Western digits with comma separators in every language (ADR 0019).</summary>
    public static string Format(long rials) => rials.ToString("#,0", CultureInfo.InvariantCulture);

    /// <summary>
    /// Accepts Western, Persian and Arabic-Indic digits, an optional leading minus sign, and any of the common
    /// thousands separators (comma, Arabic comma, Arabic thousands separator, apostrophe, spaces). Decimals are refused:
    /// amounts are whole rials.
    /// </summary>
    public static bool TryParse(string? text, out long rials)
    {
        rials = 0;
        if (string.IsNullOrWhiteSpace(text))
        {
            return false;
        }

        var cleaned = new StringBuilder(text.Length);
        foreach (var c in Digits.ToWestern(text.Trim()))
        {
            if (c is ',' or '،' or PersianGroupSeparator or '\'' or ' ' or '\u00A0' or '\u202F')
            {
                continue;
            }

            cleaned.Append(c is '−' ? '-' : c);
        }

        return long.TryParse(cleaned.ToString(), NumberStyles.AllowLeadingSign, CultureInfo.InvariantCulture, out rials);
    }
}
