using System.Text;
using Unchained.Pdf.Core;
using Unchained.Pdf.Engine.PageResources;
using Unchained.Pdf.Models;

namespace Unchained.Pdf.Content;

/// <summary>
///     Walks a list of <see cref="ContentOperator" /> instances and extracts positioned text
///     spans according to the PDF text object state machine (ISO 32000-1 §9.3–9.4).
///     Tracks the CTM (via <c>q</c>/<c>Q</c>/<c>cm</c>) and maps each text origin through it, so
///     translated / rotated / scaled coordinate systems position text correctly. Span widths and
///     font sizes are reported in device space (scaled by the CTM's average linear scale).
/// </summary>
internal static class TextExtractor
{
    // Spans whose Y coordinates differ by less than this threshold are merged into one line.
    private const double LineThreshold = 2.0;

    /// <summary>
    ///     Extracts text spans from <paramref name="operators" />, resolving font resource names
    ///     from <paramref name="fontNameMap" /> (resource name → base font name).
    ///     Returns spans sorted by reading order (Y descending, then X ascending).
    /// </summary>
    internal static IReadOnlyList<TextSpan> Extract(
        IEnumerable<ContentOperator> operators,
        IReadOnlyDictionary<string, string> fontNameMap,
        IReadOnlyDictionary<string, IReadOnlyDictionary<uint, string>>? toUnicodeMaps = null)
    {
        var spans = new List<TextSpan>();

        // Text state
        var tmA = 1.0;
        var tmB = 0.0;
        var tmC = 0.0;
        var tmD = 1.0;
        var tmE = 0.0;
        var tmF = 0.0; // text matrix (a b c d e f)
        var tlmA = 1.0;
        var tlmB = 0.0;
        var tlmC = 0.0;
        var tlmD = 1.0;
        var tlmE = 0.0;
        var tlmF = 0.0; // text line matrix

        var fontSize = 0.0;
        var fontName = string.Empty;
        var fontResourceName = string.Empty;
        var tc = 0.0;   // character spacing
        var tw = 0.0;   // word spacing
        var th = 100.0; // horizontal scaling (%)
        var tl = 0.0;   // leading
        var inText = false;

        // Current transformation matrix [a b c d e f] and its save/restore stack.
        // Text is positioned by Trm = TextMatrix × CTM, so the CTM must be tracked to place
        // text correctly on rotated/scaled/translated pages (ISO 32000-1 §9.4.4).
        var ctm = new[] { 1.0, 0, 0, 1, 0, 0 };
        var ctmStack = new Stack<double[]>();

        foreach (var op in operators)
        {
            switch (op.Name)
            {
                // ── Graphics state save/restore — Q restores the CTM (and clip, colour…),
                // but NOT the text state, which we track independently.
                case "q":
                    ctmStack.Push((double[])ctm.Clone());
                break;
                case "Q":
                    if (ctmStack.Count > 0) ctm = ctmStack.Pop();
                break;
                case "cm" when op.Operands.Count >= 6:
                {
                    double[] m =
                    [
                        op.Operands[0].ReadIntOrReal(), op.Operands[1].ReadIntOrReal(),
                        op.Operands[2].ReadIntOrReal(), op.Operands[3].ReadIntOrReal(),
                        op.Operands[4].ReadIntOrReal(), op.Operands[5].ReadIntOrReal()
                    ];
                    ctm = MultiplyMatrix(m, ctm); // cm pre-concatenates: CTM = m × CTM
                    break;
                }

                // ── Text object ──────────────────────────────────────────────
                case "BT":
                {
                    inText = true;
                    // Reset text matrix to identity at start of each text object.
                    tmA = 1;
                    tmB = 0;
                    tmC = 0;
                    tmD = 1;
                    tmE = 0;
                    tmF = 0;
                    tlmA = 1;
                    tlmB = 0;
                    tlmC = 0;
                    tlmD = 1;
                    tlmE = 0;
                    tlmF = 0;
                    break;
                }
                case "ET":
                {
                    inText = false;
                    break;
                }

                // ── Font selection ────────────────────────────────────────────
                case "Tf" when inText && op.Operands.Count >= 2:
                {
                    var resName = (op.Operands[0] as PdfName)?.Value ?? string.Empty;
                    fontName = fontNameMap.GetValueOrDefault(resName, resName);
                    fontResourceName = resName;
                    fontSize = op.Operands[1].ReadIntOrReal();
                    break;
                }

                // ── Text state parameters ─────────────────────────────────────
                case "Tc" when op.Operands.Count >= 1:
                {
                    tc = op.Operands[0].ReadIntOrReal();
                    break;
                }
                case "Tw" when op.Operands.Count >= 1:
                {
                    tw = op.Operands[0].ReadIntOrReal();
                    break;
                }
                case "Tz" when op.Operands.Count >= 1:
                {
                    th = op.Operands[0].ReadIntOrReal();
                    break;
                }
                case "TL" when op.Operands.Count >= 1:
                {
                    tl = op.Operands[0].ReadIntOrReal();
                    break;
                }

                // ── Text positioning ──────────────────────────────────────────
                case "Td" when inText && op.Operands.Count >= 2:
                {
                    var tx = op.Operands[0].ReadIntOrReal();
                    var ty = op.Operands[1].ReadIntOrReal();
                    MoveLine(
                        tx,
                        ty,
                        ref tlmA,
                        ref tlmB,
                        ref tlmC,
                        ref tlmD,
                        ref tlmE,
                        ref tlmF,
                        ref tmA,
                        ref tmB,
                        ref tmC,
                        ref tmD,
                        ref tmE,
                        ref tmF
                    );
                    break;
                }
                case "TD" when inText && op.Operands.Count >= 2:
                {
                    var tx = op.Operands[0].ReadIntOrReal();
                    var ty = op.Operands[1].ReadIntOrReal();
                    tl = -ty;
                    MoveLine(
                        tx,
                        ty,
                        ref tlmA,
                        ref tlmB,
                        ref tlmC,
                        ref tlmD,
                        ref tlmE,
                        ref tlmF,
                        ref tmA,
                        ref tmB,
                        ref tmC,
                        ref tmD,
                        ref tmE,
                        ref tmF
                    );
                    break;
                }
                case "T*" when inText:
                {
                    MoveLine(
                        0,
                        -tl,
                        ref tlmA,
                        ref tlmB,
                        ref tlmC,
                        ref tlmD,
                        ref tlmE,
                        ref tlmF,
                        ref tmA,
                        ref tmB,
                        ref tmC,
                        ref tmD,
                        ref tmE,
                        ref tmF
                    );
                    break;
                }
                case "Tm" when inText && op.Operands.Count >= 6:
                {
                    // Tm a b c d e f — set both text and line matrix directly.
                    tmA = op.Operands[0].ReadIntOrReal();
                    tmB = op.Operands[1].ReadIntOrReal();
                    tmC = op.Operands[2].ReadIntOrReal();
                    tmD = op.Operands[3].ReadIntOrReal();
                    tmE = op.Operands[4].ReadIntOrReal();
                    tmF = op.Operands[5].ReadIntOrReal();
                    tlmA = tmA;
                    tlmB = tmB;
                    tlmC = tmC;
                    tlmD = tmD;
                    tlmE = tmE;
                    tlmF = tmF;
                    break;
                }

                // ── Text showing ──────────────────────────────────────────────
                case "Tj" when inText && op.Operands.Count >= 1:
                {
                    if (op.Operands[0] is PdfString s)
                    {
                        ShowString(
                            s.GetBinaryBytes().Span,
                            fontName,
                            fontSize,
                            tc,
                            tw,
                            th,
                            ref tmE,
                            ref tmF,
                            ctm,
                            spans,
                            toUnicodeMaps?.GetValueOrDefault(fontResourceName)
                        );
                    }

                    break;
                }
                case "'" when inText && op.Operands.Count >= 1:
                {
                    MoveLine(
                        0,
                        -tl,
                        ref tlmA,
                        ref tlmB,
                        ref tlmC,
                        ref tlmD,
                        ref tlmE,
                        ref tlmF,
                        ref tmA,
                        ref tmB,
                        ref tmC,
                        ref tmD,
                        ref tmE,
                        ref tmF
                    );
                    if (op.Operands[0] is PdfString s2)
                    {
                        ShowString(
                            s2.GetBinaryBytes().Span,
                            fontName,
                            fontSize,
                            tc,
                            tw,
                            th,
                            ref tmE,
                            ref tmF,
                            ctm,
                            spans,
                            toUnicodeMaps?.GetValueOrDefault(fontResourceName)
                        );
                    }

                    break;
                }
                case "\"" when inText && op.Operands.Count >= 3:
                {
                    tw = op.Operands[0].ReadIntOrReal();
                    tc = op.Operands[1].ReadIntOrReal();
                    MoveLine(
                        0,
                        -tl,
                        ref tlmA,
                        ref tlmB,
                        ref tlmC,
                        ref tlmD,
                        ref tlmE,
                        ref tlmF,
                        ref tmA,
                        ref tmB,
                        ref tmC,
                        ref tmD,
                        ref tmE,
                        ref tmF
                    );
                    if (op.Operands[2] is PdfString s3)
                    {
                        ShowString(
                            s3.GetBinaryBytes().Span,
                            fontName,
                            fontSize,
                            tc,
                            tw,
                            th,
                            ref tmE,
                            ref tmF,
                            ctm,
                            spans,
                            toUnicodeMaps?.GetValueOrDefault(fontResourceName)
                        );
                    }

                    break;
                }
                case "TJ" when inText && op.Operands.Count >= 1:
                {
                    if (op.Operands[0] is PdfArray arr)
                    {
                        ShowArray(
                            arr,
                            fontName,
                            fontSize,
                            tc,
                            tw,
                            th,
                            ref tmE,
                            ref tmF,
                            ctm,
                            spans,
                            toUnicodeMaps?.GetValueOrDefault(fontResourceName)
                        );
                    }

                    break;
                }
            }
        }

        return SortByReadingOrder(spans);
    }

