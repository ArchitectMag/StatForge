using StatForge.Core.Data;

namespace StatForge.Tests.Stats;

/// <summary>CORRESPONDENCE (reference: numpy SVD) and OLAP CUBES (hand-computed sums).</summary>
public class CorrespondenceOlapTests : StatsTestBase
{
    private static readonly double[,] Tab = { { 20, 10, 5 }, { 8, 15, 12 }, { 4, 9, 22 }, { 10, 6, 7 } };

    private static Dataset Data()
    {
        var ds = new Dataset();
        foreach (var n in new[] { "r", "c", "w" }) ds.AddVariable(n);
        for (int i = 0; i < 4; i++) for (int j = 0; j < 3; j++) ds.AddCase([(double)(i + 1), (double)(j + 1), Tab[i, j]]);
        return ds;
    }

    [Fact]
    public void Correspondence_matches_svd()
    {
        var doc = Run("WEIGHT BY w.\nCORRESPONDENCE TABLE=r(1,4) BY c(1,3) /DIMENSIONS=2 /NORMALIZATION=SYMMETRICAL /PRINT=TABLE RPOINTS CPOINTS RPROF CPROF /PLOT=BIPLOT.", Data());
        var sum = Table(doc, "Summary");
        Assert.Equal(0.43232220443711805, Value(sum, "1", "Singular Value"), 6);
        Assert.Equal(0.15550591322816895, Value(sum, "2", "Singular Value"), 6);
        Assert.Equal(27.018825919781904, Value(sum, "Total", "Chi Square"), 4);
        var rp = Table(doc, "Overview Row Points");
        Assert.Equal(0.8471204659751913, System.Math.Abs(Value(rp, "1.00", "1")), 6);
        Assert.Equal(0.6331577387428767, System.Math.Abs(Value(rp, "2.00", "2")), 6);
        var cp = Table(doc, "Overview Column Points");
        Assert.Equal(0.5848905524607099, System.Math.Abs(Value(cp, "2.00", "2")), 6);
        // Contributions of the points to each dimension's inertia sum to one.
        double total = Enumerable.Range(0, 4).Sum(i => rp.Rows[i].Cells[4].Value!.Value);
        Assert.Equal(1, total, 6);
        Assert.Single(doc.Procedures.SelectMany(p => p.Items).OfType<StatForge.Core.Output.ChartItem>());
    }

    [Fact]
    public void Olap_cubes_sums_and_percentages()
    {
        var ds = new Dataset();
        foreach (var n in new[] { "x", "g", "h" }) ds.AddVariable(n);
        double[][] rows = [[1, 1, 1], [2, 1, 2], [3, 2, 1], [4, 2, 2], [10, 2, 2]];
        foreach (var r in rows) ds.AddCase(r.Cast<object>().ToArray());
        var doc = Run("OLAP CUBES x BY g h /CELLS=SUM COUNT MEAN NPCT SPCT HARMONIC /TITLE='Cube'.", ds);
        var t = Table(doc, "Cube");
        int Col(string h) => t.ColumnHeaders[^1].FindIndex(x => x.Text == h);
        double V(string a, string b, string h) => t.Rows.Single(r => r.Labels[0] == a && r.Labels[1] == b).Cells[Col(h)].Value!.Value;
        Assert.Equal(20, V("Total", "Total", "Sum"));
        Assert.Equal(17, V("2.00", "Total", "Sum"));
        Assert.Equal(7, V("2.00", "2.00", "Mean"), 6);
        Assert.Equal(60, V("2.00", "Total", "% of Total N"), 6);
        Assert.Equal(85, V("2.00", "Total", "% of Total Sum"), 6);
        Assert.Equal(2 / (1.0 + 1 / 3.0), V("Total", "1.00", "Harmonic Mean"), 6);
    }
}
