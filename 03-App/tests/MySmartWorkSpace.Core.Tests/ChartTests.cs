using System.Text.Json;
using MySmartWorkSpace.Core.Rendering;

namespace MySmartWorkSpace.Core.Tests;

public sealed class ChartSpecParserTests
{
    [Fact]
    public void Bar_WithLabelsAndSeries_IsValid()
    {
        var result = ChartSpecParser.Parse("""{"type":"bar","title":"Umsatz","labels":["Q1","Q2"],"series":[{"name":"2024","data":[1,2]},{"name":"2025","data":[3,4]}],"yTitle":"Umsatz","unit":"EUR","stacked":true}""");

        Assert.True(result.IsValid, result.Error);
        var spec = result.Spec!;
        Assert.Equal(ChartType.Bar, spec.Type);
        Assert.Equal(["Q1", "Q2"], spec.Labels);
        Assert.Equal(2, spec.Series.Count);
        Assert.True(spec.Stacked);
        Assert.Equal("EUR", spec.Unit);
        Assert.Equal(4, spec.DataPointCount);
    }

    [Fact]
    public void Scatter_AcceptsPoints_AndChartJsStyleDataObjects()
    {
        var points = ChartSpecParser.Parse("""{"type":"scatter","series":[{"name":"A","points":[{"x":1,"y":2},{"x":3,"y":4}]}]}""");
        var data = ChartSpecParser.Parse("""{"type":"xy","series":[{"name":"A","data":[{"x":1,"y":2},[3,4]]}]}""");

        Assert.True(points.IsValid, points.Error);
        Assert.True(data.IsValid, data.Error);
        Assert.Equal([(1d, 2d), (3d, 4d)], data.Spec!.Series[0].Points);
    }

    [Fact]
    public void MissingLabels_AreNumbered_AndGapsAreKept()
    {
        var result = ChartSpecParser.Parse("""{"type":"line","series":[{"name":"A","data":[1,null,3]}]}""");

        Assert.True(result.IsValid, result.Error);
        Assert.Equal(["1", "2", "3"], result.Spec!.Labels);
        Assert.Equal([1d, null, 3d], result.Spec.Series[0].Values);
    }

    [Fact]
    public void QuotedNumbers_TrailingCommasAndComments_AreAccepted()
    {
        var result = ChartSpecParser.Parse("""
            {"type":"bar", // Kommentar
             "labels":["a","b",],
             "series":[{"name":"A","data":["1.5","2",]},]}
            """);

        Assert.True(result.IsValid, result.Error);
        Assert.Equal([1.5, 2d], result.Spec!.Series[0].Values);
    }

    [Theory]
    [InlineData("", "leer")]
    [InlineData("{ nicht json", "JSON")]
    [InlineData("[1,2]", "Objekt")]
    [InlineData("""{"type":"kuchen","series":[{"data":[1]}]}""", "kuchen")]
    [InlineData("""{"type":"bar"}""", "series")]
    [InlineData("""{"type":"bar","series":[]}""", "series")]
    [InlineData("""{"type":"bar","series":[{"name":"A","data":[1,"x"]}]}""", "series[0].data[1]")]
    [InlineData("""{"type":"bar","labels":["a"],"series":[{"name":"A","data":[1,2]}]}""", "series[0].data")]
    [InlineData("""{"type":"bar","series":[{"name":"A"}]}""", "series[0]")]
    [InlineData("""{"type":"scatter","series":[{"name":"A","data":[1,2]}]}""", "series[0]")]
    [InlineData("""{"type":"bar","series":[{"name":"A","points":[{"x":1,"y":2}]}]}""", "series[0]")]
    [InlineData("""{"type":"pie","labels":["a","b"],"series":[{"name":"A","data":[1,-2]}]}""", "series[0].data[1]")]
    [InlineData("""{"type":"pie","labels":["a"],"series":[{"name":"A","data":[0]}]}""", "0")]
    [InlineData("""{"type":"bar","series":[{"name":"A","type":"pie","data":[1]}]}""", "series[0].type")]
    [InlineData("""{"type":"histogram","bins":500,"series":[{"name":"A","data":[1,2]}]}""", "bins")]
    public void Invalid_ReturnsAReadableError(string json, string expectedPart)
    {
        var result = ChartSpecParser.Parse(json);

        Assert.False(result.IsValid);
        Assert.Contains(expectedPart, result.Error, StringComparison.Ordinal);
    }

