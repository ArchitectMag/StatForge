using System.Text;
using MathNet.Numerics.Distributions;
using StatForge.Core.Data;
using StatForge.Core.Output;
using StatForge.Stats.Syntax;
using static StatForge.Stats.Commands.ProcUtil;
using M = System.Math;

namespace StatForge.Stats.Commands;

/// <summary>
/// TREE: classification and regression trees grown by CHAID, exhaustive CHAID (chi-square or F tests with merged predictor
/// categories and Bonferroni adjustment) or CRT (binary splits by Gini, twoing or least squares). Cases with a missing value
/// in the dependent variable or a predictor are excluded.
/// </summary>
public static class TreeProcedure
{
    public static void RegisterAll() => Session.Register("TREE", "Tree", Run);

    public enum Level { Nominal, Ordinal, Scale }

    /// <summary>A predictor: its level, the category index (CHAID bins for scale predictors) and the raw value of each case.</summary>
    public sealed class Predictor
    {
        public required string Name { get; init; }
        public required Level Level { get; init; }
        public required double[] Values { get; init; }
        public required int[] Codes { get; init; }
        public required string[] CodeLabels { get; init; }
    }

    public sealed class Node
    {
        public int Id;
        public int Parent = -1;
        public int Depth;
        public required int[] Rows;
        public List<Node> Children = [];
        public string SplitText = "";
        public int Var = -1;
        public double Stat = double.NaN, Df = double.NaN, Sig = double.NaN, Improvement = double.NaN;
        public double[] Counts = [];
        public double Mean, Sd;
        public int Predicted;
        // For classifying: the child index of each code (CHAID / nominal CRT) or the threshold (ordered CRT).
        public int[]? ChildOfCode;
        public double Threshold = double.NaN;
        public bool IsTerminal => Children.Count == 0;
    }

    public sealed record Options(string Method, int MaxDepth, int MinParent, int MinChild, double AlphaSplit, double AlphaMerge, bool LikelihoodRatio, double MinImprovement, string Impurity);

    // ---- Growing ----------------------------------------------------------------------------------------

    /// <summary>Grows the tree breadth first, so nodes are numbered level by level as in SPSS.</summary>
    public static List<Node> Grow(List<Predictor> preds, int[] yClass, double[] yScale, int classes, bool scaleTarget, Options o)
    {
        int n = scaleTarget ? yScale.Length : yClass.Length;
        var nodes = new List<Node>();
        var root = new Node { Rows = Enumerable.Range(0, n).ToArray(), Id = 0 };
        Describe(root, yClass, yScale, classes, scaleTarget);
        nodes.Add(root);
        var queue = new Queue<Node>();
        queue.Enqueue(root);
        while (queue.Count > 0)
        {
            var node = queue.Dequeue();
            if (node.Depth >= o.MaxDepth || node.Rows.Length < o.MinParent) continue;
            if (!scaleTarget && node.Counts.Count(c => c > 0) <= 1) continue;
            if (scaleTarget && node.Sd == 0) continue;
            var split = o.Method == "CRT"
                ? BestCrtSplit(node, preds, yClass, yScale, classes, scaleTarget, o, n)
                : BestChaidSplit(node, preds, yClass, yScale, classes, scaleTarget, o);
            if (split == null) continue;
            var (var, groups, labels, stat, df, sig, improvement, childOfCode, threshold) = split.Value;
            node.Var = var; node.Stat = stat; node.Df = df; node.Sig = sig; node.Improvement = improvement;
            node.ChildOfCode = childOfCode; node.Threshold = threshold;
            for (int g = 0; g < groups.Count; g++)
            {
                var child = new Node { Rows = groups[g], Parent = node.Id, Depth = node.Depth + 1, Id = nodes.Count, SplitText = labels[g] };
                Describe(child, yClass, yScale, classes, scaleTarget);
                node.Children.Add(child);
                nodes.Add(child);
                queue.Enqueue(child);
            }
        }
        return nodes;
    }

    private static void Describe(Node node, int[] yClass, double[] yScale, int classes, bool scaleTarget)
    {
        if (scaleTarget)
        {
            var v = node.Rows.Select(r => yScale[r]).ToArray();
            node.Mean = v.Average();
            node.Sd = v.Length > 1 ? M.Sqrt(v.Sum(a => (a - node.Mean) * (a - node.Mean)) / (v.Length - 1)) : 0;
        }
        else
        {
            node.Counts = new double[classes];
            foreach (var r in node.Rows) node.Counts[yClass[r]]++;
            node.Predicted = Array.IndexOf(node.Counts, node.Counts.Max());
        }
    }

    private static string Fmt(double v) => v.ToString("0.###", System.Globalization.CultureInfo.InvariantCulture);

    // ---- CRT ---------------------------------------------------------------------------------------------

    private static double Impurity(double[] counts, double total, string kind)
    {
        if (total <= 0) return 0;
        double s = 0;
        foreach (var c in counts) s += (c / total) * (c / total);
        return 1 - s;
    }

