using StatForge.Core.Data;
using StatForge.Core.Output;
using StatForge.Stats;

namespace StatForge.Tests.Stats;

/// <summary>
/// CLUSTER, QUICK CLUSTER, DISCRIMINANT, ROC, KM, CURVEFIT and PPLOT against reference values computed with
/// scipy 1.x (linkage, f_oneway), scikit-learn (roc_auc_score, LinearDiscriminantAnalysis), lifelines
/// (KaplanMeierFitter, multivariate_logrank_test) and numpy (eigenvalues, polyfit).
/// </summary>
public class ClassifyCurveTests : StatsTestBase
{
    private static readonly double[] G = [1, 1, 1, 1, 1, 1, 1, 1, 2, 2, 2, 2, 2, 2, 2, 2, 3, 3, 3, 3, 3, 3, 3, 3];
    private static readonly double[] X1 = [10.6, 7.9, 11.5, 11.9, 6.1, 7.4, 10.3, 9.4, 14.0, 12.3, 15.8, 15.6, 14.1, 16.3, 14.9, 12.3, 11.7, 9.1, 12.8, 10.9, 10.6, 9.6, 13.4, 10.7];
    private static readonly double[] X2 = [4.6, 4.6, 5.5, 5.4, 5.4, 5.4, 7.1, 4.6, 5.5, 5.2, 6.6, 7.1, 5.9, 5.2, 5.2, 6.7, 9.7, 9.5, 8.3, 9.2, 9.1, 9.2, 9.9, 9.2];

    private static Dataset Make(params (string Name, double[] Values)[] cols)
    {
        var ds = new Dataset();
        foreach (var (name, _) in cols) ds.AddVariable(name);
        for (int r = 0; r < cols[0].Values.Length; r++) ds.AddCase(cols.Select(c => (object?)c.Values[r]).ToArray());
        return ds;
    }

    private static Dataset Groups(int take = 24) => Make(("g", G.Take(take).ToArray()), ("x1", X1.Take(take).ToArray()), ("x2", X2.Take(take).ToArray()));

    private static double[] Coefficients(PivotTable t) => t.Rows.Select(r => r.Cells[2].Value!.Value).ToArray();

    [Theory]
    [InlineData("BAVERAGE", new[] { 0.17, 0.465, 0.89, 1.44, 2.785, 4.55, 6.7, 7.9775, 21.8033333333 })]
    [InlineData("SINGLE", new[] { 0.17, 0.2, 0.89, 1.44, 1.62, 1.69, 2.25, 2.98, 4.0 })]
    [InlineData("COMPLETE", new[] { 0.17, 0.73, 0.89, 1.44, 3.88, 6.25, 7.06, 20.89, 62.42 })]
    [InlineData("WARD", new[] { 0.085, 0.3666666667, 0.8116666667, 1.5316666667, 3.24, 6.5608333333, 10.7875, 20.0561904762, 58.965 })]
    public void Hierarchical_cluster_coefficients_match_scipy(string method, double[] expected)
    {
        var doc = Run($"CLUSTER x1 x2 /METHOD {method} /MEASURE=SEUCLID /PRINT SCHEDULE CLUSTER(2,3) /PLOT DENDROGRAM /SAVE CLUSTER(3).", Groups(10));
        var actual = Coefficients(Table(doc, "Agglomeration Schedule"));
        Assert.Equal(expected.Length, actual.Length);
        for (int i = 0; i < expected.Length; i++) Near(expected[i], actual[i], 1e-8);
        Assert.Contains(doc.Procedures.SelectMany(p => p.Items).OfType<ChartItem>(), c => c.Title == "Dendrogram");
        Assert.Equal(2, Table(doc, "Cluster Membership").DataColumnCount);
    }

