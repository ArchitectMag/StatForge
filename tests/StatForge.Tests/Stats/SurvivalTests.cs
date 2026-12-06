using StatForge.Core.Data;
using StatForge.Core.Output;
using StatForge.Stats;

namespace StatForge.Tests.Stats;

/// <summary>COXREG against statsmodels PHReg (ties="breslow") and SURVIVAL life tables against the actuarial formulas in numpy.</summary>
public class SurvivalTests : StatsTestBase
{
    private static readonly double[] T = [1.0, 3.0, 3.0, 36.0, 11.0, 79.0, 10.0, 10.0, 48.0, 12.0, 22.0, 9.0, 9.0, 14.0, 53.0, 6.0, 11.0, 60.0, 8.0, 17.0, 32.0, 39.0, 61.0, 15.0, 13.0, 53.0, 17.0, 69.0, 16.0, 11.0, 33.0, 64.0, 18.0, 3.0, 10.0, 25.0];
    private static readonly double[] S = [1.0, 1.0, 1.0, 0.0, 0.0, 0.0, 1.0, 1.0, 0.0, 0.0, 1.0, 1.0, 0.0, 1.0, 0.0, 1.0, 1.0, 0.0, 1.0, 0.0, 0.0, 0.0, 1.0, 0.0, 0.0, 0.0, 1.0, 1.0, 1.0, 0.0, 1.0, 0.0, 0.0, 1.0, 0.0, 1.0];
    private static readonly double[] X = [50.0, 64.0, 62.0, 45.0, 47.0, 45.0, 56.0, 49.0, 57.0, 32.0, 66.0, 49.0, 57.0, 49.0, 46.0, 55.0, 58.0, 48.0, 48.0, 57.0, 41.0, 35.0, 54.0, 43.0, 31.0, 42.0, 45.0, 38.0, 35.0, 50.0, 59.0, 48.0, 43.0, 54.0, 57.0, 47.0];
    private static readonly double[] G = [3.0, 3.0, 1.0, 1.0, 2.0, 3.0, 3.0, 1.0, 2.0, 1.0, 1.0, 1.0, 2.0, 2.0, 3.0, 2.0, 2.0, 3.0, 2.0, 3.0, 3.0, 2.0, 3.0, 1.0, 1.0, 1.0, 1.0, 3.0, 1.0, 2.0, 3.0, 3.0, 3.0, 1.0, 2.0, 1.0];
    private static readonly double[] ST = [1.0, 2.0, 1.0, 2.0, 1.0, 1.0, 2.0, 1.0, 1.0, 1.0, 2.0, 1.0, 1.0, 1.0, 1.0, 2.0, 1.0, 1.0, 1.0, 1.0, 2.0, 2.0, 2.0, 1.0, 2.0, 1.0, 1.0, 2.0, 2.0, 2.0, 2.0, 1.0, 1.0, 2.0, 2.0, 1.0];

    private static Dataset Data()
    {
        var cols = new (string, double[])[] { ("t", T), ("s", S), ("x", X), ("g", G), ("st", ST) };
        var ds = new Dataset();
        foreach (var (name, _) in cols) ds.AddVariable(name);
        for (int r = 0; r < T.Length; r++) ds.AddCase(cols.Select(c => (object?)c.Item2[r]).ToArray());
        foreach (var v in ds.Variables) v.Decimals = 0;
        return ds;
    }

