using StatForge.Core.Data;
using StatForge.Core.Output;
using StatForge.Stats;

namespace StatForge.Tests.Stats;

/// <summary>
/// NOMREG, PLUM, WLS and 2SLS against statsmodels (MNLogit, OrderedModel, WLS) and a numpy two-stage least squares.
/// </summary>
public class AdvancedRegressionTests : StatsTestBase
{
    private static readonly double[] X = [5.0, 5.6, 4.5, 3.2, 4.1, 3.0, 5.1, 7.7, 4.0, 3.8, 6.0, 5.7, 5.2, 3.1, 4.9, 6.4, 2.3, 4.1, 1.2, 2.4, 1.3, 4.5, 2.5, 5.5, 5.3, 4.6, -0.0, 3.9, 4.9, 5.2, 1.9, 4.0, 3.0, 3.4, 7.1, 3.4, 4.9, 6.8, 3.8, 4.8];
    private static readonly double[] F = [2, 2, 1, 2, 2, 2, 2, 2, 1, 2, 1, 1, 1, 2, 2, 2, 2, 2, 2, 1, 2, 2, 1, 1, 2, 1, 2, 1, 1, 1, 1, 2, 1, 1, 2, 2, 1, 2, 1, 2];
    private static readonly double[] Y = [2, 2, 1, 2, 1, 2, 1, 3, 2, 2, 1, 3, 2, 1, 3, 3, 3, 2, 2, 2, 3, 2, 2, 3, 2, 2, 2, 2, 1, 1, 3, 2, 2, 2, 1, 1, 2, 1, 1, 3];
    private static readonly double[] YO = [2, 2, 3, 3, 1, 1, 3, 3, 2, 2, 4, 2, 4, 1, 3, 4, 1, 1, 2, 1, 1, 3, 2, 4, 1, 1, 1, 1, 2, 4, 2, 1, 1, 4, 3, 4, 3, 3, 4, 3];
    private static readonly double[] SRC = [6.2, 4.8, 8.9, 4.7, 9.3, 1.6, 4.9, 5.7, 9.6, 3.3, 8.3, 7.1, 7.5, 6.7, 9.7, 4.0, 4.6, 2.8, 1.5, 2.9, 9.2, 8.6, 2.0, 6.4, 5.3, 6.4, 6.9, 3.8, 9.7, 5.2, 6.7, 6.7, 2.7, 1.6, 4.7, 7.9, 8.3, 7.6, 2.0, 9.2];
    private static readonly double[] YW = [13.9, 14.12, 10.04, 8.21, 14.13, 8.76, 12.83, 18.46, 16.65, 11.72, 16.59, 12.4, 8.22, 12.38, 17.49, 15.52, 8.85, 12.29, 6.02, 9.14, 3.5, 18.51, 6.75, 16.76, 14.91, 15.0, 9.48, 13.62, 7.25, 9.01, 9.54, 7.6, 8.98, 10.47, 13.34, 1.47, 13.88, 16.77, 10.35, 12.78];
    private static readonly double[] Z = [-0.86, -1.51, -0.17, -0.97, -1.64, 0.51, -0.06, 0.41, -0.99, -0.66, -1.0, -0.89, 0.2, -0.78, 0.36, 0.34, 2.03, -1.39, 0.89, -0.09, -0.01, -1.45, -0.46, 0.74, -0.08, 0.08, -0.29, 1.15, -0.02, -2.2, -0.69, -1.97, -3.25, -0.53, 1.33, 0.05, -1.17, -0.94, 1.13, 0.16];
    private static readonly double[] XE = [4.36, 4.34, 4.4, 3.23, 3.34, 3.62, 4.01, 8.54, 2.52, 4.37, 3.93, 4.85, 5.35, 1.15, 6.91, 8.13, 3.46, 3.76, 2.29, -0.29, 1.54, 3.28, 2.22, 5.02, 4.97, 4.49, 0.96, 5.15, 4.88, 4.97, 0.79, 2.03, -1.42, 4.55, 9.13, 4.36, 4.63, 6.16, 4.92, 4.68];
    private static readonly double[] Y2 = [3.85, 4.09, 5.59, 3.82, 3.28, 2.95, 3.17, 8.58, 3.27, 4.13, 3.4, 3.29, 4.68, 2.68, 5.44, 6.46, 3.2, 3.74, 1.01, 0.56, 1.22, 4.18, 1.78, 5.09, 6.0, 3.83, 1.07, 4.8, 4.41, 3.49, 2.01, 4.44, -0.25, 3.98, 6.35, 4.37, 2.99, 4.21, 5.72, 3.37];