    private static (int, List<int[]>, List<string>, double, double, double, double, int[]?, double)? BestCrtSplit(
        Node node, List<Predictor> preds, int[] yClass, double[] yScale, int classes, bool scaleTarget, Options o, int nTotal)
    {
        double bestImp = double.NegativeInfinity;
        (int, List<int[]>, List<string>, double, double, double, double, int[]?, double)? best = null;
        int nt = node.Rows.Length;
        double pt = (double)nt / nTotal;
        double parentI = scaleTarget ? node.Rows.Select(r => yScale[r]).Var() : Impurity(node.Counts, nt, o.Impurity);

        // Improvement of a binary split given the left-node statistics.
        double Improve(double[] lc, double ln, double lsum, double lss)
        {
            double rn = nt - ln;
            if (ln < o.MinChild || rn < o.MinChild || ln == 0 || rn == 0) return double.NegativeInfinity;
            if (scaleTarget)
            {
                double tsum = node.Rows.Sum(r => yScale[r]), tss = node.Rows.Sum(r => yScale[r] * yScale[r]);
                double rsum = tsum - lsum, rss = tss - lss;
                double li = lss / ln - (lsum / ln) * (lsum / ln), ri = rss / rn - (rsum / rn) * (rsum / rn);
                return pt * parentI - (ln / nTotal) * li - (rn / nTotal) * ri;
            }
            var rc = node.Counts.Select((c, j) => c - lc[j]).ToArray();
            if (o.Impurity == "TWOING")
            {
                double d = 0;
                for (int j = 0; j < classes; j++) d += M.Abs(lc[j] / ln - rc[j] / rn);
                return pt * (ln / nt) * (rn / nt) / 4 * d * d;
            }
            return pt * parentI - (ln / nTotal) * Impurity(lc, ln, o.Impurity) - (rn / nTotal) * Impurity(rc, rn, o.Impurity);
        }

        for (int v = 0; v < preds.Count; v++)
        {
            var pr = preds[v];
            if (pr.Level != Level.Nominal)
            {
                var order = node.Rows.OrderBy(r => pr.Values[r]).ToArray();
                var lc = new double[classes];
                double ln = 0, lsum = 0, lss = 0;
                for (int i = 0; i < order.Length - 1; i++)
                {
                    int r = order[i];
                    ln++;
                    if (scaleTarget) { lsum += yScale[r]; lss += yScale[r] * yScale[r]; } else lc[yClass[r]]++;
                    double a = pr.Values[r], b = pr.Values[order[i + 1]];
                    if (a == b) continue;
                    double imp = Improve(lc, ln, lsum, lss);
                    if (imp > bestImp + 1e-12)
                    {
                        bestImp = imp;
                        double thr = (a + b) / 2;
                        var left = node.Rows.Where(rr => pr.Values[rr] <= thr).ToArray();
                        var right = node.Rows.Where(rr => pr.Values[rr] > thr).ToArray();
                        best = (v, [left, right], [$"<= {Fmt(thr)}", $"> {Fmt(thr)}"], double.NaN, double.NaN, double.NaN, imp, null, thr);
                    }
                }
            }
            else
            {
                var codes = node.Rows.Select(r => pr.Codes[r]).Distinct().OrderBy(c => c).ToList();
                if (codes.Count < 2) continue;
                IEnumerable<HashSet<int>> subsets;
                if (codes.Count <= 12)
                    subsets = Enumerable.Range(1, (1 << (codes.Count - 1)) - 1).Select(mask => codes.Where((_, i) => (mask >> i & 1) == 1).ToHashSet());
                else
                {
                    // Order categories by the mean of the target (or the proportion of the first class) and split that order.
                    var key = codes.ToDictionary(c => c, c =>
                    {
                        var rr = node.Rows.Where(r => pr.Codes[r] == c).ToArray();
                        return scaleTarget ? rr.Average(r => yScale[r]) : rr.Count(r => yClass[r] == 0) / (double)rr.Length;
                    });
                    var sorted = codes.OrderBy(c => key[c]).ToList();
                    subsets = Enumerable.Range(1, sorted.Count - 1).Select(k => sorted.Take(k).ToHashSet());
                }
                foreach (var set in subsets)
                {
                    var lc = new double[classes];
                    double ln = 0, lsum = 0, lss = 0;
                    foreach (var r in node.Rows)
                    {
                        if (!set.Contains(pr.Codes[r])) continue;
                        ln++;
                        if (scaleTarget) { lsum += yScale[r]; lss += yScale[r] * yScale[r]; } else lc[yClass[r]]++;
                    }
                    double imp = Improve(lc, ln, lsum, lss);
                    if (imp > bestImp + 1e-12)
                    {
                        bestImp = imp;
                        var map = Enumerable.Repeat(1, pr.CodeLabels.Length).ToArray();
                        foreach (var c in set) map[c] = 0;
                        var left = node.Rows.Where(r => set.Contains(pr.Codes[r])).ToArray();
                        var right = node.Rows.Where(r => !set.Contains(pr.Codes[r])).ToArray();
                        string L(IEnumerable<int> cs) => string.Join("; ", cs.Select(c => pr.CodeLabels[c]));
                        best = (v, [left, right], [L(codes.Where(set.Contains)), L(codes.Where(c => !set.Contains(c)))], double.NaN, double.NaN, double.NaN, imp, map, double.NaN);
                    }
                }
            }
        }
        if (best == null || bestImp < o.MinImprovement) return null;
        return best;
    }

