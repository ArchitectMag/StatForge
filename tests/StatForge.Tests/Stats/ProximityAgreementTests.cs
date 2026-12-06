using StatForge.Core.Data;
using StatForge.Core.Output;

namespace StatForge.Tests.Stats;

/// <summary>PROXIMITIES against scipy.spatial.distance.pdist; WEIGHTED KAPPA and FLEISS MULTIRATER KAPPA against statsmodels.stats.inter_rater.</summary>
public class ProximityAgreementTests : StatsTestBase
{
    private static Dataset Make(params (string Name, double[] Values)[] cols)
    {
        var ds = new Dataset();
        foreach (var (name, _) in cols) ds.AddVariable(name);
        for (int r = 0; r < cols[0].Values.Length; r++) ds.AddCase(cols.Select(c => (object?)c.Values[r]).ToArray());
        foreach (var v in ds.Variables) v.Decimals = 0;
        return ds;
    }

    private static Dataset Points() => Make(("a", [1, 4, 2, 5, 3]), ("b", [2, 0, 2, 1, 3]), ("c", [3, 1, 2, 0, 1]));

    private static double[] FirstRow(OutputDocument doc) => Table(doc, "Proximity Matrix").Rows[0].Cells.Select(c => c.Value!.Value).ToArray();

    [Theory]
    [InlineData("EUCLID", new[] { 0.0, 4.123105625617661, 1.4142135623730951, 5.0990195135927845, 3.0 })]
    [InlineData("SEUCLID", new[] { 0.0, 17.0, 2.0, 26.0, 9.0 })]
    [InlineData("BLOCK", new[] { 0.0, 7.0, 2.0, 8.0, 5.0 })]
    [InlineData("CHEBYCHEV", new[] { 0.0, 3.0, 1.0, 4.0, 2.0 })]
    [InlineData("MINKOWSKI(3)", new[] { 0.0, 3.503398060386724, 1.2599210498948732, 4.514357435474001, 2.571281590658235 })]
    [InlineData("COSINE", new[] { 1.0, 1 - 0.5462573935134849, 1 - 0.07417990022744847, 1 - 0.6331003071473286, 1 - 0.2642327926180411 })]
    public void Proximities_match_scipy(string measure, double[] expected)
    {
        var row = FirstRow(Run($"PROXIMITIES a b c /VIEW=CASE /MEASURE={measure} /PRINT=PROXIMITIES.", Points()));
        for (int i = 0; i < expected.Length; i++) Near(expected[i], row[i], 1e-9);
    }

    [Fact]
    public void Proximities_standardize_and_binary_measures()
    {
        var z = FirstRow(Run("PROXIMITIES a b c /STANDARDIZE=VARIABLE Z /MEASURE=EUCLID.", Points()));
        double[] ez = [0.0, 3.1231148159883833, 1.0813097471264972, 3.753972255132913, 2.3336996049521552];
        for (int i = 0; i < ez.Length; i++) Near(ez[i], z[i], 1e-9);

        var bin = Make(("v1", [1, 1, 0, 1]), ("v2", [0, 1, 0, 0]), ("v3", [1, 0, 1, 1]), ("v4", [1, 1, 1, 0]), ("v5", [0, 0, 1, 0]));
        double[] jac = [1.0, 0.5, 0.5, 0.6666666666666667];
        var j = FirstRow(Run("PROXIMITIES v1 TO v5 /MEASURE=JACCARD(1,0).", bin));
        for (int i = 0; i < jac.Length; i++) Near(jac[i], j[i], 1e-9);
        var sm = FirstRow(Run("PROXIMITIES v1 TO v5 /MEASURE=SM(1,0).", bin));
        Near(0.6, sm[1], 1e-12);
        Near(0.8, sm[3], 1e-12);
        var dice = FirstRow(Run("PROXIMITIES v1 TO v5 /MEASURE=DICE.", bin));
        Near(0.8, dice[3], 1e-12);
        // Between variables.
        var vars = Run("PROXIMITIES a b c /VIEW=VARIABLE /MEASURE=CORRELATION.", Points());
        Assert.Equal(3, Table(vars, "Proximity Matrix").Rows.Count);
    }

    private static readonly double[] R1 = [1, 2, 3, 1, 2, 3, 3, 2, 1, 2, 3, 3, 1, 1, 2, 2, 3, 1, 2, 3];
    private static readonly double[] R2 = [1, 2, 2, 1, 3, 3, 3, 2, 1, 1, 3, 2, 1, 2, 2, 2, 3, 1, 3, 3];
    private static readonly double[] R3 = [1, 3, 3, 1, 2, 3, 2, 2, 1, 2, 3, 3, 2, 1, 2, 1, 3, 1, 2, 2];

    [Theory]
    [InlineData("LINEAR", 0.6571428571428571, 0.1261241133236728, 3.7444189408166757)]
    [InlineData("QUADRATIC", 0.7683397683397684, 0.09286169216573197, 3.4361199036483288)]
    public void Weighted_kappa_matches_statsmodels(string weighting, double kappa, double se, double zValue)
    {
        var doc = Run($"WEIGHTED KAPPA VARIABLES=r1 BY r2 /CRITERIA WEIGHTING={weighting} ASYMPTOTIC_CILEVEL=95 /PRINT TABULATION.", Make(("r1", R1), ("r2", R2), ("r3", R3)));
        var t = Table(doc, "Weighted Kappa");
        Near(kappa, Value(t, "r1 - r2", "Weighted Kappa(b)"), 1e-9);
        Near(se, Value(t, "r1 - r2", "Asymptotic Std. Error"), 1e-6);
        Near(zValue, Value(t, "r1 - r2", "Z"), 1e-6);
        Table(doc, "r1 * r2 Crosstabulation");
        var pairs = Table(Run("WEIGHTED KAPPA VARIABLES=r1 r2 r3.", Make(("r1", R1), ("r2", R2), ("r3", R3))), "Weighted Kappa");
        Assert.Equal(3, pairs.Rows.Count);
    }

    [Fact]
    public void Fleiss_kappa_matches_statsmodels()
    {
        var doc = Run("FLEISS MULTIRATER KAPPA r1 r2 r3 /CRITERIA ASYMPTOTIC_CILEVEL=95 /PRINT CATEGORY.", Make(("r1", R1), ("r2", R2), ("r3", R3)));
        var t = Table(doc, "Overall Kappa");
        Near(0.448160535117057, Value(t, "Overall Agreement", "Kappa"), 1e-9);
        Near(0.09144063888300104, Value(t, "Overall Agreement", "Asymptotic Std. Error"), 1e-9);
        var cat = Table(doc, "Kappas for Individual Categories");
        Near(0.6825396825396826, Value(cat, "1", "Kappa"), 1e-9);
        Near(0.21052631578947367, Value(cat, "2", "Kappa"), 1e-9);
        Near(0.4750000000000001, Value(cat, "3", "Kappa"), 1e-9);
    }
}
