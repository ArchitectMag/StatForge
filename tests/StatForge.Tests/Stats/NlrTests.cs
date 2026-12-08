using StatForge.Core.Data;

namespace StatForge.Tests.Stats;

/// <summary>NLR / CNLR with a MODEL PROGRAM (reference: scipy.optimize.curve_fit).</summary>
public class NlrTests : StatsTestBase
{
    private static readonly double[] Y = [3.1, 3.9, 5.2, 6.3, 8.4, 10.1, 13.5, 16.2, 21.0, 26.1, 33.4, 41.2];

    private static Dataset Data()
    {
        var ds = new Dataset();
        ds.AddVariable("x"); ds.AddVariable("y");
        for (int i = 0; i < Y.Length; i++) ds.AddCase([(double)(i + 1), Y[i]]);
        return ds;
    }

    [Fact]
    public void Nlr_exponential_matches_curve_fit()
    {
        var ds = Data();
        var doc = Run("MODEL PROGRAM a=1 b=0.1.\nCOMPUTE PRED_ = a*EXP(b*x).\nNLR y /PRED=PRED_ /SAVE PRED RESID /CRITERIA ITER 200.", ds);
        var pe = Table(doc, "Parameter Estimates");
        Assert.Equal(2.593670662138882, Value(pe, "a", "Estimate"), 5);
        Assert.Equal(0.23112611431766394, Value(pe, "b", "Estimate"), 6);
        Assert.Equal(0.05840091927564771, Value(pe, "a", "Std. Error"), 5);
        Assert.Equal(0.002136650929928463, Value(pe, "b", "Std. Error"), 6);
        var an = Table(doc, "ANOVA(a)");
        Assert.Equal(0.8546008826343806, Value(an, "Residual", "Sum of Squares"), 5);
        var cr = Table(doc, "Correlations of Parameter Estimates");
        Assert.Equal(-0.9816808379283278, Value(cr, "a", "b"), 4);
        Assert.NotNull(ds.Find("PRED_"));
        Assert.NotNull(ds.Find("RESID"));
        // The model program's COMPUTE does not run as a data transformation.
        Assert.Equal(2, ds.Variables.Count(v => v.Name is "PRED_" or "RESID"));
    }

    [Fact]
    public void Cnlr_respects_bounds()
    {
        var doc = Run("MODEL PROGRAM a=1 b=0.1 c=3.\nCOMPUTE PRED_ = a*EXP(b*x) + c.\nCNLR y /BOUNDS c >= 2.5.", Data());
        var pe = Table(doc, "Parameter Estimates");
        Assert.Equal(2.5, Value(pe, "c", "Estimate"), 6);
        Assert.Equal(1.5517431645183024, Value(pe, "a", "Estimate"), 4);
        Assert.Equal(0.27015689432762474, Value(pe, "b", "Estimate"), 5);
        Assert.Equal(7.806882429257709, Value(Table(doc, "ANOVA(a)"), "Residual", "Sum of Squares"), 4);
    }

    [Fact]
    public void Nlr_without_model_program_fails()
    {
        var ex = Assert.ThrowsAny<Exception>(() => Run("NLR y.", Data()));
        Assert.Contains("MODEL PROGRAM", ex.Message);
    }
}
