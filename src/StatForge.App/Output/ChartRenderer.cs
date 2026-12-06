using ScottPlot;
using StatForge.Core.Output;

namespace StatForge.App.Output;

/// <summary>Draws a UI-independent <see cref="ChartSpec"/> onto a ScottPlot <see cref="Plot"/> (SPSS-like defaults).</summary>
public static class ChartRenderer
{
    private static readonly Color SpssBlue = Color.FromHex("#1F78B4");
    /// <summary>Lines and text: black on the light theme, light grey on the dark one.</summary>
    private static Color Ink => Shell.Theme.IsDark ? Color.FromHex("#E6E6E6") : Colors.Black;
    private static Color Paper => Shell.Theme.IsDark ? Color.FromHex("#1B1B1B") : Colors.White;

    public static void Apply(Plot plot, ChartSpec spec)
    {
        plot.Clear();
        ApplyTheme(plot);
        if (!string.IsNullOrEmpty(spec.Title)) plot.Title(spec.Title);
        if (!string.IsNullOrEmpty(spec.XLabel)) plot.XLabel(spec.XLabel);
        if (!string.IsNullOrEmpty(spec.YLabel)) plot.YLabel(spec.YLabel);
        switch (spec)
        {
            case BarChartSpec b: Bars(plot, b.Categories, b.Values); break;
            case LineChartSpec l:
            {
                var xs = Enumerable.Range(0, l.Values.Count).Select(i => (double)i).ToArray();
                var sc = plot.Add.Scatter(xs, l.Values.ToArray());
                sc.Color = SpssBlue;
                sc.LineWidth = 2;
                CategoryTicks(plot, l.Categories);
                break;
            }
            case PieChartSpec p:
            {
                var pie = plot.Add.Pie(p.Values.ToArray());
                for (int i = 0; i < pie.Slices.Count && i < p.Categories.Count; i++)
                {
                    pie.Slices[i].LegendText = p.Categories[i];
                    pie.Slices[i].FillColor = Palette(i);
                }
                plot.ShowLegend();
                plot.Axes.Frameless();
                plot.HideGrid();
                break;
            }
            case HistogramSpec h:
            {
                for (int i = 0; i < h.Counts.Count; i++)
                {
                    var bar = new Bar
                    {
                        Position = (h.BinEdges[i] + h.BinEdges[i + 1]) / 2,
                        Value = h.Counts[i],
                        Size = h.BinEdges[i + 1] - h.BinEdges[i],
                        FillColor = SpssBlue.WithAlpha(0.8),
                        LineColor = Ink,
                        LineWidth = 1,
                    };
                    plot.Add.Bar(bar);
                }
                if (h.ShowNormalCurve && h.StdDev > 0)
                {
                    double binW = h.BinEdges.Count > 1 ? h.BinEdges[1] - h.BinEdges[0] : 1;
                    double lo = h.BinEdges[0], hi = h.BinEdges[^1];
                    var xs = Enumerable.Range(0, 101).Select(i => lo + (hi - lo) * i / 100.0).ToArray();
                    var ys = xs.Select(x => h.N * binW * MathNet.Numerics.Distributions.Normal.PDF(h.Mean, h.StdDev, x)).ToArray();
                    var curve = plot.Add.ScatterLine(xs, ys);
                    curve.Color = Ink;
                    curve.LineWidth = 1.5f;
                }
                var note = plot.Add.Annotation(string.Create(System.Globalization.CultureInfo.InvariantCulture, $"Mean = {h.Mean:0.##}\nStd. Dev. = {h.StdDev:0.###}\nN = {h.N}"), Alignment.UpperRight);
                note.LabelBackgroundColor = Paper;
                note.LabelBorderColor = Colors.Gray;
                note.LabelFontColor = Ink;
                note.LabelShadowColor = Colors.Transparent;
                if (string.IsNullOrEmpty(spec.YLabel)) plot.YLabel("Frequency");
                plot.Axes.Margins(bottom: 0);
                break;
            }
            case ScatterSpec s:
            {
                var pts = plot.Add.ScatterPoints(s.X.ToArray(), s.Y.ToArray());
                pts.Color = SpssBlue;
                pts.MarkerSize = 6;
                if (s.FitLine is { } fit && s.X.Count > 0)
                {
                    double x0 = s.X.Min(), x1 = s.X.Max();
                    var line = plot.Add.Line(x0, fit.Intercept + fit.Slope * x0, x1, fit.Intercept + fit.Slope * x1);
                    line.Color = Ink;
                    if (s.RSquared is { } r2) plot.Add.Annotation(string.Create(System.Globalization.CultureInfo.InvariantCulture, $"R² Linear = {r2:0.000}"), Alignment.UpperRight);
                }
                break;
            }
            case XYChartSpec xy:
            {
                double lo = double.PositiveInfinity, hi = double.NegativeInfinity;
                for (int i = 0; i < xy.Series.Count; i++)
                {
                    var se = xy.Series[i];
                    var xs = se.X.ToArray();
                    var ys = se.Y.ToArray();
                    if (xs.Length == 0) continue;
                    lo = System.Math.Min(lo, System.Math.Min(xs.Min(), ys.Min()));
                    hi = System.Math.Max(hi, System.Math.Max(xs.Max(), ys.Max()));
                    var color = xy.Series.Count == 1 || xy.HideLegend ? SpssBlue : Palette(i);
                    if (se.Style == XYStyle.Bars)
                    {
                        var bars = plot.Add.Bars(xs, ys);
                        bars.Color = color;
                        foreach (var b in bars.Bars) b.Size = 0.5;
                        if (xy.Series.Count > 1 && !xy.HideLegend) bars.LegendText = se.Name;
                    }
                    else if (se.Style == XYStyle.Dashed)
                    {
                        var dl = plot.Add.Scatter(xs, ys);
                        dl.Color = Colors.Gray;
                        dl.LineWidth = 1.5f;
                        dl.MarkerSize = 0;
                        dl.LinePattern = LinePattern.Dashed;
                        if (xy.Series.Count > 1 && !xy.HideLegend) dl.LegendText = se.Name;
                    }
                    else if (se.Style == XYStyle.Points)
                    {
                        var pts = plot.Add.ScatterPoints(xs, ys);
                        pts.Color = color;
                        pts.MarkerSize = 6;
                        if (xy.Series.Count > 1 && !xy.HideLegend) pts.LegendText = se.Name;
                    }
                    else
                    {
                        var sc = plot.Add.Scatter(xs, ys);
                        sc.Color = color;
                        sc.LineWidth = 2;
                        sc.MarkerSize = se.Style == XYStyle.LinePoints ? 5 : 0;
                        if (se.Style == XYStyle.Step) sc.ConnectStyle = ConnectStyle.StepHorizontal;
                        if (xy.Series.Count > 1 && !xy.HideLegend) sc.LegendText = se.Name;
                    }
                    foreach (var (mx, my) in se.Marks)
                    {
                        var m = plot.Add.Marker(mx, my, MarkerShape.Cross, 8);
                        m.Color = color;
                    }
                }
                if (xy.UnitSquare) { lo = 0; hi = 1; }
                if (xy.Diagonal && lo < hi)
                {
                    var d = plot.Add.Line(lo, lo, hi, hi);
                    d.Color = Colors.Gray;
                    d.LinePattern = LinePattern.Dashed;
                }
                if (xy.UnitSquare) plot.Axes.SetLimits(0, 1, 0, 1);
                if (xy.YTicks is { } yt)
                {
                    plot.Axes.Left.TickGenerator = new ScottPlot.TickGenerators.NumericManual(yt.Select(t => new Tick(t.Position, t.Label)).ToArray());
                    plot.HideGrid();
                }
                if (xy.Series.Count > 1 && !xy.HideLegend && xy.Series.Any(se => se.Name.Length > 0)) plot.ShowLegend();
                break;
            }
            case BoxPlotSpec bp:
            {
                for (int i = 0; i < bp.Boxes.Count; i++)
                {
                    var b = bp.Boxes[i];
                    var box = new Box
                    {
                        Position = i,
                        BoxMin = b.Q1, BoxMax = b.Q3, BoxMiddle = b.Median,
                        WhiskerMin = b.Min, WhiskerMax = b.Max,
                        FillStyle = { Color = SpssBlue.WithAlpha(0.5) },
                    };
                    plot.Add.Box(box);
                    foreach (var (v, c) in b.Outliers)
                    {
                        var m = plot.Add.Marker(i, v, MarkerShape.OpenCircle, 7);
                        m.Color = Ink;
                        { var tx = plot.Add.Text(c.ToString(), i + 0.08, v); tx.LabelFontSize = 9; tx.LabelFontColor = Ink; }
                    }
                    foreach (var (v, c) in b.Extremes)
                    {
                        var m = plot.Add.Marker(i, v, MarkerShape.Asterisk, 8);
                        m.Color = Ink;
                        { var tx = plot.Add.Text(c.ToString(), i + 0.08, v); tx.LabelFontSize = 9; tx.LabelFontColor = Ink; }
                    }
                }
                CategoryTicks(plot, bp.Boxes.Select(b => b.Label).ToList());
                break;
            }
        }
    }

