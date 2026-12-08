using StatForge.Core.Data;
using StatForge.Core.Output;
using StatForge.Stats.Syntax;
using static StatForge.Stats.Commands.ProcUtil;
using M = System.Math;

namespace StatForge.Stats.Commands;

/// <summary>
/// TWOSTEP CLUSTER: pre-clustering of the cases into at most MXBRANCH^MXLEVEL subclusters (cluster-feature summaries,
/// with a growing threshold), then agglomerative clustering of the subclusters with the log-likelihood distance
/// (Chiu et al. 2001) and an automatic number of clusters from the BIC/AIC changes and the ratio of distance measures.
/// </summary>
public static class TwoStepCluster
{
    public static void RegisterAll() => Session.Register("TWOSTEP CLUSTER", "TwoStep Cluster", Run);

    /// <summary>Sufficient statistics of a (sub)cluster: count, sums and sums of squares of the continuous variables, category counts.</summary>
    public sealed class Feature
    {
        public double N;
        public double[] S, SS;
        public double[][] Counts;

        public Feature(int kc, int[] levels)
        {
            S = new double[kc]; SS = new double[kc];
            Counts = levels.Select(l => new double[l]).ToArray();
        }

        public Feature Clone()
        {
            var f = new Feature(S.Length, Counts.Select(c => c.Length).ToArray()) { N = N };
            Array.Copy(S, f.S, S.Length); Array.Copy(SS, f.SS, SS.Length);
            for (int k = 0; k < Counts.Length; k++) Array.Copy(Counts[k], f.Counts[k], Counts[k].Length);
            return f;
        }

        public void Add(Feature o)
        {
            N += o.N;
            for (int k = 0; k < S.Length; k++) { S[k] += o.S[k]; SS[k] += o.SS[k]; }
            for (int k = 0; k < Counts.Length; k++)
                for (int l = 0; l < Counts[k].Length; l++) Counts[k][l] += o.Counts[k][l];
        }

        public void AddCase(double[] x, int[] c)
        {
            N++;
            for (int k = 0; k < S.Length; k++) { S[k] += x[k]; SS[k] += x[k] * x[k]; }
            for (int k = 0; k < Counts.Length; k++) Counts[k][c[k]]++;
        }

        public double Mean(int k) => S[k] / N;
        public double Var(int k) => M.Max(0, SS[k] / N - (S[k] / N) * (S[k] / N));
    }

    /// <summary>ξ = −N (Σ_k ½ log(σ²_k + σ²_vk) + Σ_k entropy_vk).</summary>
    public static double Xi(Feature f, double[] totalVar)
    {
        double sum = 0;
        for (int k = 0; k < f.S.Length; k++) sum += 0.5 * M.Log(totalVar[k] + f.Var(k));
        for (int k = 0; k < f.Counts.Length; k++)
            foreach (var c in f.Counts[k])
                if (c > 0) sum -= c / f.N * M.Log(c / f.N);
        return -f.N * sum;
    }

    /// <summary>The log-likelihood distance between two clusters: the decrease in log-likelihood when they are merged.</summary>
    public static double Distance(Feature a, Feature b, double[] totalVar, bool euclidean)
    {
        if (euclidean)
        {
            double d = 0;
            for (int k = 0; k < a.S.Length; k++) { double e = a.Mean(k) - b.Mean(k); d += e * e; }
            return M.Sqrt(d);
        }
        var m = a.Clone(); m.Add(b);
        return M.Max(0, Xi(a, totalVar) + Xi(b, totalVar) - Xi(m, totalVar));
    }

    public sealed record Result(int[] Assignment, int Clusters, List<Feature> Final, double[] Bic, double[] Aic, double[] MergeDistance, int Subclusters);