    [Fact]
    public void Hierarchical_cluster_saves_membership()
    {
        var ds = Groups(10);
        var s = new Session(new DataEditor(ds), new OutputDocument());
        s.Run("CLUSTER x1 x2 /METHOD COMPLETE /PRINT NONE /SAVE CLUSTER(2).");
        var m = ds.GetNumeric(ds["CLU2_1"]).Values.ToArray();
        Assert.Equal(2, m.Distinct().Count());
        Assert.Equal(1, m[0]);   // clusters are numbered by their first case
    }

    [Fact]
    public void Discriminant_matches_numpy_and_sklearn()
    {
        var doc = Run("DISCRIMINANT /GROUPS=g(1 3) /VARIABLES=x1 x2 /ANALYSIS ALL /PRIORS EQUAL /STATISTICS=MEAN STDDEV UNIVF BOXM COEFF RAW TABLE /CLASSIFY=NONMISSING POOLED.", Groups());
        var eig = Table(doc, "Eigenvalues");
        Near(6.925984483990507, eig.Rows[0].Cells[0].Value!.Value);
        Near(1.6771368045305683, eig.Rows[1].Cells[0].Value!.Value);
        Near(0.9347901945602352, eig.Rows[0].Cells[3].Value!.Value);
        Near(0.7914964338543647, eig.Rows[1].Cells[3].Value!.Value);
        var wilks = Table(doc, "Wilks' Lambda");
        Near(0.04712769700096104, Value(wilks, "1 through 2", "Wilks' Lambda"));
        Near(62.625335283270125, Value(wilks, "1 through 2", "Chi-square"));
        var uni = Table(doc, "Tests of Equality of Group Means");
        Near(17.793098551547864, Value(uni, "x1", "F"));
        Near(0.3711152379040354, Value(uni, "x1", "Wilks' Lambda"));
        Near(71.40396647385202, Value(uni, "x2", "F"));
        var fisher = Table(doc, "Classification Function Coefficients");
        Near(2.799209727065485, Value(fisher, "x1", "1.00"));
        Near(17.647839208285106, Value(fisher, "x2", "3.00"));
        Near(-65.07089683597539, Value(fisher, "(Constant)", "2.00"));
        Near(3.2120863359677596, Value(Table(doc, "Test Results"), "Box's M"));
        Assert.StartsWith("a. 100.0% of original grouped cases correctly classified.", Table(doc, "Classification Results").Footnotes[0]);
        // Group centroids lie on the canonical scale: their weighted mean is zero.
        var cent = Table(doc, "Functions at Group Centroids");
        Near(0, cent.Rows.Sum(r => r.Cells[0].Value!.Value), 1e-9);
    }

    [Fact]
    public void Discriminant_saves_class_scores_and_probabilities()
    {
        var ds = Groups();
        var s = new Session(new DataEditor(ds), new OutputDocument());
        s.Run("DISCRIMINANT /GROUPS=g(1 3) /VARIABLES=x1 x2 /SAVE=CLASS SCORES PROBS.");
        Assert.Equal(G, ds.GetNumeric(ds["Dis_1"]).Values.ToArray());
        Assert.NotNull(ds.Find("Dis1_1"));
        Assert.NotNull(ds.Find("Dis2_1"));
        var probs = Enumerable.Range(0, ds.CaseCount).Select(r => ds.GetNumeric(ds["Dis1_2"])[r] + ds.GetNumeric(ds["Dis2_2"])[r] + ds.GetNumeric(ds["Dis3_2"])[r]).ToArray();
        Assert.All(probs, p => Near(1, p, 1e-9));
    }

