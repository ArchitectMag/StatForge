using MathNet.Numerics.Distributions;
using StatForge.Core.Output;
using StatForge.Stats.Math;
using StatForge.Stats.Syntax;
using M = System.Math;

namespace StatForge.Stats.Commands;

/// <summary>
/// POWER MEANS ONESAMPLE / INDEPENDENT / RELATED, POWER ONEWAY ANOVA and POWER PEARSON ONESAMPLE: power for a given
/// sample size, or the smallest sample size reaching a given power.
/// </summary>
public static partial class PowerProcedures
{
    public static void RegisterAll()
    {
        Session.Register("POWER MEANS ONESAMPLE", "Power Analysis - One-sample Mean", MeansOneSample);
        Session.Register("POWER MEANS INDEPENDENT", "Power Analysis - Independent-samples Means", MeansIndependent);
        Session.Register("POWER MEANS RELATED", "Power Analysis - Paired-samples Means", MeansRelated);
        Session.Register("POWER ONEWAY ANOVA", "Power Analysis - One-way ANOVA", OnewayAnova);
        Session.Register("POWER PEARSON ONESAMPLE", "Power Analysis - Pearson Correlation", PearsonOneSample);
        RegisterMore();
    }

    private sealed class Params(Command c, string proc)
    {
        private readonly List<Token> _t = c.Sub("PARAMETERS")?.Tokens ?? throw new SyntaxException($"{proc}: /PARAMETERS is required.");
        public string Proc { get; } = proc;
        public List<double> Nums(string key) => AdvancedRegression.Numbers(AdvancedRegression.ValueOf(_t, key));
        public bool Has(string key) => _t.Any(t => t.Is(key));
        public double One(string key, double def) => Nums(key) is { Count: > 0 } l ? l[0] : def;
        public bool TwoSided => !AdvancedRegression.ValueOf(_t, "TEST").Any(t => t.Is("DIRECTIONAL"));
        public double Alpha => One("SIGNIFICANCE", 0.05);

        /// <summary>The targets: one row per N value (power is estimated) or per POWER value (N is estimated).</summary>
        public (List<double> Values, bool SolveN) Targets(string nKey)
        {
            var n = Nums(nKey);
            var pw = Nums("POWER");
            if (n.Count > 0 && pw.Count > 0) throw new SyntaxException($"{Proc}: specify either {nKey} or POWER, not both.");
            if (pw.Count > 0)
            {
                if (pw.Any(v => v <= 0 || v >= 1)) throw new SyntaxException($"{Proc}: POWER must be between 0 and 1.");
                return (pw, true);
            }
            if (n.Count == 0) throw new SyntaxException($"{Proc}: specify {nKey} (to estimate power) or POWER (to estimate the sample size).");
            return (n, false);
        }
    }

    /// <summary>Smallest integer m &gt;= <paramref name="min"/> with power(m) &gt;= target (power increases with m).</summary>
    internal static int SolveSize(Func<int, double> power, double target, int min)
    {
        int hi = M.Max(min, 2);
        while (power(hi) < target)
        {
            hi *= 2;
            if (hi > 100_000_000) throw new SyntaxException("POWER: the required sample size is too large (the effect is too small).");
        }
        int lo = min;
        while (lo < hi)
        {
            int mid = lo + (hi - lo) / 2;
            if (power(mid) >= target) hi = mid; else lo = mid + 1;
        }
        return lo;
    }

    private static PivotTable Table(OutputProcedure p, bool solveN, string[] nCols, string[] assumptions)
    {
        var t = p.Add(new PivotTable("Power Analysis Table"));
        var lead = nCols.Append(solveN ? "Actual Power(b)" : "Power(b)").ToList();
        var assum = (solveN ? new[] { "Power" } : []).Concat(assumptions).ToList();
        t.HeaderRow(lead.Select(_ => new HeaderCell("")).Append(new HeaderCell("Test Assumptions", assum.Count)).ToArray());
        t.Headers(lead.Concat(assum).ToArray());
        return t;
    }

    private static void Notes(PivotTable t, Params pr, string dist)
    {
        t.Footnotes.Add($"a. {(pr.TwoSided ? "Two-sided" : "One-sided")} test.");
        t.Footnotes.Add($"b. Based on {dist}.");
    }