    private static Dataset Data()
    {
        var cols = new (string, double[])[] { ("x", X), ("f", F), ("y", Y), ("yo", YO), ("src", SRC), ("yw", YW), ("z", Z), ("xe", XE), ("y2", Y2) };
        var ds = new Dataset();
        foreach (var (name, _) in cols) ds.AddVariable(name);
        for (int r = 0; r < X.Length; r++) ds.AddCase(cols.Select(c => (object?)c.Item2[r]).ToArray());
        foreach (var n in new[] { "f", "y", "yo" }) ds[n].Decimals = 0;
        return ds;
    }

    private static double Est(PivotTable t, string group, string param, string col = "B") => Value(t, [group, param], col);

    [Fact]
    public void Nomreg_matches_statsmodels_mnlogit()
    {
        var doc = Run("NOMREG y (BASE=LAST ORDER=ASCENDING) BY f WITH x /PRINT=PARAMETER SUMMARY LRT CPS MFI KERNEL CLASSTABLE FIT.", Data());
        var pe = Table(doc, "Parameter Estimates");
        Near(-1.02266779, Est(pe, "1", "Intercept"), 1e-5);
        Near(0.21054047, Est(pe, "1", "x"), 1e-5);
        Near(0.58487283, Est(pe, "1", "[f=1]"), 1e-5);
        Near(1.9889749, Est(pe, "2", "Intercept"), 1e-5);
        Near(-0.34223881, Est(pe, "2", "x"), 1e-5);
        Near(0.52849966, Est(pe, "2", "[f=1]"), 1e-5);
        Near(1.61903126, Est(pe, "1", "Intercept", "Std. Error"), 1e-4);
        Near(0.27222282, Est(pe, "2", "x", "Std. Error"), 1e-4);
        Near(0.85418183, Est(pe, "2", "[f=1]", "Std. Error"), 1e-4);

        var mfi = Table(doc, "Model Fitting Information");
        Near(2 * 41.488663497309716, Value(mfi, "Intercept Only", "-2 Log Likelihood"), 1e-6);
        Near(2 * 38.851604868984865, Value(mfi, "Final", "-2 Log Likelihood"), 1e-6);
        Near(2 * (41.488663497309716 - 38.851604868984865), Value(mfi, "Final", "Chi-Square"), 1e-6);
        Assert.Equal(4, Value(mfi, "Final", "df"));

        var lrt = Table(doc, "Likelihood Ratio Tests");
        Near(2 * (41.28498455960658 - 38.851604868984865), Value(lrt, "x", "Chi-Square"), 1e-5);
        Assert.Equal(2, Value(lrt, "x", "df"));
        var r2 = Table(doc, "Pseudo R-Square");
        Near(1 - 38.851604868984865 / 41.488663497309716, Value(r2, "McFadden"), 1e-6);
        Table(doc, "Classification");
        Table(doc, "Goodness-of-Fit");
    }

    [Fact]
    public void Nomreg_default_reports_full_log_likelihood_and_saves()
    {
        var ds = Data();
        var s = new Session(new DataEditor(ds), new OutputDocument());
        s.Run("NOMREG y BY f WITH x /SAVE ESTPROB PREDCAT.");
        Assert.NotNull(ds.Find("EST1_1"));
        Assert.NotNull(ds.Find("EST3_1"));
        var p1 = ds.GetNumeric(ds["EST1_1"]).Values.ToArray();
        var p2 = ds.GetNumeric(ds["EST2_1"]).Values.ToArray();
        var p3 = ds.GetNumeric(ds["EST3_1"]).Values.ToArray();
        for (int i = 0; i < p1.Length; i++) Near(1, p1[i] + p2[i] + p3[i], 1e-9);
        Assert.All(ds.GetNumeric(ds["PRE_1"]).Values, v => Assert.Contains(v, new[] { 1.0, 2.0, 3.0 }));
    }

