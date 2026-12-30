using System.Globalization;
using System.Xml.Linq;

namespace Unchained.Ooxml.Xml;

/// <summary>
///     Extension methods and helper utilities for working with <see cref="XElement" /> objects
///     in the context of OOXML parsing and writing.
/// </summary>
internal static class OoXmlHelper
{
    /// <summary>A new XML declaration for an OPC part.</summary>
    internal static XDeclaration Declaration() => new("1.0", "UTF-8", "yes");

    /// <summary>
    ///     Converts an <see cref="XDocument" /> to a UTF-8 byte array with an XML declaration.
    /// </summary>
    public static byte[] ToUtf8Bytes(this XDocument document)
    {
        using var ms = new MemoryStream();
        document.Save(ms);
        return ms.ToArray();
    }

    /// <summary>
    ///     Serializes <paramref name="root" /> as a standalone UTF-8 XML part with a declaration.
    /// </summary>
    internal static byte[] ToPartBytes(this XElement root) =>
        new XDocument(OoXmlHelper.Declaration(), root).ToUtf8Bytes();

    /// <summary>
    ///     Parses an XML byte array into an <see cref="XDocument" />.
    /// </summary>
    public static XDocument ParseXml(byte[] bytes) =>
        XDocument.Load(new MemoryStream(bytes));

    /// <summary>
    ///     Like <see cref="ParseXml" />, but keeps <c>a:t</c> elements that hold only spaces. They are text even without
    ///     <c>xml:space</c>, unlike the <c>t</c> of a spreadsheet, which Excel then reads as empty.
    /// </summary>
    internal static XDocument ParseDrawingXml(byte[] bytes) =>
        RemoveIndentation(XDocument.Load(new MemoryStream(bytes), LoadOptions.PreserveWhitespace));

    /// <inheritdoc cref="ParseDrawingXml(byte[])" />
    internal static XElement ParseDrawingXml(string xml) =>
        RemoveIndentation(XElement.Parse(xml, LoadOptions.PreserveWhitespace));

    private static T RemoveIndentation<T>(T root) where T : XContainer
    {
        root.DescendantNodes()
            .OfType<XText>()
            .Where(static text => text.Parent?.Name != DmlNames.Text && string.IsNullOrWhiteSpace(text.Value))
            .Remove();
        return root;
    }

    // ── Rotation helpers ─────────────────────────────────────────────────────

    /// <summary>
    ///     Converts an OOXML rotation value (in 1/60,000 degrees) to degrees.
    /// </summary>
    public static double OoxmlRotationToDegrees(int ooxmlRotation) =>
        ooxmlRotation / 60_000.0;

    /// <summary>
    ///     Converts degrees to an OOXML rotation value (in 1/60,000 degrees).
    /// </summary>
    public static int DegreesToOoxmlRotation(double degrees) =>
        (int)(degrees * 60_000);

    // ── OOXML-specific helpers ────────────────────────────────────────────────

    /// <summary>
    ///     Parses an OOXML hex ARGB colour string (with optional leading <c>#</c> and 6-digit RGB)
    ///     into a <c>uint</c>. Returns <see langword="false" /> when the input is null, empty,
    ///     or does not represent a valid 6- or 8-digit hex colour.
    /// </summary>
    public static bool TryParseHexArgb(string hex, out uint argb)
    {
        if (string.IsNullOrEmpty(hex))
        {
            argb = 0u;
            return false;
        }

        var h = hex.StartsWith('#') ? hex[1..] : hex;
        if (h.Length == 6)
            h = "FF" + h;
        if (h.Length == 8 && uint.TryParse(h, NumberStyles.HexNumber, CultureInfo.InvariantCulture, out argb))
            return true;

        argb = 0u;
        return false;
    }

    // ── Attribute reading ────────────────────────────────────────────────────

    extension(XElement element)
    {
        /// <summary>
        ///     Returns the string value of an attribute, or <see langword="null" /> if the
        ///     attribute is absent.
        /// </summary>
        public string? GetAttr(string attributeName) =>
            (string?)element.Attribute(attributeName);

