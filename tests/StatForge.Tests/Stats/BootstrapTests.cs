using StatForge.Core.Output;
using StatForge.Stats;

namespace StatForge.Tests.Stats;

/// <summary>BOOTSTRAP: pooled statistics are checked against an independent replay of the same random resamples.</summary>
public class BootstrapTests : StatsTestBase
{
    private static List<double> S1() { var ds = Sample(); return ds.GetNumeric(ds.Find("s1")!).Values.ToList(); }

    private static double Quantile(double[] sorted, double p)
    {
        double h = (sorted.Length - 1) * p;
        int lo = (int)Math.Floor(h);
        return lo + 1 < sorted.Length ? sorted[lo] + (h - lo) * (sorted[lo + 1] - sorted[lo]) : sorted[lo];
    }

    [Fact]
    public void Simple_resampling_pools_the_statistics_of_the_next_procedure()
    {
        var doc = Run("SET SEED=20251.\nBOOTSTRAP /CRITERIA CILEVEL=90 NSAMPLES=200.\nDESCRIPTIVES VARIABLES=s1 /STATISTICS=MEAN STDDEV.\nDESCRIPTIVES VARIABLES=s1.", Sample());
        Assert.DoesNotContain(doc.Procedures.SelectMany(p => p.Items).OfType<OutputText>(), t => t.Kind is OutputTextKind.Error or OutputTextKind.Warning);
        var bt = Table(doc, "Bootstrap for Descriptive Statistics");
        Assert.NotNull(Table(doc, "Bootstrap Specifications"));

        // Replay: 200 samples of the 60 cases with the same generator.
        var x = S1();
        Rand.Seed(20251);
        var means = new List<double>();
        for (int b = 0; b < 200; b++)
        {
            double sum = 0;
            for (int i = 0; i < x.Count; i++) sum += x[Rand.Shared.Next(x.Count)];
            means.Add(sum / x.Count);
        }
        double m = means.Average(), se = Math.Sqrt(means.Sum(v => (v - m) * (v - m)) / 199), orig = x.Average();
        var sorted = means.OrderBy(v => v).ToArray();
        Near(m - orig, Value(bt, ["s1", "Mean"], "Bias"), 1e-9);
        Near(se, Value(bt, ["s1", "Mean"], "Std. Error"), 1e-9);
        Near(Quantile(sorted, 0.05), Value(bt, ["s1", "Mean"], "Lower"), 1e-9);
        Near(Quantile(sorted, 0.95), Value(bt, ["s1", "Mean"], "Upper"), 1e-9);
        Assert.True(Value(bt, ["s1", "Std. Deviation"], "Std. Error") > 0);

        // BOOTSTRAP applies to the next procedure only.
        Assert.Single(doc.Procedures.SelectMany(p => p.Items).OfType<PivotTable>(), t => t.Title.StartsWith("Bootstrap for", StringComparison.Ordinal));
    }

    [Fact]
    public void Stratified_bca_residual_and_wild_resampling()
    {
        // Stratified by grp: the share of each stratum is the same in every sample, so its mean is not bootstrapped.
        var doc = Run("SET SEED=7.\nBOOTSTRAP /SAMPLING METHOD=STRATIFIED(STRATA=grp) /VARIABLES INPUT=s1 grp /CRITERIA CITYPE=BCA NSAMPLES=100.\nDESCRIPTIVES VARIABLES=s1 grp.", Sample());
        Assert.DoesNotContain(doc.Procedures.SelectMany(p => p.Items).OfType<OutputText>(), t => t.Kind is OutputTextKind.Error or OutputTextKind.Warning);
        var bt = Table(doc, "Bootstrap for Descriptive Statistics");
        Assert.DoesNotContain(bt.Rows, r => r.Labels[0] == "grp" && r.Labels[1] == "Mean");
        double lo = Value(bt, ["s1", "Mean"], "Lower"), hi = Value(bt, ["s1", "Mean"], "Upper"), est = Value(bt, ["s1", "Mean"], "Statistic");
        Assert.True(lo < est && est < hi);

        foreach (var method in new[] { "RESIDUAL(RESIDUALS=res)", "WILD(PREDICTED=pre)" })
        {
            var r = Run($"COMPUTE pre = 30 + 0.4 * s2.\nCOMPUTE res = s1 - pre.\nSET SEED=3.\n" +
                        $"BOOTSTRAP /SAMPLING METHOD={method} /VARIABLES TARGET=s1 INPUT=s2 /CRITERIA NSAMPLES=50.\nREGRESSION /DEPENDENT s1 /METHOD=ENTER s2.", Sample());
            Assert.DoesNotContain(r.Procedures.SelectMany(p => p.Items).OfType<OutputText>(), t => t.Kind == OutputTextKind.Error);
            var bc = Table(r, "Bootstrap for Coefficients");
            Assert.Contains(bc.Rows, row => row.Labels.Contains("s2"));
        }
    }

    [Fact]
    public void Unsupported_procedures_and_invalid_specifications()
    {
        var doc = Run("BOOTSTRAP /CRITERIA NSAMPLES=10.\nNPAR TESTS /K-S(NORMAL)=s1.", Sample());
        Assert.Contains(doc.Procedures.SelectMany(p => p.Items).OfType<OutputText>(), t => t.Kind == OutputTextKind.Warning && t.Text.Contains("does not support bootstrapping"));
        var bad = new OutputDocument();
        new Session(new StatForge.Core.Data.DataEditor(Sample()), bad).Run("BOOTSTRAP /SAMPLING METHOD=RESIDUAL(RESIDUALS=s2).");
        Assert.Contains(bad.Procedures.SelectMany(p => p.Items).OfType<OutputText>(), t => t.Kind == OutputTextKind.Error && t.Text.Contains("TARGET"));
    }
}
