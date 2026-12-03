using System.Globalization;
using System.Text.Json;
using MySmartWorkSpace.Core.Localization;

namespace MySmartWorkSpace.Core.Rendering;

/// <summary>
/// Parses and validates the JSON of a <c>chart</c> block. Unknown keys are ignored, numbers must be finite,
/// and <see cref="RenderLimits"/> apply. Problems come back as readable messages with the path of the value.
/// </summary>
public static class ChartSpecParser
{
    private static readonly JsonDocumentOptions Options = new() { AllowTrailingCommas = true, CommentHandling = JsonCommentHandling.Skip, MaxDepth = 16 };

    public static ChartSpecResult Parse(string? json)
    {
        if (string.IsNullOrWhiteSpace(json))
        {
            return ChartSpecResult.Fail(Loc.T("Der chart-Block ist leer.", "The chart block is empty."));
        }

        JsonDocument document;
        try
        {
            document = JsonDocument.Parse(json, Options);
        }
        catch (JsonException ex)
        {
            return ChartSpecResult.Fail(Loc.T($"Kein gültiges JSON: {ex.Message}", $"Not valid JSON: {ex.Message}"));
        }

        using (document)
        {
            var root = document.RootElement;
            if (root.ValueKind != JsonValueKind.Object)
            {
                return ChartSpecResult.Fail(Loc.T("Das JSON muss ein Objekt sein.", "The JSON must be an object."));
            }

            return ParseObject(root);
        }
    }

    private static ChartSpecResult ParseObject(JsonElement root)
    {
        var typeText = Text(root, "type")?.Trim().ToLowerInvariant();
        var type = typeText switch
        {
            "bar" or "column" or "balken" => ChartType.Bar,
            "line" or "linie" => ChartType.Line,
            "area" or "fläche" or "flaeche" => ChartType.Area,
            "scatter" or "xy" => ChartType.Scatter,
            "pie" or "kreis" => ChartType.Pie,
            "doughnut" or "donut" => ChartType.Doughnut,
            "radar" => ChartType.Radar,
            "histogram" or "histogramm" => ChartType.Histogram,
            "combo" or "kombi" => ChartType.Combo,
            _ => (ChartType?)null,
        };
        if (type is null)
        {
            return ChartSpecResult.Fail(Loc.T(
                $"type „{typeText}“ ist unbekannt. Erlaubt: bar, line, area, scatter, pie, doughnut, radar, histogram, combo.",
                $"type “{typeText}” is unknown. Allowed: bar, line, area, scatter, pie, doughnut, radar, histogram, combo."));
        }

        var labels = new List<string>();
        if (root.TryGetProperty("labels", out var labelsElement) && labelsElement.ValueKind != JsonValueKind.Null)
        {
            if (labelsElement.ValueKind != JsonValueKind.Array)
            {
                return ChartSpecResult.Fail(Loc.T("labels muss eine Liste sein.", "labels must be a list."));
            }

            foreach (var item in labelsElement.EnumerateArray())
            {
                labels.Add(Clip(item.ValueKind == JsonValueKind.String ? item.GetString() : item.ToString()) ?? string.Empty);
            }

            if (labels.Count > RenderLimits.MaxLabels)
            {
                return ChartSpecResult.Fail(Loc.T($"Zu viele labels ({labels.Count}, höchstens {RenderLimits.MaxLabels}).", $"Too many labels ({labels.Count}, at most {RenderLimits.MaxLabels})."));
            }
        }

        if (!root.TryGetProperty("series", out var seriesElement) || seriesElement.ValueKind != JsonValueKind.Array || seriesElement.GetArrayLength() == 0)
        {
            return ChartSpecResult.Fail(Loc.T("series fehlt oder ist leer (erwartet: Liste mit name und data bzw. points).", "series is missing or empty (expected: a list with name and data or points)."));
        }

        if (seriesElement.GetArrayLength() > RenderLimits.MaxSeries)
        {
            return ChartSpecResult.Fail(Loc.T($"Zu viele Reihen ({seriesElement.GetArrayLength()}, höchstens {RenderLimits.MaxSeries}).", $"Too many series ({seriesElement.GetArrayLength()}, at most {RenderLimits.MaxSeries})."));
        }

        var series = new List<ChartSeries>();
        var total = 0;
        var index = 0;
        foreach (var element in seriesElement.EnumerateArray())
        {
            var path = $"series[{index}]";
            if (element.ValueKind != JsonValueKind.Object)
            {
                return ChartSpecResult.Fail(Loc.T($"{path} muss ein Objekt sein.", $"{path} must be an object."));
            }

            var name = Clip(Text(element, "name")) ?? Loc.T($"Reihe {index + 1}", $"Series {index + 1}");
            var kind = Text(element, "type")?.Trim().ToLowerInvariant();
            if (kind is not null and not ("bar" or "line"))
            {
                return ChartSpecResult.Fail(Loc.T($"{path}.type „{kind}“ ist nicht erlaubt (nur bar oder line).", $"{path}.type “{kind}” is not allowed (only bar or line)."));
            }

            var parsed = ParseSeries(element, path, type.Value == ChartType.Scatter, name, kind);
            if (parsed.Error is not null)
            {
                return ChartSpecResult.Fail(parsed.Error);
            }

            total += parsed.Series!.Values.Count + parsed.Series.Points.Count;
            if (total > RenderLimits.MaxDataPoints)
            {
                return ChartSpecResult.Fail(Loc.T($"Zu viele Datenpunkte (mehr als {RenderLimits.MaxDataPoints}).", $"Too many data points (more than {RenderLimits.MaxDataPoints})."));
            }

            series.Add(parsed.Series);
            index++;
        }

        var spec = Validate(type.Value, labels, series);
        if (spec.Error is not null)
        {
            return ChartSpecResult.Fail(spec.Error);
        }

        int? bins = null;
        if (root.TryGetProperty("bins", out var binsElement) && binsElement.ValueKind != JsonValueKind.Null)
        {
            if (!TryNumber(binsElement, out var binsValue) || binsValue < 1 || binsValue > 100 || binsValue != Math.Floor(binsValue))
            {
                return ChartSpecResult.Fail(Loc.T("bins muss eine ganze Zahl von 1 bis 100 sein.", "bins must be a whole number from 1 to 100."));
            }

            bins = (int)binsValue;
        }

        var stacked = root.TryGetProperty("stacked", out var stackedElement) && stackedElement.ValueKind == JsonValueKind.True;
        return ChartSpecResult.Ok(new ChartSpec(
            type.Value, Clip(Text(root, "title")), spec.Labels!, series, Clip(Text(root, "xTitle")), Clip(Text(root, "yTitle")), Clip(Text(root, "unit")), stacked, bins));
    }

