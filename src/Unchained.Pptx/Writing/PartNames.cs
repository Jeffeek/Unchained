namespace Unchained.Pptx.Writing;

/// <summary>
///     Hands out part names within one save, so that a new or imported part never replaces a loaded one.
/// </summary>
internal sealed class PartNames
{
    private readonly HashSet<string> _used = new(StringComparer.OrdinalIgnoreCase);
    private readonly Dictionary<string, int> _last = new(StringComparer.Ordinal);
    private readonly List<(ReadOnlyMemory<byte> Data, string Uri)> _images = [];
    private readonly List<(string Original, ReadOnlyMemory<byte> Data, string Uri)> _media = [];
    private int _imported;

    /// <summary>Marks the name of a loaded part as taken; an empty name is ignored.</summary>
    public void Reserve(string uri)
    {
        if (uri.Length > 0)
            _ = _used.Add(uri);
    }

    /// <summary>Marks the name of a stored picture as taken; <see cref="UniqueImage" /> gives it to every copy of that picture.</summary>
    public void ReserveImage(string uri, ReadOnlyMemory<byte> data)
    {
        _ = _used.Add(uri);
        _images.Add((data, uri));
    }

    /// <summary>The next free number for all names that <paramref name="toNames" /> builds from it, which are then taken.</summary>
    public int NextNumber(string key, Func<int, string[]> toNames)
    {
        var number = _last.GetValueOrDefault(key);
        string[] names;
        do
            names = toNames(++number);
        while (names.Any(_used.Contains));

        _used.UnionWith(names);
        _last[key] = number;
        return number;
    }

    /// <summary>The next free name of the form <c>prefix1.xml</c>.</summary>
    public string Next(string prefix) => $"{prefix}{NextNumber(prefix, n => [$"{prefix}{n}.xml"])}.xml";

    /// <summary><paramref name="original" /> when it is free, otherwise a new name in the same directory.</summary>
    public string Unique(string original)
    {
        if (_used.Add(original))
            return original;

        var slash = original.LastIndexOf('/') + 1;
        string candidate;
        do
            candidate = $"{original[..slash]}imported{++_imported}_{original[slash..]}";
        while (!_used.Add(candidate));

        return candidate;
    }

    /// <summary>Marks the name of a stored sound or video as taken; <see cref="UniqueMedia" /> gives it to every copy of that part.</summary>
    public void ReserveMedia(string uri, ReadOnlyMemory<byte> data)
    {
        _ = _used.Add(uri);
        _media.Add((uri, data, uri));
    }

    /// <summary>
    ///     The name for a sound or video. A loaded part that several relationships name, e.g. a video of a slide and
    ///     of its clone, is stored once. Equal files with other names stay apart: PowerPoint does not open a
    ///     presentation whose effect sound and played media are one part.
    /// </summary>
    public string UniqueMedia(string original, ReadOnlyMemory<byte> data)
    {
        foreach (var (knownOriginal, knownData, uri) in _media)
        {
            if (knownOriginal.Equals(original, StringComparison.OrdinalIgnoreCase) && knownData.Span.SequenceEqual(data.Span))
                return uri;
        }

        var name = Unique(original);
        _media.Add((original, data, name));
        return name;
    }

    /// <summary>The name for a picture. One picture used by many slides or layouts is stored once.</summary>
    public string UniqueImage(string original, ReadOnlyMemory<byte> data)
    {
        foreach (var (knownData, uri) in _images)
        {
            if (knownData.Span.SequenceEqual(data.Span))
                return uri;
        }

        var name = Unique(original);
        _images.Add((data, name));
        return name;
    }
}