    private static void ApplyTheme(Plot plot)
    {
        plot.FigureBackground.Color = Paper;
        plot.DataBackground.Color = Paper;
        plot.Axes.Color(Ink);
        plot.Grid.MajorLineColor = Shell.Theme.IsDark ? Color.FromHex("#3A3A3A") : Color.FromHex("#E5E5E5");
        plot.Legend.BackgroundColor = Paper;
        plot.Legend.FontColor = Ink;
        plot.Legend.OutlineColor = Colors.Gray;
    }

    private static void Bars(Plot plot, IReadOnlyList<string> categories, IReadOnlyList<double> values)
    {
        var bars = plot.Add.Bars(values.ToArray());
        foreach (var b in bars.Bars) { b.FillColor = SpssBlue; b.LineColor = Ink; b.LineWidth = 1; }
        CategoryTicks(plot, categories);
        plot.Axes.Margins(bottom: 0);
    }

    private static void CategoryTicks(Plot plot, IReadOnlyList<string> labels)
    {
        var ticks = labels.Select((l, i) => new Tick(i, l)).ToArray();
        plot.Axes.Bottom.TickGenerator = new ScottPlot.TickGenerators.NumericManual(ticks);
        plot.Axes.Bottom.MajorTickStyle.Length = 0;
        plot.HideGrid();
    }

    private static readonly IPalette Pal = new ScottPlot.Palettes.Category10();
    private static Color Palette(int i) => Pal.GetColor(i);
}
