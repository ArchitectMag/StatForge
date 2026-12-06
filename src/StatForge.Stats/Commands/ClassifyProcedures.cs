using MathNet.Numerics.Distributions;
using MathNet.Numerics.LinearAlgebra;
using StatForge.Core.Data;
using StatForge.Core.Output;
using StatForge.Stats.Math;
using StatForge.Stats.Syntax;
using static StatForge.Stats.Commands.ProcUtil;
using M = System.Math;

namespace StatForge.Stats.Commands;

/// <summary>
/// Analyze &gt; Classify: QUICK CLUSTER (k-means, IBM's initial-center selection), CLUSTER (hierarchical, Lance-Williams
/// updates for the seven SPSS linkage methods) and DISCRIMINANT (direct entry, canonical functions, Fisher classification).
/// </summary>
public static class ClassifyProcedures
{
    public static void RegisterAll()
    {
        Session.Register("QUICK CLUSTER", "Quick Cluster", QuickCluster);
        Session.Register("CLUSTER", "Cluster", Cluster);
        Session.Register("DISCRIMINANT", "Discriminant", Discriminant);
    }

    private static HashSet<string> Keywords(Command c, string sub) =>
        c.Subs(sub).SelectMany(x => x.Tokens).Where(t => t.Kind == TokenKind.Identifier).Select(t => t.Text.ToUpperInvariant()).ToHashSet();

    private static double Dist2(double[] a, double[] b)
    {
        double s = 0;
        for (int j = 0; j < a.Length; j++) s += (a[j] - b[j]) * (a[j] - b[j]);
        return s;
    }

    /// <summary>Saves numeric results as new variables named base_1, base_2, ... (first free number), as SPSS does.</summary>
    internal static string FreeName(Dataset ds, string stem, int start = 1)
    {
        for (int k = start; ; k++)
            if (ds.Find($"{stem}_{k}") == null) return $"{stem}_{k}";
    }

    internal static void SaveColumns(Session s, string title, IEnumerable<(string Name, string Label, double[] Data, int Decimals)> cols)
    {
        var list = cols.ToList();
        s.Editor.Transform(title, () =>
        {
            foreach (var (name, label, data, dec) in list)
            {
                var v = new Variable(name) { Label = label, Decimals = dec, Measure = dec == 0 ? MeasureLevel.Nominal : MeasureLevel.Scale };
                s.Dataset.InsertVariable(s.Dataset.VariableCount, v, new NumericColumn(data));
            }
        });
    }

    // ---- QUICK CLUSTER --------------------------------------------------------------------------

