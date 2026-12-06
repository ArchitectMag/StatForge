using StatForge.Core.Data;
using StatForge.Core.Output;
using StatForge.Stats;

namespace StatForge.Tests.Stats;

/// <summary>POWER procedures against scipy (nct, ncf, Fisher z), ACF / PACF / CCF against statsmodels.tsa, PROBIT against statsmodels GLM, and CODEBOOK.</summary>
public class PowerSeriesTests : StatsTestBase
{
    private static Dataset Empty()
    {
        var ds = new Dataset();
        ds.AddVariable("x");
        ds.AddCase([1.0]);
        return ds;
    }

    private static double Cell0(OutputDocument doc, string col, int row = 0)
    {
        var t = Table(doc, "Power Analysis Table");
        int c = Enumerable.Range(0, t.DataColumnCount).First(i => t.ColumnHeaders[^1][i].Text == col);
        return t.Rows[row].Cells[c].Value!.Value;
    }

    [Fact]
    public void Power_one_sample_mean_matches_noncentral_t()
    {
        var doc = Run("POWER MEANS ONESAMPLE /PARAMETERS TEST=NONDIRECTIONAL SIGNIFICANCE=0.05 N=30 MEAN=0.5 NULL=0 SD=1.2.", Empty());
        Near(0.5972613284023681, Cell0(doc, "Power(b)"), 1e-7);
        doc = Run("POWER MEANS ONESAMPLE /PARAMETERS TEST=NONDIRECTIONAL SIGNIFICANCE=0.05 POWER=0.8 MEAN=0.5 NULL=0 SD=1.2.", Empty());
        Assert.Equal(48, Cell0(doc, "N"));
        Near(0.8071236860732152, Cell0(doc, "Actual Power(b)"), 1e-7);
        doc = Run("POWER MEANS ONESAMPLE /PARAMETERS TEST=DIRECTIONAL SIGNIFICANCE=0.05 N=30 MEAN=0.5 NULL=0 SD=1.2.", Empty());
        Near(0.7202427965814799, Cell0(doc, "Power(b)"), 1e-7);
    }

    [Fact]
    public void Power_independent_and_related_means()
    {
        var doc = Run("POWER MEANS INDEPENDENT /PARAMETERS TEST=NONDIRECTIONAL SIGNIFICANCE=0.05 N=20 25 MEAN=10 12 SD=3.", Empty());
        Near(0.5841409099144679, Cell0(doc, "Power(b)"), 1e-7);
        doc = Run("POWER MEANS INDEPENDENT /PARAMETERS TEST=NONDIRECTIONAL SIGNIFICANCE=0.05 POWER=0.9 NRATIO=1 MEAN=10 12 SD=3.", Empty());
        Assert.Equal(49, Cell0(doc, "N1"));
        Near(0.904339440402247, Cell0(doc, "Actual Power(b)"), 1e-7);
        doc = Run("POWER MEANS RELATED /PARAMETERS TEST=NONDIRECTIONAL SIGNIFICANCE=0.05 NPAIRS=25 MEAN=5 6 SD=2 2.5 RHO=0.6.", Empty());
        Near(0.6434056633510405, Cell0(doc, "Power(b)"), 1e-7);
        Near(2.0615528128088303, Cell0(doc, "Std. Dev. of Difference"), 1e-9);
    }

    [Fact]
    public void Power_anova_and_pearson()
    {
        var doc = Run("POWER ONEWAY ANOVA /PARAMETERS SIGNIFICANCE=0.05 GROUP_SIZES=10 12 14 GROUP_MEANS=10 12 15 POOLED_SD=5.", Empty());
        Near(0.5504711983983813, Cell0(doc, "Power(b)"), 1e-7);
        doc = Run("POWER ONEWAY ANOVA /PARAMETERS SIGNIFICANCE=0.05 POWER=0.8 GROUP_MEANS=10 12 15 POOLED_SD=5.", Empty());
        Assert.Equal(63, Cell0(doc, "Total N"));
        Near(0.8201493671804195, Cell0(doc, "Actual Power(b)"), 1e-7);
        doc = Run("POWER PEARSON ONESAMPLE /PARAMETERS TEST=NONDIRECTIONAL SIGNIFICANCE=0.05 N=50 NULL=0 ALTERNATIVE=0.3.", Empty());
        Near(0.5643676389635401, Cell0(doc, "Power(b)"), 1e-9);
        doc = Run("POWER PEARSON ONESAMPLE /PARAMETERS TEST=NONDIRECTIONAL SIGNIFICANCE=0.05 POWER=0.8 NULL=0 ALTERNATIVE=0.3.", Empty());
        Assert.Equal(85, Cell0(doc, "N"));
    }

    private static readonly double[] X = [0.0, -2.56, -1.12, -1.24, -1.19, -0.93, -2.58, -1.78, -1.93, 2.16, 1.52, 0.56, 0.06, -0.63, -1.44, -1.25, -0.27, -0.4, 0.72, 0.23, 0.16, 1.64, 1.53, 0.41, 0.07, 0.58, 2.28, 1.1, 0.42, 1.25, -0.14, -0.37, 0.66, 0.98, 0.68, 1.08, -2.18, -0.29, -1.13, -2.35, -1.13, 0.02, -0.43, -1.34, -0.78, -0.52, 1.09, 1.4, 1.04, 1.73, 0.83, -0.43, 0.33, 0.78, 0.25, -0.63, -0.15, -2.58, -0.86, -0.02];
    private static readonly double[] Y = [-0.82, 0.03, -2.53, -0.52, -2.01, -1.41, -0.39, -1.49, -2.5, -1.79, 1.89, 0.91, 1.24, -0.55, -0.33, -1.68, -0.3, -0.23, -0.51, -0.28, 1.02, 0.5, 1.69, 1.79, 0.5, -0.26, 0.06, 1.42, 1.57, -0.39, 0.7, -0.27, -0.18, 0.82, 0.16, -0.32, 0.86, -1.14, 0.15, -0.8, -2.04, -0.76, -0.11, 0.06, -1.47, -0.56, -0.47, 1.14, 1.23, 2.11, 2.13, 1.41, -1.36, 0.09, 0.32, 0.47, -1.64, 0.47, -1.53, -1.34];

