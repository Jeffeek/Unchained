using Unchained.Pdf.Content;
using Unchained.Pdf.Core;
using Unchained.Pdf.Document;
using Unchained.Pdf.Models;

namespace Unchained.Pdf.Engine.PageResources;

/// <summary>
///     Collects the named colour spaces declared on a page (and on any nested Form XObjects),
///     building a <see cref="ColorSpaceInfo" /> for each. Handles Device*, ICCBased, Separation,
///     DeviceN, Indexed, CalGray, CalRGB and Lab spaces. Extracted from <see cref="PdfPageAdapter" />.
/// </summary>
internal static class PageColorSpaceResolver
{
    internal static IReadOnlyDictionary<string, ColorSpaceInfo> GetColorSpaces(PdfDictionary page, PdfDocumentCore core)
    {
        var result = new Dictionary<string, ColorSpaceInfo>();
        var resources = core.ResolveDict(page[PdfName.Resources]);
        if (resources is null)
            return result;

        // Recurse into form XObjects as well (same pattern as CollectShadings).
        CollectColorSpaces(core, resources, result, 0, new HashSet<int>());
        return result;
    }

    private static void CollectColorSpaces(
        PdfDocumentCore core,
        PdfDictionary? resources,
        IDictionary<string, ColorSpaceInfo> result,
        int depth,
        ISet<int> seen
    )
    {
        if (resources is null || depth > PdfConstants.MaxFormXObjectDepth)
            return;

        var csDict = core.ResolveDict(resources[PdfName.ColorSpace]);
        if (csDict is not null)
        {
            foreach (var (name, value) in csDict.Entries)
            {
                if (result.ContainsKey(name))
                    continue;

                var csObj = value is PdfIndirectReference r
                    ? core.ResolveIndirect(r.ObjectNumber).Value
                    : value;
                var info = BuildColorSpaceInfo(core, csObj);
                if (info is not null)
                    result[name] = info;
            }
        }

        // Recurse into form XObjects.
        foreach (var formResources in core.GetFormXObjectResources(resources, seen))
            CollectColorSpaces(core, formResources, result, depth + 1, seen);
    }

    /// <summary>
    ///     Resolves a colour space operand or entry: a device space, a name in <paramref name="resources" />, or an array.
    ///     Null when it is unknown.
    /// </summary>
    internal static ColorSpaceInfo? Resolve(PdfDocumentCore core, PdfObject? space, PdfDictionary? resources, int depth = 0)
    {
        space = core.ResolveAny(space);
        if (depth > 8)
            return null;
        if (space is PdfArray { Count: 1 } single)
            space = core.ResolveAny(single[0]);
        if (space is PdfArray array)
        {
            return (array[0] as PdfName)?.Value == "Pattern"
                ? new ColorSpaceInfo { Kind = "Pattern", Base = Resolve(core, array[1], resources, depth + 1) }
                : BuildColorSpaceInfo(core, array, depth);
        }

        if (space is not PdfName name)
            return null;

        var device = name.Value switch
        {
            PdfConstants.DeviceGray or "G" => PdfConstants.DeviceGray,
            PdfConstants.DeviceRgb or "RGB" => PdfConstants.DeviceRgb,
            PdfConstants.DeviceCmyk or "CMYK" => PdfConstants.DeviceCmyk,
            _ => null
        };
        if (name.Value == "Pattern")
            return new ColorSpaceInfo { Kind = "Pattern" };

        // §8.6.5.6 — a default space of the resources replaces the device space.
        var spaces = core.ResolveDict(resources?[PdfName.ColorSpace]);
        var entry = spaces?[device is null ? name.Value : device.Replace("Device", "Default", StringComparison.Ordinal)];
        var resolved = entry is null ? null : Resolve(core, entry, device is null ? resources : null, depth + 1);
        return device is null || resolved?.Components == ColorSpaceInfo.Device(device).Components ? resolved : ColorSpaceInfo.Device(device);
    }