    /// <summary>Clusters the cases (rows of <paramref name="x"/> and <paramref name="cat"/>). <paramref name="fixedK"/> = 0 chooses automatically.</summary>
    public static Result Fit(double[][] x, int[][] cat, int[] levels, bool euclidean, int fixedK, int maxK, bool useAic, double initThreshold, int maxLeaves)
    {
        int n = x.Length, kc = x.Length > 0 ? x[0].Length : 0;
        var totalVar = Enumerable.Range(0, kc).Select(k =>
        {
            double mean = x.Average(r => r[k]);
            return x.Average(r => (r[k] - mean) * (r[k] - mean));
        }).ToArray();
        // Avoid log(0) for a constant variable.
        for (int k = 0; k < kc; k++) if (totalVar[k] <= 0) totalVar[k] = 1e-12;

        // ---- Step 1: pre-clustering --------------------------------------------------------------
        var subs = new List<Feature>();
        var member = new int[n];
        double threshold = initThreshold;
        var single = new Feature[n];
        for (int i = 0; i < n; i++) { single[i] = new Feature(kc, levels); single[i].AddCase(x[i], cat[i]); }
        while (true)
        {
            subs.Clear();
            bool overflow = false;
            for (int i = 0; i < n; i++)
            {
                int best = -1;
                double bd = double.PositiveInfinity;
                for (int j = 0; j < subs.Count; j++)
                {
                    double d = Distance(subs[j], single[i], totalVar, euclidean);
                    if (d < bd) { bd = d; best = j; }
                }
                if (best >= 0 && bd <= threshold) { subs[best].Add(single[i]); member[i] = best; }
                else
                {
                    if (subs.Count >= maxLeaves) { overflow = true; break; }
                    subs.Add(single[i].Clone()); member[i] = subs.Count - 1;
                }
            }
            if (!overflow) break;
            // Raise the threshold to the median nearest-neighbour distance between the current subclusters.
            var nn = subs.Select((a, i) => subs.Where((_, j) => j != i).Min(b => Distance(a, b, totalVar, euclidean))).OrderBy(d => d).ToList();
            threshold = M.Max(threshold * 2, nn[nn.Count / 2]);
            if (threshold <= 0) threshold = 1e-9;
        }

        // ---- Step 2: hierarchical clustering of the subclusters -----------------------------------------
        int m = subs.Count;
        var clusters = subs.Select(f => (Feature?)f.Clone()).ToList();
        var dist = new double[m, m];
        for (int i = 0; i < m; i++)
            for (int j = 0; j < i; j++) dist[i, j] = dist[j, i] = Distance(clusters[i]!, clusters[j]!, totalVar, euclidean);
        var merges = new List<(int A, int B, double D)>();
        var sumXi = new double[m + 1];
        double cur = clusters.Sum(c => Xi(c!, totalVar));
        sumXi[m] = cur;
        for (int count = m; count > 1; count--)
        {
            int ba = -1, bb = -1;
            double bd = double.PositiveInfinity;
            for (int i = 0; i < m; i++)
            {
                if (clusters[i] == null) continue;
                for (int j = 0; j < i; j++)
                    if (clusters[j] != null && dist[i, j] < bd) { bd = dist[i, j]; ba = j; bb = i; }
            }
            var a = clusters[ba]!;
            cur -= Xi(a, totalVar) + Xi(clusters[bb]!, totalVar);
            a.Add(clusters[bb]!);
            cur += Xi(a, totalVar);
            clusters[bb] = null;
            merges.Add((ba, bb, bd));
            sumXi[count - 1] = cur;
            for (int j = 0; j < m; j++)
                if (j != ba && clusters[j] != null) dist[ba, j] = dist[j, ba] = Distance(a, clusters[j]!, totalVar, euclidean);
        }

        int jmax = M.Min(M.Max(maxK, 1), m);
        int perCluster = 2 * kc + levels.Sum(l => l - 1);
        var bic = new double[jmax + 1];
        var aic = new double[jmax + 1];
        for (int j = 1; j <= jmax; j++)
        {
            bic[j] = -2 * sumXi[j] + j * perCluster * M.Log(n);
            aic[j] = -2 * sumXi[j] + 2 * j * perCluster;
        }
        // Distance at which J clusters merge into J−1 (index J).
        var mergeDist = new double[m + 1];
        for (int k = 0; k < merges.Count; k++) mergeDist[m - k] = merges[k].D;

        int chosen = fixedK > 0 ? M.Min(fixedK, m) : ChooseK(useAic ? aic : bic, mergeDist, jmax);

        // Partition at the chosen number of clusters.
        var label = Enumerable.Range(0, m).ToArray();
        for (int k = 0; k < m - chosen; k++)
        {
            var (a, b, _) = merges[k];
            int from = label[b], to = label[a];
            for (int i = 0; i < m; i++) if (label[i] == from) label[i] = to;
        }
        // Number the clusters by their first subcluster.
        var ids = label.Distinct().OrderBy(v => v).ToList();
        var final = ids.Select(_ => new Feature(kc, levels)).ToList();
        var subToCluster = label.Select(v => ids.IndexOf(v)).ToArray();
        for (int i = 0; i < m; i++) final[subToCluster[i]].Add(subs[i]);
        var assign = member.Select(sub => subToCluster[sub]).ToArray();
        return new Result(assign, chosen, final, bic, aic, mergeDist, m);
    }