    // ---- means ----------------------------------------------------------------------------------

    private static double Effect(Params pr, int expectedMeans, double sd, double nullValue = 0)
    {
        if (pr.Nums("ES") is { Count: > 0 } es) return es[0];
        var mean = pr.Nums("MEAN");
        if (mean.Count != expectedMeans) throw new SyntaxException($"{pr.Proc}: specify MEAN ({expectedMeans} value(s)) or ES.");
        if (!(sd > 0)) throw new SyntaxException($"{pr.Proc}: SD must be positive.");
        return expectedMeans == 1 ? (mean[0] - nullValue) / sd : (mean[1] - mean[0]) / sd;
    }

    private static void MeansOneSample(Session s, Command c, OutputProcedure p)
    {
        var pr = new Params(c, "POWER MEANS ONESAMPLE");
        double sd = pr.One("SD", 1), nul = pr.One("NULL", 0);
        double d = Effect(pr, 1, sd, nul);
        var (targets, solveN) = pr.Targets("N");
        double Power(int n) => Noncentral.TPower(d * M.Sqrt(n), n - 1, pr.Alpha, pr.TwoSided);
        var t = Table(p, solveN, ["N"], ["Effect Size", "Sig."]);
        foreach (double v in targets)
        {
            int n = solveN ? SolveSize(Power, v, 2) : (int)v;
            if (n < 2) throw new SyntaxException("POWER MEANS ONESAMPLE: N must be at least 2.");
            var cells = new List<Cell> { Cell.Count(n), Cell.Num(Power(n), 3) };
            if (solveN) cells.Add(Cell.Num(v, 3));
            cells.AddRange([Cell.Num(d, 3), Cell.Num(pr.Alpha, 3)]);
            t.AddRow("Test for Mean(a)", cells.ToArray());
        }
        Notes(t, pr, "noncentral t-distribution");
    }

    private static void MeansIndependent(Session s, Command c, OutputProcedure p)
    {
        var pr = new Params(c, "POWER MEANS INDEPENDENT");
        var sds = pr.Nums("SD");
        if (sds.Count == 0) sds = [1];
        bool pooled = sds.Count == 1;
        double ratio = pr.One("NRATIO", 1);
        if (!(ratio > 0)) throw new SyntaxException("POWER MEANS INDEPENDENT: NRATIO must be positive.");
        double diff;
        if (pr.Nums("ES") is { Count: > 0 } es) { diff = es[0]; sds = [1]; pooled = true; }
        else
        {
            var mean = pr.Nums("MEAN");
            if (mean.Count != 2) throw new SyntaxException("POWER MEANS INDEPENDENT: specify MEAN with two values (group 1, group 2) or ES.");
            diff = mean[1] - mean[0];
        }
        double Power(int n1, int n2)
        {
            if (pooled) return Noncentral.TPower(diff / (sds[0] * M.Sqrt(1.0 / n1 + 1.0 / n2)), n1 + n2 - 2, pr.Alpha, pr.TwoSided);
            double v1 = sds[0] * sds[0] / n1, v2 = sds[1] * sds[1] / n2;
            double df = (v1 + v2) * (v1 + v2) / (v1 * v1 / (n1 - 1) + v2 * v2 / (n2 - 1));
            return Noncentral.TPower(diff / M.Sqrt(v1 + v2), df, pr.Alpha, pr.TwoSided);
        }
        int N2(int n1) => M.Max(2, (int)M.Ceiling(ratio * n1 - 1e-9));
        var nList = pr.Nums("N");
        var pw = pr.Nums("POWER");
        bool solveN = pw.Count > 0;
        if (solveN == nList.Count > 0) throw new SyntaxException("POWER MEANS INDEPENDENT: specify either N (group sizes) or POWER.");
        var t = Table(p, solveN, ["N1", "N2"], ["Std. Dev.", "Effect Size", "Sig."]);
        double es2 = diff / (pooled ? sds[0] : M.Sqrt((sds[0] * sds[0] + sds[1] * sds[1]) / 2));
        Cell sdCell = pooled ? Cell.Num(sds[0], 3) : Cell.Of($"{Cell.FormatNumber(sds[0], 3, OutputSettings.Default)}, {Cell.FormatNumber(sds[1], 3, OutputSettings.Default)}");
        void Row(int n1, int n2, double? target)
        {
            var cells = new List<Cell> { Cell.Count(n1), Cell.Count(n2), Cell.Num(Power(n1, n2), 3) };
            if (target is double tg) cells.Add(Cell.Num(tg, 3));
            cells.AddRange([sdCell, Cell.Num(es2, 3), Cell.Num(pr.Alpha, 3)]);
            t.AddRow("Test for Mean Difference(a)", cells.ToArray());
        }
        if (solveN) foreach (double target in pw) { int n1 = SolveSize(n => Power(n, N2(n)), target, 2); Row(n1, N2(n1), target); }
        else
        {
            int n1 = (int)nList[0], n2 = nList.Count > 1 ? (int)nList[1] : N2(n1);
            if (n1 < 2 || n2 < 2) throw new SyntaxException("POWER MEANS INDEPENDENT: each group needs at least 2 cases.");
            Row(n1, n2, null);
        }
        Notes(t, pr, pooled ? "noncentral t-distribution" : "noncentral t-distribution with Welch-Satterthwaite degrees of freedom");
    }

