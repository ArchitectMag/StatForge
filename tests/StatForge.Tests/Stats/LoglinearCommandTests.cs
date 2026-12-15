using StatForge.Core.Data;
using StatForge.Core.Output;

namespace StatForge.Tests.Stats;

/// <summary>
/// LOGLINEAR. Reference values come from R 4.6 Poisson GLMs (glm, epsilon 1e-15) of the 2×3×2 table below with the same
/// contrast basis columns (contr.sum for deviation, indicator − 1/k for simple, contr.poly for polynomial): the multinomial
/// and Poisson likelihoods give the same estimates when the constant (and, for logit models, the independent crossing) is in the model.
/// </summary>
public class LoglinearCommandTests : StatsTestBase
{
    private static readonly double[] Counts = [12, 7, 9, 15, 4, 11, 8, 14, 6, 10, 13, 5];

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

    private static OutputDocument Go(string syntax)
    {
        var doc = Run("WEIGHT BY w.\n" + syntax, Data());
        var bad = doc.Procedures.SelectMany(p => p.Items).OfType<OutputText>().Where(t => t.Kind is OutputTextKind.Error or OutputTextKind.Warning).ToList();
        Assert.True(bad.Count == 0, string.Join("\n", bad.Select(b => b.Text)));
        return doc;
    }

    private static void Est(PivotTable t, string effect, int n, double b, double se)
    {
        Near(b, Value(t, [effect, n.ToString()], "Estimate"), 1e-8);
        Near(se, Value(t, [effect, n.ToString()], "Std. Error"), 1e-8);
    }

    [Fact]
    public void Simple_contrast_with_interaction_matches_poisson_glm()
    {
        var doc = Go("LOGLINEAR a(1,2) b(1,3) c(1,2) /CONTRAST(b)=SIMPLE(1) /PRINT=DEFAULT ESTIM COR DESIGN /DESIGN=a b c a BY b.");
        var pe = Table(doc, "Parameter Estimates");
        Est(pe, "a", 1, 0.0127566795204, 0.0949378470980);
        Est(pe, "b", 2, -0.0424194399685, 0.2248626197640);
        Est(pe, "b", 3, -0.2185297367632, 0.2346850797085);
        Est(pe, "c", 4, -0.0879453332318, 0.0940210102604);
        Est(pe, "a BY b", 5, 0.2760342911500, 0.2248626197640);
        Est(pe, "a BY b", 6, -0.0178590413010, 0.2346850797085);
        var gf = Table(doc, "Goodness-of-Fit Tests");
        Near(11.7170231165, Value(gf, "Likelihood Ratio", "Value"), 1e-8);
        Near(11.4855600045, Value(gf, "Pearson Chi-Square", "Value"), 1e-8);
        Assert.Equal(5, Value(gf, "Likelihood Ratio", "df"));
        var cells = Table(doc, "Cell Counts and Residuals");
        Near(1.68189896218, cells.Rows[0].Cells[6].Value!.Value, 1e-8);
        Near(-0.898216457165, cells.Rows[2].Cells[6].Value!.Value, 1e-8);
        Assert.NotNull(Table(doc, "Correlations of Parameter Estimates"));
        Assert.NotNull(Table(doc, "Design Matrix"));
    }

    [Fact]
    public void Logit_model_fixes_the_independent_crossing()
    {
        var doc = Go("LOGLINEAR c(1,2) BY a(1,2) b(1,3) /PRINT=ESTIM /DESIGN=c, c BY a, c BY b.");
        var pe = Table(doc, "Parameter Estimates");
        Est(pe, "c", 1, -0.0828331650969, 0.0951661385580);
        Est(pe, "c BY a", 2, -0.0363569266109, 0.0955382935557);
        Est(pe, "c BY b", 3, 0.0557434114794, 0.1313862553207);
        Est(pe, "c BY b", 4, -0.1656205715584, 0.1350579521800);
        var gf = Table(doc, "Goodness-of-Fit Tests");
        Near(9.8691229305, Value(gf, "Likelihood Ratio", "Value"), 1e-8);
        Assert.Equal(2, Value(gf, "Likelihood Ratio", "df"));
        var disp = Table(doc, "Analysis of Dispersion");
        double tot = Value(disp, "Total", "Entropy"), model = Value(disp, "Model", "Entropy");
        Assert.InRange(model / tot, 0, 1);
        Assert.Equal(3, Value(disp, "Model", "df"));
        Near(model / tot, Value(Table(doc, "Measures of Association"), "Entropy", "Value"), 1e-12);
    }

