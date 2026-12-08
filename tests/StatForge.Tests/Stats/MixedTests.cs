using StatForge.Core.Data;

namespace StatForge.Tests.Stats;

/// <summary>MIXED (reference: the REML / ML likelihood maximized with numpy + scipy Nelder-Mead, which beats statsmodels' L-BFGS here; statsmodels for the
/// random-intercept model; balanced split-plot F by hand).</summary>
public class MixedTests : StatsTestBase
{
    private static readonly double[] Y = [9.91, 11.82, 13.2, 13.84, 12.19, 14.0, 15.33, 15.27, 12.52, 13.92, 14.76, 14.66, 10.82, 12.2, 12.35, 12.96,
        11.0, 12.14, 13.95, 13.49, 9.95, 10.52, 10.59, 12.59, 11.22, 11.06, 13.27, 13.6, 10.36, 11.34, 12.87, 12.41, 11.55, 11.91, 10.61, 12.46,
        7.05, 7.82, 7.01, 7.34, 12.59, 12.73, 14.76, 15.27, 10.2, 9.95, 11.55, 11.67];

    private static Dataset Data()
    {
        var ds = new Dataset();
        foreach (var n in new[] { "subj", "x", "g", "y" }) ds.AddVariable(n);
        for (int i = 0; i < Y.Length; i++)
        {
            int subj = i / 4 + 1;
            ds.AddCase([(double)subj, (double)(i % 4), subj <= 6 ? 1.0 : 2.0, Y[i]]);
        }
        return ds;
    }

    [Theory]
    [InlineData("REML", 10.707144714462318, 0.29054390440869327, 0.7453333333333314, 0.5960677211704966, 0.10672716157396289, 2.0755935904546945, 0.3557954475278317, 0.06002957680815046, 0.38329333701733387)]
    [InlineData("ML", 10.707144709000453, 0.2905439153324094, 0.7453333333333343, 0.5468333365157989, 0.1021834752378545, 1.720296839311575, 0.3357281488326318, 0.04863888201884409, 0.38329334660689296)]
    public void Random_intercept_and_slope_unstructured(string method, double b0, double bg, double bx, double se0, double seX,
        double un11, double un21, double un22, double resid)
    {
        var doc = Run($"MIXED y BY g WITH x /FIXED=g x /RANDOM=INTERCEPT x | SUBJECT(subj) COVTYPE(UN) /METHOD={method} /PRINT=SOLUTION TESTCOV G.", Data());
        var fe = Table(doc, "Estimates of Fixed Effects");
        Assert.Equal(b0, Value(fe, "Intercept", "Estimate"), 4);
        Assert.Equal(bg, Value(fe, "[g=1.00]", "Estimate"), 4);
        Assert.Equal(bx, Value(fe, "x", "Estimate"), 5);
        Assert.Equal(se0, Value(fe, "Intercept", "Std. Error"), 3);
        Assert.Equal(seX, Value(fe, "x", "Std. Error"), 4);
        Assert.Equal(0, Value(fe, "[g=2.00]", "Estimate"));
        var cp = Table(doc, "Estimates of Covariance Parameters");
        Assert.Equal(resid, Value(cp, ["Residual"], "Estimate"), 4);
        Assert.Equal(un11, Value(cp, ["UN (1,1)"], "Estimate"), 3);
        Assert.Equal(un21, Value(cp, ["UN (2,1)"], "Estimate"), 3);
        Assert.Equal(un22, Value(cp, ["UN (2,2)"], "Estimate"), 4);
        Assert.NotNull(Table(doc, "Random Effect Covariance Structure (G)"));
        var ic = Table(doc, "Information Criteria");
        Assert.Equal(method == "REML" ? 131.33768044613765 : 129.8651363858076, Value(ic, method == "REML" ? "-2 Restricted Log Likelihood" : "-2 Log Likelihood", "Value"), 4);
    }

    [Fact]
    public void Balanced_split_plot_matches_anova()
    {
        var ds = Data();
        var doc = Run("MIXED y BY g /FIXED=g /RANDOM=INTERCEPT | SUBJECT(subj) COVTYPE(VC) /SAVE=FIXPRED PRED RESID.", ds);
        var tt = Table(doc, "Type III Tests of Fixed Effects");
        Assert.Equal(1.8387417538974458, Value(tt, "g", "F"), 5);
        Assert.Equal(10, Value(tt, "g", "Denominator df"), 4); // Satterthwaite = subjects − groups
        var cp = Table(doc, "Estimates of Covariance Parameters");
        Assert.Equal(1.3902282512384567, Value(cp, ["Residual"], "Estimate"), 4);
        Assert.Equal(2.8085386510627233, Value(cp, ["Intercept [subject = subj]"], "Estimate"), 4);
        var ic = Table(doc, "Information Criteria");
        Assert.Equal(-2 * -87.05779979127212, Value(ic, "-2 Restricted Log Likelihood", "Value"), 3);
        Assert.NotNull(ds.Find("PRED_1"));
        Assert.NotNull(ds.Find("FXPRED_1"));
        Assert.NotNull(ds.Find("RESID_1"));
    }
}
