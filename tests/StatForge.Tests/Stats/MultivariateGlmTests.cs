using StatForge.Core.Data;

namespace StatForge.Tests.Stats;

/// <summary>Multivariate GLM and MANOVA (reference: statsmodels MANOVA with sum-to-zero coding; Box's M from numpy).</summary>
public class MultivariateGlmTests : StatsTestBase
{
    private static readonly double[] A = [1, 1, 1, 1, 1, 1, 1, 2, 2, 2, 2, 2, 2, 2, 2, 3, 3, 3, 3, 3, 3, 3, 3, 3, 3, 1, 2, 3, 1, 2];
    private static readonly double[] Y1 = [6.1, 6.7, 5.83, 5.51, 5.65, 5.41, 6.16, 8.54, 6.41, 6.58, 7.39, 7.56, 7.01, 6.27, 6.87, 8.7, 6.36, 7.54, 5.8, 6.71, 5.86, 7.76, 6.43, 8.27, 7.86, 6.21, 4.38, 7.46, 6.05, 7.31];
    private static readonly double[] Y2 = [1.67, 3.32, 2.22, 2.99, 4.26, 2.99, 3.17, 4.28, 2.22, 3.29, 2.91, 3.46, 1.57, 3.48, 4.16, 1.45, 3.26, 3.12, 1.76, 5.0, 3.16, 1.8, 2.47, 3.58, 2.21, 4.48, 2.73, 3.67, 4.64, 2.72];
    private static readonly double[] Y3 = [5.25, 4.89, 5.04, 3.57, 4.25, 4.51, 5.98, 7.42, 3.88, 4.5, 6.34, 3.79, 5.04, 5.04, 6.69, 7.04, 4.85, 5.4, 4.65, 6.88, 4.5, 5.58, 5.57, 6.01, 5.73, 3.99, 4.18, 5.29, 6.19, 6.31];

    private static Dataset Data()
    {
        var ds = new Dataset();
        foreach (var n in new[] { "a", "b", "y1", "y2", "y3" }) ds.AddVariable(n);
        for (int i = 0; i < A.Length; i++) ds.AddCase([A[i], (double)(i % 2 + 1), Y1[i], Y2[i], Y3[i]]);
        return ds;
    }

    private static double Mv(StatForge.Core.Output.PivotTable t, string effect, string stat, string col) => Value(t, [effect, stat], col);

    [Theory]
    [InlineData("GLM y1 y2 y3 BY a b /PRINT=HOMOGENEITY RSSCP ETASQ.")]
    [InlineData("MANOVA y1 y2 y3 BY a(1,3) b(1,2) /PRINT=HOMOGENEITY(BOXM) ERROR(SSCP) /DESIGN.")]
    public void Multivariate_tests_match_statsmodels(string syntax)
    {
        var doc = Run(syntax, Data());
        var t = Table(doc, "Multivariate Tests(a)");
        Assert.Equal(0.677973, Mv(t, "a", "Wilks' Lambda", "Value"), 5);
        Assert.Equal(1.572923, Mv(t, "a", "Wilks' Lambda", "F"), 5);
        Assert.Equal(44, Mv(t, "a", "Wilks' Lambda", "Error df"), 6);
        Assert.Equal(0.324383, Mv(t, "a", "Pillai's Trace", "Value"), 5);
        Assert.Equal(0.204729, Mv(t, "a", "Pillai's Trace", "Sig."), 5);
        Assert.Equal(0.471509, Mv(t, "a", "Hotelling's Trace", "Value"), 5);
        Assert.Equal(1.6502815, Mv(t, "a", "Hotelling's Trace", "F"), 5); // SPSS: F = 2(sn+1)T / (s²(2m+s+1))
        Assert.Equal(0.15739, Mv(t, "a", "Hotelling's Trace", "Sig."), 4);
        Assert.Equal(3.557477, Mv(t, "a", "Roy's Largest Root", "F"), 5);
        Assert.Equal(0.020273, Mv(t, "b", "Wilks' Lambda", "Sig."), 5);
        Assert.Equal(0.79177, Mv(t, "a * b", "Wilks' Lambda", "Value"), 5);
        Assert.Equal(0.009278, Mv(t, "Intercept", "Wilks' Lambda", "Value"), 5);
        var box = Table(doc, "Box's Test of Equality of Covariance Matrices(a)");
        Assert.Equal(41.094932747299225, Value(box, "Box's M", "Value"), 6);
        Assert.Equal(3, doc.Procedures.SelectMany(p => p.Items).OfType<StatForge.Core.Output.PivotTable>().Count(x => x.Title == "Tests of Between-Subjects Effects"));
        Assert.Contains(doc.Procedures.SelectMany(p => p.Items).OfType<StatForge.Core.Output.PivotTable>(), x => x.Title == "Residual SSCP Matrix");
    }
}