    private static double Var(this IEnumerable<double> v)
    {
        var a = v.ToArray();
        double m = a.Average();
        return a.Average(x => (x - m) * (x - m));
    }

    // ---- CHAID -------------------------------------------------------------------------------------------

    /// <summary>The test statistic, df and p-value of the groups (lists of codes) against the target within the node.</summary>
    private static (double Stat, double Df, double P) Test(List<List<int>> groups, Dictionary<int, int[]> rowsByCode, int[] yClass, double[] yScale, int classes, bool scaleTarget, bool lr)
    {
        if (scaleTarget)
        {
            var vals = groups.Select(g => g.SelectMany(c => rowsByCode[c]).Select(r => yScale[r]).ToArray()).Where(a => a.Length > 0).ToList();
            int k = vals.Count, n = vals.Sum(a => a.Length);
            if (k < 2 || n <= k) return (0, 0, 1);
            double grand = vals.SelectMany(a => a).Average();
            double ssb = vals.Sum(a => a.Length * (a.Average() - grand) * (a.Average() - grand));
            double ssw = vals.Sum(a => { double m = a.Average(); return a.Sum(x => (x - m) * (x - m)); });
            double df1 = k - 1, df2 = n - k;
            if (ssw <= 0) return (double.PositiveInfinity, df1, 0);
            double f = ssb / df1 / (ssw / df2);
            return (f, df1, 1 - FisherSnedecor.CDF(df1, df2, f));
        }
        var table = groups.Select(g =>
        {
            var cnt = new double[classes];
            foreach (var c in g) foreach (var r in rowsByCode[c]) cnt[yClass[r]]++;
            return cnt;
        }).Where(row => row.Sum() > 0).ToList();
        var colTot = Enumerable.Range(0, classes).Select(j => table.Sum(row => row[j])).ToArray();
        var cols = Enumerable.Range(0, classes).Where(j => colTot[j] > 0).ToList();
        if (table.Count < 2 || cols.Count < 2) return (0, 0, 1);
        double total = colTot.Sum(), stat = 0;
        foreach (var row in table)
        {
            double rt = row.Sum();
            foreach (var j in cols)
            {
                double e = rt * colTot[j] / total;
                stat += lr ? (row[j] > 0 ? 2 * row[j] * M.Log(row[j] / e) : 0) : (row[j] - e) * (row[j] - e) / e;
            }
        }
        double df = (table.Count - 1) * (cols.Count - 1);
        return (stat, df, 1 - ChiSquared.CDF(df, stat));
    }

    private static double Bonferroni(int c, int r, bool ordinal)
    {
        if (r >= c) return 1;
        if (ordinal) return SpecialBinomial(c - 1, r - 1);
        double sum = 0;
        for (int i = 0; i < r; i++)
            sum += (i % 2 == 0 ? 1 : -1) * M.Exp((c * M.Log(r - i)) - MathNet.Numerics.SpecialFunctions.FactorialLn(i) - MathNet.Numerics.SpecialFunctions.FactorialLn(r - i));
        return M.Max(1, sum);
    }

    private static double SpecialBinomial(int n, int k) => M.Round(M.Exp(MathNet.Numerics.SpecialFunctions.FactorialLn(n) - MathNet.Numerics.SpecialFunctions.FactorialLn(k) - MathNet.Numerics.SpecialFunctions.FactorialLn(n - k)));