    // ── Text matrix helpers ───────────────────────────────────────────────────

    // Td tx ty: Tlm = [1 0 0 1 tx ty] × Tlm; Tm = Tlm
    private static void MoveLine(
        double tx,
        double ty,
        ref double tlmA,
        ref double tlmB,
        ref double tlmC,
        ref double tlmD,
        ref double tlmE,
        ref double tlmF,
        // ReSharper disable RedundantAssignment
        ref double tmA,
        ref double tmB,
        ref double tmC,
        ref double tmD,
        ref double tmE,
        ref double tmF
        // ReSharper restore RedundantAssignment
    )
    {
        // Multiply [1 0 0 1 tx ty] × Tlm (column-major 3×3)
        // Result: a'=tlmA, b'=tlmB, c'=tlmC, d'=tlmD
        //         e' = tx*tlmA + ty*tlmC + tlmE
        //         f' = tx*tlmB + ty*tlmD + tlmF
        var newE = (tx * tlmA) + (ty * tlmC) + tlmE;
        var newF = (tx * tlmB) + (ty * tlmD) + tlmF;
        tlmE = newE;
        tlmF = newF;
        tmA = tlmA;
        tmB = tlmB;
        tmC = tlmC;
        tmD = tlmD;
        tmE = tlmE;
        tmF = tlmF;
    }