    private static void MeansRelated(Session s, Command c, OutputProcedure p)
    {
        var pr = new Params(c, "POWER MEANS RELATED");
        var sds = pr.Nums("SD");
        double sdDiff = sds.Count switch
        {
            0 => 1,
            1 => sds[0],
            _ => M.Sqrt(sds[0] * sds[0] + sds[1] * sds[1] - 2 * pr.One("RHO", 0) * sds[0] * sds[1]),
        };
        double d;
        if (pr.Nums("ES") is { Count: > 0 } es) d = es[0];
        else
        {
            var mean = pr.Nums("MEAN");
            d = mean.Count switch
            {
                1 => mean[0] / sdDiff,
                2 => (mean[1] - mean[0]) / sdDiff,
                _ => throw new SyntaxException("POWER MEANS RELATED: specify MEAN (the mean difference, or two means) or ES."),
            };
        }
        var (targets, solveN) = pr.Targets("NPAIRS");
        double Power(int n) => Noncentral.TPower(d * M.Sqrt(n), n - 1, pr.Alpha, pr.TwoSided);
        var t = Table(p, solveN, ["N"], ["Std. Dev. of Difference", "Effect Size", "Sig."]);
        foreach (double v in targets)
        {
            int n = solveN ? SolveSize(Power, v, 2) : (int)v;
            if (n < 2) throw new SyntaxException("POWER MEANS RELATED: NPAIRS must be at least 2.");
            var cells = new List<Cell> { Cell.Count(n), Cell.Num(Power(n), 3) };
            if (solveN) cells.Add(Cell.Num(v, 3));
            cells.AddRange([Cell.Num(sdDiff, 3), Cell.Num(d, 3), Cell.Num(pr.Alpha, 3)]);
            t.AddRow("Test for Mean Difference(a)", cells.ToArray());
        }
        Notes(t, pr, "noncentral t-distribution");
    }

    // ---- one-way ANOVA ------------------------------------------------------------------------

