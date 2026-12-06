using StatForge.Core.Data;

namespace StatForge.Tests.Stats;

/// <summary>PROPORTIONS; reference values from statsmodels (proportion_confint, confint_proportions_2indep, mcnemar) and scipy binomtest.</summary>
public class ProportionsTests : StatsTestBase
{
    private const int P = 6;

    /// <summary>x: 7 of 20 successes. Pair (x1, y1): a=10, b=8, c=3, d=9. z: 12/30 in g=1, 5/25 in g=2.</summary>
    private static Dataset Data()
    {
        var ds = new Dataset();
        foreach (var n in new[] { "x", "x1", "y1", "z", "g" }) ds.AddVariable(n);
        var rows = new List<double[]>();
        for (int i = 0; i < 55; i++)
        {
            double x = i < 20 ? (i < 7 ? 1 : 0) : double.NaN;
            double x1 = double.NaN, y1 = double.NaN;
            if (i < 30) (x1, y1) = i < 10 ? (1, 1) : i < 18 ? (1, 0) : i < 21 ? (0, 1) : (0, 0);
            double g = i < 30 ? 1 : 2;
            double z = g == 1 ? (i < 12 ? 1 : 0) : (i < 35 ? 1 : 0);
            rows.Add([x, x1, y1, z, g]);
        }
        foreach (var r in rows) ds.AddCase(r.Cast<object>().ToArray());
        return ds;
    }

    [Fact]
    public void One_sample_intervals_and_tests_match_statsmodels()
    {
        var doc = Run("PROPORTIONS /ONESAMPLE x TESTVAL=0.5 TESTTYPES=EXACT SCORE CITYPES=ALL.", Data());
        var ci = Table(doc, "One-Sample Proportions Confidence Intervals");
        void Ci(string type, double lo, double hi)
        {
            Assert.Equal(lo, Value(ci, ["x", type], "Lower"), P);
            Assert.Equal(hi, Value(ci, ["x", type], "Upper"), P);
        }
        Ci("Wald", 0.1409626969046058, 0.5590373030953941);
        Ci("Agresti-Coull", 0.179926361438228, 0.5684111859776177);
        Ci("Clopper-Pearson (\"Exact\")", 0.15390920478454118, 0.5921885345328282);
        Ci("Wilson Score", 0.18119182410108203, 0.5671457233147638);
        Ci("Jeffreys", 0.172276213631912, 0.5677660938414961);
        // The continuity-corrected Wilson interval is wider than the plain one.
        Assert.True(Value(ci, ["x", "Wilson Score (Continuity Corrected)"], "Lower") < 0.18119182410108203);
        var t = Table(doc, "One-Sample Proportions Tests");
        Assert.Equal(0.26317596435546875, Value(t, ["x", "Exact Binomial"], "Two-Sided p"), P);
        Assert.Equal(20, Value(t, ["x", "Score"], "Trials"));
        Assert.Equal((0.35 - 0.5) / System.Math.Sqrt(0.25 / 20), Value(t, ["x", "Score"], "Z"), P);
    }

    [Fact]
    public void Paired_mcnemar_matches_statsmodels()
    {
        var doc = Run("PROPORTIONS /PAIREDSAMPLES x1 WITH y1 (PAIRED) TESTTYPES=EXACT MCNEMAR MCNEMARCC CITYPES=WALD NEWCOMBE.", Data());
        var t = Table(doc, "Paired-Samples Proportions Tests");
        Assert.Equal(0.2265625, Value(t, ["x1 - y1", "Exact Binomial"], "Two-Sided p"), 9);
        Assert.Equal(0.13166801602281455, Value(t, ["x1 - y1", "McNemar"], "Two-Sided p"), P);
        Assert.Equal(0.22779999398822554, Value(t, ["x1 - y1", "McNemar (Continuity Corrected)"], "Two-Sided p"), P);
        Assert.Equal(5.0 / 30, Value(t, ["x1 - y1", "McNemar"], "Difference in Proportions"), P);
        var ci = Table(doc, "Paired-Samples Proportions Confidence Intervals");
        double se = System.Math.Sqrt(11 - 25.0 / 30) / 30;
        Assert.Equal(5.0 / 30 - 1.959963984540054 * se, Value(ci, ["x1 - y1", "Wald"], "Lower"), P);
        double lo = Value(ci, ["x1 - y1", "Newcombe"], "Lower"), hi = Value(ci, ["x1 - y1", "Newcombe"], "Upper");
        Assert.True(lo < 5.0 / 30 && hi > 5.0 / 30);
    }

    [Fact]
    public void Independent_samples_match_statsmodels()
    {
        var doc = Run("PROPORTIONS /INDEPENDENTSAMPLES z BY g SELECT=LEVEL(1 2) TESTTYPES=WALD WALDH0 CITYPES=WALD AGRESTI_CAFFO NEWCOMBE /CRITERIA CILEVEL=95.", Data());
        var t = Table(doc, "Independent-Samples Proportions Tests");
        Assert.Equal(0.0955807045456294, Value(t, ["z", "Wald"], "Two-Sided p"), P);
        Assert.Equal(0.1100029057561823, Value(t, ["z", "Wald H0"], "Two-Sided p"), P);
        var ci = Table(doc, "Independent-Samples Proportions Confidence Intervals");
        Assert.Equal(-0.035195678144806536, Value(ci, ["z", "Wald"], "Lower"), P);
        Assert.Equal(0.43519567814480653, Value(ci, ["z", "Wald"], "Upper"), P);
        Assert.Equal(-0.04737504437932477, Value(ci, ["z", "Agresti-Caffo"], "Lower"), P);
        Assert.Equal(0.41543059993488035, Value(ci, ["z", "Agresti-Caffo"], "Upper"), P);
        Assert.Equal(-0.045650565616387945, Value(ci, ["z", "Newcombe"], "Lower"), P);
        Assert.Equal(0.4089632108989995, Value(ci, ["z", "Newcombe"], "Upper"), P);
        var gs = Table(doc, "Independent-Samples Proportions Group Statistics");
        Assert.Equal(12, Value(gs, ["z", "g = 1.00"], "Successes"));
    }

    [Fact]
    public void Success_first_counts_the_first_value()
    {
        var doc = Run("PROPORTIONS /ONESAMPLE x TESTTYPES=SCORE CITYPES=NONE /SUCCESS VALUE=FIRST.", Data());
        Assert.Equal(13, Value(Table(doc, "One-Sample Proportions Tests"), ["x", "Score"], "Successes"));
    }
}