    [Fact]
    public void Coxreg_matches_statsmodels_phreg()
    {
        var ds = Data();
        var doc = new OutputDocument();
        new Session(new DataEditor(ds), doc).Run("COXREG t /STATUS=s(1) /METHOD=ENTER x g /CATEGORICAL=g /CONTRAST (g)=Indicator /PRINT=CI(95) BASELINE /PLOT SURVIVAL /SAVE=SURVIVAL XBETA.");
        var v = Table(doc, "Variables in the Equation");
        Near(0.07416834, Value(v, "x", "B"), 1e-5);
        Near(1.11832492, Value(v, "g(1)", "B"), 1e-5);
        Near(0.6030319, Value(v, "g(2)", "B"), 1e-5);
        Near(0.02778011, Value(v, "x", "SE"), 1e-4);
        Near(0.6241663, Value(v, "g(1)", "SE"), 1e-4);
        Near(0.72321417, Value(v, "g(2)", "SE"), 1e-4);
        Assert.Equal(2, Value(v, "g", "df"));
        Near(-2 * -52.83442933415136, Table(doc, "Omnibus Tests of Model Coefficients").Rows[0].Cells[0].Value!.Value, 1e-8);
        var om = Table(doc, "Omnibus Tests of Model Coefficients", last: true);
        Near(-2 * -47.78471473484263, Value(om, "", "-2 Log Likelihood"), 1e-6);
        Near(11.282110508915528, Value(om, "", "Overall (score)", "Chi-square"), 1e-6);
        Near(2 * (52.83442933415136 - 47.78471473484263), Value(om, "", "Change From Previous Step", "Chi-square"), 1e-6);
        Table(doc, "Categorical Variable Codings");
        Table(doc, "Survival Table");
        Assert.Contains(doc.Procedures.SelectMany(p => p.Items).OfType<ChartItem>(), c => c.Title.StartsWith("Survival Function"));
        var sur = ds.GetNumeric(ds["SUR_1"]).Values.ToArray();
        Assert.All(sur, x => Assert.InRange(x, 0, 1));
        Assert.NotNull(ds.Find("XBE_1"));
    }

    [Fact]
    public void Coxreg_with_strata_matches_statsmodels()
    {
        var doc = Run("COXREG t WITH x /STATUS=s(1) /STRATA=st.", Data());
        var v = Table(doc, "Variables in the Equation");
        Near(0.08316002, Value(v, "x", "B"), 1e-5);
        Near(0.03341421, Value(v, "x", "SE"), 1e-4);
        Near(-2 * -37.34800996285523, Value(Table(doc, "Omnibus Tests of Model Coefficients", last: true), "", "-2 Log Likelihood"), 1e-6);
        Table(doc, "Stratum Status");
    }

    [Fact]
    public void Survival_life_table_matches_actuarial_formulas()
    {
        var doc = Run("SURVIVAL TABLE=t BY g(1 3) /INTERVAL=THRU 60 BY 10 /STATUS=s(1) /PRINT=TABLE /PLOTS (SURVIVAL HAZARD)=t BY g /COMPARE=t BY g.", Data());
        Table(doc, "Life Table");
        Near(1.4176651783191092, Value(Table(doc, "Overall Comparisons"), "", "Wilcoxon (Gehan) Statistic"), 1e-9);
        Assert.Equal(2, Value(Table(doc, "Overall Comparisons"), "", "df"));

        var all = Run("SURVIVAL TABLE=t /INTERVAL=THRU 60 BY 10 /STATUS=s(1).", Data());
        var lt = Table(all, "Life Table");
        double[][] expected =
        [
            [36, 1, 35.5, 7, 0.19718309859154928, 0.8028169014084507, 0.06677731001617804, 0.019718309859154928, 0.021875],
            [28, 8, 24.0, 6, 0.25, 0.602112676056338, 0.08685377594891673, 0.02007042253521127, 0.02857142857142857],
            [14, 0, 14.0, 2, 0.14285714285714285, 0.5160965794768612, 0.0933441042991604, 0.008601609657947686, 0.015384615384615382],
            [12, 3, 10.5, 1, 0.09523809523809523, 0.4669445242885887, 0.0965315835387403, 0.004915205518827249, 0.01],
        ];
        int[] cols = [0, 1, 2, 3, 4, 6, 7, 8, 10];
        for (int r = 0; r < expected.Length; r++)
            for (int k = 0; k < cols.Length; k++) Near(expected[r][k], lt.Rows[r].Cells[cols[k]].Value!.Value, 1e-9);
        Assert.Equal(7, lt.Rows.Count);
        Near(0.2001190818379666, lt.Rows[6].Cells[6].Value!.Value, 1e-9);
        Near(30 + 10 * (0.5160965794768612 - 0.5) / (0.5160965794768612 - 0.4669445242885887), Table(all, "Median Survival Time").Rows[0].Cells[0].Value!.Value, 1e-9);
    }
}