    // ── String rendering ──────────────────────────────────────────────────────

    private static void ShowString(
        ReadOnlySpan<byte> bytes,
        string fontName,
        double fontSize,
        double tc,
        double tw,
        double th,
        ref double tmE,
        ref double tmF,
        IReadOnlyList<double> ctm,
        ICollection<TextSpan> spans,
        IReadOnlyDictionary<uint, string>? toUnicodeMap = null
    )
    {
        if (bytes.IsEmpty || fontSize <= 0)
            return;

        // Map char codes to Unicode using the ToUnicode CMap when available.
        // Composite (Type0/CID) fonts use 2-byte big-endian codes; simple fonts use 1-byte.
        // This mirrors the logic in PageRenderer.Text.cs to ensure consistent decoding.
        string text;
        if (toUnicodeMap is { Count: > 0 })
        {
            var sb = new StringBuilder();
            var span = bytes;
            while (!span.IsEmpty)
            {
                var code2 = span.Length >= 2 ? (uint)((span[0] << 8) | span[1]) : 0;
                uint code1 = span[0];
                if (span.Length >= 2 && toUnicodeMap.TryGetValue(code2, out var u2))
                {
                    sb.Append(u2);
                    span = span[2..];
                }
                else if (toUnicodeMap.TryGetValue(code1, out var u1))
                {
                    sb.Append(u1);
                    span = span[1..];
                }
                else
                {
                    sb.Append((char)code1);
                    span = span[1..];
                }
            }
            text = sb.ToString();
        }
        else
        {
            text = Encoding.Latin1.GetString(bytes);
        }
        // Text origin (tmE, tmF) is in user space; map through the CTM to device space so
        // translated / rotated / scaled coordinate systems position text correctly.
        var startX = (tmE * ctm[0]) + (tmF * ctm[2]) + ctm[4];
        var startY = (tmE * ctm[1]) + (tmF * ctm[3]) + ctm[5];
        var totalAdvance = 0.0;

        foreach (var ch in text)
        {
            var w = Standard14Widths.Get(fontName, ch);
            var advance = ((w / 1000.0 * fontSize) + tc) * (th / 100.0);
            if (ch == ' ') advance += tw * (th / 100.0);
            totalAdvance += advance;
        }

        tmE += totalAdvance;

        if (text.Length <= 0)
            return;

        // Scale the reported width and font size by the CTM's average linear scale so
        // downstream consumers see device-space magnitudes.
        var ctmScale = CtmScale(ctm);
        spans.Add(
            new TextSpan(
                text,
                startX,
                startY,
                totalAdvance * ctmScale,
                fontSize * ctmScale,
                fontName
            )
        );
    }

