using System.Globalization;
using Unchained.Ooxml.Properties;
using Unchained.Studio.Models;
using static Unchained.Studio.Models.PropertyEntry;

namespace Unchained.Studio.Studio;

/// <summary>Property-panel rows for document metadata, where a missing value shows as <c>(absent)</c>.</summary>
internal static class CorePropertyRows
{
    public static PropertyGroup Core(OoXmlCoreProperties props) =>
        new()
        {
            Header = "Core",
            Entries =
            [
                Text("Title", props.Title),
                Text("Author", props.Author),
                Text("Subject", props.Subject),
                Text("Keywords", props.Keywords),
                Text("Description", props.Description),
                Text("Category", props.Category),
                Text("Last modified by", props.LastModifiedBy)
            ]
        };

    public static PropertyEntry Text(string key, string? value) => Entry(key, value ?? "(absent)");

    public static PropertyEntry Date(string key, DateTimeOffset? value) =>
        Entry(key, value?.ToString("yyyy-MM-dd HH:mm:ss zzz", CultureInfo.InvariantCulture) ?? "(absent)", PropertyValueKind.Date);
}