    private static void QuickCluster(Session s, Command c, OutputProcedure p)
    {
        var ds = s.Dataset;
        var vars = VarList.Resolve(ds, c.VariablesSpec());
        if (vars.Count == 0) throw new SyntaxException("QUICK CLUSTER: no variables are specified.");
        RequireNumeric(vars, "QUICK CLUSTER");
        var crit = c.Sub("CRITERIA");
        int k = (int)(crit?.NumberArg("CLUSTER") ?? 2);
        int maxIter = (int)(crit?.NumberArg("MXITER") ?? 10);
        double converge = crit?.NumberArg("CONVERGE") ?? 0;
        bool noInitial = crit?.Has("NOINITIAL") == true;
        var method = c.Sub("METHOD");
        bool update = method?.Has("UPDATE") == true && method.Has("NOUPDATE") == false;
        bool classifyOnly = method?.Has("CLASSIFY") == true;
        if (classifyOnly) p.Warn("QUICK CLUSTER: /METHOD=CLASSIFY needs initial centers from a file (/INITIAL or /FILE), which is not supported yet; centers are estimated instead.");
        if (c.HasSub("INITIAL") || c.HasSub("FILE") || c.HasSub("OUTFILE")) p.Warn("QUICK CLUSTER: /INITIAL, /FILE and /OUTFILE are not supported yet.");
        var print = Keywords(c, "PRINT");
        if (print.Count == 0) print = ["INITIAL"];
        bool pairwise = c.Sub("MISSING")?.Has("PAIRWISE") == true;
        var save = Keywords(c, "SAVE");
        string? idName = c.Sub("PRINT")?.Args("ID") is { Count: > 0 } ida ? ida[0].Text : null;
        var idVar = idName == null ? null : ds.Find(idName) ?? throw new SyntaxException($"Variable {idName} does not exist.");
        if (k < 2) throw new SyntaxException("QUICK CLUSTER: CLUSTER(k) must be at least 2.");

        var saveClus = new double[ds.CaseCount];
        var saveDist = new double[ds.CaseCount];
        Array.Fill(saveClus, double.NaN);
        Array.Fill(saveDist, double.NaN);

        ForEachGroup(s, p, g =>
        {
            var rows = pairwise ? g.Rows.Where(r => vars.Any(v => !s.IsMissing(v, r))).ToList() : Listwise(s, g.Rows, vars);
            double[] Row(int r) => vars.Select(v => s.IsMissing(v, r) ? double.NaN : Num(s, v, r)).ToArray();
            var x = rows.Select(Row).ToList();
            var w = rows.Select(s.Weight).ToArray();
            double D2(double[] a, double[] b)
            {
                double sum = 0;
                for (int j = 0; j < a.Length; j++) if (!double.IsNaN(a[j]) && !double.IsNaN(b[j])) sum += (a[j] - b[j]) * (a[j] - b[j]);
                return sum;
            }
            var complete = Enumerable.Range(0, x.Count).Where(i => x[i].All(v => !double.IsNaN(v))).ToList();
            if (complete.Count < k) { p.Warn($"QUICK CLUSTER: fewer than {k} complete cases. The analysis was not run."); return; }

            // Step 1: initial centers (first k distinct cases, then IBM's replacement rules).
            var centers = new List<double[]>();
            foreach (int i in complete)
            {
                if (centers.Count == k) break;
                if (centers.All(cc => D2(cc, x[i]) > 0)) centers.Add((double[])x[i].Clone());
            }
            if (centers.Count < k) { p.Warn($"QUICK CLUSTER: the data have fewer than {k} distinct cases. The analysis was not run."); return; }
            if (!noInitial)
            {
                foreach (int i in complete)
                {
                    var (mi, mj, dmin) = ClosestPair(centers);
                    var order = Enumerable.Range(0, k).OrderBy(c2 => D2(centers[c2], x[i])).ToList();
                    int q = order[0], pp = order[1];
                    double dq = M.Sqrt(D2(centers[q], x[i])), dp = M.Sqrt(D2(centers[pp], x[i]));
                    if (dq > dmin)
                    {
                        int replace = D2(centers[mi], x[i]) < D2(centers[mj], x[i]) ? mi : mj;
                        centers[replace] = (double[])x[i].Clone();
                    }
                    else
                    {
                        double qMin = Enumerable.Range(0, k).Where(c2 => c2 != q).Min(c2 => M.Sqrt(D2(centers[q], centers[c2])));
                        if (dp > qMin) centers[q] = (double[])x[i].Clone();
                    }
                }
            }
            var initial = centers.Select(cc => (double[])cc.Clone()).ToList();

            if (print.Contains("INITIAL"))
            {
                var t = p.Add(new PivotTable("Initial Cluster Centers"));
                t.HeaderRow(new HeaderCell("Cluster", k));
                t.Headers(Enumerable.Range(1, k).Select(i => i.ToString()).ToArray());
                for (int j = 0; j < vars.Count; j++) t.AddRow(vars[j].DisplayName, initial.Select(cc => Cell.Num(cc[j], Dec(vars[j], 3))).ToArray());
            }

            // Step 2: iterate.
            var (_, _, initMin) = ClosestPair(initial);
            var history = new List<double[]>();
            int[] assign = new int[x.Count];
            bool converged = false;
            int iter = 0;
            {
                for (iter = 1; iter <= maxIter; iter++)
                {
                    var old = centers.Select(cc => (double[])cc.Clone()).ToList();
                    if (update)
                    {
                        var counts = new double[k];
                        // Running means updated after each case is assigned.
                        for (int i = 0; i < x.Count; i++)
                        {
                            int a = Nearest(centers, x[i], D2);
                            assign[i] = a;
                            counts[a] += w[i];
                            for (int j = 0; j < vars.Count; j++)
                                if (!double.IsNaN(x[i][j])) centers[a][j] += w[i] * (x[i][j] - centers[a][j]) / (counts[a] + 1);
                        }
                    }
                    else
                    {
                        for (int i = 0; i < x.Count; i++) assign[i] = Nearest(centers, x[i], D2);
                        centers = Means(x, w, assign, k, vars.Count, centers);
                    }
                    var change = Enumerable.Range(0, k).Select(c2 => M.Sqrt(Dist2(old[c2], centers[c2]))).ToArray();
                    history.Add(change);
                    if (change.Max() <= converge * initMin) { converged = true; break; }
                }
                iter = M.Min(iter, maxIter);
            }

            if (history.Count > 0)
            {
                var t = p.Add(new PivotTable("Iteration History(a)"));
                t.CornerLabels.Add("Iteration");
                t.HeaderRow(new HeaderCell("Change in Cluster Centers", k));
                t.Headers(Enumerable.Range(1, k).Select(i => i.ToString()).ToArray());
                for (int i = 0; i < history.Count; i++) t.AddRow((i + 1).ToString(), history[i].Select(v => Cell.Num(v, 3)).ToArray());
                t.Footnotes.Add(converged
                    ? $"a. Convergence achieved due to no or small change in cluster centers. The maximum absolute coordinate change for any center is {history[^1].Max():0.000}. The current iteration is {history.Count}. The minimum distance between initial centers is {initMin:0.000}."
                    : $"a. Iterations stopped because the maximum number of iterations was performed. Iterations failed to converge. The maximum absolute coordinate change for any center is {history[^1].Max():0.000}. The current iteration is {history.Count}. The minimum distance between initial centers is {initMin:0.000}.");
            }

            // Step 3: final assignment to the final centers.
            for (int i = 0; i < x.Count; i++) assign[i] = Nearest(centers, x[i], D2);
            var dist = Enumerable.Range(0, x.Count).Select(i => M.Sqrt(D2(centers[assign[i]], x[i]))).ToArray();
            for (int i = 0; i < x.Count; i++) { saveClus[rows[i]] = assign[i] + 1; saveDist[rows[i]] = dist[i]; }

            if (print.Contains("CLUSTER"))
            {
                var t = p.Add(new PivotTable("Cluster Membership"));
                t.CornerLabels.Add("Case Number");
                if (idVar != null) t.Headers(idVar.DisplayName, "Cluster", "Distance"); else t.Headers("Cluster", "Distance");
                for (int i = 0; i < x.Count; i++)
                {
                    var cells = new List<Cell>();
                    if (idVar != null) cells.Add(s.StringValue(idVar, rows[i]));
                    cells.Add(Cell.Count(assign[i] + 1));
                    cells.Add(Cell.Num(dist[i], 3));
                    t.AddRow((rows[i] + 1).ToString(), cells.ToArray());
                }
            }
            {
                var t = p.Add(new PivotTable("Final Cluster Centers"));
                t.HeaderRow(new HeaderCell("Cluster", k));
                t.Headers(Enumerable.Range(1, k).Select(i => i.ToString()).ToArray());
                for (int j = 0; j < vars.Count; j++) t.AddRow(vars[j].DisplayName, centers.Select(cc => Cell.Num(cc[j], Dec(vars[j], 3))).ToArray());
            }
            if (print.Contains("DISTAN"))
            {
                var t = p.Add(new PivotTable("Distances between Final Cluster Centers"));
                t.CornerLabels.Add("Cluster");
                t.Headers(Enumerable.Range(1, k).Select(i => i.ToString()).ToArray());
                for (int a = 0; a < k; a++)
                    t.AddRow((a + 1).ToString(), Enumerable.Range(0, k).Select(b => a == b ? Cell.Empty : Cell.Num(M.Sqrt(Dist2(centers[a], centers[b])), 3)).ToArray());
            }
            if (print.Contains("ANOVA"))
            {
                var t = p.Add(new PivotTable("ANOVA"));
                t.HeaderRow(new HeaderCell("Cluster", 2), new HeaderCell("Error", 2), new HeaderCell(""), new HeaderCell(""));
                t.Headers("Mean Square", "df", "Mean Square", "df", "F", "Sig.");
                double sw = w.Sum();
                int used = Enumerable.Range(0, k).Count(a => assign.Contains(a));
                for (int j = 0; j < vars.Count; j++)
                {
                    double grand = 0, n = 0;
                    for (int i = 0; i < x.Count; i++) if (!double.IsNaN(x[i][j])) { grand += w[i] * x[i][j]; n += w[i]; }
                    grand /= n;
                    double ssb = 0, ssw = 0;
                    for (int a = 0; a < k; a++)
                    {
                        double na = 0, ma = 0;
                        for (int i = 0; i < x.Count; i++) if (assign[i] == a && !double.IsNaN(x[i][j])) { na += w[i]; ma += w[i] * x[i][j]; }
                        if (na == 0) continue;
                        ma /= na;
                        ssb += na * (ma - grand) * (ma - grand);
                        for (int i = 0; i < x.Count; i++) if (assign[i] == a && !double.IsNaN(x[i][j])) ssw += w[i] * (x[i][j] - ma) * (x[i][j] - ma);
                    }
                    double df1 = used - 1, df2 = n - used;
                    double f = ssb / df1 / (ssw / df2);
                    t.AddRow(vars[j].DisplayName, Cell.Num(ssb / df1, 3), Cell.Count(df1), Cell.Num(ssw / df2, 3), Cell.Count(df2), Cell.Num(f, 3),
                        Cell.Sig(df2 > 0 && ssw > 0 ? 1 - FisherSnedecor.CDF(df1, df2, f) : double.NaN));
                }
                t.Footnotes.Add("The F tests should be used only for descriptive purposes because the clusters have been chosen to maximize the differences among cases in different clusters. The observed significance levels are not corrected for this and thus cannot be interpreted as tests of the hypothesis that the cluster means are equal.");
            }
            {
                var t = p.Add(new PivotTable("Number of Cases in each Cluster"));
                t.RowLabelLevels = 2;
                for (int a = 0; a < k; a++)
                {
                    double na = Enumerable.Range(0, x.Count).Where(i => assign[i] == a).Sum(i => w[i]);
                    t.AddRow([a == 0 ? "Cluster" : "", (a + 1).ToString()], Cell.Num(na, 3));
                }
                t.AddRow(["Valid", ""], Cell.Num(w.Sum(), 3)).GroupStart = true;
                t.AddRow(["Missing", ""], Cell.Num(g.Rows.Count - rows.Count, 3));
            }
        });

        var cols = new List<(string, string, double[], int)>();
        if (save.Contains("CLUSTER")) cols.Add((FreeName(ds, "QCL"), "Cluster Number of Case", saveClus, 0));
        if (save.Contains("DISTANCE")) cols.Add((FreeName(ds, "QCL", cols.Count + 1), "Distance of Case from its Classification Cluster Center", saveDist, 5));
        if (cols.Count > 0) SaveColumns(s, "Quick Cluster", cols);
    }

