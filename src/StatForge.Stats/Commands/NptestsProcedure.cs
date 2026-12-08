using System.Globalization;
using MathNet.Numerics.Distributions;
using StatForge.Core.Data;
using StatForge.Core.Output;
using StatForge.Stats.Math;
using StatForge.Stats.Syntax;
using static StatForge.Stats.Commands.ProcUtil;
using M = System.Math;

namespace StatForge.Stats.Commands;

/// <summary>
/// NPTESTS: one-sample, independent-samples and related-samples nonparametric tests, reported as a Hypothesis Test Summary
/// (null hypothesis, test, significance, decision) with a table of test statistics. Significance values are asymptotic,
/// except the binomial, sign and McNemar tests on small samples, which are exact.
/// </summary>
public static class NptestsProcedure
{
    private const string Proc = "NPTESTS";

    public static void RegisterAll() => Session.Register("NPTESTS", "Nonparametric Tests", Run);

    /// <summary>One test's result: statistic, degrees of freedom (NaN if none), standardized statistic (NaN if none) and significance.</summary>
    public sealed record TestResult(double Statistic, double Df, double Z, double Sig, bool Exact = false);

    // ================================================================ statistics

    /// <summary>Average ranks (1-based) and the tie correction term Σ(t³ − t).</summary>
    public static (double[] Ranks, double TieSum) Rank(IReadOnlyList<double> x)
    {
        int n = x.Count;
        var idx = Enumerable.Range(0, n).OrderBy(i => x[i]).ToArray();
        var r = new double[n];
        double ties = 0;
        for (int i = 0; i < n;)
        {
            int j = i;
            while (j + 1 < n && x[idx[j + 1]] == x[idx[i]]) j++;
            double avg = (i + j) / 2.0 + 1;
            for (int k = i; k <= j; k++) r[idx[k]] = avg;
            double t = j - i + 1;
            ties += t * t * t - t;
            i = j + 1;
        }
        return (r, ties);
    }

    private static double TwoSided(double z) => 2 * (1 - Normal.CDF(0, 1, M.Abs(z)));

    /// <summary>Exact two-sided binomial significance: twice the smaller tail, at most 1.</summary>
    private static double BinomTwoSided(int k, int n, double p)
    {
        double lower = Binomial.CDF(p, n, k), upper = 1 - Binomial.CDF(p, n, k - 1);
        return M.Min(1, 2 * M.Min(lower, upper));
    }

    public static TestResult MannWhitney(double[] a, double[] b)
    {
        var all = a.Concat(b).ToArray();
        var (r, ties) = Rank(all);
        double n1 = a.Length, n2 = b.Length, n = n1 + n2;
        double r1 = r.Take(a.Length).Sum(), u = r1 - n1 * (n1 + 1) / 2;
        double var = n1 * n2 / 12 * (n + 1 - ties / (n * (n - 1)));
        double z = (u - n1 * n2 / 2) / M.Sqrt(var);
        return new TestResult(u, double.NaN, z, TwoSided(z));
    }

    public static TestResult KruskalWallis(IReadOnlyList<double[]> groups)
    {
        var all = groups.SelectMany(g => g).ToArray();
        var (r, ties) = Rank(all);
        double n = all.Length, h = 0;
        int pos = 0;
        foreach (var g in groups)
        {
            double rs = 0;
            for (int i = 0; i < g.Length; i++) rs += r[pos + i];
            pos += g.Length;
            h += rs * rs / g.Length;
        }
        h = 12 / (n * (n + 1)) * h - 3 * (n + 1);
        h /= 1 - ties / (n * n * n - n);
        int df = groups.Count - 1;
        return new TestResult(h, df, double.NaN, 1 - ChiSquared.CDF(df, h));
    }