    private static void ShowArray(
        PdfArray arr,
        string fontName,
        double fontSize,
        double tc,
        double tw,
        double th,
        ref double tmE,
        ref double tmF,
        IReadOnlyList<double> ctm,
        ICollection<TextSpan> spans,
        IReadOnlyDictionary<uint, string>? toUnicodeMap = null
    )
    {
        foreach (var elem in arr.Elements)
        {
            switch (elem)
            {
                case PdfString s:
                    ShowString(
                        s.GetBinaryBytes().Span,
                        fontName,
                        fontSize,
                        tc,
                        tw,
                        th,
                        ref tmE,
                        ref tmF,
                        ctm,
                        spans
                    );
                break;
                case PdfInteger n:
                    // Negative = kern (move text position); positive = gap.
                    // Displacement is in 1/1000 em, moves in opposite direction to text flow.
                    tmE -= n.Value / 1000.0 * fontSize * (th / 100.0);
                break;
                case PdfReal r:
                    tmE -= r.Value / 1000.0 * fontSize * (th / 100.0);
                break;
            }
        }
    }

    // ── Reading order sort ────────────────────────────────────────────────────

    private static IReadOnlyList<TextSpan> SortByReadingOrder(IEnumerable<TextSpan> spans) =>
        spans
            .OrderByDescending(static s => s.Y)
            .ThenBy(static s => s.X)
            .ToList();

    // ── Utilities ─────────────────────────────────────────────────────────────

    // Row-major [a b c d e f] affine matrix multiply: result = m1 × m2 (apply m1 first).
    private static double[] MultiplyMatrix(IReadOnlyList<double> m1, IReadOnlyList<double> m2) =>
    [
        (m1[0] * m2[0]) + (m1[1] * m2[2]),
        (m1[0] * m2[1]) + (m1[1] * m2[3]),
        (m1[2] * m2[0]) + (m1[3] * m2[2]),
        (m1[2] * m2[1]) + (m1[3] * m2[3]),
        (m1[4] * m2[0]) + (m1[5] * m2[2]) + m2[4],
        (m1[4] * m2[1]) + (m1[5] * m2[3]) + m2[5]
    ];

    // Average linear scale of a CTM (geometric mean of the two basis-vector magnitudes).
    private static double CtmScale(IReadOnlyList<double> m)
    {
        var sx = Math.Sqrt((m[0] * m[0]) + (m[1] * m[1]));
        var sy = Math.Sqrt((m[2] * m[2]) + (m[3] * m[3]));
        var s = Math.Sqrt(sx * sy);
        return s > 1e-6 ? s : 1.0;
    }

    // ── Plain text reconstruction from sorted spans ───────────────────────────

    /// <summary>
    ///     Joins sorted <paramref name="spans" /> into a plain string, inserting
    ///     newlines between distinct lines and spaces between spans on the same line.
    /// </summary>
    internal static string SpansToText(IReadOnlyList<TextSpan> spans)
    {
        if (spans.Count == 0) return string.Empty;

        var sb = new StringBuilder();
        var prevY = spans[0].Y;
        var prevEndX = spans[0].X + spans[0].Width;

        for (var i = 0; i < spans.Count; i++)
        {
            var span = spans[i];

            if (i > 0)
            {
                if (Math.Abs(span.Y - prevY) > LineThreshold)
                    sb.Append('\n');
                else if (span.X > prevEndX + 1.0)
                    sb.Append(' ');
            }

            sb.Append(span.Text);
            prevY = span.Y;
            prevEndX = span.X + span.Width;
        }

        return sb.ToString();
    }
}