    [Fact]
    public void NaNAndInfinity_AreRejected()
    {
        var result = ChartSpecParser.Parse("""{"type":"bar","series":[{"name":"A","data":[1,"NaN"]}]}""");

        Assert.False(result.IsValid);
        Assert.Contains("series[0].data[1]", result.Error, StringComparison.Ordinal);
    }

    [Fact]
    public void Limits_AreEnforced()
    {
        var tooManyPoints = "[" + string.Join(",", Enumerable.Repeat("1", RenderLimits.MaxDataPoints + 1)) + "]";
        var tooManySeries = "[" + string.Join(",", Enumerable.Range(0, RenderLimits.MaxSeries + 1).Select(i => $$"""{"name":"s{{i}}","data":[1]}""")) + "]";
        var tooManyLabels = "[" + string.Join(",", Enumerable.Range(0, RenderLimits.MaxLabels + 1).Select(i => $"\"l{i}\"")) + "]";

        var points = ChartSpecParser.Parse($$"""{"type":"line","series":[{"name":"A","data":{{tooManyPoints}}}]}""");
        var series = ChartSpecParser.Parse($$"""{"type":"bar","series":{{tooManySeries}}}""");
        var labels = ChartSpecParser.Parse($$"""{"type":"bar","labels":{{tooManyLabels}},"series":[{"name":"A","data":[1]}]}""");

        Assert.False(points.IsValid);
        Assert.Contains(RenderLimits.MaxDataPoints.ToString(), points.Error, StringComparison.Ordinal);
        Assert.False(series.IsValid);
        Assert.False(labels.IsValid);
    }

    [Fact]
    public void LongTexts_AreCut_AndUnknownKeysIgnored()
    {
        var title = new string('T', 500);
        var result = ChartSpecParser.Parse($$"""{"type":"bar","title":"{{title}}","onclick":"alert(1)","series":[{"name":"A","data":[1],"color":"red"}]}""");

        Assert.True(result.IsValid, result.Error);
        Assert.True(result.Spec!.Title!.Length <= RenderLimits.MaxTextLength + 1);
    }
}

public sealed class ChartJsConfigBuilderTests
{
    private static ChartSpec Spec(string json) => ChartSpecParser.Parse(json).Spec!;

    private static JsonElement Config(string json, bool dark = false)
    {
        var render = ChartJsConfigBuilder.Build(Spec(json), dark);
        return JsonDocument.Parse(render.ConfigJson).RootElement.Clone();
    }

    [Fact]
    public void StackedBar_StacksBothAxes_AndAddsUnitToTheValueAxis()
    {
        var config = Config("""{"type":"bar","labels":["a","b"],"stacked":true,"yTitle":"Umsatz","unit":"EUR","series":[{"name":"A","data":[1,2]},{"name":"B","data":[3,4]}]}""");

        Assert.Equal("bar", config.GetProperty("type").GetString());
        var scales = config.GetProperty("options").GetProperty("scales");
        Assert.True(scales.GetProperty("x").GetProperty("stacked").GetBoolean());
        Assert.True(scales.GetProperty("y").GetProperty("stacked").GetBoolean());
        Assert.Equal("Umsatz (EUR)", scales.GetProperty("y").GetProperty("title").GetProperty("text").GetString());
        Assert.Equal(2, config.GetProperty("data").GetProperty("datasets").GetArrayLength());
        Assert.True(config.GetProperty("options").GetProperty("plugins").GetProperty("legend").GetProperty("display").GetBoolean());
    }

