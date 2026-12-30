using System.Runtime.InteropServices;
using System.Text;
using System.Text.RegularExpressions;
using Unchained.Pdf.Content;
using Unchained.Pdf.Core;
using Unchained.Pdf.Document;
using Unchained.Pdf.Engine.PageResources;
using Unchained.Pdf.Models;
using Unchained.Pdf.Parsing;

namespace Unchained.Pdf.Engine;

// The bytes of the file, the syntax of its objects, and the limits and entries that any object has to keep.
internal static partial class PdfAValidator
{
    private const int HeaderWindow = 64;

    [GeneratedRegex(@"^xref\s+\d+\s+\d+")]
    private static partial Regex LooseTable();

    [GeneratedRegex(@"^xref(?:\r\n|\r|\n)")]
    private static partial Regex XrefKeyword();

    [GeneratedRegex(@"^\d+ (\d+)(?:\r\n|\r|\n)")]
    private static partial Regex SubsectionHeader();

    [GeneratedRegex(@"^\d+[\0\t\n\f\r ]\d+[\0\t\n\f\r ]obj(?:\r\n|\r|\n)")]
    private static partial Regex ObjectHeader();

    // §6.1.2, §6.1.3, §6.1.4 — the bytes around the objects.
    private static void CheckFileLayout(PdfDocumentCore core, byte[] bytes, bool isPart1, ICollection<PdfAViolation> v)
    {
        var span = bytes.AsSpan();
        var eol = span.IndexOfAny((byte)'\r', (byte)'\n');
        var comment = eol < 0 ? default : span[eol..].TrimStart("\r\n"u8);
        if (comment.Length < 5 || comment[0] != '%' || comment.Slice(1, 4).IndexOfAnyInRange((byte)0, (byte)127) >= 0)
            v.Add(E("6.1.2", "The header is not followed by a comment with four bytes above 127."));

        var end = span.LastIndexOf("%%EOF"u8);
        if (end >= 0 && span[(end + 5)..] is not ([] or [(byte)'\n'] or [(byte)'\r'] or [(byte)'\r', (byte)'\n']))
            v.Add(E("6.1.3", "There is data after the last %%EOF."));

        if (!isPart1)
            return;

        if (core.Trailer["W"] is not null || core.Trailer["XRefStm"] is not null)
            v.Add(E("6.1.4", "Cross-reference streams are not permitted in PDF/A-1."));
        else if (!XrefTableIsWellFormed(bytes))
            v.Add(E("6.1.4", "The cross-reference keyword or a subsection header is not followed by a single end-of-line marker, or has other spacing."));
    }

    // Every table of the file counts, those of earlier revisions too (§6.1.4).
    private static bool XrefTableIsWellFormed(byte[] bytes)
    {
        for (var from = 0; bytes.AsSpan(from).IndexOf("xref"u8) is var at and >= 0; from += at + 4)
        {
            var position = from + at;
            if (position == 0 || !IsLineEnd(bytes[position - 1]) || !LooseTable().IsMatch(Window(position)))
                continue; // "startxref", or the word inside other data

            if (XrefKeyword().Match(Window(position)) is not { Success: true } keyword)
                return false;

            position += keyword.Length;
            while (position < bytes.Length && !bytes.AsSpan(position).TrimStart("\r\n "u8).StartsWith("trailer"u8))
            {
                if (SubsectionHeader().Match(Window(position)) is not { Success: true } header || !int.TryParse(header.Groups[1].ValueSpan, out var count))
                    return false;

                position += header.Length;
                // One line for each entry; some writers make them a byte short, which is no matter of this rule.
                for (; count > 0 && bytes.AsSpan(position).IndexOfAny((byte)'\r', (byte)'\n') is var line and >= 0; count--)
                {
                    position += line;
                    while (position < bytes.Length && IsLineEnd(bytes[position]))
                        position++;
                }
            }
        }

        return true;

        string Window(int start) => Encoding.Latin1.GetString(bytes, start, Math.Min(HeaderWindow, bytes.Length - start));
    }