    private static void OnewayAnova(Session s, Command c, OutputProcedure p)
    {
        var pr = new Params(c, "POWER ONEWAY ANOVA");
        var means = pr.Nums("GROUP_MEANS");
        if (means.Count < 2) throw new SyntaxException("POWER ONEWAY ANOVA: GROUP_MEANS needs at least two values.");
        double sd = pr.One("POOLED_SD", double.NaN);
        if (!(sd > 0)) throw new SyntaxException("POWER ONEWAY ANOVA: POOLED_SD must be positive.");
        int k = means.Count;
        double Power(IReadOnlyList<int> n)
        {
            double N = n.Sum(), grand = means.Select((m, i) => m * n[i]).Sum() / N;
            double lambda = means.Select((m, i) => n[i] * (m - grand) * (m - grand)).Sum() / (sd * sd);
            return Noncentral.FPower(lambda, k - 1, N - k, pr.Alpha);
        }
        var sizes = pr.Nums("GROUP_SIZES");
        var pw = pr.Nums("POWER");
        var t = Table(p, pw.Count > 0, ["Total N"], ["Pooled Std. Dev.", "Sig."]);
        void Row(int[] n, double? target)
        {
            var cells = new List<Cell> { Cell.Count(n.Sum()), Cell.Num(Power(n), 3) };
            if (target is double tg) cells.Add(Cell.Num(tg, 3));
            cells.AddRange([Cell.Num(sd, 3), Cell.Num(pr.Alpha, 3)]);
            t.AddRow("Overall Test(a)", cells.ToArray());
        }
        if (pw.Count > 0)
        {
            var weights = pr.Nums("GROUP_WEIGHTS");
            if (weights.Count == 0) weights = Enumerable.Repeat(1.0, k).ToList();
            if (weights.Count != k || weights.Any(w => w <= 0 || w != M.Floor(w))) throw new SyntaxException("POWER ONEWAY ANOVA: GROUP_WEIGHTS must be positive integers, one per group.");
            foreach (double target in pw)
            {
                int m = SolveSize(mm => Power(weights.Select(w => (int)w * mm).ToArray()), target, 2);
                Row(weights.Select(w => (int)w * m).ToArray(), target);
            }
        }
        else
        {
            if (sizes.Count != k) throw new SyntaxException("POWER ONEWAY ANOVA: give GROUP_SIZES (one per group) or POWER.");
            Row(sizes.Select(x => (int)x).ToArray(), null);
        }
        t.Footnotes.Add("a. Test of equal group means.");
        t.Footnotes.Add("b. Based on noncentral F-distribution.");
    }

    // ---- Pearson correlation ------------------------------------------------------------------

    internal static double PearsonPower(double r0, double r1, int n, double alpha, bool twoSided, bool adjustBias)
    {
        double bias = adjustBias ? r1 / (2.0 * (n - 1)) - r0 / (2.0 * (n - 1)) : 0;
        double z = (M.Atanh(r1) - M.Atanh(r0) + bias) * M.Sqrt(n - 3);
        if (twoSided)
        {
            double c = Normal.InvCDF(0, 1, 1 - alpha / 2);
            return Normal.CDF(0, 1, z - c) + Normal.CDF(0, 1, -z - c);
        }
        return Normal.CDF(0, 1, M.Abs(z) - Normal.InvCDF(0, 1, 1 - alpha));
    }

    private static void PearsonOneSample(Session s, Command c, OutputProcedure p)
    {
        var pr = new Params(c, "POWER PEARSON ONESAMPLE");
        double r0 = pr.One("NULL", 0), r1 = pr.One("ALTERNATIVE", double.NaN);
        if (double.IsNaN(r1) || M.Abs(r1) >= 1 || M.Abs(r0) >= 1) throw new SyntaxException("POWER PEARSON ONESAMPLE: ALTERNATIVE (and NULL) must be between -1 and 1.");
        bool adjust = AdvancedRegression.ValueOf(c.Sub("PARAMETERS")!.Tokens, "ADJUST_BIAS").Any(t => t.Is("TRUE"));
        var (targets, solveN) = pr.Targets("N");
        double Power(int n) => PearsonPower(r0, r1, n, pr.Alpha, pr.TwoSided, adjust);
        var t = Table(p, solveN, ["N"], ["Null", "Alternative", "Sig."]);
        foreach (double v in targets)
        {
            int n = solveN ? SolveSize(Power, v, 4) : (int)v;
            if (n < 4) throw new SyntaxException("POWER PEARSON ONESAMPLE: N must be at least 4.");
            var cells = new List<Cell> { Cell.Count(n), Cell.Num(Power(n), 3) };
            if (solveN) cells.Add(Cell.Num(v, 3));
            cells.AddRange([Cell.Num(r0, 3), Cell.Num(r1, 3), Cell.Num(pr.Alpha, 3)]);
            t.AddRow("Pearson Correlation(a)", cells.ToArray());
        }
        Notes(t, pr, adjust ? "Fisher z-transformation and normal approximation with bias adjustment" : "Fisher z-transformation and normal approximation");
    }
}