    private static ColorSpaceInfo? BuildColorSpaceInfo(PdfDocumentCore core, PdfObject? csObj, int depth = 0)
    {
        if (csObj is PdfIndirectReference r)
            csObj = core.ResolveIndirect(r.ObjectNumber).Value;

        // Direct name — only handle non-Device names as named resources.
        if (csObj is PdfName n)
        {
            return n.Value switch
            {
                PdfConstants.DeviceGray or PdfConstants.DeviceRgb or PdfConstants.DeviceCmyk => null, // handled directly
                "Pattern" => null,
                _ => ColorSpaceInfo.Device(n.Value)
            };
        }

        if (csObj is not PdfArray arr || arr.Count < 1)
            return null;

        var kind = (arr[0] as PdfName)?.Value;
        if (kind is null)
            return null;

        switch (kind)
        {
            case PdfConstants.DeviceGray:
                return ColorSpaceInfo.Device(PdfConstants.DeviceGray);
            case PdfConstants.DeviceRgb:
                return ColorSpaceInfo.Device(PdfConstants.DeviceRgb);
            case PdfConstants.DeviceCmyk:
                return ColorSpaceInfo.Device(PdfConstants.DeviceCmyk);

            case PdfConstants.IccBased when arr.Count >= 2:
            {
                var iccStream = arr[1] is PdfIndirectReference iccRef
                    ? core.ResolveIndirect(iccRef.ObjectNumber).Value as PdfStream
                    : arr[1] as PdfStream;
                // Use /Alternate if present; otherwise infer from /N channel count.
                var altObj = iccStream?.Dictionary[PdfName.Alternate];
                var altName = (altObj as PdfName)?.Value;

                // ReSharper disable once InvertIf
                if (altName is null)
                {
                    var n2 = (int)(iccStream?.Dictionary.Get<PdfInteger>(PdfName.N)?.Value ?? 0);
                    altName = n2 switch { 1 => PdfConstants.DeviceGray, 4 => PdfConstants.DeviceCmyk, _ => PdfConstants.DeviceRgb };
                }

                // The number of components decides; an alternate space that does not fit is an error.
                var alternate = core.ResolveAny(altObj) is PdfArray ? Resolve(core, altObj, null, depth + 1) : null;
                var count = core.ResolveAny(iccStream?.Dictionary[PdfName.N]).ReadInt();
                var profile = iccStream is null ? null : IccProfile.TryRead(iccStream, () => core.DecodeStream(iccStream));
                return new ColorSpaceInfo
                {
                    Kind = PdfConstants.IccBased,
                    Profile = profile?.Components == count && !profile.IsPlain ? profile : null,
                    AlternateSpace = altName,
                    Base = alternate?.Components == count
                        ? alternate
                        : count is 1 or 3 or 4 && ColorSpaceInfo.Device(altName).Components != count
                            ? ColorSpaceInfo.Device(count switch { 1 => PdfConstants.DeviceGray, 4 => PdfConstants.DeviceCmyk, _ => PdfConstants.DeviceRgb })
                            : null
                };
            }

            case PdfConstants.Separation when arr.Count >= 4:
            {
                var altName = core.ResolveBaseSpaceName(arr[2]) ?? PdfConstants.DeviceRgb;
                var fn = PdfFunction.Build(arr[3], core);
                return new ColorSpaceInfo { Kind = kind, TintTransform = fn, AlternateSpace = altName, Base = Resolve(core, arr[2], null, depth + 1), Colorants = [(core.ResolveAny(arr[1]) as PdfName)?.Value ?? string.Empty] };
            }

            case PdfConstants.DeviceN when arr.Count >= 4:
            {
                // arr[1] = names array, arr[2] = alternate space, arr[3] = tint transform
                var altName = core.ResolveBaseSpaceName(arr[2]) ?? PdfConstants.DeviceRgb;
                var fn = PdfFunction.Build(arr[3], core);
                var names = (core.ResolveAny(arr[1]) as PdfArray)?.Elements.Select(n => (core.ResolveAny(n) as PdfName)?.Value ?? string.Empty).ToArray() ?? [];
                return new ColorSpaceInfo { Kind = kind, TintTransform = fn, AlternateSpace = altName, Base = Resolve(core, arr[2], null, depth + 1), Colorants = names };
            }

            case PdfConstants.Indexed when arr.Count >= 4:
            {
                var baseName = core.ResolveBaseSpaceName(arr[1]) ?? PdfConstants.DeviceRgb;
                var baseSpace = Resolve(core, arr[1], null, depth + 1) ?? ColorSpaceInfo.Device(baseName);
                var lookupObj = arr[3];
                if (lookupObj is PdfIndirectReference lr)
                    lookupObj = core.ResolveIndirect(lr.ObjectNumber).Value;
                var lookup = lookupObj switch
                {
                    PdfString s => s.Bytes.ToArray(),
                    PdfStream st => core.DecodeStream(st).ToArray(),
                    _ => []
                };
                var highest = Math.Clamp(core.ResolveAny(arr[2]).ReadInt(), 0, 255);
                // Missing bytes count as 0.
                if (lookup.Length > 0 && lookup.Length < (highest + 1) * baseSpace.Components)
                    Array.Resize(ref lookup, (highest + 1) * baseSpace.Components);
                return lookup.Length == 0
                    ? null
                    : new ColorSpaceInfo { Kind = kind, IndexedLookup = lookup, IndexedBaseChannels = baseSpace.Components, IndexedBaseSpace = baseName, Base = baseSpace, HighestIndex = highest };
            }

            case PdfConstants.CalGray when arr.Count >= 2:
            {
                var dict = core.ResolveDict(arr[1]);
                var gamma = (dict?[PdfName.Gamma]).ReadFloat();
                return ColorSpaceInfo.CalGrayInfo(gamma > 0 ? gamma : 1.0);
            }

            case PdfConstants.CalRgb when arr.Count >= 2:
            {
                var dict = core.ResolveDict(arr[1]);
                var gammaArr = dict?[PdfName.Gamma] is PdfArray ga
                    ? ga.Elements.Select(static e => (double)e.ReadFloat()).ToArray()
                    : null;
                var matArr = dict?[PdfName.Matrix] is PdfArray ma
                    ? ma.Elements.Select(static e => (double)e.ReadFloat()).ToArray()
                    : null;
                return new ColorSpaceInfo { Kind = kind, CalRgbGamma = gammaArr, CalRgbMatrix = matArr, WhitePoint = core.ResolveAny(dict?["WhitePoint"]).ReadDoubleArray() };
            }

            case PdfConstants.Lab:
                return core.ResolveAny((arr.Count > 1 ? core.ResolveDict(arr[1]) : null)?["Range"]).ReadDoubleArray() is { Length: >= 4 } limits && limits[0] <= limits[1] && limits[2] <= limits[3]
                    ? new ColorSpaceInfo { Kind = kind, LabRange = limits }
                    : ColorSpaceInfo.Lab();

            default:
                return null;
        }
    }
}