    public static TestResult MedianTest(IReadOnlyList<double[]> groups)
    {
        var all = groups.SelectMany(g => g).OrderBy(x => x).ToArray();
        int n = all.Length;
        double med = n % 2 == 1 ? all[n / 2] : (all[n / 2 - 1] + all[n / 2]) / 2;
        var above = groups.Select(g => (double)g.Count(x => x > med)).ToArray();
        var below = groups.Select(g => (double)g.Count(x => x <= med)).ToArray();
        double ta = above.Sum(), tb = below.Sum(), chi = 0;
        bool yates = groups.Count == 2;
        for (int i = 0; i < groups.Count; i++)
            foreach (var (o, tot) in new[] { (above[i], ta), (below[i], tb) })
            {
                double e = tot * groups[i].Length / n;
                if (e <= 0) continue;
                double d = M.Abs(o - e) - (yates ? 0.5 : 0);
                chi += M.Max(0, d) * M.Max(0, d) / e;
            }
        int df = groups.Count - 1;
        return new TestResult(chi, df, double.NaN, 1 - ChiSquared.CDF(df, chi));
    }

    /// <summary>Two-sample Kolmogorov-Smirnov: D and the asymptotic Kolmogorov significance of Z = D·√(n1n2/(n1+n2)).</summary>
    public static TestResult KolmogorovTwo(double[] a, double[] b)
    {
        var xs = a.Concat(b).Distinct().OrderBy(x => x).ToArray();
        double d = 0;
        foreach (var x in xs) d = M.Max(d, M.Abs(a.Count(v => v <= x) / (double)a.Length - b.Count(v => v <= x) / (double)b.Length));
        double z = d * M.Sqrt(a.Length * (double)b.Length / (a.Length + b.Length));
        return new TestResult(d, double.NaN, z, KolmogorovQ(z));
    }

    internal static double KolmogorovQ(double z)
    {
        if (z < 0.27) return 1;
        double s = 0;
        for (int k = 1; k <= 100; k++) s += (k % 2 == 1 ? 1 : -1) * M.Exp(-2 * k * k * z * z);
        return M.Max(0, M.Min(1, 2 * s));
    }

    /// <summary>Jonckheere-Terpstra J (groups in the given order) with the tie-corrected variance (Hollander &amp; Wolfe).</summary>
    public static TestResult Jonckheere(IReadOnlyList<double[]> groups)
    {
        double j = 0;
        for (int a = 0; a < groups.Count; a++)
            for (int b = a + 1; b < groups.Count; b++)
                foreach (var x in groups[a])
                    foreach (var y in groups[b])
                        j += x < y ? 1 : x == y ? 0.5 : 0;
        var all = groups.SelectMany(g => g).ToArray();
        double n = all.Length;
        var ns = groups.Select(g => (double)g.Length).ToArray();
        var ts = all.GroupBy(x => x).Select(g => (double)g.Count()).ToArray();
        double mean = (n * n - ns.Sum(v => v * v)) / 4;
        double var = (n * (n - 1) * (2 * n + 5) - ns.Sum(v => v * (v - 1) * (2 * v + 5)) - ts.Sum(t => t * (t - 1) * (2 * t + 5))) / 72
            + ns.Sum(v => v * (v - 1) * (v - 2)) * ts.Sum(t => t * (t - 1) * (t - 2)) / (36 * n * (n - 1) * (n - 2))
            + ns.Sum(v => v * (v - 1)) * ts.Sum(t => t * (t - 1)) / (8 * n * (n - 1));
        double z = (j - mean) / M.Sqrt(var);
        return new TestResult(j, double.NaN, z, TwoSided(z));
    }

    /// <summary>Wilcoxon signed-rank test of the differences (zeros dropped), normal approximation with tie correction.</summary>
    public static TestResult SignedRank(IEnumerable<double> diffs)
    {
        var d = diffs.Where(x => x != 0).ToArray();
        int n = d.Length;
        if (n == 0) return new TestResult(0, double.NaN, double.NaN, double.NaN);
        var (r, ties) = Rank(d.Select(M.Abs).ToArray());
        double wplus = d.Select((x, i) => x > 0 ? r[i] : 0).Sum();
        double var = n * (n + 1.0) * (2 * n + 1) / 24 - ties / 48;
        double z = (wplus - n * (n + 1.0) / 4) / M.Sqrt(var);
        return new TestResult(wplus, double.NaN, z, TwoSided(z));
    }

