using Unchained.Ooxml.Drawing;
using Unchained.Ooxml.Text;

namespace Unchained.Pptx.Export;

/// <summary>Shared text helpers (escaping, font-family resolution) for the HTML-family export writers.</summary>
internal static class ExportText
{
    /// <summary>
    ///     Escapes the five XML/HTML special characters (&amp;, &lt;, &gt;, ", ')
    ///     so <paramref name="text" /> can be embedded in HTML markup or attribute values.
    /// </summary>
    internal static string EscapeHtml(string text) =>
        text.Replace("&", "&amp;")
            .Replace("<", "&lt;")
            .Replace(">", "&gt;")
            .Replace("\"", "&quot;")
            .Replace("'", "&#39;");

    /// <summary>
    ///     Builds an inline <c>data:</c> URI (base64-encoded) for embedding image bytes
    ///     directly in HTML <c>&lt;img&gt;</c> or SVG <c>&lt;image&gt;</c> markup.
    /// </summary>
    internal static string ToBase64DataUri(ReadOnlyMemory<byte> data, string contentType) =>
        $"data:{contentType};base64,{Convert.ToBase64String(data.ToArray())}";

    internal static string EscapeCssIdentifier(string value) =>
        value.Replace("\\", @"\\").Replace("\"", "\\\"").Replace("'", "\\'");

    /// <summary>
    ///     Resolves the effective font family name for a run, expanding theme references
    ///     and falling back to the configured default.
    /// </summary>
    internal static string ResolveFontFamily(string? latinFont, FontScheme fontScheme) =>
        !string.IsNullOrEmpty(latinFont)
            ? latinFont switch
            {
                TextConstants.ThemeMajorLatinFont => fontScheme.MajorFont.LatinFont is { Length: > 0 } mj ? mj : TextConstants.FallbackLatinFont,
                TextConstants.ThemeMinorLatinFont => fontScheme.MinorFont.LatinFont is { Length: > 0 } mn ? mn : TextConstants.FallbackLatinFont,
                _ => latinFont
            }
            : TextConstants.FallbackLatinFont;
}
