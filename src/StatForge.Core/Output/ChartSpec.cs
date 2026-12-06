namespace StatForge.Core.Output;

/// <summary>UI-independent chart description, rendered by the app (ScottPlot).</summary>
public abstract record ChartSpec
{
    public string Title { get; init; } = "";
    public string XLabel { get; init; } = "";
    public string YLabel { get; init; } = "";
}

public sealed record BarChartSpec(IReadOnlyList<string> Categories, IReadOnlyList<double> Values) : ChartSpec;

public sealed record PieChartSpec(IReadOnlyList<string> Categories, IReadOnlyList<double> Values) : ChartSpec;

/// <summary>Histogram with optional normal curve (mean/SD/N as SPSS prints in the legend).</summary>
public sealed record HistogramSpec(IReadOnlyList<double> BinEdges, IReadOnlyList<double> Counts) : ChartSpec
{
    public bool ShowNormalCurve { get; init; }
    public double Mean { get; init; }
    public double StdDev { get; init; }
    public int N { get; init; }
}

public sealed record BoxStats(
    string Label,
    double Min, double Q1, double Median, double Q3, double Max,
    IReadOnlyList<(double Value, int Case)> Outliers,
    IReadOnlyList<(double Value, int Case)> Extremes);

public sealed record BoxPlotSpec(IReadOnlyList<BoxStats> Boxes) : ChartSpec;

public sealed record ScatterSpec(IReadOnlyList<double> X, IReadOnlyList<double> Y) : ChartSpec
{
    /// <summary>Fit line y = Intercept + Slope·x, drawn when set.</summary>
    public (double Intercept, double Slope)? FitLine { get; init; }
    public double? RSquared { get; init; }
}

public sealed record LineChartSpec(IReadOnlyList<string> Categories, IReadOnlyList<double> Values) : ChartSpec;
