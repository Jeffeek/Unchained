# Unchained.Xlsx.Extensions

Extensions for **Unchained.Xlsx** — adding Highcharts JSON export and other utilities.

## Highcharts Converter

`IHighchartsConverter` converts an `Unchained.Xlsx.Drawings.ChartDrawing` into a strongly-typed `HighchartsOptions` that serialises to camelCase JSON via `System.Text.Json`.

### Usage

```csharp
using Unchained.Xlsx.Extensions.Highcharts;

var converter = new HighchartsConverter();
var options = converter.Convert(chartDrawing);
var json = options.ToJson();
```

### Features

- **Chart type mapping** — all 28 Excel chart types mapped to Highcharts equivalents (`column`, `line`, `bar`, `pie`, `doughnut`, `area`, `scatter`, `bubble`, `line`+polar for radar)
- **Formula-safe data extraction** — reads evaluated values from the chart's underlying data
- **Explicit colour support** — extracts solid RGB fill colours as `#RRGGBB` hex strings; omits the property when not set (frontend theme handles it)
- **Null safety** — `NaN` and `Infinity` data values become `null` in the output; empty titles default to "Untitled Chart"
- **JSON serialisation** — `ToJson()` helper with camelCase policy and null-property omission

### Series-level mapping

Each series is mapped individually, preserving its name, type, colour, and data array. This enables hybrid/mixed charts (e.g. Column + Line) in future iterations where series-level type overrides are respected.

### Colour scheme

By default, only explicitly-set RGB colours on series fills are emitted. To also resolve theme-colour references, pass a `ColorScheme` to the converter:

```csharp
var converter = new HighchartsConverter(colorScheme: document.Styles.ColorScheme);
```
