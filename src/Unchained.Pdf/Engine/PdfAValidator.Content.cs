using Unchained.Pdf.Content;
using Unchained.Pdf.Core;
using Unchained.Pdf.Document;
using Unchained.Pdf.Engine.PageResources;
using Unchained.Pdf.Models;

namespace Unchained.Pdf.Engine;

// What the content streams do: operators, operands, resources and the graphics states that they select.
internal static partial class PdfAValidator
{
    private sealed class ContentRules(PdfDocumentCore core, bool isPart1, ICollection<PdfAViolation> v)
    {
        private const int MaxSavedStates = 28;

        // ISO 32000-1 Annex A, Table A.1.
        private static readonly HashSet<string> Operators =
        [
            with(StringComparer.Ordinal),
            .. "b B b* B* BDC BI BMC BT BX c cm CS cs d d0 d1 Do DP EI EMC ET EX f F f* G g gs h i ID j J K k l m M MP n q Q re RG rg ri s S SC sc SCN scn sh T* Tc Td TD Tf Tj TJ TL Tm Tr Ts Tw Tz v w W W* y ' \"".Split(' ')
        ];

        private readonly HashSet<PdfObject> _seen = new(ReferenceEqualityComparer.Instance);

        internal void Check(FontUsage.Content content)
        {
            if (!_seen.Add(content.Source))
                return;

            var found = new List<PdfAViolation>();
            var saved = new Stack<Paint>();
            var paint = new Paint();
            var missing = new SortedSet<string>(StringComparer.Ordinal);
            foreach (var op in content.Operators)
            {
                if (!Operators.Contains(op.Name))
                {
                    // A token with other characters is damaged data more likely than an operator, so it only warns.
                    var text = $"A content stream has the operator '{op.Name}', which PDF does not define.";
                    found.Add(op.Name.All(char.IsAsciiLetter) ? E("6.2.10", text) : W("6.2.10", text));
                }

                foreach (var operand in op.Operands)
                    CheckOperand(operand, found);

                var name = (op.Operands.Count > 0 ? op.Operands[^1] as PdfName : null)?.Value;
                switch (op.Name)
                {
                    case "q":
                        saved.Push(paint);
                        if (saved.Count > MaxSavedStates)
                            found.Add(E("6.1.12", "The graphics state is saved more than 28 levels deep."));
                    break;
                    case "Q" when saved.Count > 0:
                        paint = saved.Pop();
                    break;
                    case "ri" when name is not null:
                        CheckIntent(PdfName.Get(name), null, found);
                    break;
                    case "Do" when name is not null:
                        Need("XObject", name);
                    break;
                    case "sh" when name is not null:
                        Need("Shading", name);
                    break;
                    case "Tf" when op.Operands is [PdfName font, ..]:
                        Need("Font", font.Value);
                    break;
                    case "BDC" or "DP" when op.Operands is [_, PdfName properties]:
                        Need("Properties", properties.Value);
                    break;
                    case "gs" when name is not null:
                        Need("ExtGState", name);
                        if (Resource("ExtGState", name) is PdfDictionary state)
                        {
                            CheckState(state, found);
                            paint = paint.With(core, state);
                        }

                    break;
                    case "CS" or "cs" when name is not null:
                        var cmyk = false;
                        if (name is not (PdfConstants.DeviceGray or PdfConstants.DeviceRgb or PdfConstants.DeviceCmyk or PdfConstants.NamePattern))
                        {
                            Need("ColorSpace", name);
                            cmyk = IsIccCmyk(Resource("ColorSpace", name));
                        }

                        paint = op.Name == "CS" ? paint with { StrokeCmyk = cmyk } : paint with { FillCmyk = cmyk };
                    break;
                    case "SCN" or "scn" when name is not null:
                        Need(PdfConstants.NamePattern, name);
                    break;
                    case "G" or "RG" or "K":
                        paint = paint with { StrokeCmyk = false };
                    break;
                    case "g" or "rg" or "k":
                        paint = paint with { FillCmyk = false };
                    break;
                    case "S" or "s" or "f" or "F" or "f*" or "B" or "B*" or "b" or "b*" or "Tj" or "TJ" or "'" or "\"":
                        var strokes = op.Name is "S" or "s" or "B" or "B*" or "b" or "b*";
                        var fills = op.Name is not ("S" or "s");
                        if (!isPart1 && paint.Mode == 1 && ((strokes && paint.Stroke && paint.StrokeCmyk) || (fills && paint.Fill && paint.FillCmyk)))
                            found.Add(E("6.2.4.2", "Overprint mode 1 is used with overprinting of an ICCBased CMYK color space."));
                    break;
                    case "BI" when op.Operands is [.., PdfStream image]:
                        CheckImage(core, image.Dictionary, isPart1, null, found);
                        // Inline images abbreviate the filter names, so only LZW is looked for (§8.9.7, Table 94).
                        if (core.ResolveAny(image.Dictionary[PdfName.Filter]) is var filter && (filter is PdfArray several ? several.Elements : [filter ?? PdfNull.Instance]).Any(static f => f is PdfName { Value: PdfConstants.FilterLzw or PdfConstants.FilterLzwShort }))
                            found.Add(E("6.1.10", "LZWDecode filter is not permitted in PDF/A."));
                    break;
                }
            }

            if (!isPart1 && missing.Count > 0)
                found.Add(E("6.2.2", $"A content stream uses resources that its own /Resources do not have: {string.Join(", ", missing)}."));
            // Once for each stream is enough.
            foreach (var violation in found.DistinctBy(static x => (x.RuleId, x.Description)))
                v.Add(violation);
            return;

            void Need(string category, string name)
            {
                // For a page only what comes from further up counts; a name that is nowhere is another fault.
                if (core.ResolveDict(content.Own?[category])?[name] is null &&
                    (content.Source is not PdfDictionary || core.ResolveDict(content.Resources?[category])?[name] is not null))
                    _ = missing.Add(name);
            }

            PdfObject? Resource(string category, string name) => core.ResolveAny(core.ResolveDict(content.Resources?[category])?[name]);
        }