    /// <summary>The two-phase estimate: the first J whose ratio of criterion changes falls below 0.04, then the largest ratio of distance measures.</summary>
    internal static int ChooseK(double[] ic, double[] mergeDist, int jmax)
    {
        if (jmax < 2) return 1;
        double d1 = ic[1] - ic[2];
        if (d1 < 0) return 1;
        int j1 = jmax;
        for (int j = 2; j < jmax; j++)
            if ((ic[j] - ic[j + 1]) / d1 < 0.04) { j1 = j; break; }
        var ratios = new List<(int J, double R)>();
        for (int j = 2; j <= M.Min(j1, jmax); j++)
        {
            double next = j + 1 < mergeDist.Length ? mergeDist[j + 1] : 0;
            if (next > 0) ratios.Add((j, mergeDist[j] / next));
        }
        if (ratios.Count == 0) return j1;
        var sorted = ratios.OrderByDescending(r => r.R).ToList();
        if (sorted.Count == 1 || sorted[0].R / sorted[1].R > 1.15) return sorted[0].J;
        return M.Max(sorted[0].J, sorted[1].J);
    }

    private static List<Variable> VarsOf(Session s, Command c, string sub)
    {
        if (c.Sub(sub) is not { } sc) return [];
        var t = sc.Tokens.ToList();
        int nos = t.FindIndex(tk => tk.Is("NOSTANDARDIZE"));
        if (nos >= 0) t = t.Take(nos).ToList();
        if (t.Count > 0 && t[0].Is("VARIABLES")) t = t.Skip(1).ToList();
        if (t.Count > 0 && t[0].IsPunct("=")) t = t.Skip(1).ToList();
        return VarList.Resolve(s.Dataset, t);
    }