    private static Dataset Series()
    {
        var ds = new Dataset();
        ds.AddVariable("x");
        ds.AddVariable("y");
        for (int i = 0; i < X.Length; i++) ds.AddCase([X[i], Y[i]]);
        return ds;
    }

    [Fact]
    public void Acf_pacf_ccf_match_statsmodels()
    {
        var doc = Run("ACF VARIABLES=x /NOLOG /MXAUTO 16 /SERROR=MA /PACF.", Series());
        var a = Table(doc, "Autocorrelations");
        double[] r = [0.5066744242814125, 0.27101063640591694, 0.14168906802771195, 0.023647509189572907, 0.03450649949361927];
        double[] q = [16.186348756978834, 20.89707230814989, 22.20728189121391, 22.244429059964624, 22.324963577185855];
        for (int k = 0; k < 5; k++)
        {
            Near(r[k], Value(a, (k + 1).ToString(), "Autocorrelation"), 1e-9);
            Near(q[k], Value(a, (k + 1).ToString(), "Value"), 1e-8);
        }
        Near(Math.Sqrt(1.0 / 60), Value(a, "1", "Std. Error(a)"), 1e-12);
        Near(Math.Sqrt((1 + 2 * r[0] * r[0]) / 60), Value(a, "2", "Std. Error(a)"), 1e-12);
        var pa = Table(doc, "Partial Autocorrelations");
        double[] pr = [0.5066744242814126, 0.019227807048592425, -0.0036703300239766265, -0.06812675839574457, 0.062078631086124755];
        for (int k = 0; k < 5; k++) Near(pr[k], Value(pa, (k + 1).ToString(), "Partial Autocorrelation"), 1e-9);
        Assert.Equal(2, doc.Procedures.SelectMany(p => p.Items).OfType<ChartItem>().Count());

        var cc = Table(Run("CCF VARIABLES=x WITH y /NOLOG /MXCROSS 2.", Series()), "Cross Correlations");
        double[] e = [0.16079990098060618, 0.2752661289401053, 0.411890040478335, 0.8845017383496632, 0.5049563424038476];
        for (int k = -2; k <= 2; k++) Near(e[k + 2], Value(cc, k.ToString(), "Cross Correlation"), 1e-9);
    }

    private static Dataset Dose()
    {
        var ds = new Dataset();
        foreach (var n in new[] { "dose", "n", "r" }) ds.AddVariable(n);
        double[] dose = [1, 2, 4, 8, 16, 32], r = [2, 6, 13, 22, 32, 37];
        for (int i = 0; i < 6; i++) ds.AddCase([dose[i], 40.0, r[i]]);
        return ds;
    }

    [Theory]
    [InlineData("PROBIT", -1.6782436576809605, 2.058084597077761, 0.2019380897470201, 0.22359674803063304, 0.13807185278772957)]
    [InlineData("LOGIT", -2.879045072984452, 3.5203769083082577, 0.38167574092510964, 0.4270625096670121, 0.17835179565947434)]
    public void Probit_matches_statsmodels_glm(string model, double a, double b, double sea, double seb, double chi)
    {
        var doc = Run($"PROBIT r OF n WITH dose /LOG=10 /MODEL={model} /PRINT=FREQ CI.", Dose());
        var pe = Table(doc, "Parameter Estimates");
        Near(b, Value(pe, "dose", "Estimate"), 1e-6);
        Near(a, Value(pe, "Intercept", "Estimate"), 1e-6);
        Near(seb, Value(pe, "dose", "Std. Error"), 1e-5);
        Near(sea, Value(pe, "Intercept", "Std. Error"), 1e-5);
        Near(chi, Value(Table(doc, "Chi-Square Tests"), "Pearson Goodness-of-Fit Test", "Chi-Square"), 1e-5);
        var lim = Table(doc, "Confidence Limits");
        var median = lim.Rows.First(rw => rw.Labels[^1] == ".500");
        Near(Math.Pow(10, -a / b), median.Cells[0].Value!.Value, 1e-5);
        Assert.True(median.Cells[1].Value < median.Cells[0].Value && median.Cells[0].Value < median.Cells[2].Value);
        Table(doc, "Cell Counts and Residuals");
    }

    [Fact]
    public void Codebook_lists_attributes_values_and_statistics()
    {
        var doc = Run("CODEBOOK s1 grp /VARINFO POSITION LABEL TYPE FORMAT MEASURE VALUELABELS MISSING /STATISTICS COUNT PERCENT MEAN STDDEV QUARTILES.");
        var s1 = Table(doc, "s1");
        var grp = Table(doc, "grp");
        Assert.Contains(s1.Rows, r => r.Labels.Contains("Mean"));
        Assert.Contains(s1.Rows, r => r.Labels.Contains("Percentile 50"));
        Assert.Contains(grp.Rows, r => r.Labels.Contains("Position"));
    }
}
