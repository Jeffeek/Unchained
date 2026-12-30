using Unchained.Ooxml.Xml;

namespace Unchained.Ooxml.Opc;

/// <summary>
///     Extension methods for <see cref="OpcPackage" /> that are shared across OOXML formats.
/// </summary>
internal static class OpcPackageExtensions
{
    extension(OpcPart source)
    {
        /// <summary>
        ///     Follows relationship <paramref name="relId" /> of this part to its target part. Returns
        ///     <see langword="null" /> when the relationship or the target part is missing.
        /// </summary>
        /// <param name="package">The package holding the target part; <see langword="null" /> yields no part.</param>
        /// <param name="relId">The relationship id to follow.</param>
        /// <param name="uri">The resolved target URI, or an empty string when the relationship is missing.</param>
        public OpcPart? TryGetRelatedPart(OpcPackage? package, string relId, out string uri)
        {
            var rel = source.FindRelationshipById(relId);
            if (rel == null)
            {
                uri = string.Empty;
                return null;
            }

            uri = source.ResolveUri(rel.TargetUri);
            return package?.TryGetPart(uri);
        }
    }

    extension(OpcPackage package)
    {
        /// <summary>
        ///     Ensures a package-level relationship of the given type pointing to <paramref name="target" /> exists,
        ///     creating one with a fresh <c>rIdN</c> identifier if absent.
        /// </summary>
        public void EnsurePackageRelationship(string relType, string target)
        {
            var exists = package.PackageRelationships
                .Any(r => r.RelationshipType.Equals(relType, StringComparison.Ordinal));
            if (exists)
                return;

            package.AddPackageRelationship(FirstFreeId(package.PackageRelationships, RelationshipNames.IdPrefix), relType, target);
        }

        /// <summary>
        ///     Returns a relative URI from <paramref name="sourceUri" /> to <paramref name="targetUri" />.
        ///     Both must be absolute OPC part URIs starting with '/'.
        /// </summary>
        public static string GetRelativeUri(string sourceUri, string targetUri)
        {
            var fromDir = (Path.GetDirectoryName(sourceUri) ?? "/").Replace('\\', '/').TrimEnd('/');
            var fromSegments = fromDir.Split('/', StringSplitOptions.RemoveEmptyEntries);
            var targetSegments = targetUri.TrimStart('/').Split('/');

            // Find common prefix length.
            var common = 0;
            while (common < fromSegments.Length && common < targetSegments.Length - 1 &&
                   string.Equals(fromSegments[common], targetSegments[common], StringComparison.OrdinalIgnoreCase))
                common++;

            var ups = fromSegments.Length - common;
            return string.Concat(Enumerable.Repeat("../", ups)) + string.Join('/', targetSegments.Skip(common));
        }

        /// <summary>
        ///     Finds the next free relationship identifier in <paramref name="partUri" /> using the
        ///     given <paramref name="prefix" />, starting from <c>prefix1</c>.
        /// </summary>
        public string NextFreeRelId(string partUri, string prefix) =>
            FirstFreeId(package.TryGetPart(partUri)?.Relationships ?? [], prefix);
    }

    private static string FirstFreeId(IEnumerable<OpcRelationship> relationships, string prefix)
    {
        var used = new HashSet<string>(relationships.Select(static r => r.Id), StringComparer.Ordinal);
        var n = 1;
        string id;
        do
            id = $"{prefix}{n++}";
        while (!used.Add(id));
        return id;
    }
}
