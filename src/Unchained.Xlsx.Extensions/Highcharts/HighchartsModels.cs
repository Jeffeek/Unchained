using System.Text.Json;
using System.Text.Json.Serialization;
using Unchained.Xlsx.Extensions.Highcharts.Models;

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
    public static string ToJson(this HighchartsOptions options) =>
        JsonSerializer.Serialize(options, JsonOptions);

    /// <summary>Serialises a single data point, emitting a scalar when only <see cref="DataPoint.Y"/> is set.</summary>
    public static string ToJson(this DataPoint point)
    {
        var opts = new JsonSerializerOptions(JsonOptions);
        opts.Converters.Add(new DataPointJsonConverter());
        return JsonSerializer.Serialize(point, opts);
    }
}

/// <summary>
///     Serialises <see cref="DataPoint"/> as a scalar <c>double</c> when <see cref="DataPoint.IsComplex"/> is
///     <see langword="false"/>, and as an object otherwise.
/// </summary>
internal sealed class DataPointJsonConverter : JsonConverter<DataPoint>
{
    public override DataPoint Read(ref Utf8JsonReader reader, Type typeToConvert, JsonSerializerOptions options) =>
        throw new NotImplementedException();

    public override void Write(Utf8JsonWriter writer, DataPoint value, JsonSerializerOptions options)
    {
        if (value == null)
        {
            writer.WriteNullValue();
        }
        else if (!value.IsComplex)
        {
            writer.WriteNumberValue(value.Y!.Value);
        }
        else
        {
            writer.WriteStartObject();
            if (value.Name is not null) writer.WriteString("name", value.Name);
            if (value.X is not null) writer.WriteNumber("x", value.X.Value);
            if (value.Y is not null) writer.WriteNumber("y", value.Y.Value);
            if (value.Size is not null) writer.WriteNumber("size", value.Size.Value);
            if (value.Color is not null) writer.WriteString("color", value.Color);
            if (value.Selected) writer.WriteBoolean("selected", true);
            if (value.Sliced) writer.WriteBoolean("sliced", true);
            writer.WriteEndObject();
        }
    }
}