    [Fact]
    public void Structural_zeros_covariates_polynomial_and_saturated_model()
    {
        var doc = Go("LOGLINEAR a(1,2) b(1,3) c(1,2) /CWEIGHT=(1 1 0 1 1 1 1 1 1 1 0 1) /PRINT=ESTIM /DESIGN=a b c" +
                     " /CWEIGHT=(12*1) /CONTRAST(b)=POLYNOMIAL /DESIGN=a b.");
        var pe = Table(doc, "Parameter Estimates (Design 1)");
        Est(pe, "a", 1, 0.100135070801, 0.106640689344);
        Est(pe, "b", 2, 0.177883527384, 0.143233455581);
        Est(pe, "b", 3, 0.156194991770, 0.153889172519);
        Est(pe, "c", 4, -0.174980064036, 0.113058138889);
        Near(7.70520081213, Value(Table(doc, "Goodness-of-Fit Tests (Design 1)"), "Likelihood Ratio", "Value"), 1e-8);
        Assert.Equal(5, Value(Table(doc, "Goodness-of-Fit Tests (Design 1)"), "Likelihood Ratio", "df"));
        var poly = Table(doc, "Parameter Estimates (Design 2)");
        Est(poly, "b", 2, -0.1534877836086, 0.1653681864824);
        Est(poly, "b", 3, -0.0684547794295, 0.1605684040116);
        Near(14.6639087626, Value(Table(doc, "Goodness-of-Fit Tests (Design 2)"), "Likelihood Ratio", "Value"), 1e-8);

        var cov = Go("COMPUTE x = b.\nLOGLINEAR a(1,2) b(1,3) c(1,2) WITH x /PRINT=ESTIM /DESIGN=a c x.");
        var pc = Table(cov, "Parameter Estimates");
        Est(pc, "a", 1, 0.0175456599056, 0.0936729979329);
        Est(pc, "x", 3, -0.1054581622047, 0.1150268448754);
        Near(13.9658233267, Value(Table(cov, "Goodness-of-Fit Tests"), "Likelihood Ratio", "Value"), 1e-8);

        // No DESIGN: the saturated model with delta 0.5 and its estimates.
        var sat = Go("LOGLINEAR a(1,2) b(1,3) c(1,2).");
        var ps = Table(sat, "Parameter Estimates");
        Est(ps, "a", 1, 0.0111964912381, 0.0980320400169);
        Est(ps, "b", 2, 0.1033767907601, 0.1339495700466);
        Est(ps, "a BY b BY c", 10, 0.3280002163540, 0.1339495700466);
        Est(ps, "a BY b BY c", 11, 0.0642794026658, 0.1354127192578);
        Assert.Equal(0, Value(Table(sat, "Goodness-of-Fit Tests"), "Likelihood Ratio", "df"));
    }

    [Fact]
    public void Generalized_residuals_and_partitions()
    {
        var doc = Go("LOGLINEAR a(1,2) b(1,3) c(1,2) /GRESID=(6*1, 6*0) /GRESID=(1 0 1 0 1 0 1 0 1 0 1 0) /DESIGN=a b(1) c.");
        var gr = Table(doc, "Generalized Residuals");
        // The margin of a is fitted exactly, so its generalized residual is 0.
        Near(Counts.Take(6).Sum(), Value(gr, "1", "Observed"), 1e-9);
        Near(0, Value(gr, "1", "Residual"), 1e-7);
        Near(Counts.Where((x, i) => i % 2 == 0).Sum(), Value(gr, "2", "Observed"), 1e-9);
        Assert.Equal(8, Value(Table(doc, "Goodness-of-Fit Tests"), "Likelihood Ratio", "df"));
    }
}