    // §6.1.7, §6.1.8 — how the objects are written. Objects in object streams have no syntax of their own.
    private static void CheckObjectSyntax(PdfDocumentCore core, byte[] bytes, IReadOnlyList<PdfIndirectObject> objects, ICollection<PdfAViolation> v)
    {
        if (core.IsEncrypted)
            return;

        foreach (var obj in objects)
        {
            if (core.OffsetOf(obj.ObjectNumber) is not { } offset || offset <= 0 || offset >= bytes.Length)
                continue;

            var start = (int)offset;
            if (!char.IsAsciiDigit((char)bytes[start]))
                continue; // a wrong offset is damage, not a matter of syntax

            if (!IsLineEnd(bytes[start - 1]) || !ObjectHeader().IsMatch(Encoding.Latin1.GetString(bytes, start, Math.Min(HeaderWindow, bytes.Length - start))))
            {
                v.Add(E("6.1.8", "The object number, generation and 'obj' are not spaced and ended as required.", obj.ObjectNumber));
                continue;
            }

            var end = -1;
            if (obj.Value is PdfStream stream)
            {
                if (core.ResolveAny(stream.Dictionary[PdfName.Length]) is PdfInteger length && length.Value != stream.Data.Length)
                    v.Add(E("6.1.7", "The /Length of a stream does not match its data.", obj.ObjectNumber));
                if (!MemoryMarshal.TryGetArray(stream.Data, out var data) || data.Array != bytes)
                    continue;

                var keyword = bytes.AsSpan(start, data.Offset - start).LastIndexOf("stream"u8);
                var after = keyword < 0 ? default : bytes.AsSpan(start + keyword + 6, data.Offset - start - keyword - 6);
                var tail = bytes.AsSpan(data.Offset + data.Count);
                var found = tail.IndexOf("endstream"u8);
                if (after is not ([(byte)'\n'] or [(byte)'\r', (byte)'\n']) || found < 1 || !IsLineEnd(tail[found - 1]))
                    v.Add(E("6.1.7", "The keywords 'stream' and 'endstream' are not separated from the data by end-of-line markers.", obj.ObjectNumber));
                if (found >= 0)
                    end = data.Offset + data.Count + found + 9;
            }
            else
                end = start;

            if (end >= 0 && !EndsWell(bytes, end))
                v.Add(E("6.1.8", "The keyword 'endobj' is not on a line of its own.", obj.ObjectNumber));
        }
    }

    private static bool EndsWell(byte[] bytes, int from)
    {
        var lexer = new Lexer(bytes, from);
        try
        {
            while (!lexer.AtEnd)
            {
                var token = lexer.ReadNext();
                if (token.Kind != PdfTokenKind.EndObj)
                    continue;

                var at = (int)token.Offset;
                return IsLineEnd(bytes[at - 1]) && (at + 6 >= bytes.Length || IsLineEnd(bytes[at + 6]));
            }
        }
        catch (PdfException)
        {
            // the parser read the object, so this is damage that another rule reports
        }

        return true;
    }

    private static bool IsLineEnd(byte b) => b is (byte)'\r' or (byte)'\n';

    // ── §6.1.12 Limits, §6.1.7 and §6.1.10 streams, §6.2 graphics dictionaries ───