    public static TestResult Sign(IEnumerable<double> diffs)
    {
        var d = diffs.Where(x => x != 0).ToArray();
        int pos = d.Count(x => x > 0), n = d.Length;
        if (n == 0) return new TestResult(0, double.NaN, double.NaN, double.NaN);
        if (n <= 25) return new TestResult(pos, double.NaN, double.NaN, BinomTwoSided(pos, n, 0.5), Exact: true);
        double z = (M.Max(pos, n - pos) - 0.5 - n / 2.0) / (0.5 * M.Sqrt(n));
        return new TestResult(pos, double.NaN, z, TwoSided(z));
    }

    /// <summary>McNemar test from the discordant counts: exact binomial below 25, otherwise chi-square with continuity correction.</summary>
    public static TestResult McNemar(int b, int c)
    {
        int n = b + c;
        if (n == 0) return new TestResult(0, double.NaN, double.NaN, 1, Exact: true);
        if (n < 25) return new TestResult(b, double.NaN, double.NaN, BinomTwoSided(b, n, 0.5), Exact: true);
        double chi = (M.Abs(b - c) - 1.0) * (M.Abs(b - c) - 1.0) / n;
        return new TestResult(chi, 1, double.NaN, 1 - ChiSquared.CDF(1, chi));
    }

    /// <summary>Friedman chi-square on a cases × variables matrix (ranks within cases, tie-corrected).</summary>
    public static TestResult Friedman(double[][] rows)
    {
        int n = rows.Length, k = rows[0].Length;
        var rs = new double[k];
        double ties = 0;
        foreach (var row in rows)
        {
            var (r, t) = Rank(row);
            for (int j = 0; j < k; j++) rs[j] += r[j];
            ties += t;
        }
        double chi = (12.0 / (n * k * (k + 1)) * rs.Sum(x => x * x) - 3.0 * n * (k + 1)) / (1 - ties / (n * k * (k * k - 1.0)));
        return new TestResult(chi, k - 1, double.NaN, 1 - ChiSquared.CDF(k - 1, chi));
    }

    public static TestResult Cochran(bool[][] rows)
    {
        int k = rows[0].Length;
        var colSums = Enumerable.Range(0, k).Select(j => (double)rows.Count(r => r[j])).ToArray();
        var rowSums = rows.Select(r => (double)r.Count(x => x)).ToArray();
        double total = rowSums.Sum();
        double den = k * total - rowSums.Sum(x => x * x);
        double q = den == 0 ? 0 : (k - 1) * (k * colSums.Sum(x => x * x) - total * total) / den;
        return new TestResult(q, k - 1, double.NaN, den == 0 ? 1 : 1 - ChiSquared.CDF(k - 1, q));
    }

    public static TestResult Runs(double[] x, double cut)
    {
        var signs = x.Select(v => v >= cut).ToArray();
        int n = signs.Length, n1 = signs.Count(b => !b), n2 = n - n1;
        int runs = n == 0 ? 0 : 1 + Enumerable.Range(1, n - 1).Count(i => signs[i] != signs[i - 1]);
        if (n1 == 0 || n2 == 0) return new TestResult(runs, double.NaN, double.NaN, 1);
        double e = 2.0 * n1 * n2 / n + 1, v = 2.0 * n1 * n2 * (2.0 * n1 * n2 - n) / ((double)n * n * (n - 1));
        double diff = runs - e;
        if (n < 50) diff = M.Sign(diff) * M.Max(0, M.Abs(diff) - 0.5);
        double z = diff / M.Sqrt(v);
        return new TestResult(runs, double.NaN, z, TwoSided(z));
    }

