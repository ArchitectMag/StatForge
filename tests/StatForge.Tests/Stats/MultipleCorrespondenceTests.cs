using StatForge.Core.Data;
using StatForge.Core.Output;

namespace StatForge.Tests.Stats;

/// <summary>
/// MULTIPLE CORRESPONDENCE. Reference values come from R 4.6 with ca 0.71 (mjca, lambda = "indicator"): the principal
/// inertias are the MCA inertias, the row standard coordinates are the VPRINCIPAL object scores and the column standard
/// coordinates times √λ are the category centroids. Signs of dimensions are arbitrary, so absolute values are compared.
/// </summary>
public class MultipleCorrespondenceTests : StatsTestBase
{
    private static readonly double[] V1 = [1, 2, 3, 1, 2, 3, 1, 1, 2, 3, 3, 2, 1, 2, 3, 1, 2, 2, 3, 1];
    private static readonly double[] V2 = [1, 1, 2, 2, 1, 2, 1, 2, 1, 2, 2, 1, 1, 1, 2, 2, 1, 2, 2, 1];
    private static readonly double[] V3 = [1, 2, 3, 4, 1, 2, 3, 4, 2, 3, 4, 1, 1, 2, 4, 3, 2, 1, 4, 3];

    private static Dataset Data(bool missing = false)
    {
        var ds = new Dataset();
        foreach (var n in new[] { "v1", "v2", "v3", "v2s", "v1b" }) ds.AddVariable(n);
        for (int i = 0; i < V1.Length; i++)
            ds.AddCase([missing && i % 7 == 3 ? double.NaN : V1[i], V2[i], missing && i % 6 == 1 ? 0 : V3[i], V2[i], V1[i]]);
        return ds;
    }

    private static OutputDocument Go(string syntax, Dataset ds)
    {
        var doc = Run(syntax, ds);
        var bad = doc.Procedures.SelectMany(p => p.Items).OfType<OutputText>().Where(t => t.Kind is OutputTextKind.Error or OutputTextKind.Warning).ToList();
        Assert.True(bad.Count == 0, string.Join("\n", bad.Select(b => b.Text)));
        return doc;
    }

    private static void Abs(double expected, double actual, double tol = 1e-8) => Near(Math.Abs(expected), Math.Abs(actual), tol);

    [Fact]
    public void Matches_indicator_correspondence_analysis()
    {
        var doc = Go("MULTIPLE CORRESPONDENCE /VARIABLES=v1 v2 v3 /ANALYSIS=v1 v2 v3 /PRINT=DESCRIP DISCRIM QUANT OBJECT CORR OCORR HISTORY /PLOT=OBJECT DISCRIM JOINTCAT.", Data());
        var ms = Table(doc, "Model Summary");
        Near(3 * 0.782939670158, Value(ms, "1", "Total (Eigenvalue)"), 1e-9);
        Near(0.782939670158, Value(ms, "1", "Inertia"), 1e-9);
        Near(0.472073490475, Value(ms, "2", "Inertia"), 1e-9);
        Near(1.5 * (1 - 1 / (3 * 0.782939670158)), Value(ms, "1", "Cronbach's Alpha"), 1e-9);

        var dm = Table(doc, "Discrimination Measures");
        Near(0.79919995285, Value(dm, "v1", "1"), 1e-9);
        Near(0.723949025854, Value(dm, "v1", "2"), 1e-9);
        Near(0.0446769639108, Value(dm, "v2", "2"), 1e-9);
        Near(0.785647265098, Value(dm, "v3", "1"), 1e-9);

        var q3 = Table(doc, "v3: Quantifications");
        Abs(0.833589100091, Value(q3, "1.00", "1"));
        Abs(1.125106517551, Value(q3, "2.00", "2"));
        Abs(1.185284150430, Value(q3, "4.00", "1"));
        Assert.Equal(5, Value(q3, "1.00", "Frequency"));

        var obj = Table(doc, "Object Scores");
        Abs(-0.663765721474, Value(obj, "1", "1"));
        Abs(1.38421823568, Value(obj, "1", "2"));
        Abs(-1.19488816824, Value(obj, "5", "1"));
        Assert.NotNull(Table(doc, "Correlations Transformed Variables: Dimension 2"));
        Assert.NotNull(Table(doc, "Iteration History"));
        Assert.Equal(3, doc.Procedures.SelectMany(p => p.Items).OfType<ChartItem>().Count());
    }

    [Fact]
    public void Normalization_weights_and_supplementary_variables()
    {
        var doc = Go("MULTIPLE CORRESPONDENCE v1 v2 v3 v2s /ANALYSIS=v1 v2 v3 v2s /SUPPLEMENTARY=VARIABLE(v2s) /NORMALIZATION=OPRINCIPAL /PRINT=DISCRIM OBJECT /PLOT=NONE.", Data());
        var dm = Table(doc, "Discrimination Measures");
        Near(Value(dm, "v2", "1"), Value(dm, "v2s a", "1"), 1e-12);
        var obj = Table(doc, "Object Scores");
        Abs(-0.663765721474 * Math.Sqrt(0.782939670158), Value(obj, "1", "1"));
        Abs(1.38421823568 * Math.Sqrt(0.472073490475), Value(obj, "1", "2"));

        // A weight of 2 on v1 counts it twice: the same solution as listing an identical copy of v1.
        var ds = Data();
        var w = Go("MULTIPLE CORRESPONDENCE v1 v2 v3 /ANALYSIS=v1(WEIGHT=2) v2 v3 /PRINT=NONE /PLOT=NONE.", ds);
        var d = Go("MULTIPLE CORRESPONDENCE v1 v2 v3 v1b /ANALYSIS=v1 v1b v2 v3 /PRINT=NONE /PLOT=NONE.", ds);
        Near(Value(Table(d, "Model Summary"), "1", "Total (Eigenvalue)"), Value(Table(w, "Model Summary"), "1", "Total (Eigenvalue)"), 1e-9);
    }

    [Fact]
    public void Passive_missing_solution_is_the_als_fixed_point()
    {
        // Values below 1 and system-missing values are passive: the eigen solution must equal converged alternating least squares.
        var doc = Go("MULTIPLE CORRESPONDENCE v1 v2 v3 /ANALYSIS=v1 v2 v3 /CRITITER=1e-12 /MAXITER=5000 /PRINT=DISCRIM HISTORY /PLOT=NONE /SAVE=OBJECT TRDATA.", Data(missing: true));
        var ms = Table(doc, "Model Summary");
        double total = Value(ms, "Total", "Total (Eigenvalue)");
        var hist = Table(doc, "Iteration History");
        Near(total, hist.Rows[^1].Cells[0].Value!.Value, 1e-8);
        var cps = Table(doc, "Case Processing Summary");
        Assert.True(Value(cps, "Active Cases with Missing Values", "N") > 0);

        var save = Run("MULTIPLE CORRESPONDENCE v1 v2 v3 /ANALYSIS=v1 v2 v3 /PRINT=NONE /PLOT=NONE /SAVE=OBJECT.", Data());
        Assert.Equal(0, save.Procedures.SelectMany(p => p.Items).OfType<OutputText>().Count(t => t.Kind == OutputTextKind.Error));
    }
}
