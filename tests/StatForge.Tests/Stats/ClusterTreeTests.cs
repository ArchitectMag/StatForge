using StatForge.Core.Data;
using StatForge.IO;

namespace StatForge.Tests.Stats;

/// <summary>TWOSTEP CLUSTER (separated groups) and TREE (CRT against scikit-learn's DecisionTreeClassifier/Regressor, CHAID
/// chi-square against scipy).</summary>
public class ClusterTreeTests : StatsTestBase
{
    private static Dataset Groups()
    {
        var ds = new Dataset();
        ds.AddVariable("a"); ds.AddVariable("b"); ds.AddVariable("kind"); ds.AddVariable("truth");
        double[][] centers = [[0, 0], [10, 0], [0, 10]];
        for (int g = 0; g < 3; g++)
            for (int i = 0; i < 20; i++)
            {
                double da = (i % 5 - 2) * 0.4, db = (i / 5 - 1.5) * 0.4;
                double kind = g + 1;
                ds.AddCase([centers[g][0] + da, centers[g][1] + db, kind, g + 1]);
            }
        return ds;
    }

    private static void AssertRecovers(Dataset ds, string var)
    {
        var tsc = ds.GetNumeric(ds.Find(var)!);
        var truth = ds.GetNumeric(ds.Find("truth")!);
        for (int g = 1; g <= 3; g++)
        {
            var labels = Enumerable.Range(0, ds.CaseCount).Where(i => truth[i] == g).Select(i => tsc[i]).Distinct().ToList();
            Assert.Single(labels);
        }
        Assert.Equal(3, Enumerable.Range(0, ds.CaseCount).Select(i => tsc[i]).Distinct().Count());
    }

    [Fact]
    public void Twostep_auto_finds_three_groups()
    {
        var ds = Groups();
        var doc = Run("TWOSTEP CLUSTER /CONTINUOUS VARIABLES=a b /CATEGORICAL VARIABLES=kind /DISTANCE LIKELIHOOD /NUMCLUSTERS AUTO 15 BIC /PRINT IC COUNT SUMMARY /SAVE VARIABLE=TSC_1.", ds);
        Assert.Equal(3, Value(Table(doc, "Model Summary"), "Clusters", "Value"));
        AssertRecovers(ds, "TSC_1");
        var dist = Table(doc, "Cluster Distribution");
        Assert.Equal(60, Value(dist, ["Cluster", "Combined"], "N"));
        Assert.NotNull(Table(doc, "Auto-Clustering"));
        Assert.True(Value(Table(doc, "Model Summary"), "Silhouette Measure of Cohesion and Separation", "Value") > 0.8);
    }

    [Fact]
    public void Twostep_fixed_and_euclidean()
    {
        var ds = Groups();
        var doc = Run("TWOSTEP CLUSTER /CONTINUOUS VARIABLES=a b /DISTANCE EUCLIDEAN /NUMCLUSTERS FIXED=3 /SAVE VARIABLE=grp.", ds);
        AssertRecovers(ds, "grp");
        var c = Table(doc, "Centroids");
        var means = Enumerable.Range(1, 3).Select(k => Value(c, k.ToString(), "a", "Mean")).OrderBy(v => v).ToArray();
        Assert.Equal(0, means[0], 6);
        Assert.Equal(10, means[2], 6);
        Assert.Equal(2, Value(Table(Run("TWOSTEP CLUSTER /CONTINUOUS VARIABLES=a b /NUMCLUSTERS FIXED=2.", Groups()), "Model Summary"), "Clusters", "Value"));
    }

    [Fact]
    public void Twostep_log_likelihood_distance()
    {
        // Two single cases on one standardized variable with total variance 1: d = ξa + ξb − ξab = log(1 + 0.25) for values ±0.5.
        var a = new StatForge.Stats.Commands.TwoStepCluster.Feature(1, []);
        a.AddCase([0.5], []);
        var b = new StatForge.Stats.Commands.TwoStepCluster.Feature(1, []);
        b.AddCase([-0.5], []);
        Assert.Equal(Math.Log(1.25), StatForge.Stats.Commands.TwoStepCluster.Distance(a, b, [1.0], false), 12);
    }

    private static Dataset TreeData() => CsvImporter.Import(Path.Combine(AppContext.BaseDirectory, "TestData", "tree.csv"));

    [Fact]
    public void Tree_crt_classification_matches_sklearn()
    {
        var ds = TreeData();
        var doc = Run("TREE y [n] BY x1 [s] x2 [s] /METHOD TYPE=CRT /GROWTHLIMIT MAXDEPTH=2 MINPARENTSIZE=40 MINCHILDSIZE=20 /SAVE NODEID PREDVAL PREDPROB.", ds);
        var t = Table(doc, "Tree Table");
        // Nodes are numbered breadth first: 1/2 split the root, 3/4 split node 1, 5/6 split node 2.
        (string Node, double N0, double N1)[] expected = [("0", 159, 141), ("1", 133, 17), ("2", 26, 124), ("3", 121, 6), ("4", 12, 11), ("5", 18, 21), ("6", 8, 103)];
        foreach (var (node, n0, n1) in expected)
        {
            Assert.Equal(n0, Value(t, node, "0", "N"));
            Assert.Equal(n1, Value(t, node, "1", "N"));
        }
        Assert.Equal("<= 4.68", t.Rows.First(r => r.Labels[0] == "1").Cells[^1].Text);
        Assert.Equal("> 5.995", t.Rows.First(r => r.Labels[0] == "6").Cells[^1].Text);
        Assert.Equal(7, Value(Table(doc, "Model Summary"), ["Results", "Number of Nodes"], "Value"));
        var risk = Table(doc, "Risk");
        Assert.Equal((6 + 11 + 18 + 8) / 300.0, Value(risk, "", "Estimate"), 6);
        Assert.NotNull(ds.Find("NodeID"));
        Assert.NotNull(ds.Find("PredictedProbability_2"));
    }