    private static (int A, int B, double Dist) ClosestPair(List<double[]> centers)
    {
        (int, int, double) best = (0, 1, double.PositiveInfinity);
        for (int a = 0; a < centers.Count; a++)
            for (int b = a + 1; b < centers.Count; b++)
            {
                double d = M.Sqrt(Dist2(centers[a], centers[b]));
                if (d < best.Item3) best = (a, b, d);
            }
        return best;
    }

    private static int Nearest(List<double[]> centers, double[] x, Func<double[], double[], double> d2)
    {
        int best = 0;
        double bd = double.PositiveInfinity;
        for (int c = 0; c < centers.Count; c++)
        {
            double d = d2(centers[c], x);
            if (d < bd) { bd = d; best = c; }
        }
        return best;
    }

    private static List<double[]> Means(List<double[]> x, double[] w, int[] assign, int k, int p, List<double[]> previous)
    {
        var sums = Enumerable.Range(0, k).Select(_ => new double[p]).ToList();
        var counts = Enumerable.Range(0, k).Select(_ => new double[p]).ToList();
        for (int i = 0; i < x.Count; i++)
            for (int j = 0; j < p; j++)
                if (!double.IsNaN(x[i][j])) { sums[assign[i]][j] += w[i] * x[i][j]; counts[assign[i]][j] += w[i]; }
        return Enumerable.Range(0, k).Select(a => Enumerable.Range(0, p).Select(j => counts[a][j] > 0 ? sums[a][j] / counts[a][j] : previous[a][j]).ToArray()).ToList();
    }

    // ---- CLUSTER (hierarchical) -----------------------------------------------------------------

    internal enum Linkage { BAverage, WAverage, Single, Complete, Centroid, Median, Ward }

    private static void Cluster(Session s, Command c, OutputProcedure p)
    {
        var ds = s.Dataset;
        var vars = VarList.Resolve(ds, c.VariablesSpec());
        if (vars.Count == 0) throw new SyntaxException("CLUSTER: no variables are specified.");
        RequireNumeric(vars, "CLUSTER");
        var measureTok = c.Sub("MEASURE")?.Tokens.FirstOrDefault(t => t.Kind == TokenKind.Identifier).Text?.ToUpperInvariant() ?? "SEUCLID";
        var methods = Keywords(c, "METHOD");
        if (methods.Count == 0) methods = ["BAVERAGE"];
        if (methods.Count > 1) p.Warn("CLUSTER: only the first method on /METHOD is used.");
        var linkage = methods.First() switch
        {
            "BAVERAGE" or "DEFAULT" => Linkage.BAverage,
            "WAVERAGE" => Linkage.WAverage,
            "SINGLE" => Linkage.Single,
            "COMPLETE" => Linkage.Complete,
            "CENTROID" => Linkage.Centroid,
            "MEDIAN" => Linkage.Median,
            "WARD" => Linkage.Ward,
            var m => throw new SyntaxException($"CLUSTER: method {m} is not known."),
        };
        bool similarity = measureTok is "COSINE" or "CORRELATION";
        Func<double[], double[], double> measure = measureTok switch
        {
            "SEUCLID" => Dist2,
            "EUCLID" => (a, b) => M.Sqrt(Dist2(a, b)),
            "BLOCK" => (a, b) => a.Zip(b, (u, v) => M.Abs(u - v)).Sum(),
            "CHEBYCHEV" => (a, b) => a.Zip(b, (u, v) => M.Abs(u - v)).Max(),
            "COSINE" => (a, b) => a.Zip(b, (u, v) => u * v).Sum() / M.Sqrt(a.Sum(u => u * u) * b.Sum(v => v * v)),
            "CORRELATION" => Pearson,
            _ => throw new SyntaxException($"CLUSTER: measure {measureTok} is not supported. Use SEUCLID, EUCLID, BLOCK, CHEBYCHEV, COSINE or CORRELATION."),
        };
        if (similarity && linkage is Linkage.Centroid or Linkage.Median or Linkage.Ward)
            throw new SyntaxException("CLUSTER: centroid, median and Ward's methods need a distance measure (for example SEUCLID).");
        var printSub = c.Sub("PRINT");
        var print = Keywords(c, "PRINT");
        if (printSub == null) print = ["SCHEDULE"];
        (int Lo, int Hi)? membership = null;
        if (printSub?.Args("CLUSTER") is { Count: > 0 } ca)
        {
            var nums = ca.Where(t => t.Kind == TokenKind.Number).Select(t => (int)t.Number).ToList();
            membership = (nums[0], nums.Count > 1 ? nums[1] : nums[0]);
        }
        var plot = Keywords(c, "PLOT");
        bool dendrogram = plot.Contains("DENDROGRAM");
        foreach (var icicle in plot.Intersect(["VICICLE", "HICICLE"])) p.Warn($"CLUSTER: icicle plots (/PLOT {icicle}) are not supported yet; use DENDROGRAM.");
        (int Lo, int Hi)? saveRange = null;
        if (c.Sub("SAVE")?.Args("CLUSTER") is { Count: > 0 } sa)
        {
            var nums = sa.Where(t => t.Kind == TokenKind.Number).Select(t => (int)t.Number).ToList();
            saveRange = (nums[0], nums.Count > 1 ? nums[1] : nums[0]);
        }
        var idVar = c.Sub("ID")?.Tokens.FirstOrDefault() is { Kind: TokenKind.Identifier } idt ? ds.Find(idt.Text) : null;
        if (c.HasSub("MATRIX")) p.Warn("CLUSTER: /MATRIX is not supported yet; distances are computed from the data.");

        var rows = Listwise(s, s.Groups().SelectMany(g => g.Rows).ToList(), vars);
        int n = rows.Count;
        {
            var t = p.Add(CaseSummary("Case Processing Summary(a)", [("", rows.Count, s.Groups().Sum(g => g.Rows.Count) - rows.Count)], false));
            t.Footnotes.Add($"a. {MeasureName(measureTok)} used");
        }
        if (n < 2) { p.Warn("CLUSTER: at least two cases are needed."); return; }
        if (n > 5000) throw new SyntaxException("CLUSTER: hierarchical clustering is limited to 5,000 cases. Use QUICK CLUSTER for large files.");
        var x = rows.Select(r => vars.Select(v => Num(s, v, r)).ToArray()).ToArray();
        string CaseLabel(int i) => idVar != null ? s.StringValue(idVar, rows[i]).Trim() : (rows[i] + 1).ToString();

        // Proximity matrix; similarities are negated so the algorithm always merges the smallest value.
        var d = new double[n, n];
        for (int a = 0; a < n; a++)
            for (int b = a + 1; b < n; b++)
            {
                double v = measure(x[a], x[b]);
                d[a, b] = d[b, a] = similarity ? -v : v;
            }
        if (print.Contains("DISTANCE"))
        {
            var t = p.Add(new PivotTable("Proximity Matrix"));
            t.CornerLabels.Add("Case");
            t.HeaderRow(new HeaderCell(MeasureName(measureTok), n));
            t.Headers(Enumerable.Range(0, n).Select(CaseLabel).ToArray());
            for (int a = 0; a < n; a++)
                t.AddRow(CaseLabel(a), Enumerable.Range(0, n).Select(b => a == b ? Cell.Num(similarity ? 1 : 0, 3) : Cell.Num(similarity ? -d[a, b] : d[a, b], 3)).ToArray());
            t.Footnotes.Add(similarity ? "This is a similarity matrix" : "This is a dissimilarity matrix");
        }

        var schedule = Agglomerate(d, n, linkage);
        if (similarity) for (int i = 0; i < schedule.Count; i++) schedule[i] = schedule[i] with { Coefficient = -schedule[i].Coefficient };

        if (print.Contains("SCHEDULE"))
        {
            var t = p.Add(new PivotTable("Agglomeration Schedule"));
            t.CornerLabels.Add("Stage");
            t.HeaderRow(new HeaderCell("Cluster Combined", 2), new HeaderCell(""), new HeaderCell("Stage Cluster First Appears", 2), new HeaderCell(""));
            t.Headers("Cluster 1", "Cluster 2", "Coefficients", "Cluster 1", "Cluster 2", "Next Stage");
            for (int i = 0; i < schedule.Count; i++)
            {
                var st = schedule[i];
                t.AddRow((i + 1).ToString(), Cell.Count(st.A + 1), Cell.Count(st.B + 1), Cell.Num(st.Coefficient, 3),
                    Cell.Count(st.FirstA), Cell.Count(st.FirstB), Cell.Count(st.Next));
            }
        }
        if (membership is { } mr)
        {
            int lo = M.Max(1, M.Min(mr.Lo, mr.Hi)), hi = M.Min(n, M.Max(mr.Lo, mr.Hi));
            var t = p.Add(new PivotTable("Cluster Membership"));
            t.CornerLabels.Add("Case");
            if (lo == hi) t.Headers($"{lo} Clusters");
            else t.Headers(Enumerable.Range(lo, hi - lo + 1).Select(k => $"{k} Clusters").ToArray());
            var sol = Enumerable.Range(lo, hi - lo + 1).Select(k => Membership(schedule, n, k)).ToList();
            for (int i = 0; i < n; i++) t.AddRow(CaseLabel(i), sol.Select(m => Cell.Count(m[i])).ToArray());
        }
        if (dendrogram) p.Add(new ChartItem("Dendrogram", Dendrogram(schedule, n, CaseLabel, LinkageName(linkage))));

        if (saveRange is { } sr)
        {
            int lo = M.Max(1, M.Min(sr.Lo, sr.Hi)), hi = M.Min(n, M.Max(sr.Lo, sr.Hi));
            var cols = new List<(string, string, double[], int)>();
            for (int k = lo; k <= hi; k++)
            {
                var m = Membership(schedule, n, k);
                var data = Enumerable.Repeat(double.NaN, ds.CaseCount).ToArray();
                for (int i = 0; i < n; i++) data[rows[i]] = m[i];
                string name = FreeName(ds, $"CLU{k}");
                while (cols.Any(cc => cc.Item1 == name)) name = FreeName(ds, $"CLU{k}", int.Parse(name.Split('_')[1]) + 1);
                cols.Add((name, $"{LinkageName(linkage)}", data, 0));
            }
            SaveColumns(s, "Cluster", cols);
        }
    }

