using StatForge.Core.Data;

namespace StatForge.Tests.Stats;

/// <summary>HILOGLINEAR and GENLOG; reference values from statsmodels Poisson GLMs of the same table.</summary>
public class LoglinearTests : StatsTestBase
{
    private static readonly double[] Counts = [12, 7, 9, 15, 4, 11, 8, 14, 6, 10, 13, 5];

    /// <summary>A 2×3×2 table as weighted cases (c varies fastest).</summary>
    private static Dataset Data()
    {
        var ds = new Dataset();
        foreach (var n in new[] { "a", "b", "c", "w" }) ds.AddVariable(n);
        int k = 0;
        for (int a = 1; a <= 2; a++)
            for (int b = 1; b <= 3; b++)
                for (int c = 1; c <= 2; c++)
                    ds.AddCase([(double)a, (double)b, (double)c, Counts[k++]]);
        return ds;
    }

    private const int P = 4;

    [Fact]
    public void Hiloglinear_k_way_tests_and_custom_design()
    {
        var doc = Run("WEIGHT BY w.\nHILOGLINEAR a(1,2) b(1,3) c(1,2) /CRITERIA ITERATE(100) CONVERGE(0.000001) /PRINT=ALL.\n" +
                      "HILOGLINEAR a(1,2) b(1,3) c(1,2) /CRITERIA ITERATE(100) CONVERGE(0.000001) /DESIGN=a*b c.", Data());
        var k = Table(doc, "K-Way and Higher-Order Effects");
        Assert.Equal(15.722118720110174, Value(k, ["K-way and Higher Order Effects", "1"], "Chi-Square"), P);
        Assert.Equal(11, Value(k, ["K-way and Higher Order Effects", "1"], "df"));
        Assert.Equal(13.785587350844004, Value(k, ["K-way and Higher Order Effects", "2"], "Chi-Square"), P);
        Assert.Equal(9.869122930501888, Value(k, ["K-way and Higher Order Effects", "3"], "Chi-Square"), P);
        Assert.Equal(15.722118720110174 - 13.785587350844004, Value(k, ["K-way Effects", "1"], "Chi-Square"), P);
        Assert.Contains(doc.Procedures.SelectMany(p => p.Items).OfType<StatForge.Core.Output.PivotTable>(), t => t.Title == "Partial Associations");
        Assert.Contains(doc.Procedures.SelectMany(p => p.Items).OfType<StatForge.Core.Output.PivotTable>(), t => t.Title == "Parameter Estimates");

        var gf = Table(doc, "Goodness-of-Fit Tests", last: true);
        Assert.Equal(11.717023116482984, Value(gf, "Likelihood Ratio", "Chi-Square"), P);
        Assert.Equal(11.48556000451161, Value(gf, "Pearson", "Chi-Square"), P);
        Assert.Equal(5, Value(gf, "Likelihood Ratio", "df"));
        var cells = Table(doc, "Cell Counts and Residuals", last: true);
        Assert.Equal(8.666667, cells.Rows[0].Cells[2].Value!.Value, 4);
    }

    [Fact]
    public void Hiloglinear_backward_elimination_runs()
    {
        var doc = Run("WEIGHT BY w.\nHILOGLINEAR a(1,2) b(1,3) c(1,2) /METHOD=BACKWARD /CRITERIA P(.05).", Data());
        Assert.NotEmpty(Table(doc, "Step Summary").Rows);
    }

    [Fact]
    public void Genlog_poisson_matches_glm()
    {
        var doc = Run("WEIGHT BY w.\nGENLOG a b c /MODEL=POISSON /PRINT=FREQ RESID ESTIM /DESIGN=a b c a*b.", Data());
        var gf = Table(doc, "Goodness-of-Fit Tests");
        Assert.Equal(11.717023116482984, Value(gf, "Likelihood Ratio", "Value"), P);
        Assert.Equal(5, Value(gf, "Likelihood Ratio", "df"));
        var pe = Table(doc, "Parameter Estimates");
        Assert.Equal(2.281308, Value(pe, "Constant", "Estimate"), 5);
        Assert.Equal(0.250824, Value(pe, "Constant", "Std. Error"), 5);
        Assert.Equal(-0.182322, Value(pe, "[a = 1.00]", "Estimate"), 5);
        Assert.Equal(0.587787, Value(pe, "[a = 1.00] * [b = 2.00]", "Estimate"), 5);
        Assert.Equal(0.475803, Value(pe, "[a = 1.00] * [b = 2.00]", "Std. Error"), 5);
        var cells = Table(doc, "Cell Counts and Residuals");
        Assert.Equal(1.6818989622169906, cells.Rows[0].Cells[6].Value!.Value, 4);
    }
}