    private static void CheckValues(PdfDocumentCore core, IReadOnlyList<PdfIndirectObject> objects, bool isPart1, ICollection<PdfAViolation> v)
    {
        var profiles = new HashSet<PdfStream>(ReferenceEqualityComparer.Instance);
        foreach (var obj in objects)
            Walk(obj.Value, obj.ObjectNumber);
        return;

        void Walk(PdfObject value, int number)
        {
            switch (value)
            {
                case PdfStream stream:
                    CheckStream(core, stream, isPart1, number, v);
                    Walk(stream.Dictionary, number);
                break;
                case PdfDictionary dict:
                    if (isPart1 && dict.Entries.Count > 4095)
                        v.Add(E("6.1.12", "A dictionary has more than 4095 entries.", number));
                    if (!isPart1 && dict[PdfName.EF] is not null && (dict[PdfName.F] is null || dict[PdfName.UF] is null))
                        v.Add(E("6.8", "The specification of an embedded file has to have both /F and /UF.", number));
                    foreach (var (key, entry) in dict.Entries)
                    {
                        if (key.Length > 127)
                            v.Add(E("6.1.12", "A name is longer than 127 bytes.", number));
                        Walk(entry, number);
                    }

                break;
                case PdfArray array:
                    if (isPart1 && array.Count > 8191)
                        v.Add(E("6.1.12", "An array has more than 8191 elements.", number));
                    CheckColorSpace(array, number);
                    foreach (var element in array.Elements)
                        Walk(element, number);
                break;
                default:
                    if (BrokenLimit(value, isPart1) is { } broken)
                        v.Add(E(broken.Rule, broken.Text, number));
                break;
            }
        }

        void CheckColorSpace(PdfArray space, int number)
        {
            if (space.Count < 2 || space[0] is not PdfName kind)
                return;

            if (kind.Value == PdfConstants.DeviceN && core.ResolveAny(space[1]) is PdfArray names)
            {
                if (names.Count > (isPart1 ? 8 : 32))
                    v.Add(E("6.1.12", "A DeviceN color space has too many components.", number));
                // Part 2 wants every spot color described on its own (ISO 32000-1 §8.6.6.5, Table 71).
                var colorants = space.Count > 4 ? core.ResolveDict(core.ResolveDict(space[4])?["Colorants"]) : null;
                if (!isPart1 && names.Elements.Any(n => core.ResolveAny(n) is PdfName { Value: not ("Cyan" or "Magenta" or "Yellow" or "Black" or "None") } spot && colorants?[spot.Value] is null))
                    v.Add(E("6.2.4.4", "A spot color of a DeviceN color space is not in its /Colorants.", number));
            }

            // PDF 1.4 knows the profiles of version 2 only (§6.2.3.2). Byte 8 is the version.
            if (!isPart1 || kind.Value != PdfConstants.IccBased || core.ResolveStream(space[1]) is not { } source || !profiles.Add(source))
                return;

            try
            {
                var data = core.DecodeStream(source).ToArray();
                if (data.Length <= 20)
                    return;

                if (data[8] > 2)
                    v.Add(E("6.2.3.2", $"An ICC profile has version {data[8]}, but PDF/A-1 permits version 2 only.", number));
                // Byte 16 starts the name of the colour space, which tells the number of components.
                var components = Encoding.ASCII.GetString(data, 16, 4) switch { "GRAY" => 1, "RGB " or "Lab " => 3, PdfConstants.AbbreviatedCmyk => 4, _ => 0 };
                if (components != core.ResolveAny(source.Dictionary[PdfName.N]).ReadInt())
                    v.Add(E("6.2.3.2", "The number of components (/N) of an ICC profile is wrong.", number));
            }
            catch (PdfException)
            {
                // a profile that cannot be decoded has no version
            }
        }
    }

    // The implementation limits of a value that is no container (ISO 19005-1 §6.1.12, ISO 19005-2 §6.1.13).
    private static (string Rule, string Text)? BrokenLimit(PdfObject value, bool isPart1) => value switch
    {
        PdfInteger { Value: < int.MinValue or > int.MaxValue } => ("6.1.12", "An integer is out of range."),
        PdfReal r when (isPart1 ? Math.Abs(r.Value) > 32767 : Math.Abs(r.Value) > 3.403e38 || (r.Value != 0 && Math.Abs(r.Value) < 1.175e-38)) => ("6.1.12", "A real number is out of range."),
        PdfString s when s.Bytes.Length > (isPart1 ? 65535 : 32767) => ("6.1.12", "A string is too long."),
        PdfString { IsDamagedHex: true } => ("6.1.6", "A hexadecimal string has an odd number of digits, or other characters."),
        PdfName { Value.Length: > 127 } => ("6.1.12", "A name is longer than 127 bytes."),
        _ => null
    };

    private static void CheckStream(PdfDocumentCore core, PdfStream stream, bool isPart1, int number, ICollection<PdfAViolation> v)
    {
        var dict = stream.Dictionary;
        if (dict[PdfName.F] is not null || dict["FFilter"] is not null || dict["FDecodeParms"] is not null)
            v.Add(E("6.1.7", "A stream must not take its data from another file (/F, /FFilter, /FDecodeParms).", number));

        CheckFilters(core, dict[PdfName.Filter], isPart1, number, v);
    }