    [Fact]
    public void Tree_crt_regression_matches_sklearn()
    {
        var doc = Run("TREE ys [s] BY x1 [s] x2 [s] /METHOD TYPE=CRT /GROWTHLIMIT MAXDEPTH=1 MINPARENTSIZE=40 MINCHILDSIZE=20.", TreeData());
        var t = Table(doc, "Tree Table");
        Assert.Equal(4.86728, Value(t, "0", "Mean"), 5);
        Assert.Equal(2.82023077, Value(t, "1", "Mean"), 6);
        Assert.Equal(7.08491667, Value(t, "2", "Mean"), 6);
        Assert.Equal(156, Value(t, "1", "N"));
        Assert.Equal("<= 2.585", t.Rows.First(r => r.Labels[0] == "1").Cells[^1].Text);
    }

    [Fact]
    public void Tree_chaid_merges_similar_categories()
    {
        var ds = new Dataset();
        ds.AddVariable("g"); ds.AddVariable("y");
        int[] ones = [10, 10, 35, 35];
        for (int k = 0; k < 4; k++)
            for (int i = 0; i < 50; i++) ds.AddCase([(double)(k + 1), i < ones[k] ? 1.0 : 0.0]);
        var doc = Run("TREE y [n] BY g [n] /METHOD TYPE=CHAID /GROWTHLIMIT MAXDEPTH=1 MINPARENTSIZE=20 MINCHILDSIZE=10.", ds);
        var t = Table(doc, "Tree Table");
        Assert.Equal(50.505050505050505, Value(t, "1", "Chi-Square"), 6);
        Assert.Equal(1, Value(t, "1", "df"));
        Assert.Equal("1.00; 2.00", t.Rows.First(r => r.Labels[0] == "1").Cells[^1].Text);
        Assert.Equal("3.00; 4.00", t.Rows.First(r => r.Labels[0] == "2").Cells[^1].Text);
        Assert.Equal(3, Value(Table(doc, "Model Summary"), ["Results", "Number of Nodes"], "Value"));
        var cl = Table(doc, "Classification");
        Assert.Equal(75, Value(cl, "Overall Percentage", "Percent Correct"), 6);
    }

    [Fact]
    public void Tree_chaid_with_scale_predictor_and_target()
    {
        var doc = Run("TREE ys [s] BY x1 [s] x2 [s] /GROWTHLIMIT MAXDEPTH=2.", TreeData());
        Assert.True(Value(Table(doc, "Model Summary"), ["Results", "Number of Nodes"], "Value") >= 3);
        Assert.NotNull(Table(doc, "Risk"));
    }
}

/// <summary>CREATE (references computed by hand / pandas rolling).</summary>
public class CreateTests : StatsTestBase
{
    [Fact]
    public void Create_functions()
    {
        var ds = new Dataset();
        ds.AddVariable("x");
        double[] x = [3, 1, 4, 1, 5, 9, 2, 6];
        foreach (var v in x) ds.AddCase([v]);
        Run("CREATE cs = CSUM(x) /d1 = DIFF(x, 1) /d2 = DIFF(x, 2) /sd = SDIFF(x, 1, 2) /lg = LAG(x, 2) /ld = LEAD(x) /ma3 = MA(x, 3) /ma4 = MA(x, 4) /pma = PMA(x, 2) /rm3 = RMED(x, 3).", ds);
        double[] Col(string n) => Enumerable.Range(0, ds.CaseCount).Select(i => ds.GetNumeric(ds.Find(n)!)[i]).ToArray();
        Assert.Equal([3, 4, 8, 9, 14, 23, 25, 31], Col("cs"));
        Assert.Equal([double.NaN, -2, 3, -3, 4, 4, -7, 4], Col("d1"));
        Assert.Equal([double.NaN, double.NaN, 5, -6, 7, 0, -11, 11], Col("d2"));
        Assert.Equal([double.NaN, double.NaN, 1, 0, 1, 8, -3, -3], Col("sd"));
        Assert.Equal([double.NaN, double.NaN, 3, 1, 4, 1, 5, 9], Col("lg"));
        Assert.Equal([1, 4, 1, 5, 9, 2, 6, double.NaN], Col("ld"));
        Assert.Equal([double.NaN, 8 / 3.0, 2, 10 / 3.0, 5, 16 / 3.0, 17 / 3.0, double.NaN], Col("ma3"), new ToleranceComparer());
        // Even span: mean of the two neighbouring uncentered averages (weights .5 at the ends).
        Assert.Equal((0.5 * 3 + 1 + 4 + 1 + 0.5 * 5) / 4, Col("ma4")[2], 12);
        Assert.Equal([double.NaN, double.NaN, 2, 2.5, 2.5, 3, 7, 5.5], Col("pma"));
        Assert.Equal([double.NaN, 3, 1, 4, 5, 5, 6, double.NaN], Col("rm3"));
    }

    private sealed class ToleranceComparer : IEqualityComparer<double>
    {
        public bool Equals(double a, double b) => (double.IsNaN(a) && double.IsNaN(b)) || Math.Abs(a - b) < 1e-12;
        public int GetHashCode(double v) => 0;
    }
}