    // ================================================================ syntax

    /// <summary>Splits "TEST(a b) GROUP(g) MANN_WHITNEY KRUSKAL_WALLIS(COMPARE=PAIRWISE)" into keyword → argument tokens.</summary>
    private static List<(string Key, List<Token> Args)> Parts(List<Token> toks)
    {
        var list = new List<(string, List<Token>)>();
        for (int i = 0; i < toks.Count; i++)
        {
            if (toks[i].Kind != TokenKind.Identifier) throw new SyntaxException($"{Proc}: unexpected \"{toks[i].Text}\".");
            string key = toks[i].Text.ToUpperInvariant();
            var args = new List<Token>();
            if (i + 1 < toks.Count && toks[i + 1].IsPunct("("))
            {
                int depth = 0, j = i + 1;
                for (; j < toks.Count; j++)
                {
                    if (toks[j].IsPunct("(")) { if (depth++ > 0) args.Add(toks[j]); continue; }
                    if (toks[j].IsPunct(")")) { if (--depth == 0) break; args.Add(toks[j]); continue; }
                    args.Add(toks[j]);
                }
                i = j;
            }
            list.Add((key, args));
        }
        return list;
    }

    private static double? Opt(List<Token> args, string key)
    {
        int i = args.FindIndex(t => t.Is(key));
        if (i < 0) return null;
        int j = i + 1;
        if (j < args.Count && args[j].IsPunct("=")) j++;
        return j < args.Count && args[j].Kind == TokenKind.Number ? args[j].Number : null;
    }

    private sealed record Row(string Hypothesis, string Test, TestResult R, string? Note = null);