        /// <summary>
        ///     Returns the string value of an attribute, or <paramref name="defaultValue" /> if absent.
        /// </summary>
        public string GetAttr(
            string attributeName,
            string defaultValue
        ) => (string?)element.Attribute(attributeName) ?? defaultValue;

        /// <summary>
        ///     Returns the <see langword="long" /> value of an attribute, or <see langword="null" />
        ///     if the attribute is absent or not a valid integer.
        /// </summary>
        public long? GetAttrLong(string attributeName)
        {
            var raw = (string?)element.Attribute(attributeName);
            return raw != null && long.TryParse(raw, out var value) ? value : null;
        }

        /// <summary>
        ///     Returns the <see langword="long" /> value of an attribute, or
        ///     <paramref name="defaultValue" /> if absent or unparseable.
        /// </summary>
        public long GetAttrLong(
            string attributeName,
            long defaultValue
        ) => GetAttrLong(element, attributeName) ?? defaultValue;

        /// <summary>
        ///     Returns the <see langword="int" /> value of an attribute, or <see langword="null" />
        ///     if the attribute is absent or not a valid integer.
        /// </summary>
        public int? GetAttrInt(string attributeName)
        {
            var raw = (string?)element.Attribute(attributeName);
            return raw != null && int.TryParse(raw, out var value) ? value : null;
        }

        /// <summary>
        ///     Returns the <see langword="int" /> value of an attribute, or
        ///     <paramref name="defaultValue" /> if absent or unparseable.
        /// </summary>
        public int GetAttrInt(
            string attributeName,
            int defaultValue
        ) => GetAttrInt(element, attributeName) ?? defaultValue;

        /// <summary>
        ///     Returns the <see langword="double" /> value of an attribute, or <see langword="null" />
        ///     if absent or unparseable.
        /// </summary>
        public double? GetAttrDouble(string attributeName)
        {
            var raw = (string?)element.Attribute(attributeName);
            return raw != null && double.TryParse(
                raw,
                NumberStyles.Float,
                CultureInfo.InvariantCulture,
                out var value
            )
                ? value
                : null;
        }

        /// <summary>
        ///     Returns the <see langword="bool" /> value of an attribute encoded as <c>"1"</c>/<c>"0"</c>
        ///     or <c>"true"</c>/<c>"false"</c>, or <see langword="null" /> if absent.
        /// </summary>
        public bool? GetAttrBool(string attributeName)
        {
            var raw = (string?)element.Attribute(attributeName);
            return raw is null
                ? null
                : raw == "1" || raw.Equals("true", StringComparison.OrdinalIgnoreCase)
                    ? true
                    : raw == "0" || raw.Equals("false", StringComparison.OrdinalIgnoreCase)
                        ? false
                        : null;
        }

        /// <summary>
        ///     Returns the first child element with the given name, or <see langword="null" /> if absent.
        /// </summary>
        public XElement? Child(XName name) =>
            element.Element(name);

        /// <summary>
        ///     Returns the first child element with the given name.
        ///     Throws <see cref="OoXmlException" /> if the element is absent.
        /// </summary>
        public XElement RequiredChild(XName name) =>
            element.Element(name)
            ?? throw new OoXmlException(
                $"Required child element '{name.LocalName}' is missing inside '{element.Name.LocalName}'."
            );

        /// <summary>
        ///     Returns all child elements with the given name.
        /// </summary>
        public IEnumerable<XElement> Children(XName name) =>
            element.Elements(name);

        /// <summary>
        ///     Reads a long integer attribute and wraps it as an <see cref="Emu" />.
        ///     Returns <see cref="Emu.Zero" /> when the attribute is absent.
        /// </summary>
        public Emu GetAttrEmu(string attributeName) =>
            new(GetAttrLong(element, attributeName) ?? 0L);
    }
}
