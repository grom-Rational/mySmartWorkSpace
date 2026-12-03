using System.Globalization;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace MySmartWorkSpace.Core.Rendering;

/// <summary>A drawn chart: Chart.js configuration (JSON) and the height to draw it at (CSS pixels).</summary>
public sealed record ChartRender(string ConfigJson, int Height);

/// <summary>Translates a validated <see cref="ChartSpec"/> into a Chart.js configuration. Only fixed options are emitted, nothing from the model is passed through.</summary>
public static class ChartJsConfigBuilder
{
    private static readonly string[] Palette =
    [
        "#4E79A7", "#F28E2B", "#E15759", "#76B7B2", "#59A14F", "#EDC948", "#B07AA1", "#FF9DA7", "#9C755F", "#BAB0AC",
    ];

    public static ChartRender Build(ChartSpec spec, bool dark)
    {
        ArgumentNullException.ThrowIfNull(spec);
        var text = dark ? "#C9D1DC" : "#4B5563";
        var grid = dark ? "rgba(255,255,255,0.12)" : "rgba(0,0,0,0.10)";
        var circular = spec.Type is ChartType.Pie or ChartType.Doughnut;

        var labels = spec.Labels;
        var series = spec.Series;
        if (spec.Type == ChartType.Histogram)
        {
            (labels, series) = Histogram.Bin(spec);
        }

        var config = new JsonObject
        {
            ["type"] = ChartJsType(spec.Type),
            ["data"] = Data(spec, labels, series),
            ["options"] = Options(spec, series.Count, text, grid, circular),
        };
        var height = spec.Type switch
        {
            ChartType.Pie or ChartType.Doughnut or ChartType.Radar => 420,
            _ => 360,
        };
        return new ChartRender(config.ToJsonString(), height);
    }

    private static string ChartJsType(ChartType type) => type switch
    {
        ChartType.Line or ChartType.Area => "line",
        ChartType.Scatter => "scatter",
        ChartType.Pie => "pie",
        ChartType.Doughnut => "doughnut",
        ChartType.Radar => "radar",
        _ => "bar",
    };

    private static JsonObject Data(ChartSpec spec, IReadOnlyList<string> labels, IReadOnlyList<ChartSeries> series)
    {
        var datasets = new JsonArray();
        for (var i = 0; i < series.Count; i++)
        {
            var s = series[i];
            var color = Palette[i % Palette.Length];
            var dataset = new JsonObject { ["label"] = s.Name };
            switch (spec.Type)
            {
                case ChartType.Scatter:
                    dataset["data"] = new JsonArray([.. s.Points.Select(p => (JsonNode)new JsonObject { ["x"] = p.X, ["y"] = p.Y })]);
                    dataset["backgroundColor"] = color;
                    dataset["borderColor"] = color;
                    dataset["pointRadius"] = 4;
                    break;
                case ChartType.Pie or ChartType.Doughnut:
                    dataset["data"] = Numbers(s.Values);
                    dataset["backgroundColor"] = new JsonArray([.. Enumerable.Range(0, s.Values.Count).Select(n => (JsonNode)Palette[n % Palette.Length])]);
                    dataset["borderWidth"] = 0;
                    break;
                case ChartType.Line or ChartType.Area:
                    dataset["data"] = Numbers(s.Values);
                    dataset["borderColor"] = color;
                    dataset["backgroundColor"] = spec.Type == ChartType.Area ? Rgba(color, 0.35) : color;
                    dataset["fill"] = spec.Type == ChartType.Area;
                    dataset["tension"] = 0.25;
                    dataset["pointRadius"] = s.Values.Count > 60 ? 0 : 3;
                    dataset["borderWidth"] = 2;
                    break;
                case ChartType.Radar:
                    dataset["data"] = Numbers(s.Values);
                    dataset["borderColor"] = color;
                    dataset["backgroundColor"] = Rgba(color, 0.25);
                    dataset["borderWidth"] = 2;
                    dataset["pointRadius"] = 3;
                    break;
                case ChartType.Combo:
                {
                    dataset["data"] = Numbers(s.Values);
                    var asLine = string.Equals(s.Kind, "line", StringComparison.Ordinal);
                    dataset["type"] = asLine ? "line" : "bar";
                    dataset["borderColor"] = color;
                    dataset["backgroundColor"] = color;
                    if (asLine)
                    {
                        dataset["borderWidth"] = 2;
                        dataset["tension"] = 0.25;
                        dataset["order"] = 0;
                    }
                    else
                    {
                        dataset["order"] = 1;
                    }

                    break;
                }

                default: // Bar, Histogram
                    dataset["data"] = Numbers(s.Values);
                    dataset["backgroundColor"] = color;
                    dataset["borderWidth"] = 0;
                    if (spec.Type == ChartType.Histogram)
                    {
                        dataset["categoryPercentage"] = 1.0;
                        dataset["barPercentage"] = 0.98;
                    }

                    break;
            }

            datasets.Add(dataset);
        }

        var data = new JsonObject { ["datasets"] = datasets };
        if (spec.Type != ChartType.Scatter)
        {
            data["labels"] = new JsonArray([.. labels.Select(l => (JsonNode)l)]);
        }

        return data;
    }