    [Fact]
    public void Area_IsAFilledLine()
    {
        var config = Config("""{"type":"area","labels":["a","b"],"series":[{"name":"A","data":[1,2]}]}""");

        Assert.Equal("line", config.GetProperty("type").GetString());
        Assert.True(config.GetProperty("data").GetProperty("datasets")[0].GetProperty("fill").GetBoolean());
    }

    [Fact]
    public void Scatter_UsesLinearXAxis_AndPoints()
    {
        var config = Config("""{"type":"scatter","xTitle":"x","series":[{"name":"A","points":[{"x":1,"y":2}]}]}""");

        Assert.Equal("scatter", config.GetProperty("type").GetString());
        Assert.Equal("linear", config.GetProperty("options").GetProperty("scales").GetProperty("x").GetProperty("type").GetString());
        Assert.Equal(1, config.GetProperty("data").GetProperty("datasets")[0].GetProperty("data")[0].GetProperty("x").GetDouble());
    }

    [Fact]
    public void Pie_GetsOneColorPerSlice_AndNoAxes()
    {
        var config = Config("""{"type":"pie","labels":["a","b","c"],"series":[{"name":"A","data":[1,2,3]}]}""");

        Assert.Equal(3, config.GetProperty("data").GetProperty("datasets")[0].GetProperty("backgroundColor").GetArrayLength());
        Assert.False(config.GetProperty("options").TryGetProperty("scales", out _));
    }

    [Fact]
    public void Combo_MixesBarsAndLines()
    {
        var config = Config("""{"type":"combo","labels":["a","b"],"series":[{"name":"A","type":"bar","data":[1,2]},{"name":"B","type":"line","data":[2,3]}]}""");

        var datasets = config.GetProperty("data").GetProperty("datasets");
        Assert.Equal(["bar", "line"], datasets.EnumerateArray().Select(d => d.GetProperty("type").GetString()));
    }

    [Fact]
    public void Histogram_BinsRawValues_IntoBars()
    {
        var config = Config("""{"type":"histogram","bins":2,"series":[{"name":"A","data":[1,2,3,4,10]}]}""");

        Assert.Equal("bar", config.GetProperty("type").GetString());
        Assert.Equal(2, config.GetProperty("data").GetProperty("labels").GetArrayLength());
        var counts = config.GetProperty("data").GetProperty("datasets")[0].GetProperty("data").EnumerateArray().Select(v => v.GetDouble()).ToArray();
        Assert.Equal([4d, 1d], counts);
    }

    [Fact]
    public void Theme_ChangesTextColor_AndNothingFromTheModelIsPassedThrough()
    {
        var light = ChartJsConfigBuilder.Build(Spec("""{"type":"bar","labels":["a"],"series":[{"name":"A","data":[1],"color":"red","callback":"x"}],"onclick":"y"}"""), dark: false).ConfigJson;
        var dark = ChartJsConfigBuilder.Build(Spec("""{"type":"bar","labels":["a"],"series":[{"name":"A","data":[1]}]}"""), dark: true).ConfigJson;

        Assert.NotEqual(light, dark);
        Assert.DoesNotContain("callback", light, StringComparison.Ordinal);
        Assert.DoesNotContain("onclick", light, StringComparison.Ordinal);
        Assert.DoesNotContain("red", light, StringComparison.Ordinal);
    }

    [Fact]
    public void Table_ListsLabelsAndSeries_AndDefusesFormulas()
    {
        var spec = Spec("""{"type":"bar","labels":["=cmd","b"],"series":[{"name":"A\tB","data":[1.5,null]}]}""");

        var tsv = ChartTable.ToTsv(spec);

        Assert.Equal("\tA B\n'=cmd\t1.5\nb\t\n", tsv);
    }

    [Fact]
    public void Table_OfScatter_ListsPoints()
    {
        var spec = Spec("""{"type":"scatter","series":[{"name":"A","points":[{"x":1,"y":2}]}]}""");

        Assert.Equal("A\tx\ty\n\t1\t2\n", ChartTable.ToTsv(spec));
    }
}