    private static double Pearson(double[] a, double[] b)
    {
        double ma = a.Average(), mb = b.Average(), sab = 0, saa = 0, sbb = 0;
        for (int j = 0; j < a.Length; j++) { sab += (a[j] - ma) * (b[j] - mb); saa += (a[j] - ma) * (a[j] - ma); sbb += (b[j] - mb) * (b[j] - mb); }
        return sab / M.Sqrt(saa * sbb);
    }

    private static string MeasureName(string m) => m switch
    {
        "SEUCLID" => "Squared Euclidean Distance",
        "EUCLID" => "Euclidean Distance",
        "BLOCK" => "Block Distance",
        "CHEBYCHEV" => "Chebychev Distance",
        "COSINE" => "Cosine",
        _ => "Correlation between Vectors of Values",
    };

    private static string LinkageName(Linkage l) => l switch
    {
        Linkage.BAverage => "Average Linkage (Between Groups)",
        Linkage.WAverage => "Average Linkage (Within Group)",
        Linkage.Single => "Single Linkage",
        Linkage.Complete => "Complete Linkage",
        Linkage.Centroid => "Centroid Linkage",
        Linkage.Median => "Median Linkage",
        _ => "Ward Linkage",
    };

    internal sealed record Stage(int A, int B, double Coefficient, int FirstA, int FirstB, int Next);

    /// <summary>
    /// Agglomerative clustering. Clusters keep the number of their lowest case (as SPSS labels them); each stage merges
    /// the pair with the smallest proximity, ties going to the lowest numbers.
    /// </summary>
    internal static List<Stage> Agglomerate(double[,] d0, int n, Linkage linkage)
    {
        var d = (double[,])d0.Clone();
        var size = Enumerable.Repeat(1.0, n).ToArray();
        var within = new double[n];          // WAVERAGE: sum of proximities inside each cluster
        var active = Enumerable.Repeat(true, n).ToArray();
        var lastStage = new int[n];           // stage at which each cluster was last formed (0 = a single case)
        var stages = new List<(int A, int B, double Coef, int FA, int FB)>();
        double wardTotal = 0;
        for (int step = 1; step < n; step++)
        {
            int ba = -1, bb = -1;
            double best = double.PositiveInfinity;
            for (int a = 0; a < n; a++)
            {
                if (!active[a]) continue;
                for (int b = a + 1; b < n; b++)
                {
                    if (!active[b]) continue;
                    double v = linkage == Linkage.WAverage ? (within[a] + within[b] + d[a, b] * size[a] * size[b]) / Pairs(size[a] + size[b]) : d[a, b];
                    if (v < best - 1e-12) { best = v; ba = a; bb = b; }
                }
            }
            double coef = best;
            if (linkage == Linkage.Ward) { wardTotal += d[ba, bb] / 2; coef = wardTotal; }
            stages.Add((ba, bb, coef, lastStage[ba], lastStage[bb]));
            double na = size[ba], nb = size[bb];
            for (int k = 0; k < n; k++)
            {
                if (!active[k] || k == ba || k == bb) continue;
                double nk = size[k], dak = d[ba, k], dbk = d[bb, k], dab = d[ba, bb];
                double nv = linkage switch
                {
                    Linkage.BAverage or Linkage.WAverage => (na * dak + nb * dbk) / (na + nb),
                    Linkage.Single => M.Min(dak, dbk),
                    Linkage.Complete => M.Max(dak, dbk),
                    Linkage.Centroid => (na * dak + nb * dbk) / (na + nb) - na * nb * dab / ((na + nb) * (na + nb)),
                    Linkage.Median => (dak + dbk) / 2 - dab / 4,
                    _ => ((na + nk) * dak + (nb + nk) * dbk - nk * dab) / (na + nb + nk),
                };
                d[ba, k] = d[k, ba] = nv;
            }
            within[ba] += within[bb] + d0Sum(ba, bb);
            size[ba] = na + nb;
            active[bb] = false;
            lastStage[ba] = step;
            double d0Sum(int a, int b) => d[a, b] * na * nb;
        }
        var result = new List<Stage>();
        for (int i = 0; i < stages.Count; i++)
        {
            var st = stages[i];
            int next = 0;
            for (int j = i + 1; j < stages.Count; j++)
                if (stages[j].A == st.A || stages[j].B == st.A) { next = j + 1; break; }
            result.Add(new Stage(st.A, st.B, st.Coef, st.FA, st.FB, next));
        }
        return result;

        static double Pairs(double m) => m * (m - 1) / 2;
    }