    private static JsonObject Options(ChartSpec spec, int seriesCount, string text, string grid, bool circular)
    {
        var plugins = new JsonObject
        {
            ["legend"] = new JsonObject
            {
                ["display"] = circular || seriesCount > 1,
                ["position"] = circular ? "right" : "top",
                ["labels"] = new JsonObject { ["color"] = text },
            },
        };
        plugins["title"] = string.IsNullOrWhiteSpace(spec.Title)
            ? new JsonObject { ["display"] = false }
            : new JsonObject
            {
                ["display"] = true,
                ["text"] = spec.Title,
                ["color"] = text,
                ["font"] = new JsonObject { ["size"] = 15, ["weight"] = "bold" },
                ["padding"] = new JsonObject { ["bottom"] = 12 },
            };

        var options = new JsonObject { ["plugins"] = plugins };
        if (circular)
        {
            return options;
        }

        if (spec.Type == ChartType.Radar)
        {
            options["scales"] = new JsonObject
            {
                ["r"] = new JsonObject
                {
                    ["grid"] = new JsonObject { ["color"] = grid },
                    ["angleLines"] = new JsonObject { ["color"] = grid },
                    ["pointLabels"] = new JsonObject { ["color"] = text },
                    ["ticks"] = new JsonObject { ["color"] = text, ["backdropColor"] = "rgba(0,0,0,0)" },
                    ["beginAtZero"] = true,
                },
            };
            return options;
        }

        var xTitle = spec.XTitle;
        var yTitle = spec.YTitle;
        if (!string.IsNullOrEmpty(spec.Unit))
        {
            yTitle = string.IsNullOrEmpty(yTitle) ? spec.Unit : $"{yTitle} ({spec.Unit})";
        }

        var stackable = spec.Type is ChartType.Bar or ChartType.Line or ChartType.Area or ChartType.Combo or ChartType.Histogram;
        var stacked = spec.Stacked && stackable;
        options["scales"] = new JsonObject
        {
            ["x"] = Axis(xTitle, text, grid, stacked, spec.Type == ChartType.Scatter, beginAtZero: false),
            ["y"] = Axis(yTitle, text, grid, stacked, false, beginAtZero: spec.Type != ChartType.Scatter),
        };
        return options;
    }

    private static JsonObject Axis(string? title, string text, string grid, bool stacked, bool linear, bool beginAtZero)
    {
        var axis = new JsonObject
        {
            ["ticks"] = new JsonObject { ["color"] = text },
            ["grid"] = new JsonObject { ["color"] = grid },
        };
        if (linear)
        {
            axis["type"] = "linear";
        }

        if (stacked)
        {
            axis["stacked"] = true;
        }

        if (beginAtZero)
        {
            axis["beginAtZero"] = true;
        }

        if (!string.IsNullOrEmpty(title))
        {
            axis["title"] = new JsonObject { ["display"] = true, ["text"] = title, ["color"] = text };
        }

        return axis;
    }

