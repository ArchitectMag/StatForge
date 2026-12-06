using StatForge.Core.Data;
using StatForge.Core.Output;

namespace StatForge.Tests.Stats;

/// <summary>DATE, TSET / TSHOW, TSPLOT and CASEPLOT.</summary>
public class TimeSeriesUtilityTests : StatsTestBase
{
    private static Dataset Series(int n)
    {
        var ds = new Dataset();
        ds.AddVariable("sales").Decimals = 2;
        for (int i = 0; i < n; i++) ds.AddCase([100 + 10 * System.Math.Sin(2 * System.Math.PI * i / 4) + i]);
        return ds;
    }

    [Fact]
    public void Date_creates_year_quarter_and_label()
    {
        var ds = Series(10);
        Run("DATE YEAR 1999 QUARTER 3.", ds);
        var y = ds.GetNumeric(ds.Find("YEAR_")!);
        var q = ds.GetNumeric(ds.Find("QUARTER_")!);
        double[] ey = [1999, 1999, 2000, 2000, 2000, 2000, 2001, 2001, 2001, 2001], eq = [3, 4, 1, 2, 3, 4, 1, 2, 3, 4];
        for (int i = 0; i < 10; i++) { Assert.Equal(ey[i], y[i]); Assert.Equal(eq[i], q[i]); }
        Assert.Equal("Q3 1999", ds.GetString(ds.Find("DATE_")!)[0]);
        Assert.Equal("Q1 2000", ds.GetString(ds.Find("DATE_")!)[2]);

        // A new DATE replaces the old date variables; hours start at 0.
        Run("DATE DAY 1 5 HOUR 22.", ds);
        Assert.Null(ds.Find("YEAR_"));
        var d = ds.GetNumeric(ds.Find("DAY_")!);
        var h = ds.GetNumeric(ds.Find("HOUR_")!);
        Assert.Equal([1, 1, 2, 2], new[] { d[0], d[1], d[2], d[3] });
        Assert.Equal([22, 23, 0, 1], new[] { h[0], h[1], h[2], h[3] });
    }

    [Fact]
    public void Periodicity_from_date_or_tset_is_used_by_season()
    {
        var ds = Series(16);
        var doc = Run("DATE YEAR 2000 QUARTER 1.\nSEASON VARIABLES=sales.", ds);
        Assert.Equal(4, Table(doc, "Seasonal Factors: sales").Rows.Count);

        var ds2 = Series(16);
        var shown = Run("TSET PERIOD=4 MXAUTO=10.\nTSHOW.\nSEASON VARIABLES=sales /MODEL=ADDITIVE.", ds2);
        var t = Table(shown, "Time Series Settings");
        Assert.Contains(t.Rows, r => r.Labels[^1] == "Periodicity" && r.Cells[0].Text == "4");
        Assert.Contains(t.Rows, r => r.Labels[^1].Contains("MXAUTO") && r.Cells[0].Text == "10");
        Assert.Equal(4, Table(shown, "Seasonal Factors: sales").Rows.Count);
    }

    [Fact]
    public void Sequence_and_case_plots_draw_the_series()
    {
        var ds = Series(12);
        var doc = Run("TSPLOT VARIABLES=sales /DIFF=1.\nCASEPLOT VARIABLES=sales.", ds);
        var charts = doc.Procedures.SelectMany(p => p.Items).OfType<ChartItem>().ToList();
        Assert.Equal(2, charts.Count);
        var ts = (XYChartSpec)charts[0].Spec;
        Assert.Equal(11, ts.Series[0].Y.Count);
        Assert.Equal(2, ts.Series[0].X[0]);
        var cp = (XYChartSpec)charts[1].Spec;
        Assert.Equal(12, cp.Series[0].X.Count);
        Assert.Equal(1, cp.Series[0].Y[0]);
    }
}