    /// <summary>Cluster number (1..k, numbered in order of the first case of each cluster) for a k-cluster solution.</summary>
    internal static int[] Membership(List<Stage> schedule, int n, int k)
    {
        var parent = Enumerable.Range(0, n).ToArray();
        int Find(int i) => parent[i] == i ? i : parent[i] = Find(parent[i]);
        for (int i = 0; i < n - k; i++) parent[Find(schedule[i].B)] = Find(schedule[i].A);
        var labels = new Dictionary<int, int>();
        var m = new int[n];
        for (int i = 0; i < n; i++)
        {
            int root = Find(i);
            if (!labels.TryGetValue(root, out int l)) labels[root] = l = labels.Count + 1;
            m[i] = l;
        }
        return m;
    }

    /// <summary>Dendrogram drawn with line segments, distances rescaled to 0–25 as in SPSS.</summary>
    private static XYChartSpec Dendrogram(List<Stage> schedule, int n, Func<int, string> label, string linkage)
    {
        double min = schedule.Min(st => st.Coefficient), max = schedule.Max(st => st.Coefficient);
        double Scale(double v) => max > min ? 1 + 24 * (v - min) / (max - min) : 25;
        // Leaf order: depth-first through the merge tree so branches do not cross.
        var children = new Dictionary<int, (int L, int R)>();
        var node = Enumerable.Range(0, n).ToArray();   // current tree node of each cluster label
        for (int i = 0; i < schedule.Count; i++)
        {
            int id = n + i;
            children[id] = (node[schedule[i].A], node[schedule[i].B]);
            node[schedule[i].A] = id;
        }
        var order = new List<int>();
        void Walk(int id) { if (id < n) order.Add(id); else { Walk(children[id].L); Walk(children[id].R); } }
        Walk(n + schedule.Count - 1);
        var y = new Dictionary<int, double>();
        var x = new Dictionary<int, double>();
        for (int i = 0; i < order.Count; i++) { y[order[i]] = order.Count - i; x[order[i]] = 0; }
        var series = new List<XYSeries>();
        for (int i = 0; i < schedule.Count; i++)
        {
            int id = n + i;
            var (l, r) = children[id];
            double h = Scale(schedule[i].Coefficient);
            series.Add(new XYSeries("", [x[l], h, h, x[r]], [y[l], y[l], y[r], y[r]]));
            x[id] = h;
            y[id] = (y[l] + y[r]) / 2;
        }
        return new XYChartSpec(series)
        {
            Title = $"Dendrogram using {linkage}",
            XLabel = "Rescaled Distance Cluster Combine",
            HideLegend = true,
            YTicks = order.Select((leaf, i) => ((double)(order.Count - i), label(leaf))).ToList(),
        };
    }

    // ---- DISCRIMINANT ---------------------------------------------------------------------------

