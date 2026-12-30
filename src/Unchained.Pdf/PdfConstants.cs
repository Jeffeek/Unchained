namespace Unchained.Pdf;

/// <summary>PDF specification constants (ISO 32000-1).</summary>
internal static class PdfConstants
{
    // ── Cross-reference table (ISO 32000-1 §7.5.4) ──────────────────────────

    /// <summary>
    ///     Generation number used for the mandatory free head entry (object 0) in an xref table.
    ///     The free list head always carries generation 65535.
    /// </summary>
    internal const int XrefFreeGenerationNumber = 65535;

    /// <summary>
    ///     Number of bytes scanned from the file start or end when searching for the
    ///     linearisation marker (/Linearized) or the xref/%%EOF trailer.
    /// </summary>
    internal const int XrefScanWindowBytes = 1024;

    // ── UTF-16 encoding (ISO 32000-1 §7.9.2.2) ──────────────────────────────

    /// <summary>First byte of the UTF-16 big-endian byte-order mark (0xFE 0xFF).</summary>
    internal const byte Utf16BeBomByte0 = 0xFE;

    /// <summary>Second byte of the UTF-16 big-endian byte-order mark.</summary>
    internal const byte Utf16BeBomByte1 = 0xFF;

    // ── Resource resolution limits ────────────────────────────────────────────

    /// <summary>Maximum depth when recursing into nested Form XObjects — prevents infinite loops on malformed documents.</summary>
    internal const int MaxFormXObjectDepth = 10;

    /// <summary>Maximum nesting of outline items that is read or carried over.</summary>
    internal const int MaxOutlineDepth = 200;

    // ── Device color spaces (ISO 32000-1 §8.6.2) ────────────────────────────

    /// <summary>Device gray color space name.</summary>
    internal const string DeviceGray = "DeviceGray";

    /// <summary>Device RGB color space name.</summary>
    internal const string DeviceRgb = "DeviceRGB";

    /// <summary>Device CMYK color space name.</summary>
    internal const string DeviceCmyk = "DeviceCMYK";

    /// <summary>Calibrated gray color space name.</summary>
    internal const string CalGray = "CalGray";

    /// <summary>Calibrated RGB color space name.</summary>
    internal const string CalRgb = "CalRGB";

    /// <summary>ICC-based color space name.</summary>
    internal const string IccBased = "ICCBased";

    /// <summary>Separation color space name.</summary>
    internal const string Separation = "Separation";

    /// <summary>DeviceN color space name.</summary>
    internal const string DeviceN = "DeviceN";

    /// <summary>Indexed color space name.</summary>
    internal const string Indexed = "Indexed";

    /// <summary>Lab color space name.</summary>
    internal const string Lab = "Lab";

    /// <summary>Form XObject subtype value.</summary>
    internal const string XObjectForm = "Form";

    // ── Standard 14 fonts (ISO 32000-1 §9.6.2) ────────────────────────────────

    /// <summary>Helvetica (sans-serif) Standard 14 font name.</summary>
    internal const string FontHelvetica = "Helvetica";

    /// <summary>Helvetica-Bold Standard 14 font name.</summary>
    internal const string FontHelveticaBold = "Helvetica-Bold";

    // ── Printable ASCII range ────────────────────────────────────────────────

    /// <summary>First printable ASCII character (space, 0x20).</summary>
    internal const byte PrintableAsciiMin = 0x20;

    /// <summary>Last printable ASCII character (tilde ~, 0x7E).</summary>
    internal const byte PrintableAsciiMax = 0x7E;

    // ── PDF/A compliance ─────────────────────────────────────────────────────

    /// <summary>PDF/A-1b conformance marker in XMP metadata.</summary>
    internal const string PdfAIdentifier = "pdfuaid";

    // ── Names matched by value (ISO 32000-1) ────────────────────────────────

    /// <summary>The <c>/CMYK</c> name.</summary>
    internal const string AbbreviatedCmyk = "CMYK";

    /// <summary>The <c>/RGB</c> name.</summary>
    internal const string AbbreviatedRgb = "RGB";