    private static void Run(Session s, Command c, OutputProcedure p)
    {
        const string proc = "TWOSTEP CLUSTER";
        var ds = s.Dataset;
        var cont = VarsOf(s, c, "CONTINUOUS");
        var cats = VarsOf(s, c, "CATEGORICAL");
        if (cont.Count + cats.Count == 0) throw new SyntaxException($"{proc}: specify variables with /CATEGORICAL VARIABLES= and/or /CONTINUOUS VARIABLES=.");
        RequireNumeric(cont, proc);
        var noStd = new HashSet<Variable>();
        if (c.Sub("CONTINUOUS") is { } cs && cs.Tokens.FindIndex(t => t.Is("NOSTANDARDIZE")) is var ni and >= 0)
        {
            var rest = cs.Tokens.Skip(ni + 1).Where(t => !t.IsPunct("(") && !t.IsPunct(")")).ToList();
            noStd = rest.Count == 0 ? cont.ToHashSet() : VarList.Resolve(ds, rest).ToHashSet();
        }
        bool euclidean = c.Sub("DISTANCE")?.Has("EUCLIDEAN") == true;
        if (euclidean && cats.Count > 0) throw new SyntaxException($"{proc}: the Euclidean distance can be used only with continuous variables.");
        var num = c.Sub("NUMCLUSTERS");
        int fixedK = 0, maxK = 15;
        bool useAic = false;
        if (num != null)
        {
            if (num.Has("FIXED")) fixedK = (int)(num.NumberArg("FIXED") ?? AdvancedRegression.Numbers(num.Tokens).FirstOrDefault(0));
            else
            {
                var nums = AdvancedRegression.Numbers(num.Tokens);
                if (nums.Count > 0) maxK = (int)nums[0];
                useAic = num.Has("AIC");
            }
            if (num.Has("FIXED") && fixedK < 1) throw new SyntaxException($"{proc}: FIXED needs a number of clusters of at least 1.");
            if (maxK < 2 && fixedK == 0) throw new SyntaxException($"{proc}: the maximum number of clusters must be at least 2.");
        }
        var crit = c.Sub("CRITERIA");
        double initThr = crit?.NumberArg("INITHRESHOLD") ?? 0;
        int mxBranch = (int)(crit?.NumberArg("MXBRANCH") ?? 8), mxLevel = (int)(crit?.NumberArg("MXLEVEL") ?? 3);
        int maxLeaves = (int)M.Min(5000, M.Pow(mxBranch, mxLevel));
        foreach (var unsupported in new[] { "INFILE", "OUTFILE", "HANDLENOISE" })
            if (c.HasSub(unsupported) && !(unsupported == "HANDLENOISE" && AdvancedRegression.Numbers(c.Sub(unsupported)!.Tokens).FirstOrDefault(0) == 0))
                p.Warn($"{proc}: /{unsupported} is not supported and is ignored.");

        var all = s.Groups().SelectMany(g => g.Rows).Distinct().OrderBy(r => r).ToList();
        var rows = all.Where(r => !cont.Any(v => s.IsMissing(v, r)) && !cats.Any(v => s.IsMissing(v, r))).ToList();
        if (rows.Count < 2) throw new SyntaxException($"{proc}: too few cases with valid values.");
        var catLists = cats.Select(v => Categories(s, v, rows)).ToList();
        var catIndex = cats.Select((v, k) => catLists[k].Select((cc, i) => (Key: KeyOf(cc), i)).ToDictionary(z => z.Key, z => z.i)).ToList();
        var means = cont.Select(v => rows.Average(r => Num(s, v, r))).ToArray();
        var sds = cont.Select((v, k) => M.Sqrt(rows.Sum(r => (Num(s, v, r) - means[k]) * (Num(s, v, r) - means[k])) / (rows.Count - 1))).ToArray();
        var x = rows.Select(r => cont.Select((v, k) => noStd.Contains(v) || sds[k] == 0 ? Num(s, v, r) : (Num(s, v, r) - means[k]) / sds[k]).ToArray()).ToArray();
        var cat = rows.Select(r => cats.Select((v, k) => catIndex[k][Key(s, v, r)]).ToArray()).ToArray();
        var levels = catLists.Select(l => l.Count).ToArray();

        var res = Fit(x, cat, levels, euclidean, fixedK, maxK, useAic, initThr, maxLeaves);
        int K = res.Clusters, n = rows.Count;

        if (fixedK == 0)
        {
            string crName = useAic ? "Akaike's Information Criterion (AIC)" : "Schwarz's Bayesian Criterion (BIC)";
            string ab = useAic ? "AIC" : "BIC";
            var ic = useAic ? res.Aic : res.Bic;
            var at = p.Add(new PivotTable("Auto-Clustering"));
            at.Headers(crName, $"{ab} Change(a)", $"Ratio of {ab} Changes(b)", "Ratio of Distance Measures(c)");
            at.CornerLabels.Add("Number of Clusters");
            int jmax = ic.Length - 1;
            for (int j = 1; j <= jmax; j++)
            {
                double change = j > 1 ? ic[j] - ic[j - 1] : double.NaN;
                double ratio = j > 1 && jmax >= 2 ? change / (ic[2] - ic[1]) : double.NaN;
                double next = j + 1 < res.MergeDistance.Length ? res.MergeDistance[j + 1] : 0;
                double dr = j > 1 && next > 0 ? res.MergeDistance[j] / next : double.NaN;
                at.AddRow(j.ToString(), Cell.Num(ic[j], 3), double.IsNaN(change) ? Cell.Empty : Cell.Num(change, 3),
                    double.IsNaN(ratio) ? Cell.Empty : Cell.Num(ratio, 3), double.IsNaN(dr) ? Cell.Empty : Cell.Num(dr, 3));
            }
            at.Footnotes.Add("a. The changes are from the previous number of clusters in the table.");
            at.Footnotes.Add("b. The ratios of changes are relative to the change for the two cluster solution.");
            at.Footnotes.Add("c. The ratios of distance measures are based on the current number of clusters against the previous number of clusters.");
        }

        var dist = p.Add(new PivotTable("Cluster Distribution") { RowLabelLevels = 2 });
        dist.Headers("N", "% of Combined", "% of Total");
        int total = all.Count;
        for (int k = 0; k < K; k++)
            dist.AddRow(["Cluster", (k + 1).ToString()], Cell.Count(res.Final[k].N), Cell.Pct(100 * res.Final[k].N / n), Cell.Pct(100 * res.Final[k].N / total));
        dist.AddRow(["Cluster", "Combined"], Cell.Count(n), Cell.Pct(100), Cell.Pct(100.0 * n / total));
        if (total > n) dist.AddRow(["Excluded Cases", ""], Cell.Count(total - n), Cell.Empty, Cell.Pct(100.0 * (total - n) / total)).GroupStart = true;
        dist.AddRow(["Total", ""], Cell.Count(total), Cell.Empty, Cell.Pct(100)).GroupStart = true;

        // Centroids in the original units.
        var groups = Enumerable.Range(0, K).Select(k => rows.Where((_, i) => res.Assignment[i] == k).ToList()).ToList();
        if (cont.Count > 0)
        {
            var ct = p.Add(new PivotTable("Centroids") { RowLabelLevels = 1 });
            ct.HeaderRow(cont.SelectMany(v => new[] { new HeaderCell(v.DisplayName, 2) }).ToArray());
            ct.Headers(cont.SelectMany(_ => new[] { "Mean", "Std. Deviation" }).ToArray());
            void Row(string label, List<int> rr, bool start = false)
            {
                var cells = new List<Cell>();
                foreach (var v in cont)
                {
                    var vals = rr.Select(r => Num(s, v, r)).ToArray();
                    double mean = vals.Average();
                    double sd = vals.Length > 1 ? M.Sqrt(vals.Sum(a => (a - mean) * (a - mean)) / (vals.Length - 1)) : double.NaN;
                    cells.Add(Cell.Num(mean, Dec(v, 2)));
                    cells.Add(double.IsNaN(sd) ? Cell.Empty : Cell.Num(sd, Dec(v, 2)));
                }
                var row = ct.AddRow(label, [.. cells]);
                if (start) row.GroupStart = true;
            }
            for (int k = 0; k < K; k++) Row((k + 1).ToString(), groups[k]);
            Row("Combined", rows, true);
        }
        for (int j = 0; j < cats.Count; j++)
        {
            var v = cats[j];
            var ft = p.Add(new PivotTable(v.DisplayName));
            ft.HeaderRow(catLists[j].Select(cc => new HeaderCell(cc.Label, 2)).ToArray());
            ft.Headers(catLists[j].SelectMany(_ => new[] { "Frequency", "Percent" }).ToArray());
            var colTotals = catLists[j].Select((_, l) => res.Final.Sum(f => f.Counts[j][l])).ToArray();
            for (int k = 0; k < K; k++)
                ft.AddRow((k + 1).ToString(), catLists[j].SelectMany((_, l) => new[] { Cell.Count(res.Final[k].Counts[j][l]), Cell.Pct(colTotals[l] > 0 ? 100 * res.Final[k].Counts[j][l] / colTotals[l] : 0) }).ToArray());
            ft.AddRow("Combined", catLists[j].SelectMany((_, l) => new[] { Cell.Count(colTotals[l]), Cell.Pct(100) }).ToArray()).GroupStart = true;
        }

        // Model summary with the silhouette measure of cohesion and separation.
        double sil = Silhouette(x, cat, res.Assignment, K);
        var ms = p.Add(new PivotTable("Model Summary"));
        ms.Headers("Value");
        ms.AddRow("Algorithm", Cell.Of("TwoStep"));
        ms.AddRow("Inputs", Cell.Count(cont.Count + cats.Count));
        ms.AddRow("Clusters", Cell.Count(K));
        ms.AddRow("Distance Measure", Cell.Of(euclidean ? "Euclidean" : "Log-likelihood"));
        ms.AddRow("Silhouette Measure of Cohesion and Separation", Cell.Num(sil, 2));
        ms.AddRow("Cluster Quality", Cell.Of(sil < 0.2 ? "Poor" : sil < 0.5 ? "Fair" : "Good"));
        ms.AddRow("Number of Subclusters", Cell.Count(res.Subclusters));
        ms.Footnotes.Add("The silhouette uses distances to the cluster centers: standardized Euclidean for continuous inputs and 0/1 mismatches with the modal category for categorical inputs.");

        if (c.Sub("SAVE") is { } save)
        {
            string name = save.Tokens.SkipWhile(t => !t.Is("VARIABLE")).Skip(1).FirstOrDefault(t => t.Kind == TokenKind.Identifier).Text ?? "";
            if (name.Length == 0) { int i = 1; while (ds.Find($"TSC_{i}") != null) i++; name = $"TSC_{i}"; }
            if (ds.Find(name) != null) throw new SyntaxException($"{proc}: the variable {name} already exists.");
            var col = Enumerable.Repeat(double.NaN, ds.CaseCount).ToArray();
            for (int i = 0; i < n; i++) col[rows[i]] = res.Assignment[i] + 1;
            s.Editor.Transform(proc, () => ds.InsertVariable(ds.VariableCount, new Variable(name) { Label = "TwoStep Cluster Number", Decimals = 0, Measure = MeasureLevel.Nominal }, new NumericColumn(col)));
        }
    }