    private static void Discriminant(Session s, Command c, OutputProcedure p)
    {
        var ds = s.Dataset;
        var groupsSub = c.Sub("GROUPS") ?? throw new SyntaxException("DISCRIMINANT: /GROUPS=variable(min,max) is required.");
        var gTok = groupsSub.Tokens;
        var gVar = ds.Find(gTok.FirstOrDefault().Text ?? "") ?? throw new SyntaxException("DISCRIMINANT: the grouping variable does not exist.");
        if (gVar.IsString) throw new SyntaxException("DISCRIMINANT: the grouping variable must be numeric.");
        var range = groupsSub.Args(gVar.Name)?.Where(t => t.Kind == TokenKind.Number).Select(t => t.Number).ToList();
        if (range is not { Count: 2 }) throw new SyntaxException($"DISCRIMINANT: expected /GROUPS={gVar.Name}(min,max).");
        double gMin = range[0], gMax = range[1];
        var vars = VarList.Resolve(ds, c.Sub("VARIABLES")?.Tokens ?? []);
        if (c.Sub("ANALYSIS") is { } an && !an.Has("ALL")) vars = VarList.Resolve(ds, an.Tokens);
        if (vars.Count == 0) throw new SyntaxException("DISCRIMINANT: /VARIABLES is required.");
        RequireNumeric(vars, "DISCRIMINANT");
        var method = c.Sub("METHOD")?.Tokens.FirstOrDefault().Text?.ToUpperInvariant() ?? "DIRECT";
        if (method != "DIRECT") p.Warn($"DISCRIMINANT: stepwise selection (/METHOD={method}) is not supported yet; all variables are entered together.");
        var stats = Keywords(c, "STATISTICS");
        if (stats.Contains("ALL")) stats.UnionWith(["MEAN", "STDDEV", "UNIVF", "BOXM", "COEFF", "RAW", "TABLE", "CORR", "COV", "GCOV", "TCOV"]);
        foreach (var u in stats.Intersect(["FPAIR", "CROSSVALID"])) p.Warn($"DISCRIMINANT: /STATISTICS={u} is not supported yet.");
        var priorsTok = c.Sub("PRIORS")?.Tokens.FirstOrDefault().Text?.ToUpperInvariant() ?? "EQUAL";
        var save = Keywords(c, "SAVE");
        if (c.Sub("CLASSIFY")?.Has("SEPARATE") == true) p.Warn("DISCRIMINANT: separate-groups covariance classification is not supported yet; the pooled matrix is used.");
        if (c.HasSub("PLOT")) foreach (var pl in Keywords(c, "PLOT")) if (pl != "NONE") p.Warn($"DISCRIMINANT: /PLOT={pl} is not supported yet.");

        bool InRange(int r) => !s.IsMissing(gVar, r) && Num(s, gVar, r) >= gMin && Num(s, gVar, r) <= gMax && Num(s, gVar, r) == M.Floor(Num(s, gVar, r));
        var all = s.Groups().SelectMany(g => g.Rows).ToList();
        var rows = all.Where(r => InRange(r) && vars.All(v => !s.IsMissing(v, r))).ToList();
        int pv = vars.Count;
        var groupVals = rows.Select(r => Num(s, gVar, r)).Distinct().OrderBy(v => v).ToList();
        int g = groupVals.Count;

        {
            double outRange = all.Where(r => !s.IsMissing(gVar, r) && !InRange(r)).Sum(s.Weight);
            double missGroup = all.Where(r => s.IsMissing(gVar, r)).Sum(s.Weight);
            double missVar = all.Where(r => InRange(r) && vars.Any(v => s.IsMissing(v, r))).Sum(s.Weight);
            double valid = rows.Sum(s.Weight), total = all.Sum(s.Weight);
            var t = p.Add(new PivotTable("Analysis Case Processing Summary") { RowLabelLevels = 2 });
            t.CornerLabels.AddRange(["Unweighted Cases", ""]);
            t.Headers("N", "Percent");
            t.AddRow(["Valid", ""], Cell.Count(valid), Pct(valid, total));
            var r1 = t.AddRow(["Excluded", "Missing or out-of-range group codes"], Cell.Count(outRange + missGroup), Pct(outRange + missGroup, total));
            r1.GroupStart = true;
            t.AddRow(["", "At least one missing discriminating variable"], Cell.Count(missVar), Pct(missVar, total));
            t.AddRow(["", "Total"], Cell.Count(outRange + missGroup + missVar), Pct(outRange + missGroup + missVar, total));
            t.AddRow(["Total", ""], Cell.Count(total), Pct(total, total)).GroupStart = true;
        }
        if (g < 2) { p.Warn("DISCRIMINANT: fewer than two non-empty groups. No functions can be computed."); return; }

        var w = rows.Select(s.Weight).ToArray();
        var X = rows.Select(r => vars.Select(v => Num(s, v, r)).ToArray()).ToArray();
        var gi = rows.Select(r => groupVals.IndexOf(Num(s, gVar, r))).ToArray();
        double n = w.Sum();
        var ng = new double[g];
        var means = new double[g, pv];
        var grand = new double[pv];
        for (int i = 0; i < X.Length; i++)
        {
            ng[gi[i]] += w[i];
            for (int j = 0; j < pv; j++) { means[gi[i], j] += w[i] * X[i][j]; grand[j] += w[i] * X[i][j]; }
        }
        for (int a = 0; a < g; a++) for (int j = 0; j < pv; j++) means[a, j] /= ng[a];
        for (int j = 0; j < pv; j++) grand[j] /= n;
        var W = Matrix<double>.Build.Dense(pv, pv);
        var T = Matrix<double>.Build.Dense(pv, pv);
        var Sg = Enumerable.Range(0, g).Select(_ => Matrix<double>.Build.Dense(pv, pv)).ToArray();
        for (int i = 0; i < X.Length; i++)
            for (int a = 0; a < pv; a++)
                for (int b = 0; b < pv; b++)
                {
                    double dw = w[i] * (X[i][a] - means[gi[i], a]) * (X[i][b] - means[gi[i], b]);
                    W[a, b] += dw;
                    Sg[gi[i]][a, b] += dw;
                    T[a, b] += w[i] * (X[i][a] - grand[a]) * (X[i][b] - grand[b]);
                }
        var B = T - W;
        double dfw = n - g;
        var Sw = W / dfw;
        string GroupLabel(int a) => Session.FormatValue(gVar, groupVals[a]);

        if (stats.Contains("MEAN") || stats.Contains("STDDEV"))
        {
            var t = p.Add(new PivotTable("Group Statistics") { RowLabelLevels = 2 });
            t.CornerLabels.AddRange([gVar.DisplayName, ""]);
            t.HeaderRow(new HeaderCell(""), new HeaderCell(""), new HeaderCell("Valid N (listwise)", 2));
            t.Headers("Mean", "Std. Deviation", "Unweighted", "Weighted");
            for (int a = 0; a <= g; a++)
            {
                for (int j = 0; j < pv; j++)
                {
                    var idx = Enumerable.Range(0, X.Length).Where(i => a == g || gi[i] == a).ToList();
                    var mo = new Moments();
                    foreach (int i in idx) mo.Add(X[i][j], w[i]);
                    var row = t.AddRow([j == 0 ? (a == g ? "Total" : GroupLabel(a)) : "", vars[j].DisplayName],
                        Cell.Num(mo.Mean, Dec(vars[j], 4)), Cell.Num(mo.StdDev, Dec(vars[j], 5)), Cell.Count(idx.Count), Cell.Num(mo.W, 3));
                    row.GroupStart = j == 0;
                }
            }
        }
        if (stats.Contains("UNIVF"))
        {
            var t = p.Add(new PivotTable("Tests of Equality of Group Means"));
            t.Headers("Wilks' Lambda", "F", "df1", "df2", "Sig.");
            for (int j = 0; j < pv; j++)
            {
                double lam = W[j, j] / T[j, j];
                double f = (B[j, j] / (g - 1)) / (W[j, j] / dfw);
                t.AddRow(vars[j].DisplayName, Cell.Num(lam, 3), Cell.Num(f, 3), Cell.Count(g - 1), Cell.Count(dfw), Cell.Sig(1 - FisherSnedecor.CDF(g - 1, dfw, f)));
            }
        }
        if (stats.Contains("CORR") || stats.Contains("COV"))
        {
            var t = p.Add(new PivotTable("Pooled Within-Groups Matrices") { RowLabelLevels = 2 });
            t.Headers(vars.Select(v => v.DisplayName).ToArray());
            void Block(string name, Func<int, int, double> f, int dec)
            {
                for (int a = 0; a < pv; a++)
                    t.AddRow([a == 0 ? name : "", vars[a].DisplayName], Enumerable.Range(0, pv).Select(b => Cell.Num(f(a, b), dec)).ToArray()).GroupStart = a == 0;
            }
            if (stats.Contains("COV")) Block("Covariance", (a, b) => Sw[a, b], 3);
            if (stats.Contains("CORR")) Block("Correlation", (a, b) => Sw[a, b] / M.Sqrt(Sw[a, a] * Sw[b, b]), 3);
            if (stats.Contains("COV")) t.Footnotes.Add($"a. The covariance matrix has {dfw:0} degrees of freedom.");
        }
        if (stats.Contains("BOXM")) BoxM(p, Sg, ng, Sw, dfw, g, pv, GroupLabel);

        // Canonical functions: eigenvectors of W⁻¹B through the Cholesky factor of W.
        int m = M.Min(g - 1, pv);
        Matrix<double> L;
        try { L = W.Cholesky().Factor; }
        catch (Exception) { p.Warn("DISCRIMINANT: the pooled within-groups matrix is singular (a variable may be constant or redundant). No functions were computed."); return; }
        var Li = L.Inverse();
        var A = Li * B * Li.Transpose();
        A = (A + A.Transpose()) / 2;
        var evd = A.Evd(MathNet.Numerics.LinearAlgebra.Symmetricity.Symmetric);
        var order = Enumerable.Range(0, pv).OrderByDescending(i => evd.EigenValues[i].Real).Take(m).ToList();
        var lambda = order.Select(i => M.Max(evd.EigenValues[i].Real, 0)).ToArray();
        var V = Matrix<double>.Build.Dense(pv, m);
        for (int f = 0; f < m; f++)
        {
            var v = Li.Transpose() * evd.EigenVectors.Column(order[f]);
            double scale = M.Sqrt(v * Sw * v);
            v /= scale;
            // Sign: the largest standardized coefficient is positive.
            var std = Enumerable.Range(0, pv).Select(j => v[j] * M.Sqrt(Sw[j, j])).ToArray();
            if (std[Array.IndexOf(std.Select(M.Abs).ToArray(), std.Select(M.Abs).Max())] < 0) v = -v;
            V.SetColumn(f, v);
        }
        var constant = Enumerable.Range(0, m).Select(f => -Enumerable.Range(0, pv).Sum(j => V[j, f] * grand[j])).ToArray();

        p.Add(new OutputText("Summary", "Summary of Canonical Discriminant Functions", OutputTextKind.Note));
        {
            var t = p.Add(new PivotTable("Eigenvalues"));
            t.CornerLabels.Add("Function");
            t.Headers("Eigenvalue", "% of Variance", "Cumulative %", "Canonical Correlation");
            double sum = lambda.Sum(), cum = 0;
            for (int f = 0; f < m; f++)
            {
                cum += lambda[f];
                t.AddRow($"{f + 1}(a)", Cell.Num(lambda[f], 3), Cell.Num(100 * lambda[f] / sum, 1), Cell.Num(100 * cum / sum, 1), Cell.Num(M.Sqrt(lambda[f] / (1 + lambda[f])), 3));
            }
            t.Footnotes.Add($"a. First {m} canonical discriminant functions were used in the analysis.");
        }
        {
            var t = p.Add(new PivotTable("Wilks' Lambda"));
            t.CornerLabels.Add("Test of Function(s)");
            t.Headers("Wilks' Lambda", "Chi-square", "df", "Sig.");
            for (int k = 0; k < m; k++)
            {
                double lam = 1;
                for (int f = k; f < m; f++) lam /= 1 + lambda[f];
                double chi = -(n - 1 - (pv + g) / 2.0) * M.Log(lam);
                double df = (pv - k) * (g - k - 1);
                t.AddRow(k == m - 1 ? $"{k + 1}" : $"{k + 1} through {m}", Cell.Num(lam, 3), Cell.Num(chi, 3), Cell.Count(df), Cell.Sig(1 - ChiSquared.CDF(df, chi)));
            }
        }
        {
            var t = p.Add(new PivotTable("Standardized Canonical Discriminant Function Coefficients"));
            t.HeaderRow(new HeaderCell("Function", m));
            t.Headers(Enumerable.Range(1, m).Select(f => f.ToString()).ToArray());
            for (int j = 0; j < pv; j++) t.AddRow(vars[j].DisplayName, Enumerable.Range(0, m).Select(f => Cell.Num(V[j, f] * M.Sqrt(Sw[j, j]), 3)).ToArray());
        }
        {
            // Pooled within-groups correlations between variables and functions, ordered by largest absolute correlation.
            var r = Matrix<double>.Build.Dense(pv, m, (j, f) => (Sw * V.Column(f))[j] / M.Sqrt(Sw[j, j]));
            var best = Enumerable.Range(0, pv).Select(j => Enumerable.Range(0, m).OrderByDescending(f => M.Abs(r[j, f])).First()).ToArray();
            var ord = Enumerable.Range(0, pv).OrderBy(j => best[j]).ThenByDescending(j => M.Abs(r[j, best[j]])).ToList();
            var t = p.Add(new PivotTable("Structure Matrix"));
            t.HeaderRow(new HeaderCell("Function", m));
            t.Headers(Enumerable.Range(1, m).Select(f => f.ToString()).ToArray());
            foreach (int j in ord) t.AddRow(vars[j].DisplayName, Enumerable.Range(0, m).Select(f => Cell.Num(r[j, f], 3).WithMarker(m > 1 && f == best[j] ? "*" : "")).ToArray());
            t.Footnotes.Add("Pooled within-groups correlations between discriminating variables and standardized canonical discriminant functions. Variables ordered by absolute size of correlation within function.");
            if (m > 1) t.Footnotes.Add("*. Largest absolute correlation between each variable and any discriminant function");
        }
        if (stats.Contains("RAW"))
        {
            var t = p.Add(new PivotTable("Canonical Discriminant Function Coefficients"));
            t.HeaderRow(new HeaderCell("Function", m));
            t.Headers(Enumerable.Range(1, m).Select(f => f.ToString()).ToArray());
            for (int j = 0; j < pv; j++) t.AddRow(vars[j].DisplayName, Enumerable.Range(0, m).Select(f => Cell.Num(V[j, f], 3)).ToArray());
            t.AddRow("(Constant)", constant.Select(v => Cell.Num(v, 3)).ToArray());
            t.Footnotes.Add("Unstandardized coefficients");
        }
        var centroid = new double[g, m];
        for (int a = 0; a < g; a++) for (int f = 0; f < m; f++) centroid[a, f] = constant[f] + Enumerable.Range(0, pv).Sum(j => V[j, f] * means[a, j]);
        {
            var t = p.Add(new PivotTable("Functions at Group Centroids"));
            t.CornerLabels.Add(gVar.DisplayName);
            t.HeaderRow(new HeaderCell("Function", m));
            t.Headers(Enumerable.Range(1, m).Select(f => f.ToString()).ToArray());
            for (int a = 0; a < g; a++) t.AddRow(GroupLabel(a), Enumerable.Range(0, m).Select(f => Cell.Num(centroid[a, f], 3)).ToArray());
            t.Footnotes.Add("Unstandardized canonical discriminant functions evaluated at group means");
        }

        // Classification.
        var priors = priorsTok == "SIZE" ? ng.Select(v => v / n).ToArray() : Enumerable.Repeat(1.0 / g, g).ToArray();
        if (priorsTok is not ("EQUAL" or "SIZE"))
        {
            var given = c.Sub("PRIORS")!.Tokens.Where(t => t.Kind == TokenKind.Number).Select(t => t.Number).ToArray();
            if (given.Length == g) priors = given.Select(v => v / given.Sum()).ToArray();
            else p.Warn("DISCRIMINANT: /PRIORS needs one value per group; equal priors are used.");
        }
        {
            var t = p.Add(new PivotTable("Prior Probabilities for Groups"));
            t.CornerLabels.Add(gVar.DisplayName);
            t.HeaderRow(new HeaderCell(""), new HeaderCell("Cases Used in Analysis", 2));
            t.Headers("Prior", "Unweighted", "Weighted");
            for (int a = 0; a < g; a++) t.AddRow(GroupLabel(a), Cell.Num(priors[a], 3), Cell.Count(gi.Count(v => v == a)), Cell.Num(ng[a], 3));
            t.AddRow("Total", Cell.Num(priors.Sum(), 3), Cell.Count(X.Length), Cell.Num(n, 3)).GroupStart = true;
        }
        var SwInv = Sw.Inverse();
        var fisher = Enumerable.Range(0, g).Select(a => SwInv * Vector<double>.Build.Dense(pv, j => means[a, j])).ToArray();
        var fisherConst = Enumerable.Range(0, g).Select(a => -0.5 * fisher[a].DotProduct(Vector<double>.Build.Dense(pv, j => means[a, j])) + M.Log(priors[a])).ToArray();
        if (stats.Contains("COEFF"))
        {
            var t = p.Add(new PivotTable("Classification Function Coefficients"));
            t.HeaderRow(new HeaderCell(gVar.DisplayName, g));
            t.Headers(Enumerable.Range(0, g).Select(GroupLabel).ToArray());
            for (int j = 0; j < pv; j++) t.AddRow(vars[j].DisplayName, Enumerable.Range(0, g).Select(a => Cell.Num(fisher[a][j], 3)).ToArray());
            t.AddRow("(Constant)", fisherConst.Select(v => Cell.Num(v, 3)).ToArray());
            t.Footnotes.Add("Fisher's linear discriminant functions");
        }

        // Every in-range case with complete predictors is classified (also the ones with group codes out of range).
        var classRows = all.Where(r => vars.All(v => !s.IsMissing(v, r))).ToList();
        var predicted = new Dictionary<int, (int Group, double[] Post, double[] Score)>();
        foreach (int r in classRows)
        {
            var xv = Vector<double>.Build.Dense(pv, j => Num(s, vars[j], r));
            var scoresF = Enumerable.Range(0, g).Select(a => fisher[a].DotProduct(xv) + fisherConst[a]).ToArray();
            double mx = scoresF.Max();
            var post = scoresF.Select(v => M.Exp(v - mx)).ToArray();
            double sp = post.Sum();
            for (int a = 0; a < g; a++) post[a] /= sp;
            int best = Array.IndexOf(post, post.Max());
            var sc = Enumerable.Range(0, m).Select(f => constant[f] + Enumerable.Range(0, pv).Sum(j => V[j, f] * xv[j])).ToArray();
            predicted[r] = (best, post, sc);
        }
        {
            var counts = new double[g, g];
            var ungrouped = new double[g];
            foreach (var (r, pr) in predicted)
            {
                if (InRange(r) && groupVals.Contains(Num(s, gVar, r))) counts[groupVals.IndexOf(Num(s, gVar, r)), pr.Group] += s.Weight(r);
                else ungrouped[pr.Group] += s.Weight(r);
            }
            var t = p.Add(new PivotTable("Classification Results(a)") { RowLabelLevels = 3 });
            t.CornerLabels.AddRange(["", "", gVar.DisplayName]);
            t.HeaderRow(new HeaderCell("Predicted Group Membership", g), new HeaderCell(""));
            t.Headers([.. Enumerable.Range(0, g).Select(GroupLabel), "Total"]);
            bool hasUngrouped = ungrouped.Sum() > 0;
            for (int pass = 0; pass < 2; pass++)
            {
                for (int a = 0; a <= g; a++)
                {
                    if (a == g && !hasUngrouped) continue;
                    double rowTotal = a < g ? Enumerable.Range(0, g).Sum(b => counts[a, b]) : ungrouped.Sum();
                    var cells = Enumerable.Range(0, g).Select(b =>
                    {
                        double v = a < g ? counts[a, b] : ungrouped[b];
                        return pass == 0 ? Cell.Count(v) : Cell.Num(rowTotal > 0 ? 100 * v / rowTotal : double.NaN, 1);
                    }).Append(pass == 0 ? Cell.Count(rowTotal) : Cell.Num(100, 1)).ToArray();
                    var row = t.AddRow([pass == 0 && a == 0 ? "Original" : "", a == 0 ? (pass == 0 ? "Count" : "%") : "", a < g ? GroupLabel(a) : "Ungrouped cases"], cells);
                    row.GroupStart = a == 0;
                }
            }
            double correct = Enumerable.Range(0, g).Sum(a => counts[a, a]), totalGrouped = Enumerable.Range(0, g).Sum(a => Enumerable.Range(0, g).Sum(b => counts[a, b]));
            t.Footnotes.Add($"a. {100 * correct / totalGrouped:0.0}% of original grouped cases correctly classified.");
        }

        if (save.Count > 0)
        {
            var cols = new List<(string, string, double[], int)>();
            if (save.Contains("CLASS"))
            {
                var data = Enumerable.Repeat(double.NaN, ds.CaseCount).ToArray();
                foreach (var (r, pr) in predicted) data[r] = groupVals[pr.Group];
                cols.Add((FreeName(ds, "Dis"), "Predicted Group for Analysis 1", data, 0));
            }
            if (save.Contains("SCORES"))
                for (int f = 0; f < m; f++)
                {
                    var data = Enumerable.Repeat(double.NaN, ds.CaseCount).ToArray();
                    foreach (var (r, pr) in predicted) data[r] = pr.Score[f];
                    cols.Add((FreeName(ds, $"Dis{f + 1}"), $"Discriminant Scores from Function {f + 1} for Analysis 1", data, 5));
                }
            if (save.Contains("PROBS"))
                for (int a = 0; a < g; a++)
                {
                    var data = Enumerable.Repeat(double.NaN, ds.CaseCount).ToArray();
                    foreach (var (r, pr) in predicted) data[r] = pr.Post[a];
                    string stem = $"Dis{a + 1}";
                    string name = FreeName(ds, stem, 2);
                    while (cols.Any(cc => cc.Item1 == name)) name = FreeName(ds, stem, int.Parse(name.Split('_')[1]) + 1);
                    cols.Add((name, $"Probabilities of Membership in Group {GroupLabel(a)} for Analysis 1", data, 5));
                }
            SaveColumns(s, "Discriminant", cols);
        }
    }