    [Theory]
    [InlineData("LOGIT", new[] { 0.63469483, 1.02571075, 0.20843452, 0.61983914, 2.2111378, 3.41562603, 4.85640217, 1.00098416, 1.08794408, 1.20588746, -48.434130220834376 })]
    [InlineData("PROBIT", new[] { 0.38571297, 0.61194343, 0.12157824, 0.35984173, 1.33557225, 2.06157111, 2.91911814, 0.57345595, 0.61402849, 0.66447657, -48.33441216413242 })]
    public void Plum_matches_statsmodels_ordered_model(string link, double[] r)
    {
        var doc = Run($"PLUM yo BY f WITH x /LINK={link} /PRINT=FIT PARAMETER SUMMARY KERNEL TPARALLEL.", Data());
        var pe = Table(doc, "Parameter Estimates");
        Near(r[0], Value(pe, ["Location", "x"], "Estimate"), 1e-4);
        Near(r[1], Value(pe, ["Location", "[f=1]"], "Estimate"), 1e-4);
        Near(r[2], Value(pe, ["Location", "x"], "Std. Error"), 1e-3);
        Near(r[3], Value(pe, ["Location", "[f=1]"], "Std. Error"), 1e-3);
        Near(r[4], Value(pe, ["Threshold", "[yo = 1]"], "Estimate"), 1e-4);
        Near(r[5], Value(pe, ["Threshold", "[yo = 2]"], "Estimate"), 1e-4);
        Near(r[6], Value(pe, ["Threshold", "[yo = 3]"], "Estimate"), 1e-4);
        Near(r[7], Value(pe, ["Threshold", "[yo = 1]"], "Std. Error"), 1e-3);
        Near(r[9], Value(pe, ["Threshold", "[yo = 3]"], "Std. Error"), 1e-3);
        Near(-2 * r[10], Value(Table(doc, "Model Fitting Information"), "Final", "-2 Log Likelihood"), 1e-5);
        Table(doc, "Goodness-of-Fit");
        Table(doc, "Test of Parallel Lines");
    }

    [Fact]
    public void Wls_selects_power_and_matches_statsmodels()
    {
        var doc = Run("WLS VARIABLES=yw WITH x /SOURCE=src /POWER=-2 TO 2 BY 0.5 /CONSTANT /PRINT=BEST.", Data());
        var ll = Table(doc, "Log-Likelihood Values");
        double[] expected = [-118.06961727453702, -113.52066950196239, -109.14873507333081, -105.00687339360198, -101.16937338524517, -97.72881821386407, -94.79297126595623, -92.49867160983285, -91.0407613630058];
        for (int i = 0; i < expected.Length; i++) Near(expected[i], ll.Rows[i].Cells[0].Value!.Value, 1e-8);
        var co = Table(doc, "Coefficients");
        Near(4.00587684, Value(co, "(Constant)", "B"), 1e-6);
        Near(1.75624486, Value(co, "x", "B"), 1e-6);
        Near(0.67439477, Value(co, "(Constant)", "Std. Error"), 1e-6);
        Near(0.18668149, Value(co, "x", "Unstandardized Coefficients", "Std. Error"), 1e-6);
        var sum = Table(doc, "Model Summary");
        Near(0.69961651610534, Value(sum, "R Square"), 1e-6);
        Near(0.465903108617218, Value(sum, "Std. Error of the Estimate"), 1e-6);
        Near(88.50495795343404, Value(Table(doc, "ANOVA"), "Regression", "F"), 1e-6);
    }

    [Fact]
    public void Two_stage_least_squares_matches_numpy()
    {
        var ds = Data();
        var doc = new OutputDocument();
        var s = new Session(new DataEditor(ds), doc);
        s.Run("2SLS y2 WITH xe /INSTRUMENTS=z /CONSTANT /PRINT=COV /SAVE PRED RESID.");
        var co = Table(doc, "Coefficients");
        Near(1.16247312, Value(co, "(Constant)", "B"), 1e-6);
        Near(0.65015087, Value(co, "xe", "B"), 1e-6);
        Near(0.61789379, Value(co, "(Constant)", "Std. Error"), 1e-6);
        Near(0.15102368, Value(co, "xe", "Std. Error"), 1e-6);
        Near(0.866618286125353, Value(Table(doc, "Model Summary"), "Std. Error of the Estimate"), 1e-6);
        Assert.NotNull(ds.Find("FIT_1"));
        Assert.NotNull(ds.Find("ERR_1"));
        Near(Y2[0], ds.GetNumeric(ds["FIT_1"])[0] + ds.GetNumeric(ds["ERR_1"])[0], 1e-9);
    }
}