    private static (string? Error, IReadOnlyList<string>? Labels) Validate(ChartType type, List<string> labels, List<ChartSeries> series)
    {
        if (type == ChartType.Scatter)
        {
            for (var i = 0; i < series.Count; i++)
            {
                if (series[i].Points.Count == 0)
                {
                    return (Loc.T($"series[{i}] braucht points (Liste aus {{\"x\":…,\"y\":…}}) für ein scatter-Diagramm.", $"series[{i}] needs points (list of {{\"x\":…,\"y\":…}}) for a scatter chart."), null);
                }
            }

            return (null, labels);
        }

        for (var i = 0; i < series.Count; i++)
        {
            if (series[i].Values.Count == 0)
            {
                return (Loc.T($"series[{i}] braucht data (Liste von Zahlen).", $"series[{i}] needs data (list of numbers)."), null);
            }
        }

        if (type == ChartType.Histogram)
        {
            // Histogram: data are the raw values, the labels are the bin names the app computes.
            return (null, []);
        }

        var longest = series.Max(s => s.Values.Count);
        if (labels.Count == 0)
        {
            labels = [.. Enumerable.Range(1, longest).Select(n => n.ToString(CultureInfo.InvariantCulture))];
        }

        for (var i = 0; i < series.Count; i++)
        {
            if (series[i].Values.Count > labels.Count)
            {
                return (Loc.T(
                    $"series[{i}].data hat {series[i].Values.Count} Werte, aber es gibt nur {labels.Count} labels.",
                    $"series[{i}].data has {series[i].Values.Count} values but there are only {labels.Count} labels."), null);
            }
        }

        if (type is ChartType.Pie or ChartType.Doughnut)
        {
            var values = series[0].Values;
            for (var i = 0; i < values.Count; i++)
            {
                if (values[i] is < 0)
                {
                    return (Loc.T($"series[0].data[{i}] ist negativ; Kreisdiagramme brauchen Werte ab 0.", $"series[0].data[{i}] is negative; pie charts need values from 0."), null);
                }
            }

            if (values.All(v => v is null or 0))
            {
                return (Loc.T("Alle Werte sind 0 oder leer; es gibt nichts darzustellen.", "All values are 0 or empty; there is nothing to draw."), null);
            }
        }

        return (null, labels);
    }