    private static void BoxM(OutputProcedure p, Matrix<double>[] sscp, double[] ng, Matrix<double> Sw, double dfw, int g, int pv, Func<int, string> label)
    {
        var logDet = new double[g];
        var t1 = p.Add(new PivotTable("Log Determinants"));
        t1.Headers("Rank", "Log Determinant");
        double mStat = dfw * M.Log(Sw.Determinant());
        double sumInv = 0, sumInv2 = 0;
        bool ok = true;
        for (int a = 0; a < g; a++)
        {
            double df = ng[a] - 1;
            if (df < pv) { ok = false; t1.AddRow(label(a), Cell.Of("."), Cell.Of(".")); continue; }
            var S = sscp[a] / df;
            double det = S.Determinant();
            logDet[a] = det > 0 ? M.Log(det) : double.NaN;
            t1.AddRow(label(a), Cell.Count(pv), Cell.Num(logDet[a], 3));
            mStat -= df * logDet[a];
            sumInv += 1 / df;
            sumInv2 += 1 / (df * df);
        }
        t1.AddRow("Pooled within-groups", Cell.Count(pv), Cell.Num(M.Log(Sw.Determinant()), 3)).GroupStart = true;
        t1.Footnotes.Add("The ranks and natural logarithms of determinants printed are those of the group covariance matrices.");
        var t = p.Add(new PivotTable("Test Results"));
        if (!ok || double.IsNaN(mStat)) { t.AddRow("Box's M", Cell.Of(".")); t.Footnotes.Add("Box's M cannot be computed: a group has too few cases or a singular covariance matrix."); return; }
        double c1 = (sumInv - 1 / dfw) * (2.0 * pv * pv + 3 * pv - 1) / (6.0 * (pv + 1) * (g - 1));
        double c2 = (sumInv2 - 1 / (dfw * dfw)) * (pv - 1.0) * (pv + 2) / (6.0 * (g - 1));
        double df1 = (g - 1) * pv * (pv + 1) / 2.0;
        double df2, f;
        if (c2 - c1 * c1 > 0)
        {
            df2 = (df1 + 2) / (c2 - c1 * c1);
            double b = df1 / (1 - c1 - df1 / df2);
            f = mStat / b;
        }
        else
        {
            df2 = (df1 + 2) / (c1 * c1 - c2);
            double b = df2 / (1 - c1 + 2 / df2);
            f = df2 * mStat / (df1 * (b - mStat));
        }
        t.RowLabelLevels = 2;
        t.Headers("");
        t.AddRow(["Box's M", ""], Cell.Num(mStat, 3));
        t.AddRow(["F", "Approx."], Cell.Num(f, 3));
        t.AddRow(["", "df1"], Cell.Count(df1));
        t.AddRow(["", "df2"], Cell.Num(df2, 3));
        t.AddRow(["", "Sig."], Cell.Sig(1 - FisherSnedecor.CDF(df1, df2, f)));
        t.Footnotes.Add("Tests null hypothesis of equal population covariance matrices.");
    }
}
