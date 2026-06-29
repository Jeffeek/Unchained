using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.Json.Serialization;

namespace Unchained.Xlsx.Extensions.Highcharts.Models;

/// <summary>
///     Base class for Highcharts models with support for additional properties
///     (arbitrary JSON properties not covered by the typed API).
/// </summary>
public abstract class HighchartsBase
{
    /// <summary>
    ///     Additional properties not covered by the typed API.
    ///     Serialized inline alongside typed properties during JSON output.
    /// </summary>
    [JsonIgnore]
    public Dictionary<string, object>? AdditionalProperties { get; set; }

    /// <summary>
    ///     Serializes this instance to JSON, including any additional properties.
    /// </summary>
    public string ToJson()
    {
        var options = new JsonSerializerOptions
        {
            PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
            DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull
        };

        // Serialize typed properties first
        var json = JsonSerializer.Serialize(this, options);
        var node = JsonNode.Parse(json)!;

        // Merge additional properties
        if (AdditionalProperties is { Count: > 0 })
        {
            foreach (var (key, value) in AdditionalProperties)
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
                        _ => JsonValue.Create(JsonSerializer.Serialize(value, options))
                    };
                }
            }
        }

        return node.ToJsonString(options);
    }
}