    // The entries of the images and forms that are drawn, and of the masks of those images.
    private static void CheckDrawnXObjects(PdfDocumentCore core, FontUsage usage, bool isPart1, ICollection<PdfAViolation> v)
    {
        foreach (var number in usage.XObjects)
        {
            if (core.ResolveIndirect(number).Value is not PdfStream { Dictionary: var dict })
                continue;

            if (dict.IsSubtype(PdfConstants.SubtypeImage))
            {
                CheckImage(core, dict, isPart1, number, v);
                foreach (var key in (ReadOnlySpan<PdfName>)[PdfName.SMask, PdfName.Mask])
                {
                    if (core.ResolveStream(dict[key]) is { } mask)
                        CheckImage(core, mask.Dictionary, isPart1, number, v);
                }
            }
            else if (dict.IsSubtype(PdfConstants.XObjectForm))
            {
                if (dict["PS"] is not null || dict.GetName("Subtype2") == "PS")
                    v.Add(E("6.2.5", "A form XObject must not have PostScript (/PS, /Subtype2 /PS).", number));
                if (dict["Ref"] is not null)
                    v.Add(E("6.2.6", "A reference XObject (/Ref) is not permitted.", number));
                if (dict[PdfName.OPI] is not null)
                    v.Add(E("6.2.4", "An XObject must not have /OPI.", number));
            }
            else if (dict.IsSubtype("PS"))
                v.Add(E("6.2.7", "A PostScript XObject is not permitted.", number));
        }
    }

    private static void CheckFilters(PdfDocumentCore core, PdfObject? filter, bool isPart1, int number, ICollection<PdfAViolation> v)
    {
        var value = core.ResolveAny(filter);
        for (var i = 0; i < ((value as PdfArray)?.Count ?? 1); i++)
        {
            if (core.ResolveAny(value is PdfArray all ? all[i] : value) is not PdfName name)
                continue;

            if (name.Value is PdfConstants.FilterLzw or PdfConstants.FilterLzwShort)
                v.Add(E("6.1.10", "LZWDecode filter is not permitted in PDF/A.", number));
            else if (!isPart1 && name.Value is not (PdfConstants.FilterAsciiHex or PdfConstants.FilterAscii85 or PdfConstants.FilterFlate or PdfConstants.FilterRunLength or PdfConstants.FilterCcittFax or PdfConstants.FilterJbig2 or PdfConstants.FilterDct or PdfConstants.FilterJpx or PdfConstants.FilterCrypt))
                v.Add(E("6.1.7.2", $"The filter /{name.Value} is not a standard stream filter.", number));
        }
    }

    // §6.2.4 (part 2: §6.2.8) — the entries of an image dictionary.
    private static void CheckImage(PdfDocumentCore core, PdfDictionary image, bool isPart1, int? number, ICollection<PdfAViolation> v)
    {
        if (image["Alternates"] is not null || image[PdfName.OPI] is not null)
            v.Add(E("6.2.4", "An image must not have /Alternates or /OPI.", number));
        if (core.ResolveAny(image["Interpolate"]) is PdfBoolean { Value: true })
            v.Add(E("6.2.4", "An image must not ask for interpolation (/Interpolate true).", number));

        var isMask = core.ResolveAny(image[PdfName.ImageMask]) is PdfBoolean { Value: true };
        if (core.ResolveAny(image[PdfName.BitsPerComponent]) is PdfInteger bits && !(bits.Value == 1 || (!isMask && (bits.Value is 2 or 4 or 8 || (!isPart1 && bits.Value == 16)))))
            v.Add(E("6.2.4", $"An image has {bits.Value} bits per component, which is not permitted.", number));
        CheckIntent(core.ResolveAny(image["Intent"]), number, v);
    }

    // §6.2.9 — the four intents of ISO 32000-1 §8.6.5.8.
    private static void CheckIntent(PdfObject? intent, int? number, ICollection<PdfAViolation> v)
    {
        if (intent is PdfName { Value: not ("RelativeColorimetric" or "AbsoluteColorimetric" or "Perceptual" or "Saturation") } name)
            v.Add(E("6.2.9", $"The rendering intent /{name.Value} is not one of the standard ones.", number));
    }
}