    private static void Run(Session s, Command c, OutputProcedure p)
    {
        var ds = s.Dataset;
        var crit = c.Sub("CRITERIA");
        double alpha = crit != null && Opt(crit.Tokens, "ALPHA") is { } al ? al : 0.05;
        var miss = c.Sub("MISSING");
        bool listwise = miss?.Has("LISTWISE") == true, include = miss?.Has("INCLUDE") == true;
        if (s.WeightVariable != null) p.Warn($"{Proc}: case weights are ignored.");

        var specs = new List<(string Kind, List<(string Key, List<Token> Args)> Parts)>();
        foreach (var sub in c.Subcommands)
        {
            string name = sub.Name.ToUpperInvariant();
            if (name is "ONESAMPLE" or "INDEPENDENT" or "RELATED") specs.Add((name, Parts(sub.Tokens)));
            else if (name is not ("MISSING" or "CRITERIA")) throw new SyntaxException($"{Proc}: unknown subcommand /{sub.Name}.");
        }
        if (specs.Count == 0) throw new SyntaxException($"{Proc}: specify /ONESAMPLE, /INDEPENDENT or /RELATED.");
        List<Variable> VarsOf(List<(string Key, List<Token> Args)> parts, string key)
        {
            var a = parts.FirstOrDefault(x => x.Key == key).Args;
            return a == null ? [] : VarList.Resolve(ds, a);
        }
        var allVars = specs.SelectMany(sp => VarsOf(sp.Parts, "TEST").Concat(VarsOf(sp.Parts, "GROUP"))).Distinct().ToList();

        ForEachGroup(s, p, g =>
        {
            bool Miss(Variable v, int r) => include ? (!v.IsString && double.IsNaN(Num(s, v, r))) : s.IsMissing(v, r);
            var baseRows = listwise ? g.Rows.Where(r => allVars.All(v => !Miss(v, r))).ToList() : g.Rows.ToList();
            var results = new List<Row>();
            foreach (var (kind, parts) in specs)
            {
                var tests = VarsOf(parts, "TEST");
                if (tests.Count == 0) throw new SyntaxException($"{Proc}: /{kind} needs TEST(variables).");
                var keys = parts.Select(x => x.Key).Where(k => k is not ("TEST" or "GROUP")).ToList();
                switch (kind)
                {
                    case "ONESAMPLE": OneSample(s, parts, tests, keys, baseRows, Miss, results, p); break;
                    case "INDEPENDENT":
                    {
                        var grp = VarsOf(parts, "GROUP");
                        if (grp.Count != 1) throw new SyntaxException($"{Proc}: /INDEPENDENT needs GROUP(variable).");
                        Independent(s, parts, tests, grp[0], keys, baseRows, Miss, results, p);
                        break;
                    }
                    case "RELATED": Related(s, parts, tests, keys, baseRows, Miss, results, p); break;
                }
            }
            if (results.Count == 0) return;

            var t = p.Add(new PivotTable("Hypothesis Test Summary") { RowLabelLevels = 1 });
            t.Headers("Null Hypothesis", "Test", "Sig.", "Decision");
            int k = 0;
            foreach (var r in results)
                t.AddRow((++k).ToString(), Cell.Of(r.Hypothesis), Cell.Of(r.Test), double.IsNaN(r.R.Sig) ? Cell.Of(".") : Cell.Sig(r.R.Sig).WithMarker(r.R.Exact ? "b" : ""),
                    Cell.Of(double.IsNaN(r.R.Sig) ? "Unable to compute." : r.R.Sig <= alpha ? "Reject the null hypothesis." : "Retain the null hypothesis."));
            t.Footnotes.Add($"Asymptotic significances are displayed. The significance level is {alpha.ToString("0.###", CultureInfo.InvariantCulture)}.");
            if (results.Any(r => r.R.Exact)) t.Footnotes.Add("b. Exact significance is displayed for this test.");

            var st = p.Add(new PivotTable("Test Statistics") { RowLabelLevels = 1 });
            st.Headers("Test", "Test Statistic", "df", "Standardized Test Statistic", "Sig.");
            k = 0;
            foreach (var r in results)
                st.AddRow((++k).ToString(), Cell.Of(r.Test + (r.Note == null ? "" : $" ({r.Note})")), Cell.Num(r.R.Statistic, 3),
                    double.IsNaN(r.R.Df) ? Cell.Empty : Cell.Count(r.R.Df), double.IsNaN(r.R.Z) ? Cell.Empty : Cell.Num(r.R.Z, 3),
                    double.IsNaN(r.R.Sig) ? Cell.Of(".") : Cell.Sig(r.R.Sig));
        });
    }

    private static readonly string[] Unsupported = ["WALD_WOLFOWITZ", "MOSES", "HODGES_LEHMAN", "MARGINAL_HOMOGENEITY", "POISSON"];

    private static void OneSample(Session s, List<(string Key, List<Token> Args)> parts, List<Variable> tests, List<string> keys, List<int> baseRows,
        Func<Variable, int, bool> miss, List<Row> results, OutputProcedure p)
    {
        foreach (var k in keys.Where(Unsupported.Contains)) p.Warn($"{Proc}: {k} is not supported yet and was skipped.");
        foreach (var v in tests)
        {
            var rows = baseRows.Where(r => !miss(v, r)).ToList();
            if (rows.Count == 0) { p.Warn($"{Proc}: {v.Name} has no valid cases."); continue; }
            var cats = Categories(s, v, rows);
            bool scale = !v.IsString && (v.Measure == MeasureLevel.Scale || v.Measure == MeasureLevel.Unknown && cats.Count > 10);
            var chosen = keys.Where(k => !Unsupported.Contains(k)).ToList();
            if (chosen.Count == 0) chosen = [scale ? "KOLMOGOROV_SMIRNOV" : cats.Count == 2 ? "BINOMIAL" : "CHISQUARE"];
            string vn = v.DisplayName;
            foreach (var key in chosen)
            {
                var args = parts.FirstOrDefault(x => x.Key == key).Args ?? [];
                switch (key)
                {
                    case "BINOMIAL":
                    {
                        double p0 = Opt(args, "TESTVALUE") ?? 0.5;
                        Func<int, bool> success;
                        string what;
                        if (cats.Count == 2 || v.IsString)
                        {
                            var first = KeyOf(cats[0]);
                            success = r => Key(s, v, r).Equals(first);
                            what = $"{vn} = {cats[0].Label}";
                        }
                        else
                        {
                            var xs = rows.Select(r => Num(s, v, r)).ToList();
                            double cut = Opt(args, "CUTPOINT") ?? (xs.Min() + xs.Max()) / 2;
                            success = r => Num(s, v, r) <= cut;
                            what = $"{vn} <= {cut.ToString("0.###", CultureInfo.InvariantCulture)}";
                        }
                        int x = rows.Count(success), n = rows.Count;
                        results.Add(new Row($"The categories defined by {what} and otherwise occur with probabilities {p0.ToString("0.###", CultureInfo.InvariantCulture)} and {(1 - p0).ToString("0.###", CultureInfo.InvariantCulture)}.",
                            "One-Sample Binomial Test", new TestResult(x, double.NaN, double.NaN, BinomTwoSided(x, n, p0), Exact: true)));
                        break;
                    }
                    case "CHISQUARE":
                    {
                        var counts = cats.Select(cat => (double)rows.Count(r => Key(s, v, r).Equals(KeyOf(cat)))).ToArray();
                        double e = counts.Sum() / counts.Length, chi = counts.Sum(o => (o - e) * (o - e) / e);
                        int df = counts.Length - 1;
                        results.Add(new Row($"The categories of {vn} occur with equal probabilities.", "One-Sample Chi-Square Test",
                            new TestResult(chi, df, double.NaN, df > 0 ? 1 - ChiSquared.CDF(df, chi) : double.NaN)));
                        break;
                    }
                    case "KOLMOGOROV_SMIRNOV":
                    {
                        RequireNumeric([v], Proc);
                        var xs = rows.Select(r => Num(s, v, r)).OrderBy(z => z).ToArray();
                        var m = new Moments(xs);
                        var (d, pl) = NormalityTests.Lilliefors(xs);
                        results.Add(new Row($"The distribution of {vn} is normal with mean {m.Mean.ToString("0.000", CultureInfo.InvariantCulture)} and standard deviation {m.StdDev.ToString("0.000", CultureInfo.InvariantCulture)}.",
                            "One-Sample Kolmogorov-Smirnov Test", new TestResult(d, double.NaN, double.NaN, pl), "Lilliefors corrected"));
                        break;
                    }
                    case "WILCOXON":
                    {
                        RequireNumeric([v], Proc);
                        double m0 = Opt(args, "TESTVALUE") ?? 0;
                        results.Add(new Row($"The median of {vn} equals {m0.ToString("0.###", CultureInfo.InvariantCulture)}.", "One-Sample Wilcoxon Signed Rank Test",
                            SignedRank(rows.Select(r => Num(s, v, r) - m0))));
                        break;
                    }
                    case "RUNS":
                    {
                        RequireNumeric([v], Proc);
                        var xs = rows.Select(r => Num(s, v, r)).ToArray();
                        var sorted = xs.OrderBy(z => z).ToArray();
                        double cut = Opt(args, "CUTPOINT") ?? (args.Any(t => t.Is("SAMPLEMEAN")) ? xs.Average()
                            : sorted.Length % 2 == 1 ? sorted[sorted.Length / 2] : (sorted[sorted.Length / 2 - 1] + sorted[sorted.Length / 2]) / 2);
                        results.Add(new Row($"The sequence of values defined by {vn} <= {cut.ToString("0.###", CultureInfo.InvariantCulture)} and > {cut.ToString("0.###", CultureInfo.InvariantCulture)} is random.",
                            "One-Sample Runs Test", Runs(xs, cut)));
                        break;
                    }
                    default: throw new SyntaxException($"{Proc}: {key} is not a one-sample test.");
                }
            }
        }
    }

    private static void Independent(Session s, List<(string Key, List<Token> Args)> parts, List<Variable> tests, Variable grp, List<string> keys, List<int> baseRows,
        Func<Variable, int, bool> miss, List<Row> results, OutputProcedure p)
    {
        foreach (var k in keys.Where(Unsupported.Contains)) p.Warn($"{Proc}: {k} is not supported yet and was skipped.");
        RequireNumeric(tests, Proc);
        foreach (var v in tests)
        {
            var rows = baseRows.Where(r => !miss(v, r) && !miss(grp, r)).ToList();
            var cats = Categories(s, grp, rows);
            if (cats.Count < 2) { p.Warn($"{Proc}: {grp.Name} has fewer than two groups for {v.Name}."); continue; }
            var groups = cats.Select(cat => rows.Where(r => Key(s, grp, r).Equals(KeyOf(cat))).Select(r => Num(s, v, r)).ToArray()).ToList();
            var chosen = keys.Where(k => !Unsupported.Contains(k)).ToList();
            if (chosen.Count == 0) chosen = [cats.Count == 2 ? "MANN_WHITNEY" : "KRUSKAL_WALLIS"];
            string vn = v.DisplayName, gn = grp.DisplayName;
            foreach (var key in chosen)
            {
                var args = parts.FirstOrDefault(x => x.Key == key).Args ?? [];
                bool two = cats.Count == 2;
                switch (key)
                {
                    case "MANN_WHITNEY" when two:
                        results.Add(new Row($"The distribution of {vn} is the same across categories of {gn}.", "Independent-Samples Mann-Whitney U Test", MannWhitney(groups[0], groups[1])));
                        break;
                    case "KOLMOGOROV_SMIRNOV" when two:
                        results.Add(new Row($"The distribution of {vn} is the same across categories of {gn}.", "Independent-Samples Kolmogorov-Smirnov Test", KolmogorovTwo(groups[0], groups[1])));
                        break;
                    case "MANN_WHITNEY" or "KOLMOGOROV_SMIRNOV":
                        p.Warn($"{Proc}: {key} needs exactly two groups; {gn} has {cats.Count}.");
                        break;
                    case "KRUSKAL_WALLIS":
                        if (args.Any(t => t.Is("PAIRWISE") || t.Is("STEPWISE"))) p.Warn($"{Proc}: multiple comparisons for KRUSKAL_WALLIS are not supported yet.");
                        results.Add(new Row($"The distribution of {vn} is the same across categories of {gn}.", "Independent-Samples Kruskal-Wallis Test", KruskalWallis(groups)));
                        break;
                    case "MEDIAN":
                        results.Add(new Row($"The medians of {vn} are the same across categories of {gn}.", "Independent-Samples Median Test", MedianTest(groups)));
                        break;
                    case "JONCKHEERE_TERPSTRA":
                    {
                        var ordered = args.Any(t => t.Is("DESCENDING")) ? Enumerable.Reverse(groups).ToList() : groups;
                        results.Add(new Row($"The distribution of {vn} is the same across categories of {gn}.", "Independent-Samples Jonckheere-Terpstra Test for Ordered Alternatives", Jonckheere(ordered)));
                        break;
                    }
                    default: throw new SyntaxException($"{Proc}: {key} is not an independent-samples test.");
                }
            }
        }
    }

    private static void Related(Session s, List<(string Key, List<Token> Args)> parts, List<Variable> tests, List<string> keys, List<int> baseRows,
        Func<Variable, int, bool> miss, List<Row> results, OutputProcedure p)
    {
        foreach (var k in keys.Where(Unsupported.Contains)) p.Warn($"{Proc}: {k} is not supported yet and was skipped.");
        if (tests.Count < 2) throw new SyntaxException($"{Proc}: /RELATED needs at least two test variables.");
        var rows = baseRows.Where(r => tests.All(v => !miss(v, r))).ToList();
        if (rows.Count == 0) { p.Warn($"{Proc}: there are no complete cases for the related-samples tests."); return; }
        var chosen = keys.Where(k => !Unsupported.Contains(k)).ToList();
        if (chosen.Count == 0) chosen = [tests.Count == 2 ? "WILCOXON" : "FRIEDMAN"];
        string names = string.Join(", ", tests.Select(v => v.DisplayName));
        foreach (var key in chosen)
        {
            var args = parts.FirstOrDefault(x => x.Key == key).Args ?? [];
            bool two = tests.Count == 2;
            switch (key)
            {
                case "WILCOXON" or "SIGN" when two:
                {
                    RequireNumeric(tests, Proc);
                    var diffs = rows.Select(r => Num(s, tests[1], r) - Num(s, tests[0], r));
                    results.Add(key == "WILCOXON"
                        ? new Row($"The median of differences between {tests[0].DisplayName} and {tests[1].DisplayName} equals 0.", "Related-Samples Wilcoxon Signed Rank Test", SignedRank(diffs))
                        : new Row($"The median of differences between {tests[0].DisplayName} and {tests[1].DisplayName} equals 0.", "Related-Samples Sign Test", Sign(diffs)));
                    break;
                }
                case "MCNEMAR" when two:
                {
                    var first = Categories(s, tests[0], rows).FirstOrDefault();
                    if (first == null) break;
                    var key0 = KeyOf(first);
                    var key1 = Categories(s, tests[1], rows).Select(KeyOf).FirstOrDefault();
                    int b = rows.Count(r => Key(s, tests[0], r).Equals(key0) && !Key(s, tests[1], r).Equals(key1));
                    int cc = rows.Count(r => !Key(s, tests[0], r).Equals(key0) && Key(s, tests[1], r).Equals(key1));
                    results.Add(new Row($"The distributions of different values across {tests[0].DisplayName} and {tests[1].DisplayName} are equally likely.", "Related-Samples McNemar Test", McNemar(b, cc)));
                    break;
                }
                case "WILCOXON" or "SIGN" or "MCNEMAR":
                    p.Warn($"{Proc}: {key} needs exactly two test variables.");
                    break;
                case "FRIEDMAN":
                case "KENDALL":
                {
                    RequireNumeric(tests, Proc);
                    if (args.Any(t => t.Is("PAIRWISE") || t.Is("STEPWISE"))) p.Warn($"{Proc}: multiple comparisons for {key} are not supported yet.");
                    var fr = Friedman(rows.Select(r => tests.Select(v => Num(s, v, r)).ToArray()).ToArray());
                    if (key == "FRIEDMAN")
                        results.Add(new Row($"The distributions of {names} are the same.", "Related-Samples Friedman's Two-Way Analysis of Variance by Ranks", fr));
                    else
                        results.Add(new Row($"The distributions of {names} are the same.", "Related-Samples Kendall's Coefficient of Concordance",
                            fr with { Statistic = fr.Statistic / (rows.Count * (tests.Count - 1.0)) }, "Kendall's W"));
                    break;
                }
                case "COCHRAN":
                {
                    if (args.Any(t => t.Is("PAIRWISE") || t.Is("STEPWISE"))) p.Warn($"{Proc}: multiple comparisons for COCHRAN are not supported yet.");
                    var firstKeys = tests.Select(v => KeyOf(Categories(s, v, rows)[0])).ToList();
                    var m = rows.Select(r => tests.Select((v, j) => Key(s, v, r).Equals(firstKeys[j])).ToArray()).ToArray();
                    results.Add(new Row($"The distributions of {names} are the same.", "Related-Samples Cochran's Q Test", Cochran(m)));
                    break;
                }
                default: throw new SyntaxException($"{Proc}: {key} is not a related-samples test.");
            }
        }
    }
}
