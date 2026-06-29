using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.Json.Serialization;

namespace Unchained.Xlsx.Extensions.Highcharts;

/// <summary>
///     Convenience extension for serialising <see cref="HighchartsOptions"/> to JSON.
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
        if (options.AdditionalProperties is { Count: > 0 })
        {
            foreach (var (key, value) in options.AdditionalProperties)
            {
                if (node[key] is null)
                {
                    node[key] = value switch
                    {
                        JsonArray ja => ja,
                        JsonObject jo => jo,
                        JsonNode jn => jn,
                        string s => JsonValue.Create(s),
                        int i => JsonValue.Create(i),
                        double d => JsonValue.Create(d),
                        bool b => JsonValue.Create(b),
                        _ => JsonValue.Create(JsonSerializer.Serialize(value, JsonOptions))
                    };
                }
            }
        }

        // Merge additional properties from chart
        if (options.Chart.AdditionalProperties is { Count: > 0 })
        {
            var chartNode = node["chart"]!;
            foreach (var (key, value) in options.Chart.AdditionalProperties)
            {
                if (chartNode[key] is null)
                {
                    chartNode[key] = value switch
                    {
                        JsonArray ja => ja,
                        JsonObject jo => jo,
                        JsonNode jn => jn,
                        string s => JsonValue.Create(s),
                        int i => JsonValue.Create(i),
                        double d => JsonValue.Create(d),
                        bool b => JsonValue.Create(b),
                        _ => JsonValue.Create(JsonSerializer.Serialize(value, JsonOptions))
                    };
                }
            }
        }

        // Merge additional properties from title
        if (options.Title.AdditionalProperties is { Count: > 0 })
        {
            var titleNode = node["title"]!;
            foreach (var (key, value) in options.Title.AdditionalProperties)
            {
                if (titleNode[key] is null)
                {
                    titleNode[key] = value switch
                    {
                        JsonArray ja => ja,
                        JsonObject jo => jo,
                        JsonNode jn => jn,
                        string s => JsonValue.Create(s),
                        int i => JsonValue.Create(i),
                        double d => JsonValue.Create(d),
                        bool b => JsonValue.Create(b),
                        _ => JsonValue.Create(JsonSerializer.Serialize(value, JsonOptions))
                    };
                }
            }
        }

        return node.ToJsonString(JsonOptions);
    }
}