    private static (int, List<int[]>, List<string>, double, double, double, double, int[]?, double)? BestChaidSplit(
        Node node, List<Predictor> preds, int[] yClass, double[] yScale, int classes, bool scaleTarget, Options o)
    {
        bool exhaustive = o.Method == "EXHAUSTIVECHAID";
        (int Var, List<List<int>> Groups, double Stat, double Df, double AdjP)? best = null;
        for (int v = 0; v < preds.Count; v++)
        {
            var pr = preds[v];
            var rowsByCode = node.Rows.GroupBy(r => pr.Codes[r]).ToDictionary(g => g.Key, g => g.ToArray());
            var codes = rowsByCode.Keys.OrderBy(c => c).ToList();
            int c0 = codes.Count;
            if (c0 < 2) continue;
            bool ordered = pr.Level != Level.Nominal;
            var groups = codes.Select(c => new List<int> { c }).ToList();
            var candidates = new List<(List<List<int>> G, double Stat, double Df, double AdjP)>();
            void Record()
            {
                var (st, df, pv) = Test(groups, rowsByCode, yClass, yScale, classes, scaleTarget, o.LikelihoodRatio);
                candidates.Add((groups.Select(g => g.ToList()).ToList(), st, df, M.Min(1, pv * Bonferroni(c0, groups.Count, ordered))));
            }
            if (exhaustive) Record();
            while (groups.Count > (exhaustive ? 2 : 1))
            {
                int ba = -1, bb = -1;
                double bp = -1;
                for (int a = 0; a < groups.Count; a++)
                    for (int b = a + 1; b < groups.Count; b++)
                    {
                        if (ordered && b != a + 1) continue;
                        var (_, _, pv) = Test([groups[a], groups[b]], rowsByCode, yClass, yScale, classes, scaleTarget, o.LikelihoodRatio);
                        if (pv > bp) { bp = pv; ba = a; bb = b; }
                    }
                if (ba < 0 || (!exhaustive && bp <= o.AlphaMerge)) break;
                groups[ba].AddRange(groups[bb]);
                groups[ba].Sort();
                groups.RemoveAt(bb);
                if (exhaustive) Record();
            }
            // Children smaller than the minimum size are merged with their most similar neighbour.
            while (groups.Count > 1)
            {
                int small = groups.FindIndex(g => g.Sum(c => rowsByCode[c].Length) < o.MinChild);
                if (small < 0) break;
                int partner = -1;
                double bp = -1;
                for (int b = 0; b < groups.Count; b++)
                {
                    if (b == small || (ordered && M.Abs(b - small) != 1)) continue;
                    var (_, _, pv) = Test([groups[small], groups[b]], rowsByCode, yClass, yScale, classes, scaleTarget, o.LikelihoodRatio);
                    if (pv > bp) { bp = pv; partner = b; }
                }
                int lo = M.Min(small, partner), hi = M.Max(small, partner);
                groups[lo].AddRange(groups[hi]); groups[lo].Sort(); groups.RemoveAt(hi);
            }
            if (exhaustive)
            {
                // The best grouping whose children are all large enough.
                var ok = candidates.Where(cd => cd.G.Count >= 2 && cd.G.All(g => g.Sum(c => rowsByCode[c].Length) >= o.MinChild)).OrderBy(cd => cd.AdjP).ThenByDescending(cd => cd.Stat).ToList();
                if (ok.Count > 0) groups = ok[0].G; else if (groups.Count < 2) continue;
            }
            if (groups.Count < 2) continue;
            var (stat, dfv, p) = Test(groups, rowsByCode, yClass, yScale, classes, scaleTarget, o.LikelihoodRatio);
            double adj = M.Min(1, p * Bonferroni(c0, groups.Count, ordered));
            if (best == null || adj < best.Value.AdjP || (adj == best.Value.AdjP && stat > best.Value.Stat))
                best = (v, groups, stat, dfv, adj);
        }
        if (best == null || best.Value.AdjP > o.AlphaSplit) return null;
        var (bv, bg, bs, bdf, bpv) = best.Value;
        var pred = preds[bv];
        var childOf = Enumerable.Repeat(-1, pred.CodeLabels.Length).ToArray();
        for (int g = 0; g < bg.Count; g++) foreach (var c in bg[g]) childOf[c] = g;
        var rowsG = bg.Select(g => node.Rows.Where(r => g.Contains(pred.Codes[r])).ToArray()).ToList();
        var labels = bg.Select(g => string.Join("; ", g.Select(c => pred.CodeLabels[c]))).ToList();
        if (pred.Level == Level.Scale) labels = bg.Select(g => ScaleRange(pred, g)).ToList();
        return (bv, rowsG, labels, bs, bdf, bpv, double.NaN, childOf, double.NaN);
    }

    /// <summary>Bin labels are "lo|hi" pairs; a merged run of bins becomes "&lt;= hi", "(lo, hi]" or "&gt; lo".</summary>
    private static string ScaleRange(Predictor pr, List<int> codes)
    {
        string lo = pr.CodeLabels[codes.Min()].Split('|')[0], hi = pr.CodeLabels[codes.Max()].Split('|')[1];
        if (lo == "" && hi == "") return "all values";
        if (lo == "") return $"<= {hi}";
        if (hi == "") return $"> {lo}";
        return $"({lo}, {hi}]";
    }

    // ---- Command ------------------------------------------------------------------------------------------

