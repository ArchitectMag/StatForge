using StatForge.Core.Data;
using StatForge.Core.Output;

namespace StatForge.Tests.Stats;

/// <summary>
/// POWER PROPORTIONS / SPEARMAN / PARTIALCORR / UNIVARIATE LINEAR against scipy (exact enumerations use scipy's
/// chi2_contingency, fisher_exact and binomtest), QUANTILE REGRESSION against scipy linprog (HiGHS) with the
/// covariance formulas of R quantreg, RATIO STATISTICS against numpy and SEASON against statsmodels seasonal_decompose.
/// </summary>
public class PowerQuantileTests : StatsTestBase
{
    private static Dataset Empty()
    {
        var ds = new Dataset();
        ds.AddVariable("x");
        ds.AddCase([1.0]);
        return ds;
    }

    private static double Power(string syntax, string col = "Power(b)")
    {
        var t = Table(Run(syntax, Empty()), "Power Analysis Table");
        int c = Enumerable.Range(0, t.DataColumnCount).First(i => t.ColumnHeaders[^1][i].Text == col);
        return t.Rows[0].Cells[c].Value!.Value;
    }

    [Fact]
    public void One_sample_proportion_normal_and_exact()
    {
        const string b = "POWER PROPORTIONS ONESAMPLE /PARAMETERS TEST=NONDIRECTIONAL SIGNIFICANCE=0.05 NULL=0.5 ALTERNATIVE=0.65";
        Near(0.6485478365459177, Power(b + " N=60."), 1e-9);
        Near(0.5971840923961298, Power(b + " N=60 CONTINUITY=TRUE."), 1e-9);
        Near(0.5590342871632598, Power(b + " N=60 ESTIMATE=BINOMIAL."), 1e-9);
        const string s = "POWER PROPORTIONS ONESAMPLE /PARAMETERS TEST=NONDIRECTIONAL SIGNIFICANCE=0.05 NULL=0.3 ALTERNATIVE=0.45 POWER=0.8";
        Assert.Equal(78, Power(s + ".", "N"));
        Assert.Equal(83, Power(s + " ESTIMATE=BINOMIAL.", "N"));
        Near(0.8018259413859521, Power(s + " ESTIMATE=BINOMIAL.", "Actual Power(b)"), 1e-9);
    }

    [Theory]
    [InlineData("POOLED=TRUE", 0.4820142450040047)]
    [InlineData("POOLED=FALSE", 0.5062229716679904)]
    public void Independent_proportions_normal(string pooled, double expected) =>
        Near(expected, Power($"POWER PROPORTIONS INDEPENDENT /PARAMETERS TEST=NONDIRECTIONAL SIGNIFICANCE=0.05 N=40 50 PROPORTIONS=0.3 0.5 {pooled}."), 1e-9);

    [Theory]
    [InlineData("CHISQ", 0.5264636916133397)]
    [InlineData("LRT", 0.5363719196786843)]
    [InlineData("FISHER", 0.4625005569060241)]
    public void Independent_proportions_exact(string method, double expected) =>
        Near(expected, Power($"POWER PROPORTIONS INDEPENDENT /PARAMETERS TEST=NONDIRECTIONAL SIGNIFICANCE=0.05 N=20 25 PROPORTIONS=0.3 0.6 METHOD={method} ESTIMATE=BINOMIAL."), 1e-9);

    [Fact]
    public void Related_proportions_and_correlations()
    {
        const string m = "POWER PROPORTIONS RELATED /PARAMETERS TEST=NONDIRECTIONAL SIGNIFICANCE=0.05 NPAIRS=50 VALUES=PROPORTIONS 0.4 0.1 0.25 0.25";
        Near(0.4314697969537149, Power(m + "."), 1e-9);
        Near(0.3552704937241113, Power(m + " ESTIMATE=BINOMIAL."), 1e-9);
        Near(0.4314697969537149, Power("POWER PROPORTIONS RELATED /PARAMETERS NPAIRS=50 VALUES=COUNTS 40 10 25 25."), 1e-9);
        Near(0.723650175886547, Power("POWER SPEARMAN ONESAMPLE /PARAMETERS TEST=NONDIRECTIONAL SIGNIFICANCE=0.05 N=40 NULL=0 ALTERNATIVE=0.4."), 1e-9);
        Near(0.7734462481614894, Power("POWER PARTIALCORR /PARAMETERS TEST=NONDIRECTIONAL SIGNIFICANCE=0.05 N=60 PARTIALOUT=2 NULL=0 ALTERNATIVE=0.35."), 1e-9);
        Near(0.6936102479501571, Power("POWER UNIVARIATE LINEAR /PARAMETERS SIGNIFICANCE=0.05 N=80 TOTAL_PREDICTORS=5 TEST_PREDICTORS=2 PARTIAL_CORR=0.3."), 1e-7);
        Near(0.9034367436509707, Power("POWER UNIVARIATE LINEAR /PARAMETERS SIGNIFICANCE=0.05 N=80 TOTAL_PREDICTORS=5 TEST_PREDICTORS=2 FULL_MODEL=0.4 NESTED_MODEL=0.3."), 1e-7);
    }