    private static JsonArray Numbers(IReadOnlyList<double?> values) =>
        new([.. values.Select(v => v is { } d ? (JsonNode)d : null)]);

    private static string Rgba(string hex, double alpha)
    {
        var r = int.Parse(hex.AsSpan(1, 2), NumberStyles.HexNumber, CultureInfo.InvariantCulture);
        var g = int.Parse(hex.AsSpan(3, 2), NumberStyles.HexNumber, CultureInfo.InvariantCulture);
        var b = int.Parse(hex.AsSpan(5, 2), NumberStyles.HexNumber, CultureInfo.InvariantCulture);
        return string.Create(CultureInfo.InvariantCulture, $"rgba({r},{g},{b},{alpha})");
    }
}

/// <summary>Histogram binning: raw values in, bars out.</summary>
internal static class Histogram
{
    public static (IReadOnlyList<string> Labels, IReadOnlyList<ChartSeries> Series) Bin(ChartSpec spec)
    {
        var all = spec.Series.SelectMany(s => s.Values).Where(v => v.HasValue).Select(v => v!.Value).ToList();
        if (all.Count == 0)
        {
            return ([], spec.Series);
        }

        var min = all.Min();
        var max = all.Max();
        var count = spec.Bins ?? Math.Clamp((int)Math.Ceiling(Math.Sqrt(all.Count)), 1, 50);
        var width = max > min ? (max - min) / count : 1;
        var labels = Enumerable.Range(0, count)
            .Select(i => $"{Format(min + (i * width))}–{Format(min + ((i + 1) * width))}")
            .ToList();
        var binned = new List<ChartSeries>();
        foreach (var series in spec.Series)
        {
            var counts = new double?[count];
            Array.Fill(counts, 0d);
            foreach (var value in series.Values.Where(v => v.HasValue).Select(v => v!.Value))
            {
                var index = max > min ? (int)Math.Min(count - 1, Math.Floor((value - min) / width)) : 0;
                counts[index]++;
            }

            binned.Add(new ChartSeries(series.Name, counts, []));
        }

        return (labels, binned);
    }

    private static string Format(double value) => value.ToString("0.##", CultureInfo.InvariantCulture);
}

/// <summary>The data behind a chart as a tab-separated table (for pasting into Excel).</summary>
public static class ChartTable
{
    public static string ToTsv(ChartSpec spec)
    {
        ArgumentNullException.ThrowIfNull(spec);
        var sb = new StringBuilder();
        if (spec.Type == ChartType.Scatter)
        {
            foreach (var series in spec.Series)
            {
                sb.Append(Cell(series.Name)).Append('\t').Append("x\ty\n");
                foreach (var (x, y) in series.Points)
                {
                    sb.Append('\t').Append(Number(x)).Append('\t').Append(Number(y)).Append('\n');
                }
            }

            return sb.ToString();
        }

        var labels = spec.Labels;
        var series2 = spec.Series;
        if (spec.Type == ChartType.Histogram)
        {
            (labels, series2) = Histogram.Bin(spec);
        }

        sb.Append('\t').AppendJoin('\t', series2.Select(s => Cell(s.Name))).Append('\n');
        for (var row = 0; row < labels.Count; row++)
        {
            sb.Append(Cell(labels[row]));
            foreach (var series in series2)
            {
                sb.Append('\t');
                if (row < series.Values.Count && series.Values[row] is { } value)
                {
                    sb.Append(Number(value));
                }
            }

            sb.Append('\n');
        }

        return sb.ToString();
    }

    private static string Number(double value) => value.ToString("R", CultureInfo.InvariantCulture);

    /// <summary>Tabs and line breaks in a cell would break the table; text that looks like a formula is defused.</summary>
    private static string Cell(string text)
    {
        var clean = text.Replace('\t', ' ').Replace('\r', ' ').Replace('\n', ' ');
        return clean.Length > 0 && clean[0] is '=' or '+' or '-' or '@' ? "'" + clean : clean;
    }
}