        private bool IsIccCmyk(PdfObject? space) =>
            space is PdfArray { Count: > 1 } a && core.ResolveAny(a[0]) is PdfName { Value: PdfConstants.IccBased } && core.ResolveStream(a[1]) is { } profile &&
            core.ResolveAny(profile.Dictionary[PdfName.N]).ReadInt() == 4;

        private void CheckOperand(PdfObject operand, ICollection<PdfAViolation> found)
        {
            switch (operand)
            {
                case PdfArray a:
                    foreach (var element in a.Elements)
                        CheckOperand(element, found);
                break;
                case PdfDictionary d:
                    foreach (var entry in d.Entries.Values)
                        CheckOperand(entry, found);
                break;
                default:
                    if (BrokenLimit(operand, isPart1) is { } broken)
                        found.Add(E(broken.Rule, broken.Text));
                break;
            }
        }

        // §6.2.8 (part 2: §6.2.5, §6.2.10) — entries of a graphics state that change how colors come out.
        private void CheckState(PdfDictionary state, ICollection<PdfAViolation> found)
        {
            if (state[PdfName.TR] is not null || (state["TR2"] is { } transfer && core.ResolveAny(transfer) is not PdfName { Value: "Default" }))
                found.Add(E("6.2.8", "A graphics state must not set a transfer function (/TR, /TR2 other than /Default)."));
            CheckIntent(core.ResolveAny(state["RI"]), null, found);
            if (isPart1)
                return;

            if (state["HTP"] is not null)
                found.Add(E("6.2.5", "A graphics state must not have /HTP."));
            var halftone = core.ResolveAny(state["HT"]) is var value && value is PdfStream s ? s.Dictionary : value as PdfDictionary;
            if (halftone is not null && (core.ResolveAny(halftone["HalftoneType"]).ReadInt() is not (1 or 5) || halftone["HalftoneName"] is not null))
                found.Add(E("6.2.5", "A halftone has to be of type 1 or 5 and have no /HalftoneName."));
            foreach (var mode in core.ResolveAny(state[PdfName.BM]) is PdfArray several ? several.Elements : [state[PdfName.BM] ?? PdfNull.Instance])
            {
                if (core.ResolveAny(mode) is PdfName { Value: not ("Normal" or "Compatible" or "Multiply" or "Screen" or "Overlay" or "Darken" or "Lighten" or "ColorDodge" or "ColorBurn" or "HardLight" or "SoftLight" or "Difference" or "Exclusion" or "Hue" or "Saturation" or "Color" or "Luminosity") } blend)
                    found.Add(E("6.2.10", $"The blend mode /{blend.Value} is not a standard one."));
            }
        }

        // The overprint state (ISO 32000-1 §8.6.7).
        private readonly record struct Paint(bool Stroke, bool Fill, int Mode, bool StrokeCmyk, bool FillCmyk)
        {
            internal Paint With(PdfDocumentCore core, PdfDictionary state)
            {
                var stroke = core.ResolveAny(state[PdfName.StrokeOverprint]) is PdfBoolean op ? op.Value : (bool?)null;
                var fill = core.ResolveAny(state[PdfName.FillOverprint]) is PdfBoolean other ? other.Value : stroke;
                return this with { Stroke = stroke ?? Stroke, Fill = fill ?? Fill, Mode = core.ResolveAny(state["OPM"]) is PdfInteger mode ? (int)mode.Value : Mode };
            }
        }
    }
}
