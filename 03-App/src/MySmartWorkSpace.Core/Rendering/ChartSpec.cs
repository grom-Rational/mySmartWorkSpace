namespace MySmartWorkSpace.Core.Rendering;

public enum ChartType
{
    Bar,
    Line,
    Area,
    Scatter,
    Pie,
    Doughnut,
    Radar,
    Histogram,
    Combo,
}

/// <summary>One data series. Category charts use <see cref="Values"/> (null = gap), scatter charts use <see cref="Points"/>.</summary>
public sealed record ChartSeries(string Name, IReadOnlyList<double?> Values, IReadOnlyList<(double X, double Y)> Points, string? Kind = null);

/// <summary>A validated chart description (what Sparky writes in a <c>chart</c> block).</summary>
public sealed record ChartSpec(
    ChartType Type,
    string? Title,
    IReadOnlyList<string> Labels,
    IReadOnlyList<ChartSeries> Series,
    string? XTitle,
    string? YTitle,
    string? Unit,
    bool Stacked,
    int? Bins)
{
    public int DataPointCount => Series.Sum(s => s.Values.Count + s.Points.Count);
}

/// <summary>Result of parsing: either a spec or a readable error (with the path of the offending value).</summary>
public sealed record ChartSpecResult(ChartSpec? Spec, string? Error)
{
    public bool IsValid => Spec is not null;

    public static ChartSpecResult Ok(ChartSpec spec) => new(spec, null);

    public static ChartSpecResult Fail(string error) => new(null, error);
}