    private static (ChartSeries? Series, string? Error) ParseSeries(JsonElement element, string path, bool scatter, string name, string? kind)
    {
        var values = new List<double?>();
        var points = new List<(double X, double Y)>();

        if (element.TryGetProperty("points", out var pointsElement) && pointsElement.ValueKind == JsonValueKind.Array)
        {
            var i = 0;
            foreach (var item in pointsElement.EnumerateArray())
            {
                if (!TryPoint(item, out var point, out var problem))
                {
                    return (null, Loc.T($"{path}.points[{i}]: {problem}", $"{path}.points[{i}]: {problem}"));
                }

                points.Add(point);
                i++;
            }
        }
        else if (element.TryGetProperty("data", out var dataElement) && dataElement.ValueKind == JsonValueKind.Array)
        {
            var i = 0;
            foreach (var item in dataElement.EnumerateArray())
            {
                if (item.ValueKind == JsonValueKind.Object || (item.ValueKind == JsonValueKind.Array && scatter))
                {
                    // Chart.js style: data entries like {"x":1,"y":2} or [1,2] are points.
                    if (!TryPoint(item, out var point, out var problem))
                    {
                        return (null, $"{path}.data[{i}]: {problem}");
                    }

                    points.Add(point);
                }
                else if (item.ValueKind == JsonValueKind.Null)
                {
                    values.Add(null);
                }
                else if (TryNumber(item, out var number))
                {
                    values.Add(number);
                }
                else
                {
                    return (null, Loc.T($"{path}.data[{i}] ist keine Zahl.", $"{path}.data[{i}] is not a number."));
                }

                i++;
            }
        }

        if (points.Count > 0 && values.Count > 0)
        {
            return (null, Loc.T($"{path} mischt Zahlen und Punkte.", $"{path} mixes numbers and points."));
        }

        if (!scatter && points.Count > 0)
        {
            return (null, Loc.T($"{path} enthält Punkte (x/y); die gibt es nur bei scatter.", $"{path} contains points (x/y); those are only for scatter."));
        }

        return (new ChartSeries(name, values, points, kind), null);
    }

    private static bool TryPoint(JsonElement item, out (double X, double Y) point, out string problem)
    {
        point = default;
        problem = Loc.T("erwartet {\"x\":Zahl,\"y\":Zahl}", "expected {\"x\":number,\"y\":number}");
        double x;
        double y;
        if (item.ValueKind == JsonValueKind.Object && item.TryGetProperty("x", out var xe) && item.TryGetProperty("y", out var ye))
        {
            if (!TryNumber(xe, out x) || !TryNumber(ye, out y))
            {
                problem = Loc.T("x und y müssen endliche Zahlen sein", "x and y must be finite numbers");
                return false;
            }
        }
        else if (item.ValueKind == JsonValueKind.Array && item.GetArrayLength() == 2)
        {
            var pair = item.EnumerateArray().ToArray();
            if (!TryNumber(pair[0], out x) || !TryNumber(pair[1], out y))
            {
                problem = Loc.T("x und y müssen endliche Zahlen sein", "x and y must be finite numbers");
                return false;
            }
        }
        else
        {
            return false;
        }

        point = (x, y);
        return true;
    }

    /// <summary>JSON numbers, and numbers in quotes (models like to quote them); never NaN or infinity.</summary>
    private static bool TryNumber(JsonElement element, out double value)
    {
        value = 0;
        if (element.ValueKind == JsonValueKind.Number)
        {
            return element.TryGetDouble(out value) && double.IsFinite(value);
        }

        if (element.ValueKind == JsonValueKind.String)
        {
            var text = element.GetString()?.Trim();
            return text is { Length: > 0 }
                && double.TryParse(text, NumberStyles.Float, CultureInfo.InvariantCulture, out value)
                && double.IsFinite(value);
        }

        return false;
    }

    private static string? Text(JsonElement element, string name) =>
        element.TryGetProperty(name, out var value) && value.ValueKind == JsonValueKind.String ? value.GetString() : null;

    private static string? Clip(string? text)
    {
        if (string.IsNullOrWhiteSpace(text))
        {
            return null;
        }

        var trimmed = text.Trim();
        return trimmed.Length <= RenderLimits.MaxTextLength ? trimmed : trimmed[..RenderLimits.MaxTextLength] + "…";
    }
}
