using StatForge.Core.Data;

namespace StatForge.Tests.Stats;

/// <summary>ANOVA (classic) and MVA; reference values from statsmodels.</summary>
public class AnovaMvaTests : StatsTestBase
{
    private static readonly double[][] Rows =
    [
        [1, 1, 0, 13.0], [2, 1, 2, 17.6], [3, 1, 4, 22.2], [1, 2, 6, 16.8], [3, 2, 10, 21.0], [1, 1, 1, 15.3], [2, 1, 3, 19.9], [3, 1, 5, 19.5],
        [1, 2, 7, 19.1], [2, 2, 9, 20.2], [1, 1, 2, 17.6], [2, 1, 4, 17.2], [3, 1, 6, 21.8], [1, 2, 8, 16.4], [2, 2, 10, 22.5], [1, 1, 3, 14.9],
        [2, 1, 5, 19.5], [3, 1, 7, 19.1], [1, 2, 9, 18.7], [2, 2, 0, 21.5], [3, 2, 2, 19.6], [1, 1, 4, 17.2], [2, 1, 6, 16.8], [3, 1, 8, 21.4],
        [1, 2, 10, 21.0], [2, 2, 1, 18.8], [3, 2, 3, 21.9],
    ];

    private static Dataset AnovaData()
    {
        var ds = new Dataset();
        foreach (var n in new[] { "a", "b", "x", "y" }) ds.AddVariable(n);
        foreach (var r in Rows) ds.AddCase(r.Cast<object>().ToArray());
        ds.AddCase([9.0, 1.0, 1.0, 50.0]); // outside the factor range: excluded
        return ds;
    }

    private const int P = 4;

    [Fact]
    public void Unique_method_matches_type_iii()
    {
        var t = Table(Run("ANOVA y BY a(1,3) b(1,2) WITH x.", AnovaData()), "ANOVA");
        Assert.Equal(65.132246, Value(t, ["Main Effects", "a"], "Sum of Squares"), P);
        Assert.Equal(12.289389, Value(t, ["Main Effects", "b"], "Sum of Squares"), P);
        Assert.Equal(4.934529, Value(t, ["2-Way Interactions", "a * b"], "Sum of Squares"), P);
        Assert.Equal(3.906250, Value(t, ["Covariates", "x"], "Sum of Squares"), P);
        Assert.Equal(50.110417, Value(t, ["Residual"], "Sum of Squares"), P);
        Assert.Equal(20, Value(t, ["Residual"], "df"));
        Assert.Equal(2.416280e-04, Value(t, ["Main Effects", "a"], "Sig."), 6);
    }

    [Fact]
    public void Experimental_and_hierarchical_methods()
    {
        var e = Table(Run("ANOVA y BY a(1,3) b(1,2) WITH x /COVARIATES=WITH /MAXORDERS=NONE /METHOD=EXPERIMENTAL.", AnovaData()), "ANOVA");
        Assert.Equal(69.261500, Value(e, ["Main Effects", "a"], "Sum of Squares"), P);
        Assert.Equal(12.278340, Value(e, ["Main Effects", "b"], "Sum of Squares"), P);
        Assert.Equal(8.463213, Value(e, ["Main Effects", "x"], "Sum of Squares"), P);
        Assert.Equal(55.044945, Value(e, ["Residual"], "Sum of Squares"), P);

        var h = Table(Run("ANOVA y BY a(1,3) b(1,2) WITH x /COVARIATES=AFTER /MAXORDERS=NONE /METHOD=HIERARCHICAL.", AnovaData()), "ANOVA");
        Assert.Equal(67.049769, Value(h, ["Main Effects", "a"], "Sum of Squares"), P);
        Assert.Equal(24.560592, Value(h, ["Main Effects", "b"], "Sum of Squares"), P);
        Assert.Equal(8.463213, Value(h, ["Covariates", "x"], "Sum of Squares"), P);
    }

    [Fact]
    public void Mca_deviations()
    {
        var doc = Run("ANOVA y BY a(1,3) b(1,2) /MAXORDERS=NONE /STATISTICS=MCA MEAN.", AnovaData());
        var t = Table(doc, "Multiple Classification Analysis");
        Assert.Equal(-1.907407, Value(t, ["a", "1.00"], "Unadjusted Deviation"), P);
        Assert.Equal(-2.014601, Value(t, ["a", "1.00"], "Adjusted for Factors"), P);
        Assert.Equal(0.5905830038780635, Value(Table(doc, "Model Goodness of Fit"), "Factors", "R Squared"), 6);
        Assert.Equal(18.907407, Value(Table(doc, "Cell Means"), ["Grand Mean"], "Mean"), P);
    }

    private static readonly double[][] MvaRows =
    [
        [10, 5, 21], [17, 11.5, 17.3], [15, double.NaN, 18.7], [13, 10.5, double.NaN], [11, 7.5, 15.5], [18, double.NaN, 17.8], [16, 11, 20.2],
        [14, 8, 21.6], [12, 10, 17], [10, double.NaN, double.NaN], [17, 8.5, 20.7], [double.NaN, 10.5, 16.1], [13, 7.5, 17.5], [11, 9.5, 19.9],
        [18, double.NaN, 22.2], [16, 8, 16.6], [14, 10, 19], [12, 7, double.NaN], [10, 9, 15.8], [17, 10.5, 18.1],
    ];

    private static Dataset MvaData()
    {
        var ds = new Dataset();
        foreach (var n in new[] { "a", "b", "c" }) ds.AddVariable(n);
        foreach (var r in MvaRows) ds.AddCase(r.Cast<object>().ToArray());
        return ds;
    }

    [Fact]
    public void Em_estimates_and_littles_test_match_reference()
    {
        var res = StatForge.Stats.Commands.MvaProcedure.Em(MvaRows, 2000, 1e-12);
        Assert.True(res.Converged);
        double[] mu = [13.90871389583862, 9.0834858542874, 18.452887351614656];
        for (int j = 0; j < 3; j++) Assert.Equal(mu[j], res.Mean[j], 6);
        Assert.Equal(2.4472503236090972, res.Cov[0, 1], 5);
        Assert.Equal(-0.5599245772927475, res.Cov[1, 2], 5);
        Assert.Equal(4.147476889609209, res.Cov[2, 2], 5);
        Assert.Equal(8.60749686875321, res.Chi2, 4);
        Assert.Equal(7, res.Df);
        Assert.Equal(0.2820773169702806, res.Sig, 4);
    }

    [Fact]
    public void Mva_tables()
    {
        var doc = Run("MVA VARIABLES=a b c /TTEST PERCENT=5 /TPATTERN PERCENT=1 /MISMATCH /LISTWISE /PAIRWISE /EM (ITERATIONS=200 CONVERGENCE=0.000001).", MvaData());
        var u = Table(doc, "Univariate Statistics");
        Assert.Equal(16, Value(u, "b", "N"));
        Assert.Equal(20, Value(u, "b", "Percent"), 6);
        Assert.Equal(13, Value(Table(doc, "Tabulated Patterns"), "1", "Number of Cases"));
        Assert.Contains("13", Table(doc, "Listwise Means").Footnotes[0]);
        Assert.Equal(16, Value(Table(doc, "Pairwise Frequencies"), "a", "c"));
        Assert.Equal(13.90871389583862, Value(Table(doc, "EM Means"), "EM", "a"), 4);
        Assert.Equal(20, Value(Table(doc, "Percent Mismatch of Indicator Variables"), "b", "b"), 6);
        Assert.Contains(Table(doc, "Separate Variance t Tests").Rows, r => r.Labels[0] == "b");
    }
}