    [Fact]
    public void Quick_cluster_finds_separated_groups()
    {
        var ds = Make(("a", [0, 1, 0, 1, 10, 11, 10, 11, 20, 21, 20, 21]), ("b", [0, 0, 1, 1, 10, 10, 11, 11, 0, 0, 1, 1]));
        var s = new Session(new DataEditor(ds), new OutputDocument());
        s.Run("QUICK CLUSTER a b /CRITERIA=CLUSTER(3) MXITER(10) CONVERGE(0) /METHOD=KMEANS(NOUPDATE) /SAVE CLUSTER DISTANCE /PRINT INITIAL ANOVA CLUSTER DISTAN.");
        var doc = s.Output;
        Assert.DoesNotContain(doc.Procedures.SelectMany(p => p.Items).OfType<OutputText>(), t => t.Kind == OutputTextKind.Error);
        var final = Table(doc, "Final Cluster Centers");
        var centers = Enumerable.Range(0, 3).Select(k => (final.Rows[0].Cells[k].Value!.Value, final.Rows[1].Cells[k].Value!.Value)).OrderBy(c => c.Item1).ToList();
        Assert.Equal([(0.5, 0.5), (10.5, 10.5), (20.5, 0.5)], centers);
        var member = ds.GetNumeric(ds["QCL_1"]).Values.ToArray();
        Assert.Equal(3, member.Distinct().Count());
        for (int g = 0; g < 3; g++) Assert.Single(member.Skip(4 * g).Take(4).Distinct());
        Assert.All(ds.GetNumeric(ds["QCL_2"]).Values, d => Near(System.Math.Sqrt(0.5), d, 1e-12));
        var counts = Table(doc, "Number of Cases in each Cluster");
        Assert.Equal(12, Value(counts, ["Valid"]));
    }

    [Fact]
    public void Roc_area_matches_sklearn()
    {
        var ds = Make(("score", [0.1, 0.4, 0.35, 0.8, 0.7, 0.2, 0.9, 0.6, 0.55, 0.3, 0.65, 0.75]), ("state", [0, 0, 1, 1, 1, 0, 1, 0, 1, 0, 0, 1]));
        var doc = Run("ROC score BY state (1) /PLOT=CURVE(REFERENCE) /PRINT=SE COORDINATES /CRITERIA=CUTOFF(INCLUDE) TESTPOS(LARGE) DISTRIBUTION(FREE) CI(95).", ds);
        var auc = Table(doc, "Area Under the Curve");
        Near(0.8611111111111112, Value(auc, "score", "Area"));
        Assert.Equal(13, Table(doc, "Coordinates of the Curve").Rows.Count);
        // The smallest cutoff classifies everyone positive.
        var coords = Table(doc, "Coordinates of the Curve");
        Assert.Equal(1, coords.Rows[0].Cells[1].Value);
        Assert.Equal(1, coords.Rows[0].Cells[2].Value);
    }

    private static Dataset Survival()
    {
        double[] time = [5, 8, 8, 12, 15, 17, 20, 22, 25, 30, 6, 9, 11, 14, 14, 18, 21, 24, 27, 33];
        double[] ev = [1, 1, 0, 1, 1, 0, 1, 1, 0, 1, 1, 0, 1, 1, 1, 1, 0, 1, 1, 0];
        double[] grp = [.. Enumerable.Repeat(1.0, 10), .. Enumerable.Repeat(2.0, 10)];
        return Make(("time", time), ("status", ev), ("grp", grp));
    }