    private static readonly double[] X1 = [6.25, 8.97, 7.76, 2.25, 3.0, 8.74, 0.05, 8.21, 7.97, 4.68, 3.03, 2.78, 2.55, 4.45, 5.05, 5.53, 9.96, 7.93, 6.22, 9.89, 2.15, 1.6, 6.13, 0.44, 0.36, 5.15, 4.66, 9.17, 6.29, 5.14, 4.97, 2.48, 0.12, 1.92, 6.92, 2.01, 3.7, 0.04, 8.3, 1.54];
    private static readonly double[] X2 = [4.78, 5.22, 5.13, 2.55, 5.15, 7.72, 1.91, 6.72, 5.24, 3.72, 9.0, 6.52, 2.6, 5.15, 6.15, 4.62, 6.37, 4.87, 6.33, 7.88, 3.65, 5.41, 4.07, 5.25, 2.63, 3.84, 4.61, 6.8, 7.29, 2.35, 3.41, 6.29, 1.02, 4.07, 4.81, 7.51, 6.38, 4.35, 4.26, 4.5];
    private static readonly double[] Y = [8.42, 6.75, 1.4, 2.98, 2.26, 4.12, 0.55, 4.43, 3.08, 2.46, 0.61, 0.08, 0.75, 2.24, -6.71, -0.47, 9.82, 5.92, 6.59, 4.05, -0.01, -2.41, 3.61, -2.28, -0.02, -1.68, -0.23, 3.51, 1.65, 5.65, 1.87, -0.62, 2.59, 0.43, 6.1, -1.12, 1.78, -0.41, 6.69, 1.7];

    private static Dataset Regression()
    {
        var ds = new Dataset();
        foreach (var n in new[] { "y", "x1", "x2" }) ds.AddVariable(n).Decimals = 2;
        for (int i = 0; i < Y.Length; i++) ds.AddCase([Y[i], X1[i], X2[i]]);
        return ds;
    }

    [Theory]
    [InlineData(0.5, "IID=TRUE BANDWIDTH=BOFINGER", new[] { 1.6122916912577416, 0.7966085780815758, -0.5770272880428375 }, new[] { 1.1347962179113171, 0.1390828334340621, 0.235971028681058 }, 0.34058890069462755)]
    [InlineData(0.5, "IID=FALSE BANDWIDTH=HALL_SHEATHER", new[] { 1.6122916912577416, 0.7966085780815758, -0.5770272880428375 }, new[] { 1.8425189083642637, 0.23755057401206295, 0.38940760936267377 }, 0.34058890069462755)]
    [InlineData(0.25, "IID=TRUE BANDWIDTH=BOFINGER", new[] { -0.25242852977997016, 0.6410625782442427, -0.3111934283411378 }, new[] { 1.6462843892737358, 0.2017718193667344, 0.34233055654125344 }, 0.23539249404290896)]
    [InlineData(0.25, "IID=FALSE BANDWIDTH=HALL_SHEATHER", new[] { -0.25242852977997016, 0.6410625782442427, -0.3111934283411378 }, new[] { 1.8191610713435522, 0.2288480878992378, 0.3741258376634177 }, 0.23539249404290896)]
    public void Quantile_regression_matches_linear_programming(double tau, string crit, double[] b, double[] se, double r2)
    {
        var ds = Regression();
        string q = tau.ToString(System.Globalization.CultureInfo.InvariantCulture);
        var doc = Run($"QUANTILE REGRESSION y WITH x1 x2 /CRITERIA QUANTILE={q} {crit} /SAVE PRED RESID.", ds);
        var pe = Table(doc, $"Parameter Estimates (Quantile = {q})");
        string[] names = ["(Intercept)", "x1", "x2"];
        for (int j = 0; j < 3; j++)
        {
            Near(b[j], Value(pe, names[j], "Coefficient"), 1e-8);
            Near(se[j], Value(pe, names[j], "Std. Error"), 1e-6);
        }
        Near(r2, Value(Table(doc, $"Model Quality (Quantile = {q})"), "Pseudo R Squared", "Value"), 1e-8);
        var resid = ds.GetNumeric(ds.Find("RESID_1")!);
        int zeros = 0; for (int i = 0; i < Y.Length; i++) if (System.Math.Abs(resid[i]) < 1e-9) zeros++; Assert.True(zeros >= 3);
    }

