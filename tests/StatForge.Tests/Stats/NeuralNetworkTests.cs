using StatForge.Core.Data;
using StatForge.Core.Output;
using StatForge.IO;
using StatForge.Stats;
using StatForge.Stats.Commands;
using Xunit.Abstractions;

namespace StatForge.Tests.Stats;

/// <summary>MLP and RBF: gradient correctness, learning on known functions, tables and SAVE.</summary>
public class NeuralNetworkTests(ITestOutputHelper log) : StatsTestBase
{
    private static Dataset Ml() => CsvImporter.Import(Path.Combine(AppContext.BaseDirectory, "TestData", "ml.csv"));

    private (Session S, OutputDocument Doc) Go(Dataset ds, string syntax)
    {
        var doc = new OutputDocument();
        var s = new Session(new DataEditor(ds), doc);
        s.Run(syntax);
        foreach (var t in doc.Procedures.SelectMany(p => p.Items))
            log.WriteLine(t is PivotTable pt ? pt.ToText() : t is OutputText ot ? $"[{ot.Kind}] {ot.Text}" : t.Title);
        Assert.DoesNotContain(doc.Procedures.SelectMany(p => p.Items).OfType<OutputText>(), t => t.Kind == OutputTextKind.Error);
        return (s, doc);
    }

    [Fact]
    public void Mlp_gradient_matches_finite_differences()
    {
        foreach (var output in new[] { "IDENTITY", "SOFTMAX", "SIGMOID" })
            foreach (bool tanh in new[] { true, false })
            {
                var rnd = new Random(3);
                var net = new NeuralNetworks.Mlp { Sizes = [3, 4, 2, 3], Tanh = tanh, Output = output };
                net.W = Enumerable.Range(0, NeuralNetworks.Mlp.Count(net.Sizes)).Select(_ => rnd.NextDouble() - 0.5).ToArray();
                var X = Enumerable.Range(0, 6).Select(_ => Enumerable.Range(0, 3).Select(_ => rnd.NextDouble() * 2 - 1).ToArray()).ToList();
                var Y = Enumerable.Range(0, 6).Select(i => output == "IDENTITY" ? new[] { rnd.NextDouble(), rnd.NextDouble(), rnd.NextDouble() } : Enumerable.Range(0, 3).Select(j => j == i % 3 ? 1.0 : 0.0).ToArray()).ToList();
                var rows = Enumerable.Range(0, 6).ToList();
                var g = new double[net.W.Length];
                net.Error(net.W, X, Y, rows, g);
                for (int k = 0; k < net.W.Length; k++)
                {
                    var wp = (double[])net.W.Clone(); wp[k] += 1e-6;
                    var wm = (double[])net.W.Clone(); wm[k] -= 1e-6;
                    double fd = (net.Error(wp, X, Y, rows, null) - net.Error(wm, X, Y, rows, null)) / 2e-6;
                    Assert.True(Math.Abs(fd - g[k]) < 1e-6 * Math.Max(1, Math.Abs(fd)), $"{output} tanh={tanh} w{k}: {g[k]} vs {fd}");
                }
            }
    }

    [Fact]
    public void Mlp_regression_learns_a_nonlinear_function()
    {
        var ds = new Dataset();
        var rnd = new Random(11);
        int n = 200;
        var x1 = Enumerable.Range(0, n).Select(_ => rnd.NextDouble() * 4 - 2).ToArray();
        var x2 = Enumerable.Range(0, n).Select(_ => rnd.NextDouble() * 4 - 2).ToArray();
        var y = Enumerable.Range(0, n).Select(i => Math.Sin(x1[i]) + 0.5 * x2[i] * x2[i]).ToArray();
        ds.InsertCases(0, n);
        ds.InsertVariable(0, new Variable("x1") { Measure = MeasureLevel.Scale }, new NumericColumn(x1));
        ds.InsertVariable(1, new Variable("x2") { Measure = MeasureLevel.Scale }, new NumericColumn(x2));
        ds.InsertVariable(2, new Variable("y") { Measure = MeasureLevel.Scale }, new NumericColumn(y));
        var (s, doc) = Go(ds, "SET SEED=7.\nMLP y WITH x1 x2 /PARTITION TRAINING=7 TESTING=3 /ARCHITECTURE AUTOMATIC=NO HIDDENLAYERS=1 (NUMUNITS=6) /PRINT CPS NETWORKINFO SUMMARY SOLUTION IMPORTANCE /SAVE PREDVAL.");
        var ms = Table(doc, "Model Summary");
        double rel = Value(ms, ["Training", "Relative Error"], "Value");
        Assert.True(rel < 0.05, $"training relative error {rel}");
        Assert.True(Value(ms, ["Testing", "Relative Error"], "Value") < 0.06);
        var pred = s.Dataset.GetNumeric(s.Dataset.Find("MLP_PredictedValue")!);
        double sse = Enumerable.Range(0, n).Sum(i => (pred[i] - y[i]) * (pred[i] - y[i]));
        double sst = Enumerable.Range(0, n).Sum(i => (y[i] - y.Average()) * (y[i] - y.Average()));
        Assert.True(sse / sst < 0.06);
        var imp = Table(doc, "Independent Variable Importance");
        Assert.Equal(1, Value(imp, "x1", "Importance") + Value(imp, "x2", "Importance"), 6);
    }