    [Fact]
    public void Kaplan_meier_matches_lifelines()
    {
        var doc = Run("KM time BY grp /STATUS=status(1) /PRINT TABLE MEAN /PLOT SURVIVAL /TEST LOGRANK BRESLOW TARONE /COMPARE OVERALL POOLED /PERCENTILES.", Survival());
        var table = Table(doc, "Survival Table");
        var group1 = table.Rows.Take(10).Where(r => r.Cells[2].Value.HasValue).Select(r => r.Cells[2].Value!.Value).ToArray();
        double[] expected = [0.9, 0.8, 0.6857142857142855, 0.5714285714285712, 0.42857142857142844, 0.2857142857142856, 0.0];
        Assert.Equal(expected.Length, group1.Length);
        for (int i = 0; i < expected.Length; i++) Near(expected[i], group1[i], 1e-12);
        var mm = Table(doc, "Means and Medians for Survival Time");
        Near(18.957142857142852, mm.Rows[0].Cells[0].Value!.Value, 1e-12);
        Near(20, mm.Rows[0].Cells[4].Value!.Value);
        var cmp = Table(doc, "Overall Comparisons");
        Near(0.05008956193462179, Value(cmp, "Log Rank (Mantel-Cox)", "Chi-Square"), 1e-9);
        Near(0.0297951582867784, Value(cmp, "Breslow (Generalized Wilcoxon)", "Chi-Square"), 1e-9);
        Near(0.03032295157629299, Value(cmp, "Tarone-Ware", "Chi-Square"), 1e-9);
        Near(0.8229075025836263, Value(cmp, "Log Rank (Mantel-Cox)", "Sig."), 1e-9);
        var chart = doc.Procedures.SelectMany(p => p.Items).OfType<ChartItem>().Single();
        var spec = Assert.IsType<XYChartSpec>(chart.Spec);
        Assert.Equal(2, spec.Series.Count);
        Assert.Equal(XYStyle.Step, spec.Series[0].Style);
        Assert.Equal(3, spec.Series[0].Marks.Count);   // censored at 8, 17 and 25
    }

    [Fact]
    public void Curvefit_matches_numpy()
    {
        var ds = Make(("x", [1, 2, 3, 4, 5, 6, 7, 8]), ("y", [2.1, 3.9, 8.2, 15.8, 26.0, 37.5, 50.2, 65.9]));
        var doc = Run("CURVEFIT /VARIABLES=y WITH x /CONSTANT /MODEL=LINEAR QUADRATIC EXPONENTIAL /PRINT ANOVA /PLOT FIT.", ds);
        var t = Table(doc, "Model Summary and Parameter Estimates");
        Near(0.9462145415199177, Value(t, "Linear", "R Square"));
        Near(-15.382142857142876, Value(t, "Linear", "Constant"));
        Near(9.240476190476192, Value(t, "Linear", "b1"));
        Near(0.9993859282779306, Value(t, "Quadratic", "R Square"));
        Near(1.046428571428618, Value(t, "Quadratic", "Constant"));
        Near(-0.616666666666683, Value(t, "Quadratic", "b1"));
        Near(1.0952380952380967, Value(t, "Quadratic", "b2"));
        Near(0.9676355622764732, Value(t, "Exponential", "R Square"));
        Near(1.642949730672719, Value(t, "Exponential", "Constant"));
        Near(0.4994917497544171, Value(t, "Exponential", "b1"));
        var chart = Assert.IsType<XYChartSpec>(doc.Procedures.SelectMany(p => p.Items).OfType<ChartItem>().Single().Spec);
        Assert.Equal(4, chart.Series.Count);
    }

    [Fact]
    public void Pplot_normal_uses_blom_positions()
    {
        var ds = Make(("v", [3, 1, 4, 1, 5]));
        var doc = Run("PPLOT v /TYPE=P-P /DIST=NORMAL /FRACTION=BLOM /TIES=MEAN.", ds);
        var prm = Table(doc, "Estimated Distribution Parameters");
        Near(2.8, Value(prm, ["Location"], "v"));
        Near(System.Math.Sqrt(3.2), Value(prm, ["Scale"], "v"));
        var charts = doc.Procedures.SelectMany(p => p.Items).OfType<ChartItem>().ToList();
        Assert.Equal(2, charts.Count);
        var pp = Assert.IsType<XYChartSpec>(charts[0].Spec).Series[0];
        // Sorted 1 1 3 4 5: the tied 1s share rank 1.5; Blom = (r - 3/8) / (n + 1/4).
        Near((1.5 - 0.375) / 5.25, pp.X[0]);
        Near((5 - 0.375) / 5.25, pp.X[4]);
        Near(MathNet.Numerics.Distributions.Normal.CDF(2.8, System.Math.Sqrt(3.2), 5), pp.Y[4]);
    }
}
