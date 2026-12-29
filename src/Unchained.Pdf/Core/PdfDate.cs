using System.Globalization;
using System.Text.RegularExpressions;

namespace Unchained.Pdf.Core;

/// <summary>Dates as text strings, <c>D:YYYYMMDDHHmmSSOHH'mm'</c> (ISO 32000-1 §7.9.4).</summary>
internal static partial class PdfDate
{
    /// <summary>Returns null when the text is not a date. Everything after the year is optional; without a zone, UTC is assumed.</summary>
    internal static DateTimeOffset? Parse(string? text)
    {
        if (text is null || Pattern().Match(text) is not { Success: true } match)
            return null;

        // The digits that are missing are those of the first moment of the year.
        var digits = match.Groups[1].Value;
        digits += "00010101000000"[digits.Length..];
        if (!DateTime.TryParseExact(digits, "yyyyMMddHHmmss", CultureInfo.InvariantCulture, DateTimeStyles.None, out var local))
            return null;

        // Z says that the time is UT, so an offset after it is ignored (ISO 32000-1 §7.9.4).
        var minutes = match.Groups[2].Value == "Z" ? 0 : (Number(3) * 60) + Number(4);
        try
        {
            return new DateTimeOffset(local, TimeSpan.FromMinutes(match.Groups[2].Value == "-" ? -minutes : minutes));
        }
        catch (ArgumentException)
        {
            return null; // more than 14 hours, or outside the range of dates
        }

        int Number(int group) => match.Groups[group].Success ? int.Parse(match.Groups[group].ValueSpan, CultureInfo.InvariantCulture) : 0;
    }

    internal static string Format(DateTimeOffset date) => $"D:{date.UtcDateTime.ToString("yyyyMMddHHmmss", CultureInfo.InvariantCulture)}Z";

    // Older files leave out the prefix.
    [GeneratedRegex(@"^\s*(?:D:)?([0-9]{4}(?:[0-9]{2}){0,5})(?:([+\-Z])(?:([0-9]{2})'?([0-9]{2})?'?)?)?\s*$")]
    private static partial Regex Pattern();
}