    private static (Variable Var, Level? Level) ReadVar(Dataset ds, List<Token> tokens, ref int i)
    {
        var v = ds.Find(tokens[i].Text) ?? throw new SyntaxException($"TREE: variable {tokens[i].Text} does not exist.");
        i++;
        Level? level = null;
        if (i + 2 < tokens.Count + 1 && i < tokens.Count && tokens[i].IsPunct("["))
        {
            string tag = i + 1 < tokens.Count ? tokens[i + 1].Text.ToUpperInvariant() : "";
            level = tag switch { "N" => Level.Nominal, "O" => Level.Ordinal, "S" => Level.Scale, _ => throw new SyntaxException($"TREE: unknown measurement level [{tag}]; use [n], [o] or [s].") };
            i += 3;
        }
        return (v, level);
    }

    /// <summary>KEY=value or KEY(value).</summary>
    private static double? Opt(Subcommand? s, string key)
    {
        if (s == null) return null;
        if (s.NumberArg(key) is { } v) return v;
        var t = s.Tokens;
        for (int i = 0; i + 2 < t.Count; i++)
            if (t[i].Is(key) && t[i + 1].IsPunct("=") && t[i + 2].Kind == TokenKind.Number) return t[i + 2].Number;
        return null;
    }

    private static Level LevelOf(Variable v, Level? given) =>
        given ?? (v.IsString ? Level.Nominal : v.Measure switch { MeasureLevel.Nominal => Level.Nominal, MeasureLevel.Ordinal => Level.Ordinal, _ => Level.Scale });

