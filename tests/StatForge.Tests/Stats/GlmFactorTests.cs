using StatForge.Core.Data;
using StatForge.IO;

namespace StatForge.Tests.Stats;

/// <summary>
/// UNIANOVA and FACTOR compared with statsmodels / scipy / factor_analyzer on TestData/glm_factor.csv
/// (reference script: tests/StatForge.Tests/TestData/reference_glm_factor.py).
/// </summary>
public class GlmFactorTests : StatsTestBase
{
    private static Dataset Data() => CsvImporter.Import(Path.Combine(AppContext.BaseDirectory, "TestData", "glm_factor.csv"));

    [Fact]
    public void TwoWayAnovaTypeIII()
    {
        var doc = Run("UNIANOVA y BY A B /METHOD=SSTYPE(3) /PRINT=ETASQ DESCRIPTIVE HOMOGENEITY /DESIGN=A B A*B.", Data());
        var t = Table(doc, "Tests of Between-Subjects Effects");
        Near(136582.9233, Value(t, "Intercept", "Type III Sum of Squares"));
        Near(817.4332588, Value(t, "A", "Type III Sum of Squares"));
        Near(36.64653666, Value(t, "A", "F"));
        Near(123.5089842, Value(t, "B", "Type III Sum of Squares"));
        Near(11.07411882, Value(t, "B", "F"));
        Near(9.268657847, Value(t, "A * B", "Type III Sum of Squares"));
        Near(0.4155253117, Value(t, "A * B", "F"));
        Near(1606.023379, Value(t, "Error", "Type III Sum of Squares"));
        Near(1082.497961, Value(t, "Corrected Model", "Type III Sum of Squares"));
        Near(0.3373005508, Value(t, "A", "Partial Eta Squared"));
        Near(144, Value(t, "Error", "df"));
        Assert.Contains("a. R Squared = .403 (Adjusted R Squared = .382)", t.Footnotes);

        var lev = Table(doc, "Levene's Test");
        Near(1.587757304, Value(lev, "Based on Mean", "Levene Statistic"));
        Near(1.469717203, Value(lev, "Based on Median", "Levene Statistic"));
        var desc = Table(doc, "Descriptive Statistics");
        Assert.Equal(["", "Total"], desc.Rows[^1].Labels);
        Assert.Equal(["Total", "1"], desc.Rows[^3].Labels);
        Near(150, desc.Rows[^1].Cells[2].Value!.Value);
        Assert.Equal(12, desc.Rows.Count);   // 3 levels of A + Total, each with 2 levels of B + Total
    }

    [Fact]
    public void DefaultDesignIsFullFactorial()
    {
        var t = Table(Run("UNIANOVA y BY A B.", Data()), "Tests of Between-Subjects Effects");
        Near(9.268657847, Value(t, "A * B", "Type III Sum of Squares"));
    }

    [Fact]
    public void TypeISequentialSums()
    {
        var t = Table(Run("UNIANOVA y BY A B /METHOD=SSTYPE(1).", Data()), "Tests of Between-Subjects Effects");
        Near(950.449757, Value(t, "A", "Type I Sum of Squares"));
        Near(122.7795458, Value(t, "B", "Type I Sum of Squares"));
    }

    [Fact]
    public void EstimatedMarginalMeans()
    {
        var doc = Run("UNIANOVA y BY A B /EMMEANS=TABLES(A) /EMMEANS=TABLES(OVERALL).", Data());
        var t = Table(doc, "A");
        Near(27.85479296, Value(t, "1", "Mean"));
        Near(0.503984828, Value(t, "1", "Std. Error"));
        Near(33.97208824, Value(t, "3", "Mean"));
        Near(0.5069072826, Value(t, "3", "Std. Error"));
        Assert.NotNull(Table(doc, "Grand Mean"));
    }

    [Fact]
    public void AncovaWithCovariate()
    {
        var doc = Run("UNIANOVA y BY A WITH x /EMMEANS=TABLES(A).", Data());
        var t = Table(doc, "Tests of Between-Subjects Effects");
        Near(434.8248525, Value(t, "x", "Type III Sum of Squares"));
        Near(48.71251699, Value(t, "x", "F"));
        Near(999.5962255, Value(t, "A", "Type III Sum of Squares"));
        Near(2735.555485, Value(t, "Intercept", "Type III Sum of Squares"));
        var em = Table(doc, "A");
        Near(27.84074427, Value(em, "1", "Mean"));
        Near(0.4504577161, Value(em, "1", "Std. Error"));
        Near(34.44428512, Value(em, "3", "Mean"));
    }

