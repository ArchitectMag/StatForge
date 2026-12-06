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

/// <summary>How an <see cref="XYSeries"/> is drawn.</summary>
public enum XYStyle { Line, Step, Points, LinePoints, Bars, Dashed }

/// <summary>One series of an <see cref="XYChartSpec"/> (numeric x and y).</summary>
public sealed record XYSeries(string Name, IReadOnlyList<double> X, IReadOnlyList<double> Y, XYStyle Style = XYStyle.Line)
{
    /// <summary>Points drawn as "+" marks on top of the series (censored cases on a survival curve).</summary>
    public IReadOnlyList<(double X, double Y)> Marks { get; init; } = [];
}

/// <summary>Several numeric x/y series on shared axes: ROC curves, survival functions, P-P / Q-Q plots, fitted curves.</summary>
public sealed record XYChartSpec(IReadOnlyList<XYSeries> Series) : ChartSpec
{
    /// <summary>Draws the reference line y = x across the data range (ROC, P-P and Q-Q plots).</summary>
    public bool Diagonal { get; init; }
    /// <summary>Fixes both axes to [0, 1] (ROC curves, P-P plots).</summary>
    public bool UnitSquare { get; init; }
    /// <summary>No legend even with several series (dendrogram segments).</summary>
    public bool HideLegend { get; init; }
    /// <summary>Labelled ticks on the y axis instead of numbers (dendrogram leaves).</summary>
    public IReadOnlyList<(double Position, string Label)>? YTicks { get; init; }
}
