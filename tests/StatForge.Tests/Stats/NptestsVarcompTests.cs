using StatForge.Core.Data;
using StatForge.Stats.Commands;

namespace StatForge.Tests.Stats;

/// <summary>NPTESTS (reference: scipy.stats) and VARCOMP (reference: statsmodels MixedLM and the balanced one-way ANOVA formulas).</summary>
public class NptestsVarcompTests : StatsTestBase
{
    private static readonly double[] A = [12.1, 14.3, 11.8, 15.2, 13.4, 16.0, 12.9, 14.8];
    private static readonly double[] B = [15.5, 17.2, 14.9, 18.1, 16.4, 13.9, 17.8, 16.6, 15.0];
    private static readonly double[] C = [11.0, 12.2, 10.5, 13.1, 11.7, 12.8, 10.9];
    private static readonly double[] X = [5.1, 6.2, 4.8, 7.0, 5.5, 6.8, 5.9, 6.4, 5.0, 6.1];
    private static readonly double[] Y = [5.6, 6.0, 5.9, 7.4, 6.3, 7.1, 6.0, 6.9, 5.2, 6.8];
    private static readonly double[] Z = [6.0, 6.5, 6.1, 7.9, 6.2, 7.5, 6.6, 7.0, 5.9, 7.2];

    [Fact]
    public void Independent_sample_tests_match_scipy()
    {
        var mw = NptestsProcedure.MannWhitney(A, B);
        Assert.Equal(9, mw.Statistic, 9);
        Assert.Equal(0.009374768459434876, mw.Sig, 9);
        var kw = NptestsProcedure.KruskalWallis([A, B, C]);
        Assert.Equal(15.57, kw.Statistic, 9);
        Assert.Equal(0.00041592733019242686, kw.Sig, 9);
        var ks = NptestsProcedure.KolmogorovTwo(A, B);
        Assert.Equal(0.6388888888888888, ks.Statistic, 9);
        Assert.Equal(0.06301386866648814, ks.Sig, 6);
        var med = NptestsProcedure.MedianTest([A, B, C]);
        Assert.Equal(12.444444444444445, med.Statistic, 9);
        Assert.Equal(0.0019848295804182044, med.Sig, 9);
    }

    [Fact]
    public void Related_sample_tests_match_scipy()
    {
        var w = NptestsProcedure.SignedRank(X.Zip(Y, (a, b) => b - a));
        Assert.Equal(55 - 2.5, w.Statistic, 9); // W+ of y − x; scipy reports min(W+, W−) = 2.5
        Assert.Equal(0.01072443760306013, w.Sig, 9);
        var f = NptestsProcedure.Friedman(Enumerable.Range(0, X.Length).Select(i => new[] { X[i], Y[i], Z[i] }).ToArray());
        Assert.Equal(16.2, f.Statistic, 9);
        Assert.Equal(0.00030353913807886407, f.Sig, 9);
        // Cochran Q by hand: column sums 2, 5, 6 (N = 13), Σ row² = 29: Q = 2·(3·65 − 169)/(39 − 29) = 5.2.
        bool[][] rows = [[true, true, true], [false, true, true], [false, false, true], [true, true, true], [false, true, true], [false, false, true], [false, true, false]];
        var q = NptestsProcedure.Cochran(rows);
        Assert.Equal(5.2, q.Statistic, 9);
        var mc = NptestsProcedure.McNemar(3, 12);
        Assert.True(mc.Exact);
        Assert.Equal(0.03515625, mc.Sig, 9); // 2·P(Bin(15, .5) ≤ 3)
    }

    [Fact]
    public void Nptests_command_produces_summary()
    {
        var ds = new Dataset();
        ds.AddVariable("y"); ds.AddVariable("g");
        foreach (var v in A) ds.AddCase([v, 1.0]);
        foreach (var v in B) ds.AddCase([v, 2.0]);
        var doc = Run("NPTESTS /INDEPENDENT TEST(y) GROUP(g) MANN_WHITNEY KOLMOGOROV_SMIRNOV.", ds);
        var st = Table(doc, "Test Statistics");
        Assert.Equal(9, Value(st, "1", "Test Statistic"), 6);
        Assert.Equal(0.009374768459434876, Value(st, "1", "Sig."), 6);
        Assert.Equal(2, Table(doc, "Hypothesis Test Summary").Rows.Count);
    }

    private static readonly double[] Yv = [12.06, 13.85, 13.22, 17.4, 14.31, 4.54, 4.61, 4.22, 3.83, 4.5, 11.32, 10.6, 11.79, 10.64, 10.86,
        10.41, 9.41, 8.36, 8.68, 9.4, 11.03, 8.83, 8.85, 10.1, 8.21, 9.28, 10.45, 10.15, 9.66, 10.24];

    private static Dataset OneWay()
    {
        var ds = new Dataset();
        ds.AddVariable("y"); ds.AddVariable("g");
        for (int i = 0; i < Yv.Length; i++) ds.AddCase([Yv[i], (double)(i / 5)]);
        return ds;
    }

    [Theory]
    [InlineData("SSTYPE(3)", 9.95313, 1.0815533333)] // (MSB − MSW)/5 and MSW
    [InlineData("SSTYPE(1)", 9.95313, 1.0815533333)]
    [InlineData("MINQUE(1)", 9.95313, 1.0815533333)] // balanced: MINQUE = ANOVA
    [InlineData("REML", 9.95313, 1.0815533333)]      // balanced, positive: REML = ANOVA
    [InlineData("ML", 8.2582266667, 1.0815533333)]   // ((1 − 1/a)·MSB − MSW)/n
    public void Varcomp_one_way_random(string method, double varG, double varE)
    {
        var doc = Run($"VARCOMP y BY g /RANDOM=g /METHOD={method} /PRINT=SS EMS HISTORY.", OneWay());
        var t = Table(doc, "Variance Estimates");
        Assert.Equal(varG, Value(t, "Var(g)", "Estimate"), 4);
        Assert.Equal(varE, Value(t, "Var(Error)", "Estimate"), 4);
    }
}
