namespace StatForge.Tests.Stats;

/// <summary>
/// Results compared with scipy / statsmodels on TestData/sample.csv (reference script: tests/StatForge.Tests/TestData/reference.py).
/// </summary>
public class ReferenceTests : StatsTestBase
{
    [Fact]
    public void IndependentSamplesTTest()
    {
        var t = Table(Run("T-TEST GROUPS=grp(1 2) /VARIABLES=s1 /CRITERIA=CI(.95)."), "Independent Samples Test");
        Near(-2.429610554, Value(t, "Equal variances assumed", "t"));
        Near(0.01823221275, Value(t, "Equal variances assumed", "Two-Sided p"));
        Near(0.0384311392, Value(t, "Equal variances assumed", "F"));
        Near(-2.429610554, Value(t, "Equal variances not assumed", "t"));
    }

    [Fact]
    public void OneSampleAndPairedTTest()
    {
        Near(2.497710817, Value(Table(Run("T-TEST /TESTVAL=50 /VARIABLES=s1."), "One-Sample Test"), "s1", "t"));
        var p = Table(Run("T-TEST PAIRS=s1 WITH s2 (PAIRED)."), "Paired Samples Test");
        Near(2.840508696, p.Rows[0].Cells[Column(p, "t")].Value!.Value);
    }

    private static int Column(global::StatForge.Core.Output.PivotTable t, string header) =>
        Enumerable.Range(0, t.DataColumnCount).First(c => t.ColumnHeaders[^1].SelectMany(h => Enumerable.Repeat(h.Text, h.Span)).ElementAt(c) == header);

    [Fact]
    public void OneWayAnova()
    {
        var t = Table(Run("ONEWAY s3 BY g3."), "ANOVA");
        Near(1.401800665, Value(t, "Between Groups", "F"));
        Near(0.2545096554, Value(t, "Between Groups", "Sig."));
    }

    [Fact]
    public void Correlations()
    {
        var t = Table(Run("CORRELATIONS /VARIABLES=s1 s2."), "Correlations");
        Near(0.6980162691, Value(t, ["s1", "Pearson Correlation"], "s2"));
        var sp = Table(Run("NONPAR CORR /VARIABLES=s1 s2 /PRINT=BOTH."), "Correlations");
        Near(0.6760643622, Value(sp, ["Spearman's rho", "s1", "Correlation Coefficient"], "s2"));
        Near(0.4954649322, Value(sp, ["Kendall's tau_b", "s1", "Correlation Coefficient"], "s2"));
    }

    [Fact]
    public void CrosstabsChiSquare()
    {
        var t = Table(Run("CROSSTABS /TABLES=sex BY cat /STATISTICS=CHISQ."), "Chi-Square Tests");
        Near(3.888126112, Value(t, "Pearson Chi-Square", "Value"));
    }

    [Fact]
    public void NonparametricTests()
    {
        Near(310, Value(Table(Run("NPAR TESTS /M-W=s1 BY grp(1 2)."), "Test Statistics"), "Mann-Whitney U", "s1"));
        Near(4.043828516, Value(Table(Run("NPAR TESTS /K-W=s3 BY g3(1 3)."), "Test Statistics"), "Kruskal-Wallis H", "s3"));
        Near(89.43333333, Value(Table(Run("NPAR TESTS /FRIEDMAN=s1 s2 s3."), "Test Statistics"), "Chi-Square", ""), 1e-6);
        Near(-2.753323455, Value(Table(Run("NPAR TESTS /WILCOXON=s1 WITH s2 (PAIRED)."), "Test Statistics"), "Z", "s2 - s1"));
    }

    [Fact]
    public void LinearRegression()
    {
        var doc = Run("REGRESSION /STATISTICS COEFF OUTS R ANOVA /DEPENDENT s2 /METHOD=ENTER s1 s3.");
        Near(0.5452383266, Value(Table(doc, "Coefficients"), "s1", "B"));
        Near(0.07383555834, Value(Table(doc, "Coefficients"), "s1", "Std. Error"));
        Near(0.4897777586, Value(Table(doc, "Model Summary"), "1", "R Square"));
        Near(27.35801183, Value(Table(doc, "ANOVA"), "Regression", "F"));
    }

    [Fact]
    public void LogisticRegression()
    {
        var doc = Run("LOGISTIC REGRESSION VARIABLES y /METHOD=ENTER s1 s2.");
        Near(0.09175334456, Value(Table(doc, "Variables in the Equation", last: true), "s1", "B"), 1e-4);
        Near(54.76425338, Value(Table(doc, "Model Summary"), "1", "-2 Log likelihood"), 1e-5);
    }

    [Fact]
    public void ReliabilityAlpha() =>
        Near(0.5339815119, Value(Table(Run("RELIABILITY /VARIABLES=s1 s2 s3 /MODEL=ALPHA."), "Reliability Statistics"), "", "Cronbach's Alpha"));

    [Fact]
    public void SkewnessKurtosisAndShapiroWilk()
    {
        var f = Table(Run("FREQUENCIES VARIABLES=s1 /FORMAT=NOTABLE /STATISTICS=SKEWNESS KURTOSIS."), "Statistics");
        Near(-0.04401872081, Value(f, "Skewness", "s1"));
        Near(0.4103995459, Value(f, "Kurtosis", "s1"));
        var e = Table(Run("EXAMINE VARIABLES=s1 /PLOT NPPLOT /STATISTICS NONE."), "Tests of Normality");
        Near(0.992628377, Value(e, "s1", "Shapiro-Wilk", "Statistic"), 1e-4);
    }
}