    private static PivotTable Table(OutputDocument doc, string title) =>
        doc.Procedures.SelectMany(p => p.Items).OfType<PivotTable>().Last(t => t.Title == title);

    [Fact]
    public void Mlp_classification_with_factor_and_automatic_architecture()
    {
        var (s, doc) = Go(Ml(), "SET SEED=42.\nMLP cls (MLEVEL=N) BY f WITH x1 x2 x3 /PARTITION VARIABLE=part /SAVE PREDVAL PSEUDOPROB.");
        var ms = Table(doc, "Model Summary");
        Assert.True(Value(ms, ["Training", "Percent Incorrect Predictions"], "Value") < 15);
        Assert.NotNull(Table(doc, "Classification"));
        Assert.NotNull(Table(doc, "Hidden Units Selection"));
        var ds = s.Dataset;
        var p1 = ds.GetNumeric(ds.Find("MLP_PseudoProbability_1")!);
        var p2 = ds.GetNumeric(ds.Find("MLP_PseudoProbability_2")!);
        var p3 = ds.GetNumeric(ds.Find("MLP_PseudoProbability_3")!);
        for (int r = 0; r < ds.CaseCount; r++) Assert.Equal(1, p1[r] + p2[r] + p3[r], 9);
    }

    [Fact]
    public void Rbf_regression_and_classification()
    {
        var (s, doc) = Go(Ml(), "SET SEED=5.\nRBF y WITH x1 x2 x3 /PARTITION TRAINING=8 TESTING=2 /PRINT CPS NETWORKINFO SUMMARY SOLUTION /SAVE PREDVAL.");
        var ms = Table(doc, "Model Summary");
        Assert.True(Value(ms, ["Training", "Relative Error"], "Value") < 0.5);
        Assert.NotNull(s.Dataset.Find("RBF_PredictedValue"));
        var (_, doc2) = Go(Ml(), "SET SEED=5.\nRBF cls (MLEVEL=N) BY f WITH x1 x2 x3 /ARCHITECTURE MINUNITS=3 MAXUNITS=8 HIDDENFUNCTION=ORBF.");
        Assert.True(Value(Table(doc2, "Model Summary"), ["Training", "Percent Incorrect Predictions"], "Value") < 50);
    }

    [Fact]
    public void Rbf_output_weights_are_least_squares()
    {
        // With one hidden unit per distinct training point (and a tiny width) the network interpolates the training data.
        var ds = new Dataset();
        double[] x = [1, 2, 3, 4, 5, 6], y = [2, 4, 1, 5, 3, 6];
        ds.InsertCases(0, 6);
        ds.InsertVariable(0, new Variable("x") { Measure = MeasureLevel.Scale }, new NumericColumn(x));
        ds.InsertVariable(1, new Variable("y") { Measure = MeasureLevel.Scale }, new NumericColumn(y));
        var (s, _) = Go(ds, "SET SEED=1.\nRBF y WITH x /PARTITION TRAINING=1 TESTING=0 /ARCHITECTURE NUMUNITS=6 HIDDENFUNCTION=ORBF /CRITERIA OVERLAP=0.01 /SAVE PREDVAL.");
        var pred = s.Dataset.GetNumeric(s.Dataset.Find("RBF_PredictedValue")!);
        for (int i = 0; i < 6; i++) Assert.Equal(y[i], pred[i], 4);
    }
}
