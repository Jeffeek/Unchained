namespace Unchained.Pptx.Writing;

/// <summary>
///     Hands out part names within one save, so that a new or imported part never replaces a loaded one.
/// </summary>
internal sealed class PartNames
{
    private readonly HashSet<string> _used = new(StringComparer.OrdinalIgnoreCase);
    private readonly Dictionary<string, int> _last = new(StringComparer.Ordinal);
    private readonly Dictionary<string, List<(byte[] Data, string Uri)>> _images = new(StringComparer.OrdinalIgnoreCase);
    private int _imported;

    /// <summary>Marks the name of a loaded part as taken; an empty name is ignored.</summary>
    public void Reserve(string uri)
    {
        if (uri.Length > 0)
            _ = _used.Add(uri);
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

    /// <summary>The name for a picture. One picture used by many layouts is stored once.</summary>
    public string UniqueImage(string original, byte[] data)
    {
        if (!_images.TryGetValue(original, out var known))
            _images[original] = known = [];

        foreach (var (knownData, uri) in known)
        {
            if (ReferenceEquals(knownData, data) || knownData.AsSpan().SequenceEqual(data))
                return uri;
        }

        var name = Unique(original);
        known.Add((data, name));
        return name;
    }
}