    [Fact]
    public void Ratio_statistics_match_definitions()
    {
        var ds = new Dataset();
        ds.AddVariable("num"); ds.AddVariable("den");
        double[] num = [90, 120, 85, 140, 100, 75, 110, 95, 130, 105], den = [100, 110, 100, 150, 95, 90, 100, 100, 120, 115];
        for (int i = 0; i < num.Length; i++) ds.AddCase([num[i], den[i]]);
        var doc = Run("RATIO STATISTICS num WITH den /PRINT=AAD CIN(95) COD MDCOV MEAN MEDIAN MNCOV PRD STDDEV WGTMEAN WCOC(10).", ds);
        var t = Table(doc, "Ratio Statistics for num / den");
        Near(0.9706584148117328, Value(t, "Mean", "Value"), 1e-12);
        Near(0.9416666666666667, Value(t, "Median", "Value"), 1e-12);
        Near(0.9722222222222222, Value(t, "Weighted Mean", "Value"), 1e-12);
        Near(0.1022813999808815, Value(t, "Std. Deviation", "Value"), 1e-12);
        Near(0.08471638582622562, Value(t, "Average Absolute Deviation", "Value"), 1e-12);
        Near(8.996430353227499, Value(t, "Coefficient of Dispersion", "Value"), 1e-10);
        Near(0.9983915123777822, Value(t, "Price Related Differential", "Value"), 1e-12);
        Near(10.537321721021685, Value(t, "Coefficient of Variation: Mean Centered", "Value"), 1e-10);
        Near(10.754464668387335, Value(t, "Coefficient of Variation: Median Centered", "Value"), 1e-10);
        Near(50, Value(t, "Coefficient of Concentration: Within 10% of Median Inclusive", "Value"), 1e-10);
        Assert.Contains(t.Rows, r => r.Labels[^1].StartsWith("95% Confidence Interval for Median"));
    }

    private static readonly double[] Sx = [48.75, 57.36, 51.49, 46.37, 53.88, 59.98, 51.85, 45.81, 54.82, 59.48, 54.99, 50.34, 54.36, 60.39, 57.26, 51.54, 57.75, 64.54, 58.14, 51.99, 59.83, 65.53, 59.36, 56.01, 61.94, 68.91, 62.01, 56.84, 63.0, 69.61, 65.2, 58.72, 66.36, 72.84, 69.03, 60.11];

    [Theory]
    [InlineData("MULTIPLICATIVE", 4, new[] { 100.51268373275448, 110.11624169244032, 99.73592613634767, 89.63514843845752 })]
    [InlineData("ADDITIVE", 4, new[] { 0.2543359374999994, 5.9330859375, -0.1676953124999987, -6.0197265625 })]
    [InlineData("MULTIPLICATIVE", 3, new[] { 99.1700157505967, 99.61290648903567, 101.21707776036764 })]
    public void Season_factors_match_statsmodels(string model, int period, double[] factors)
    {
        var ds = new Dataset();
        ds.AddVariable("sx").Decimals = 2;
        foreach (double v in Sx) ds.AddCase([v]);
        var doc = Run($"SEASON VARIABLES=sx /MODEL={model} /MA=CENTERED /PERIOD={period}.", ds);
        var t = Table(doc, "Seasonal Factors: sx");
        string col = model == "ADDITIVE" ? "Seasonal Factor" : "Seasonal Factor (%)";
        for (int j = 0; j < period; j++) Near(factors[j], Value(t, (j + 1).ToString(), col), 1e-9);
        var sas = ds.GetNumeric(ds.Find("SAS_1")!);
        var saf = ds.GetNumeric(ds.Find("SAF_1")!);
        for (int i = 0; i < Sx.Length; i++) Near(Sx[i], model == "ADDITIVE" ? sas[i] + saf[i] : sas[i] * saf[i], 1e-9);
        Assert.NotNull(ds.Find("STC_1"));
        Assert.NotNull(ds.Find("ERR_1"));
    }
}