    /// <summary>Average silhouette (b − a) / max(a, b) with distances to the cluster centers.</summary>
    internal static double Silhouette(double[][] x, int[][] cat, int[] assign, int k)
    {
        if (k < 2) return double.NaN;
        int n = x.Length, kc = x.Length > 0 ? x[0].Length : 0, kk = cat.Length > 0 ? cat[0].Length : 0;
        var centers = Enumerable.Range(0, k).Select(c => Enumerable.Range(0, kc).Select(j => Enumerable.Range(0, n).Where(i => assign[i] == c).Average(i => x[i][j])).ToArray()).ToArray();
        var modes = Enumerable.Range(0, k).Select(c => Enumerable.Range(0, kk).Select(j => Enumerable.Range(0, n).Where(i => assign[i] == c).GroupBy(i => cat[i][j]).OrderByDescending(g => g.Count()).First().Key).ToArray()).ToArray();
        double D(int i, int c)
        {
            double d = 0;
            for (int j = 0; j < kc; j++) d += (x[i][j] - centers[c][j]) * (x[i][j] - centers[c][j]);
            for (int j = 0; j < kk; j++) d += cat[i][j] == modes[c][j] ? 0 : 1;
            return M.Sqrt(d);
        }
        double sum = 0;
        for (int i = 0; i < n; i++)
        {
            double a = D(i, assign[i]);
            double b = Enumerable.Range(0, k).Where(c => c != assign[i]).Min(c => D(i, c));
            double mx = M.Max(a, b);
            sum += mx > 0 ? (b - a) / mx : 0;
        }
        return sum / n;
    }
}
