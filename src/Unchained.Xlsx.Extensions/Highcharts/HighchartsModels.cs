using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.Json.Serialization;
using Unchained.Xlsx.Extensions.Highcharts.Models;

namespace Unchained.Xlsx.Extensions.Highcharts;

/// <summary>
///     Convenience extension for serialising <see cref="HighchartsOptions" /> to JSON.
/// </summary>
public static class HighchartsJsonExtensions
{
    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull
    };

    /// <summary>Serialises this options object to camelCase JSON, ignoring null properties.</summary>
    public static string ToJson(this HighchartsOptions options)
    {
        var json = JsonSerializer.Serialize(options, JsonOptions);
        var node = JsonNode.Parse(json)!;

        // Merge additional properties from root
        MergeAdditionalProperties(node, options.AdditionalProperties, JsonOptions);

        // Merge additional properties from chart
        MergeAdditionalProperties(node["chart"]!, options.Chart.AdditionalProperties, JsonOptions);

        // Merge additional properties from title
        MergeAdditionalProperties(node["title"]!, options.Title.AdditionalProperties, JsonOptions);

        return node.ToJsonString(JsonOptions);
    }

    private static void MergeAdditionalProperties(
        JsonNode target,
        IDictionary<string, object>? additional,
        JsonSerializerOptions opts
    )
    {
        if (additional is null || additional.Count == 0) return;

        foreach (var (key, value) in additional)
        {
            if (target[key] is not null) continue;

            target[key] = value switch
            {
                JsonArray ja => ja,
                JsonObject jo => jo,
                JsonNode jn => jn,
                string s => JsonValue.Create(s),
                int i => JsonValue.Create(i),
                double d => JsonValue.Create(d),
                bool b => JsonValue.Create(b),
                _ => JsonValue.Create(JsonSerializer.Serialize(value, opts))
            };
        }
    }
}