    /// <summary>The <c>/Identity-H</c> name.</summary>
    internal const string EncodingIdentityH = "Identity-H";

    /// <summary>The <c>/Identity-V</c> name.</summary>
    internal const string EncodingIdentityV = "Identity-V";

    /// <summary>The <c>/WinAnsiEncoding</c> name.</summary>
    internal const string EncodingWinAnsi = "WinAnsiEncoding";

    /// <summary>The <c>/Btn</c> name.</summary>
    internal const string FieldTypeButton = "Btn";

    /// <summary>The <c>/Ch</c> name.</summary>
    internal const string FieldTypeChoice = "Ch";

    /// <summary>The <c>/Tx</c> name.</summary>
    internal const string FieldTypeText = "Tx";

    /// <summary>The <c>/ASCII85Decode</c> name.</summary>
    internal const string FilterAscii85 = "ASCII85Decode";

    /// <summary>The <c>/ASCIIHexDecode</c> name.</summary>
    internal const string FilterAsciiHex = "ASCIIHexDecode";

    /// <summary>The <c>/CCITTFaxDecode</c> name.</summary>
    internal const string FilterCcittFax = "CCITTFaxDecode";

    /// <summary>The <c>/CCF</c> name.</summary>
    internal const string FilterCcittFaxShort = "CCF";

    /// <summary>The <c>/Crypt</c> name.</summary>
    internal const string FilterCrypt = "Crypt";

    /// <summary>The <c>/DCTDecode</c> name.</summary>
    internal const string FilterDct = "DCTDecode";

    /// <summary>The <c>/DCT</c> name.</summary>
    internal const string FilterDctShort = "DCT";

    /// <summary>The <c>/FlateDecode</c> name.</summary>
    internal const string FilterFlate = "FlateDecode";

    /// <summary>The <c>/JBIG2Decode</c> name.</summary>
    internal const string FilterJbig2 = "JBIG2Decode";

    /// <summary>The <c>/JPXDecode</c> name.</summary>
    internal const string FilterJpx = "JPXDecode";

    /// <summary>The <c>/LZWDecode</c> name.</summary>
    internal const string FilterLzw = "LZWDecode";

    /// <summary>The <c>/LZW</c> name.</summary>
    internal const string FilterLzwShort = "LZW";

    /// <summary>The <c>/RunLengthDecode</c> name.</summary>
    internal const string FilterRunLength = "RunLengthDecode";

    /// <summary>The <c>/CIDFontType2</c> name.</summary>
    internal const string FontCidType2 = "CIDFontType2";

    /// <summary>The <c>/Symbol</c> name.</summary>
    internal const string FontSymbol = "Symbol";

    /// <summary>The <c>/TrueType</c> name.</summary>
    internal const string FontTrueType = "TrueType";

    /// <summary>The <c>/Type0</c> name.</summary>
    internal const string FontType0 = "Type0";

    /// <summary>The <c>/Type3</c> name.</summary>
    internal const string FontType3 = "Type3";

    /// <summary>The <c>/ZapfDingbats</c> name.</summary>
    internal const string FontZapfDingbats = "ZapfDingbats";

    /// <summary>The <c>/.notdef</c> name.</summary>
    internal const string GlyphNotDef = ".notdef";

    /// <summary>The <c>/Identity</c> name.</summary>
    internal const string IdentityName = "Identity";

    /// <summary>The <c>/Pattern</c> name.</summary>
    internal const string NamePattern = "Pattern";

    /// <summary>The <c>/GTS_PDFA1</c> name.</summary>
    internal const string OutputIntentPdfA = "GTS_PDFA1";

    /// <summary>The <c>/Off</c> name.</summary>
    internal const string StateOff = "Off";

    /// <summary>The <c>/Image</c> name.</summary>
    internal const string SubtypeImage = "Image";

    /// <summary>The <c>/Link</c> name.</summary>
    internal const string SubtypeLink = "Link";

    /// <summary>The <c>/Popup</c> name.</summary>
    internal const string SubtypePopup = "Popup";

    /// <summary>The <c>/Widget</c> name.</summary>
    internal const string SubtypeWidget = "Widget";
}