    private static void Run(Session s, Command c, OutputProcedure p)
    {
        const string proc = "TREE";
        var ds = s.Dataset;
        var t = c.Main.Tokens;
        if (t.Count == 0) throw new SyntaxException($"{proc}: specify the dependent variable BY the independent variables.");
        int i = 0;
        var (dep, depLevelGiven) = ReadVar(ds, t, ref i);
        if (i >= t.Count || !t[i].Is("BY")) throw new SyntaxException($"{proc}: BY and the independent variables must follow the dependent variable.");
        i++;
        var indep = new List<(Variable, Level)>();
        while (i < t.Count)
        {
            if (t[i].Is("TO") && indep.Count > 0 && i + 1 < t.Count)
            {
                int a = ds.IndexOf(indep[^1].Item1.Name), b = ds.IndexOf(t[i + 1].Text);
                if (b < 0) throw new SyntaxException($"{proc}: variable {t[i + 1].Text} does not exist.");
                for (int k = a + 1; k <= b; k++) indep.Add((ds.Variables[k], LevelOf(ds.Variables[k], null)));
                i += 2;
                continue;
            }
            if (t[i].Kind != TokenKind.Identifier) throw new SyntaxException($"{proc}: unexpected '{t[i].Text}'.");
            var (v, lv) = ReadVar(ds, t, ref i);
            indep.Add((v, LevelOf(v, lv)));
        }
        indep = indep.Where(x => x.Item1 != dep).DistinctBy(x => x.Item1).ToList();
        if (indep.Count == 0) throw new SyntaxException($"{proc}: specify at least one independent variable.");
        var depLevel = LevelOf(dep, depLevelGiven);
        bool scaleTarget = depLevel == Level.Scale;
        if (scaleTarget && dep.IsString) throw new SyntaxException($"{proc}: a string dependent variable cannot have scale measurement level.");
        foreach (var (v, lv) in indep) if (v.IsString && lv != Level.Nominal) throw new SyntaxException($"{proc}: the string variable {v.Name} must be nominal.");

        string method = c.Sub("METHOD") is { } me ? (me.Has("CRT") ? "CRT" : me.Has("EXHAUSTIVECHAID") ? "EXHAUSTIVECHAID" : me.Has("QUEST") ? "QUEST" : "CHAID") : "CHAID";
        if (method == "QUEST") { p.Warn($"{proc}: QUEST is not supported; CRT is used instead."); method = "CRT"; }
        var gl = c.Sub("GROWTHLIMIT");
        int maxDepth = Opt(gl, "MAXDEPTH") is { } md ? (int)md : method == "CRT" ? 5 : 3;
        int minParent = (int)(Opt(gl, "MINPARENTSIZE") ?? 100), minChild = (int)(Opt(gl, "MINCHILDSIZE") ?? 50);
        var ch = c.Sub("CHAID");
        var crt = c.Sub("CRT");
        string impurity = crt?.Has("TWOING") == true || crt?.Has("ORDEREDTWOING") == true ? "TWOING" : "GINI";
        var o = new Options(method, maxDepth, minParent, minChild, Opt(ch, "ALPHASPLIT") ?? 0.05, Opt(ch, "ALPHAMERGE") ?? 0.05,
            ch?.Has("LR") == true, Opt(crt, "MINIMPROVEMENT") ?? 0.0001, impurity);
        int intervals = (int)(Opt(ch, "INTERVALS") ?? 10);
        if (c.Sub("VALIDATION") is { } val && !val.Has("NONE")) p.Warn($"{proc}: validation is not supported; the tree is grown on all cases.");
        if (c.Sub("PRUNE") is { } pr0 && pr0.Tokens.Any(tk => tk.Is("TRUE") || tk.Is("YES"))) p.Warn($"{proc}: pruning is not supported; the tree is not pruned.");
        foreach (var sub in new[] { "COSTS", "PRIORS", "SCORES", "PROFITS", "INFLUENCE", "OUTFILE", "RULES" })
            if (c.HasSub(sub)) p.Warn($"{proc}: /{sub} is not supported and is ignored.");

        var all = s.Groups().SelectMany(g => g.Rows).Distinct().OrderBy(r => r).ToList();
        var rows = all.Where(r => !s.IsMissing(dep, r) && indep.All(x => !s.IsMissing(x.Item1, r))).ToList();
        if (rows.Count < 2) throw new SyntaxException($"{proc}: too few cases with valid values.");
        int n = rows.Count;

        List<Category> depCats = scaleTarget ? [] : Categories(s, dep, rows);
        var depIndex = depCats.Select((cc, k) => (KeyOf(cc), k)).ToDictionary(z => z.Item1, z => z.k);
        int[] yClass = scaleTarget ? [] : rows.Select(r => depIndex[Key(s, dep, r)]).ToArray();
        double[] yScale = scaleTarget ? rows.Select(r => Num(s, dep, r)).ToArray() : [];

        var preds = new List<Predictor>();
        foreach (var (v, lv) in indep)
        {
            if (lv == Level.Scale && method != "CRT")
            {
                var vals = rows.Select(r => Num(s, v, r)).ToArray();
                var sorted = vals.OrderBy(a => a).ToArray();
                var cuts = Enumerable.Range(1, intervals - 1).Select(k => sorted[M.Min(sorted.Length - 1, (int)M.Ceiling(k * sorted.Length / (double)intervals) - 1)])
                    .Where(cu => cu < sorted[^1]).Distinct().ToList();
                var codes = vals.Select(a => cuts.Count(cu => cu < a)).ToArray();
                var labels = Enumerable.Range(0, cuts.Count + 1).Select(k => (k == 0 ? "" : Fmt(cuts[k - 1])) + "|" + (k == cuts.Count ? "" : Fmt(cuts[k]))).ToArray();
                preds.Add(new Predictor { Name = v.Name, Level = Level.Scale, Values = vals, Codes = codes, CodeLabels = labels });
            }
            else
            {
                var cats = Categories(s, v, rows);
                var idx = cats.Select((cc, k) => (KeyOf(cc), k)).ToDictionary(z => z.Item1, z => z.k);
                var codes = rows.Select(r => idx[Key(s, v, r)]).ToArray();
                double[] vals = v.IsString ? codes.Select(cd => (double)cd).ToArray() : rows.Select(r => Num(s, v, r)).ToArray();
                preds.Add(new Predictor { Name = v.Name, Level = lv, Values = vals, Codes = codes, CodeLabels = cats.Select(cc => cc.Label).ToArray() });
            }
        }

        var nodes = Grow(preds, yClass, yScale, depCats.Count, scaleTarget, o);
        var terminals = nodes.Where(nd => nd.IsTerminal).ToList();
        int depth = nodes.Max(nd => nd.Depth);
        string methodName = method switch { "CRT" => "CRT", "EXHAUSTIVECHAID" => "Exhaustive CHAID", _ => "CHAID" };

        // ---- Model summary --------------------------------------------------------------------------------
        var ms = p.Add(new PivotTable("Model Summary") { RowLabelLevels = 2 });
        ms.Headers("Value");
        void Spec(string g, string label, Cell cell, bool start = false) { var r = ms.AddRow([g, label], cell); if (start) r.GroupStart = true; }
        Spec("Specifications", "Growing Method", Cell.Of(methodName), true);
        Spec("Specifications", "Dependent Variable", Cell.Of(dep.DisplayName));
        Spec("Specifications", "Independent Variables", Cell.Of(string.Join(", ", indep.Select(x => x.Item1.DisplayName))));
        Spec("Specifications", "Validation", Cell.Of("None"));
        Spec("Specifications", "Maximum Tree Depth", Cell.Count(maxDepth));
        Spec("Specifications", "Minimum Cases in Parent Node", Cell.Count(minParent));
        Spec("Specifications", "Minimum Cases in Child Node", Cell.Count(minChild));
        Spec("Results", "Independent Variables Included", Cell.Of(string.Join(", ", nodes.Where(nd => nd.Var >= 0).Select(nd => indep[nd.Var].Item1.DisplayName).Distinct())), true);
        Spec("Results", "Number of Nodes", Cell.Count(nodes.Count));
        Spec("Results", "Number of Terminal Nodes", Cell.Count(terminals.Count));
        Spec("Results", "Depth", Cell.Count(depth));

        // ---- Tree diagram (text) and tree table --------------------------------------------------------------------
        string NodeText(Node nd) => scaleTarget
            ? $"Node {nd.Id}: Mean={nd.Mean:0.###}, Std. Dev.={nd.Sd:0.###}, n={nd.Rows.Length} ({100.0 * nd.Rows.Length / n:0.0}%)"
            : $"Node {nd.Id}: n={nd.Rows.Length} ({100.0 * nd.Rows.Length / n:0.0}%), predicted {depCats[nd.Predicted].Label} [" +
              string.Join(", ", depCats.Select((cc, k) => $"{cc.Label} {100 * nd.Counts[k] / nd.Rows.Length:0.0}%")) + "]";
        var sb = new StringBuilder();
        void Draw(Node nd, string indent, bool last, bool root)
        {
            sb.AppendLine(root ? NodeText(nd) : $"{indent}{(last ? "└─ " : "├─ ")}{indep[nodes[nd.Parent].Var].Item1.Name} {(nd.SplitText.StartsWith('<') || nd.SplitText.StartsWith('>') || nd.SplitText.StartsWith('(') || nd.SplitText == "all values" ? nd.SplitText : "= " + nd.SplitText)} → {NodeText(nd)}");
            if (!root && nodes[nd.Parent] is { } par && par.Children[0] == nd)
            {
                // Statistic line once per split.
            }
            string childIndent = root ? "" : indent + (last ? "   " : "│  ");
            if (nd.Var >= 0)
            {
                string stat = method == "CRT" ? $"Improvement={nd.Improvement:0.0000}" : $"{(scaleTarget ? "F" : "Chi-square")}={nd.Stat:0.000}, df={nd.Df:0.##}, Adj. P-value={nd.Sig:0.000}";
                sb.AppendLine($"{childIndent}   split on {indep[nd.Var].Item1.Name}: {stat}");
            }
            for (int k = 0; k < nd.Children.Count; k++) Draw(nd.Children[k], childIndent, k == nd.Children.Count - 1, false);
        }
        Draw(nodes[0], "", true, true);
        p.Add(new OutputText("Tree Diagram", sb.ToString().TrimEnd(), OutputTextKind.Note));

        var tt = p.Add(new PivotTable("Tree Table"));
        var hc = new List<HeaderCell>();
        var leaf = new List<string>();
        if (scaleTarget) { leaf.AddRange(["Mean", "Std. Deviation", "N", "Percent", "Predicted Mean"]); hc.AddRange(leaf.Select(l => new HeaderCell("", 1))); }
        else
        {
            foreach (var cc in depCats) { hc.Add(new HeaderCell(cc.Label, 2)); leaf.AddRange(["N", "Percent"]); }
            hc.Add(new HeaderCell("Total", 2)); leaf.AddRange(["N", "Percent"]);
            hc.Add(new HeaderCell("", 1)); leaf.Add("Predicted Category");
        }
        hc.Add(new HeaderCell("", 1)); leaf.Add("Parent Node");
        var primary = method == "CRT" ? new[] { "Variable", "Improvement", "Split Values" } : new[] { "Variable", "Sig.(a)", scaleTarget ? "F" : "Chi-Square", "df", "Split Values" };
        hc.Add(new HeaderCell("Primary Independent Variable", primary.Length)); leaf.AddRange(primary);
        tt.HeaderRow([.. hc]);
        tt.Headers([.. leaf]);
        tt.CornerLabels.Add("Node");
        foreach (var nd in nodes)
        {
            var cells = new List<Cell>();
            if (scaleTarget) cells.AddRange([Cell.Num(nd.Mean, Dec(dep, 3)), Cell.Num(nd.Sd, Dec(dep, 3)), Cell.Count(nd.Rows.Length), Cell.Pct(100.0 * nd.Rows.Length / n), Cell.Num(nd.Mean, Dec(dep, 3))]);
            else
            {
                for (int k = 0; k < depCats.Count; k++) { cells.Add(Cell.Count(nd.Counts[k])); cells.Add(Cell.Pct(100 * nd.Counts[k] / nd.Rows.Length)); }
                cells.Add(Cell.Count(nd.Rows.Length)); cells.Add(Cell.Pct(100.0 * nd.Rows.Length / n));
                cells.Add(Cell.Of(depCats[nd.Predicted].Label));
            }
            cells.Add(nd.Parent < 0 ? Cell.Empty : Cell.Count(nd.Parent));
            if (nd.Parent < 0) cells.AddRange(primary.Select(_ => Cell.Empty));
            else
            {
                var par = nodes[nd.Parent];
                cells.Add(Cell.Of(indep[par.Var].Item1.DisplayName));
                if (method == "CRT") cells.Add(Cell.Num(par.Improvement, 3));
                else { cells.Add(Cell.Sig(par.Sig)); cells.Add(Cell.Num(par.Stat, 3)); cells.Add(Cell.Num(par.Df, 0)); }
                cells.Add(Cell.Of(nd.SplitText));
            }
            tt.AddRow(nd.Id.ToString(), [.. cells]);
        }
        tt.Footnotes.Add($"Growing Method: {methodName}");
        tt.Footnotes.Add($"Dependent Variable: {dep.DisplayName}");
        if (method != "CRT") tt.Footnotes.Add("a. Bonferroni adjusted");

        // ---- Risk and classification -----------------------------------------------------------------------
        var nodeOf = new int[n];
        foreach (var nd in terminals) foreach (var r in nd.Rows) nodeOf[r] = nd.Id;
        var risk = p.Add(new PivotTable("Risk"));
        risk.Headers("Estimate", "Std. Error");
        if (scaleTarget)
        {
            var sq = Enumerable.Range(0, n).Select(r => { double e = yScale[r] - nodes[nodeOf[r]].Mean; return e * e; }).ToArray();
            double est = sq.Average();
            double se = M.Sqrt(sq.Sum(v => (v - est) * (v - est)) / n / n);
            risk.AddRow("", Cell.Num(est, 3), Cell.Num(se, 3));
        }
        else
        {
            int wrong = Enumerable.Range(0, n).Count(r => nodes[nodeOf[r]].Predicted != yClass[r]);
            double est = (double)wrong / n;
            risk.AddRow("", Cell.Num(est, 3), Cell.Num(M.Sqrt(est * (1 - est) / n), 3));
            var cl = p.Add(new PivotTable("Classification"));
            cl.HeaderRow(new HeaderCell("Predicted", depCats.Count + 1));
            cl.Headers([.. depCats.Select(cc => cc.Label), "Percent Correct"]);
            cl.CornerLabels.Add("Observed");
            var conf = new double[depCats.Count, depCats.Count];
            for (int r = 0; r < n; r++) conf[yClass[r], nodes[nodeOf[r]].Predicted]++;
            for (int a = 0; a < depCats.Count; a++)
            {
                double rowTot = Enumerable.Range(0, depCats.Count).Sum(b => conf[a, b]);
                cl.AddRow(depCats[a].Label, [.. Enumerable.Range(0, depCats.Count).Select(b => Cell.Count(conf[a, b])), Cell.Pct(rowTot > 0 ? 100 * conf[a, a] / rowTot : 0)]);
            }
            cl.AddRow("Overall Percentage", [.. Enumerable.Range(0, depCats.Count).Select(b => Cell.Pct(100 * Enumerable.Range(0, depCats.Count).Sum(a => conf[a, b]) / n)), Cell.Pct(100.0 * (n - wrong) / n)]).GroupStart = true;
        }
        risk.Footnotes.Add($"Growing Method: {methodName}");
        risk.Footnotes.Add($"Dependent Variable: {dep.DisplayName}");

        // ---- Saved variables ---------------------------------------------------------------------------------
        if (c.Sub("SAVE") is { } save)
        {
            string Name(string key, string fallback)
            {
                var a = save.Args(key);
                var nm = a?.FirstOrDefault(tk => tk.Kind == TokenKind.Identifier).Text;
                return string.IsNullOrEmpty(nm) ? fallback : nm;
            }
            var cols = new List<(string, string, double[], int)>();
            double[] Col(Func<int, double> f)
            {
                var col = Enumerable.Repeat(double.NaN, ds.CaseCount).ToArray();
                for (int k = 0; k < n; k++) col[rows[k]] = f(k);
                return col;
            }
            if (save.Has("NODEID")) cols.Add((Name("NODEID", "NodeID"), "Terminal Node Identifier", Col(k => nodeOf[k]), 0));
            if (save.Has("PREDVAL"))
            {
                if (scaleTarget) cols.Add((Name("PREDVAL", "PredictedValue"), "Predicted Value", Col(k => nodes[nodeOf[k]].Mean), Dec(dep, 3)));
                else if (!dep.IsString) cols.Add((Name("PREDVAL", "PredictedValue"), "Predicted Value", Col(k => depCats[nodes[nodeOf[k]].Predicted].Num), dep.Decimals));
                else p.Warn($"{proc}: predicted values of a string dependent variable are saved as category numbers.");
                if (!scaleTarget && dep.IsString) cols.Add((Name("PREDVAL", "PredictedValue"), "Predicted Category Number", Col(k => nodes[nodeOf[k]].Predicted + 1), 0));
            }
            if (save.Has("PREDPROB") && !scaleTarget)
            {
                string root = Name("PREDPROB", "PredictedProbability");
                for (int j = 0; j < depCats.Count; j++)
                {
                    int jj = j;
                    cols.Add(($"{root}_{j + 1}", $"Predicted Probability for {dep.Name}={depCats[j].Label}", Col(k => nodes[nodeOf[k]].Counts[jj] / nodes[nodeOf[k]].Rows.Length), 3));
                }
            }
            foreach (var (nm, _, _, _) in cols) if (ds.Find(nm) != null) throw new SyntaxException($"{proc}: the variable {nm} already exists.");
            if (cols.Count > 0) ClassifyProcedures.SaveColumns(s, proc, cols);
        }
    }
}