    [Fact]
    public void PostHocAndParameterEstimates()
    {
        var doc = Run("UNIANOVA y BY A B /POSTHOC=A(TUKEY BONFERRONI) /PRINT=PARAMETER.", Data());
        var mc = Table(doc, "Multiple Comparisons");
        Assert.Contains(mc.Footnotes, f => f.StartsWith("Based on observed means. The error term is Mean Square(Error) = 11.153"));
        var pe = Table(doc, "Parameter Estimates");
        Assert.Contains("a. This parameter is set to zero because it is redundant.", pe.Footnotes);
        // With indicator coding the intercept is the mean of the last cell (A=3, B=2) predicted by the full factorial.
        var cell = Table(Run("UNIANOVA y BY A B /PRINT=DESCRIPTIVE.", Data()), "Descriptive Statistics");
        Near(Value(cell, ["3", "2"], "Mean"), Value(pe, "Intercept", "B"), 1e-3);
    }

    private const string Items = "q1 q2 q3 q4 q5 q6 q7 q8";

    [Fact]
    public void FactorPrincipalComponentsVarimax()
    {
        var doc = Run($"FACTOR /VARIABLES {Items} /PRINT INITIAL KMO DET EXTRACTION ROTATION FSCORE /PLOT EIGEN /EXTRACTION PC /ROTATION VARIMAX.", Data());
        var kmo = Table(doc, "KMO and Bartlett's Test");
        Near(0.8081606852, kmo.Rows[0].Cells[0].Value!.Value);
        Near(547.9250191, kmo.Rows[1].Cells[0].Value!.Value, 1e-4);
        Near(28, kmo.Rows[2].Cells[0].Value!.Value);
        Assert.Contains(Table(doc, "Correlation Matrix").Footnotes, f => f.StartsWith("a. Determinant = .023"));

        var tve = Table(doc, "Total Variance Explained");
        Near(3.483599746, tve.Rows[0].Cells[0].Value!.Value);
        Near(2.138536747, tve.Rows[1].Cells[0].Value!.Value);
        Near(0.5547519708, tve.Rows[2].Cells[0].Value!.Value);
        Assert.Equal(8, tve.Rows.Count);
        Near(2.816878692, tve.Rows[0].Cells[6].Value!.Value);   // rotation sums of squared loadings
        Near(2.805257801, tve.Rows[1].Cells[6].Value!.Value);

        var cm = Table(doc, "Component Matrix");
        Near(0.6274068919, Value(cm, "q1", "1"));
        Near(0.4893027012, Value(cm, "q5", "2"));
        Near(0.7650554699, Value(Table(doc, "Communalities"), "q1", "Extraction"));

        var rot = Table(doc, "Rotated Component Matrix");
        Near(0.8746289385, Value(rot, "q1", "1"));
        Near(0.008926919799, Value(rot, "q1", "2"));
        Near(0.8147708477, Value(rot, "q5", "2"));
        Near(0.1268536096, Value(rot, "q5", "1"));
        Assert.NotNull(Table(doc, "Component Transformation Matrix"));
        Assert.NotNull(Table(doc, "Component Score Coefficient Matrix"));
        Assert.Contains(doc.Procedures.SelectMany(p => p.Items), i => i is StatForge.Core.Output.ChartItem);
    }

    [Fact]
    public void FactorPrincipalAxis()
    {
        var doc = Run($"FACTOR /VARIABLES {Items} /CRITERIA FACTORS(2) ITERATE(25) /EXTRACTION PAF /ROTATION NOROTATE.", Data());
        var comm = Table(doc, "Communalities");
        Near(0.5756947745, Value(comm, "q1", "Initial"));
        Near(0.7061103011, Value(comm, "q1", "Extraction"), 1e-5);
        var fm = Table(doc, "Factor Matrix");
        Near(0.608187286, Value(fm, "q1", "1"), 1e-5);
        Assert.Contains("a. 2 factors extracted. 9 iterations required.", fm.Footnotes);
        Assert.DoesNotContain(doc.Procedures.SelectMany(p => p.Items), i => i is StatForge.Core.Output.PivotTable pt && pt.Title.StartsWith("Rotated"));
    }

    [Fact]
    public void FactorSortBlankAndSaveScores()
    {
        var ds = Data();
        var doc = Run($"FACTOR /VARIABLES {Items} /FORMAT SORT BLANK(.30) /SAVE REG(ALL).", ds);
        var rot = Table(doc, "Rotated Component Matrix");
        Assert.Equal(8, rot.Rows.Count);
        Assert.Contains(rot.Rows, r => r.Cells.Any(c => c.Value == null));
        var f1 = ds.Find("FAC1_1");
        Assert.NotNull(f1);
        Assert.NotNull(ds.Find("FAC2_1"));
    }

    [Fact]
    public void GlmWithOneDependentRunsUnivariate()
    {
        var t = Table(Run("GLM y BY A B.", Data()), "Tests of Between-Subjects Effects");
        Near(817.4332588, Value(t, "A", "Type III Sum of Squares"));
    }
}
