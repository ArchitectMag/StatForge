using MathNet.Numerics.Distributions;
using MathNet.Numerics.LinearAlgebra;
using StatForge.Core.Data;
using StatForge.Core.Output;
using StatForge.Stats.Syntax;
using static StatForge.Stats.Commands.ProcUtil;
using M = System.Math;

namespace StatForge.Stats.Commands;

/// <summary>
/// MULTIPLE CORRESPONDENCE (homogeneity analysis). Object scores solve the generalized eigenproblem
/// Σ_j w_j G_j D_j⁻¹ G_j' x = λ M x (M: number of active, nonmissing variables per object), which is what the
/// alternating least squares of HOMALS converges to; categories are the centroids of the object scores.
/// Missing values can be passive, imputed (mode or extra category) or listwise; supplementary objects and variables
/// are projected into the solution.
/// </summary>
public static class MultipleCorrespondence
{
    public static void RegisterAll() => Session.Register("MULTIPLE CORRESPONDENCE", "Multiple Correspondence Analysis", Run);

    private const string Proc = "MULTIPLE CORRESPONDENCE";

    private enum Miss { Passive, Active, Listwise }

    private sealed class Var(Variable v, double weight)
    {
        public Variable V { get; } = v;
        public double Weight { get; set; } = weight;
        public bool Supplementary { get; set; }
        public Miss Missing { get; set; } = Miss.Passive;
        public bool ExtraCat { get; set; }
        /// <summary>Category per object (−1: missing).</summary>
        public int[] Codes { get; set; } = [];
        public List<string> Labels { get; } = [];
        public int K => Labels.Count;
        public double[] Freq { get; set; } = [];
        public int Mode { get; set; }
        /// <summary>Centroids per category and dimension (from the active objects).</summary>
        public double[,] Y { get; set; } = new double[0, 0];
        public double[] Discrim { get; set; } = [];
    }

    private static void Run(Session s, Command c, OutputProcedure p)
    {
        var ds = s.Dataset;
        var vtoks = c.Sub("VARIABLES")?.Tokens ?? c.VariablesSpec();
        if (vtoks.Count > 0 && vtoks[0].Is("VARIABLES") && s.Dataset.Find("VARIABLES") == null) vtoks = vtoks.Skip(1).ToList();
        var all = VarList.Resolve(ds, vtoks.Where(t => !t.IsPunct("=")).ToList());
        if (all.Count == 0) throw new SyntaxException($"{Proc}: /VARIABLES is required.");
        var ana = c.Sub("ANALYSIS") ?? throw new SyntaxException($"{Proc}: /ANALYSIS is required.");
        var vars = ParseAnalysis(ana.Tokens, all);
        if (vars.Count < 2) throw new SyntaxException($"{Proc}: at least two analysis variables are required.");

        if (c.Sub("CONFIGURATION") is { } conf)
        {
            if (conf.Has("FIXED")) throw new SyntaxException($"{Proc}: CONFIGURATION=FIXED is not supported.");
            p.Warn($"{Proc}: an initial configuration is not needed (the solution is computed directly) and was ignored.");
        }
        var supObjects = new HashSet<int>();
        if (c.Sub("SUPPLEMENTARY") is { } sup)
        {
            if (sup.Args("OBJECT") is { } ob)
                for (int i = 0; i < ob.Count; i++)
                {
                    if (ob[i].Kind != TokenKind.Number) continue;
                    int a = (int)ob[i].Number, b = a;
                    if (i + 2 < ob.Count && ob[i + 1].Is("TO") && ob[i + 2].Kind == TokenKind.Number) { b = (int)ob[i + 2].Number; i += 2; }
                    for (int k = a; k <= b; k++) supObjects.Add(k);
                }
            if (sup.Args("VARIABLE") is { } sv)
                foreach (var v in ResolveIn(sv, vars.Select(x => x.V).ToList()))
                {
                    var x = vars.First(q => q.V == v);
                    x.Supplementary = true;
                    x.Weight = 1;
                }
        }
        if (vars.Count(v => !v.Supplementary) < 2) throw new SyntaxException($"{Proc}: at least two active (not supplementary) variables are required.");
        if (c.Sub("MISSING") is { } ms) ParseMissing(ms.Tokens, vars);
        if (vars.Any(v => v.Supplementary && v.Missing == Miss.Listwise)) throw new SyntaxException($"{Proc}: LISTWISE cannot be used for supplementary variables.");

        int dim = (int)(c.Sub("DIMENSION")?.Tokens.FirstOrDefault(t => t.Kind == TokenKind.Number).Number ?? 2);
        if (dim < 1) throw new SyntaxException($"{Proc}: DIMENSION must be at least 1.");
        double q = -1;
        string normName = "Variable Principal";
        if (c.Sub("NORMALIZATION") is { } nz && nz.Tokens.FirstOrDefault(t => !t.IsPunct("=")) is { } nt)
        {
            if (nt.Kind == TokenKind.Number || nt.IsPunct("-"))
            {
                var nums = nz.Tokens.Where(t => !t.IsPunct("=")).ToList();
                q = nums[0].IsPunct("-") ? -nums[1].Number : nums[0].Number;
                if (q < -1 || q > 1) throw new SyntaxException($"{Proc}: a NORMALIZATION value must be between -1 and 1.");
                normName = $"Normalization {q:0.###}";
            }
            else
                (q, normName) = nt.Text.ToUpperInvariant() switch
                {
                    "VPRINCIPAL" => (-1.0, "Variable Principal"),
                    "OPRINCIPAL" => (1.0, "Object Principal"),
                    "SYMMETRICAL" => (0.0, "Symmetrical"),
                    "INDEPENDENT" => (double.NaN, "Independent"),
                    _ => throw new SyntaxException($"{Proc}: unknown NORMALIZATION {nt.Text}."),
                };
        }
        int maxIter = (int)(c.Sub("MAXITER")?.Tokens.FirstOrDefault(t => t.Kind == TokenKind.Number).Number ?? 100);
        double crit = c.Sub("CRITITER")?.Tokens.FirstOrDefault(t => t.Kind == TokenKind.Number).Number ?? 1e-5;
        if (c.HasSub("OUTFILE")) p.Warn($"{Proc}: /OUTFILE is not supported; use /SAVE to add the results to the active dataset.");

        // PRINT: default DESCRIP DISCRIM CORR; NONE keeps only what follows it.
        var print = new Dictionary<string, List<Token>?>(StringComparer.OrdinalIgnoreCase) { ["DESCRIP"] = null, ["DISCRIM"] = null, ["CORR"] = null };
        if (c.Sub("PRINT") is { } pr && pr.Tokens.Count > 0)
        {
            print.Clear();
            var t = pr.Tokens.Where(x => !x.IsPunct("=")).ToList();
            for (int i = 0; i < t.Count; i++)
            {
                string k = t[i].Text.ToUpperInvariant();
                List<Token>? args = null;
                if (i + 1 < t.Count && t[i + 1].IsPunct("("))
                {
                    int depth = 0, j = i + 1;
                    args = [];
                    for (; j < t.Count; j++)
                    {
                        if (t[j].IsPunct("(")) { if (depth++ > 0) args.Add(t[j]); continue; }
                        if (t[j].IsPunct(")")) { if (--depth == 0) break; args.Add(t[j]); continue; }
                        args.Add(t[j]);
                    }
                    i = j;
                }
                if (k == "NONE") { print.Clear(); continue; }
                if (k is not ("DESCRIP" or "DISCRIM" or "QUANT" or "HISTORY" or "CORR" or "OCORR" or "OBJECT")) throw new SyntaxException($"{Proc}: unknown /PRINT keyword {t[i].Text}.");
                print[k] = args;
            }
        }
        var plot = new Dictionary<string, List<Token>?>(StringComparer.OrdinalIgnoreCase) { ["OBJECT"] = null, ["DISCRIM"] = null };
        if (c.Sub("PLOT") is { } pl && pl.Tokens.Count > 0)
        {
            plot.Clear();
            var t = pl.Tokens.Where(x => !x.IsPunct("=")).ToList();
            for (int i = 0; i < t.Count; i++)
            {
                if (t[i].Kind != TokenKind.Identifier) continue;
                string k = t[i].Text.ToUpperInvariant();
                List<Token>? args = null;
                if (i + 1 < t.Count && t[i + 1].IsPunct("("))
                {
                    int depth = 0, j = i + 1;
                    args = [];
                    for (; j < t.Count; j++)
                    {
                        if (t[j].IsPunct("(")) { if (depth++ > 0) args.Add(t[j]); continue; }
                        if (t[j].IsPunct(")")) { if (--depth == 0) break; args.Add(t[j]); continue; }
                        args.Add(t[j]);
                    }
                    i = j;
                }
                if (k == "NONE") { plot.Clear(); continue; }
                if (k is "BIPLOT" or "RESID" or "TRANS" or "NDIM") { p.Warn($"{Proc}: /PLOT {k} is not supported."); continue; }
                plot[k] = args;
            }
        }

        var groupRows = s.Groups();
        foreach (var g in groupRows)
        {
            if (g.Label != "") p.Add(new OutputText("Split", g.Label, OutputTextKind.Note));
            Analyze(s, c, p, g.Rows.ToList(), vars, supObjects, dim, q, normName, maxIter, crit, print, plot);
        }
    }

    // ================================================================ parsing

    /// <summary>ANALYSIS: variables (TO in the order of VARIABLES) with optional (WEIGHT=n) after a variable or list.</summary>
    private static List<Var> ParseAnalysis(List<Token> toks, List<Variable> all)
    {
        var result = new List<Var>();
        var pending = new List<Variable>();
        var t = toks.SkipWhile(x => x.IsPunct("=")).ToList();
        for (int i = 0; i < t.Count; i++)
        {
            if (t[i].IsPunct("("))
            {
                int close = t.FindIndex(i, x => x.IsPunct(")"));
                var inner = t.Skip(i + 1).Take(close - i - 1).ToList();
                double w = KeyValues.Number(inner, "WEIGHT") ?? 1;
                if (w <= 0) throw new SyntaxException($"{Proc}: a variable weight must be positive.");
                foreach (var v in pending) result.First(r => r.V == v).Weight = w;
                pending.Clear();
                i = close;
                continue;
            }
            if (t[i].Kind != TokenKind.Identifier) throw new SyntaxException($"{Proc}: unexpected \"{t[i].Text}\" on /ANALYSIS.");
            List<Variable> list;
            if (i + 2 < t.Count && t[i + 1].Is("TO"))
            {
                int a = all.FindIndex(v => v.Name.Equals(t[i].Text, StringComparison.OrdinalIgnoreCase)), b = all.FindIndex(v => v.Name.Equals(t[i + 2].Text, StringComparison.OrdinalIgnoreCase));
                if (a < 0 || b < a) throw new SyntaxException($"{Proc}: {t[i].Text} TO {t[i + 2].Text} must follow the order of /VARIABLES.");
                list = all.Skip(a).Take(b - a + 1).ToList();
                i += 2;
            }
            else list = [all.FirstOrDefault(v => v.Name.Equals(t[i].Text, StringComparison.OrdinalIgnoreCase)) ?? throw new SyntaxException($"{Proc}: {t[i].Text} on /ANALYSIS is not on /VARIABLES.")];
            foreach (var v in list)
            {
                if (result.Any(r => r.V == v)) throw new SyntaxException($"{Proc}: {v.Name} appears twice on /ANALYSIS.");
                result.Add(new Var(v, 1));
                pending.Add(v);
            }
            if (i + 1 < t.Count && !t[i + 1].IsPunct("(")) pending.Clear();
        }
        return result;
    }

    /// <summary>A variable list resolved within <paramref name="order"/> (TO follows that order).</summary>
    private static List<Variable> ResolveIn(List<Token> t, List<Variable> order)
    {
        var list = new List<Variable>();
        for (int i = 0; i < t.Count; i++)
        {
            if (t[i].Kind != TokenKind.Identifier) continue;
            if (t[i].Is("ALL")) { list.AddRange(order); continue; }
            int a = order.FindIndex(v => v.Name.Equals(t[i].Text, StringComparison.OrdinalIgnoreCase));
            if (a < 0) throw new SyntaxException($"{Proc}: {t[i].Text} is not an analysis variable.");
            if (i + 2 < t.Count && t[i + 1].Is("TO"))
            {
                int b = order.FindIndex(v => v.Name.Equals(t[i + 2].Text, StringComparison.OrdinalIgnoreCase));
                if (b < a) throw new SyntaxException($"{Proc}: {t[i].Text} TO {t[i + 2].Text} must follow the order of /ANALYSIS.");
                list.AddRange(order.Skip(a).Take(b - a + 1));
                i += 2;
            }
            else list.Add(order[a]);
        }
        return list;
    }

    private static void ParseMissing(List<Token> toks, List<Var> vars)
    {
        var t = toks.Where(x => !x.IsPunct("=")).ToList();
        var pending = new List<Token>();
        for (int i = 0; i < t.Count; i++)
        {
            if (!t[i].IsPunct("(")) { pending.Add(t[i]); continue; }
            int close = t.FindIndex(i, x => x.IsPunct(")"));
            var opts = t.Skip(i + 1).Take(close - i - 1).Select(x => x.Text.ToUpperInvariant()).ToList();
            var targets = ResolveIn(pending, vars.Select(v => v.V).ToList());
            foreach (var v in vars.Where(x => targets.Contains(x.V)))
            {
                v.Missing = opts.Contains("LISTWISE") ? Miss.Listwise : opts.Contains("ACTIVE") ? Miss.Active : Miss.Passive;
                v.ExtraCat = opts.Contains("EXTRACAT");
            }
            pending.Clear();
            i = close;
        }
    }

    // ================================================================ coding

    /// <summary>Category indicators: values below 1 are missing; fractional or string values are discretized first.</summary>
    private static double[] Indicators(Session s, Command c, Variable v, List<int> rows, out List<string> labelsOf, out bool valueLabels)
    {
        valueLabels = false;
        labelsOf = [];
        var disc = c.Sub("DISCRETIZATION");
        List<Token>? spec = null;
        bool listed = false;
        if (disc != null)
        {
            var t = disc.Tokens.Where(x => !x.IsPunct("=")).ToList();
            for (int i = 0; i < t.Count; i++)
                if (t[i].Kind == TokenKind.Identifier && t[i].Text.Equals(v.Name, StringComparison.OrdinalIgnoreCase))
                {
                    listed = true;
                    if (i + 1 < t.Count && t[i + 1].IsPunct("("))
                    {
                        int close = t.FindIndex(i, x => x.IsPunct(")"));
                        spec = t.Skip(i + 2).Take(close - i - 2).ToList();
                    }
                }
        }
        var res = new double[rows.Count];
        if (v.IsString)
        {
            var str = rows.Select(r => s.IsMissing(v, r) || s.Dataset.GetString(v)[r].Trim().Length == 0 ? null : s.Dataset.GetString(v)[r].TrimEnd()).ToList();
            var distinct = str.Where(x => x != null).Distinct(StringComparer.Ordinal).OrderBy(x => x, StringComparer.Ordinal).ToList();
            for (int i = 0; i < rows.Count; i++) res[i] = str[i] == null ? double.NaN : distinct.IndexOf(str[i]!) + 1;
            labelsOf = distinct.Select(x => Session.Label(v, x!)).ToList();
            return res;
        }
        var x = rows.Select(r => s.IsMissing(v, r) ? double.NaN : Num(s, v, r)).ToArray();
        var valid = x.Where(z => !double.IsNaN(z)).ToArray();
        string mode = spec?.FirstOrDefault(t => t.Kind == TokenKind.Identifier).Text?.ToUpperInvariant() ?? "";
        bool fractional = valid.Any(z => z != M.Floor(z));
        if (mode == "" && (listed || fractional)) mode = fractional || listed ? "GROUPING" : "";
        if (mode == "")
        {
            valueLabels = true;
            return x.Select(z => double.IsNaN(z) || z < 1 ? double.NaN : z).ToArray();
        }
        if (mode == "RANKING")
        {
            var d = valid.Distinct().OrderBy(z => z).ToList();
            return x.Select(z => double.IsNaN(z) ? double.NaN : d.BinarySearch(z) + 1).ToArray();
        }
        if (mode == "MULTIPLYING")
        {
            double mean = valid.Average(), sd = M.Sqrt(valid.Sum(z => (z - mean) * (z - mean)) / M.Max(valid.Length - 1, 1));
            var r = x.Select(z => double.IsNaN(z) ? double.NaN : M.Round(sd > 0 ? 10 * (z - mean) / sd : 0, MidpointRounding.AwayFromZero)).ToArray();
            double lo = r.Where(z => !double.IsNaN(z)).Min();
            return r.Select(z => double.IsNaN(z) ? double.NaN : z - lo + 1).ToArray();
        }
        if (mode != "GROUPING") throw new SyntaxException($"{Proc}: unknown discretization {mode} for {v.Name}.");
        if (KeyValues.Number(spec, "EQINTV") is { } width)
        {
            if (width <= 0) throw new SyntaxException($"{Proc}: EQINTV must be positive.");
            double lo = valid.Min();
            return x.Select(z => double.IsNaN(z) ? double.NaN : M.Floor((z - lo) / width) + 1).ToArray();
        }
        int ncat = (int)(KeyValues.Number(spec, "NCAT") ?? 7);
        var distinctVals = valid.Distinct().OrderBy(z => z).ToList();
        if (distinctVals.Count <= ncat) return x.Select(z => double.IsNaN(z) ? double.NaN : distinctVals.BinarySearch(z) + 1).ToArray();
        bool uniform = KeyValues.Word(spec, "DISTR") == "UNIFORM";
        // Target cumulative shares: equal (uniform) or normal probabilities of equal-width bands over ±3 SD.
        var cum = Enumerable.Range(1, ncat).Select(k => uniform ? (double)k / ncat
            : (Normal.CDF(0, 1, -3 + 6.0 * k / ncat) - Normal.CDF(0, 1, -3)) / (Normal.CDF(0, 1, 3) - Normal.CDF(0, 1, -3))).ToArray();
        int n = valid.Length;
        var catOf = new Dictionary<double, int>();
        int seen = 0, cat = 1;
        foreach (var val in distinctVals)
        {
            int cnt = valid.Count(z => z == val);
            double mid = (seen + cnt / 2.0) / n;
            while (cat < ncat && mid > cum[cat - 1]) cat++;
            catOf[val] = cat;
            seen += cnt;
        }
        return x.Select(z => double.IsNaN(z) ? double.NaN : catOf[z]).ToArray();
    }

    // ================================================================ analysis

    private static void Analyze(Session s, Command c, OutputProcedure p, List<int> groupRows, List<Var> vars, HashSet<int> supObjects, int dim, double q, string normName,
        int maxIter, double crit, Dictionary<string, List<Token>?> print, Dictionary<string, List<Token>?> plot)
    {
        // Code every variable over the selected cases.
        var raw = new Dictionary<Var, double[]>();
        var rawLabels = new Dictionary<Var, (List<string> Labels, bool ValueLabels)>();
        foreach (var v in vars)
        {
            raw[v] = Indicators(s, c, v.V, groupRows, out var labels, out bool vl);
            rawLabels[v] = (labels, vl);
        }
        // Listwise deletion (after mode/extra-category imputation of the other variables, which does not drop cases).
        var keep = Enumerable.Range(0, groupRows.Count).Where(i => vars.All(v => v.Missing != Miss.Listwise || !double.IsNaN(raw[v][i]))).ToList();
        var rows = keep.Select(i => groupRows[i]).ToList();
        int nAll = rows.Count;
        foreach (var v in vars)
        {
            var vals = keep.Select(i => raw[v][i]).ToArray();
            var cats = vals.Where(z => !double.IsNaN(z)).Distinct().OrderBy(z => z).ToList();
            v.Labels.Clear();
            var (labs, vl) = rawLabels[v];
            foreach (var cv in cats) v.Labels.Add(vl ? Session.FormatValue(v.V, cv) : labs.Count >= cv ? labs[(int)cv - 1] : cv.ToString("0"));
            v.Codes = vals.Select(z => double.IsNaN(z) ? -1 : cats.BinarySearch(z)).ToArray();
            if (v.Missing == Miss.Active && v.Codes.Any(k => k < 0))
            {
                if (v.ExtraCat) { v.Labels.Add("Missing"); int extra = v.K - 1; v.Codes = v.Codes.Select(k => k < 0 ? extra : k).ToArray(); }
                else
                {
                    var f = new double[v.K];
                    foreach (int k in v.Codes) if (k >= 0) f[k]++;
                    int mode = Array.IndexOf(f, f.Max());
                    v.Codes = v.Codes.Select(k => k < 0 ? mode : k).ToArray();
                }
            }
        }
        var activeVars = vars.Where(v => !v.Supplementary).ToList();
        // Objects: supplementary when listed or when every active variable is (passively) missing.
        var isSupObj = Enumerable.Range(0, nAll).Select(i => supObjects.Contains(rows[i] + 1) || activeVars.All(v => v.Codes[i] < 0)).ToArray();
        var act = Enumerable.Range(0, nAll).Where(i => !isSupObj[i]).ToArray();
        int n = act.Length;
        if (n < 3) { p.Warn($"{Proc}: there must be at least three valid active objects."); return; }
        foreach (var v in vars)
        {
            v.Freq = new double[v.K];
            foreach (int i in act) if (v.Codes[i] >= 0) v.Freq[v.Codes[i]]++;
            v.Mode = Array.IndexOf(v.Freq, v.Freq.Max());
        }
        // Empty categories (only among supplementary objects) are dropped from the active indicator matrices.
        int K = activeVars.Sum(v => v.K);
        int maxDim = M.Max(1, M.Min(n - 1, K - activeVars.Count));
        if (dim > maxDim) { p.Warn($"{Proc}: the number of dimensions was reduced to the maximum, {maxDim}."); dim = maxDim; }

        // Generalized eigenproblem in category space: A = M^(−1/2) G̃ D^(−1/2), G̃ = [√w_j G_j].
        double[] mObj = act.Select(i => activeVars.Sum(v => v.Codes[i] >= 0 ? v.Weight : 0)).ToArray();
        var offsets = new List<int>();
        int off = 0;
        foreach (var v in activeVars) { offsets.Add(off); off += v.K; }
        var A = Matrix<double>.Build.Dense(n, K);
        for (int a = 0; a < n; a++)
            for (int j = 0; j < activeVars.Count; j++)
            {
                var v = activeVars[j];
                int k = v.Codes[act[a]];
                if (k >= 0 && v.Freq[k] > 0) A[a, offsets[j] + k] = M.Sqrt(v.Weight / v.Freq[k] / mObj[a]);
            }
        var u0 = Vector<double>.Build.Dense(n, a => M.Sqrt(mObj[a]));
        u0 /= u0.L2Norm();
        var v0 = A.TransposeThisAndMultiply(u0);
        var B = A.TransposeThisAndMultiply(A) - v0.OuterProduct(v0);
        var evd = B.Evd(Symmetricity.Symmetric);
        var order = Enumerable.Range(0, K).OrderByDescending(i => evd.EigenValues[i].Real).ToArray();
        var lambda = order.Take(dim).Select(i => M.Max(evd.EigenValues[i].Real, 0)).ToArray();
        double trM = mObj.Sum();
        var X = new double[nAll, dim];
        for (int d = 0; d < dim; d++)
        {
            var vec = evd.EigenVectors.Column(order[d]);
            var u = A * vec;
            double norm = u.L2Norm();
            for (int a = 0; a < n; a++) X[act[a], d] = norm > 0 ? u[a] / norm / M.Sqrt(mObj[a]) * M.Sqrt(trM) : 0;
        }
        // Orientation: the first active variable's first category lies on the negative side.
        for (int d = 0; d < dim; d++)
        {
            var v = activeVars[0];
            double cen = act.Where(i => v.Codes[i] == 0).Sum(i => X[i, d]);
            if (cen > 0) foreach (int i in act) X[i, d] = -X[i, d];
        }

        // Centroids and discrimination measures (active and supplementary variables, from the active objects).
        foreach (var v in vars)
        {
            v.Y = new double[v.K, dim];
            for (int d = 0; d < dim; d++)
            {
                foreach (int i in act) if (v.Codes[i] >= 0) v.Y[v.Codes[i], d] += X[i, d];
                for (int k = 0; k < v.K; k++) v.Y[k, d] = v.Freq[k] > 0 ? v.Y[k, d] / v.Freq[k] : double.NaN;
            }
            v.Discrim = Enumerable.Range(0, dim).Select(d => Enumerable.Range(0, v.K).Where(k => v.Freq[k] > 0).Sum(k => v.Freq[k] * v.Y[k, d] * v.Y[k, d]) / n).ToArray();
        }
        // Supplementary objects: x = Σ_j w_j y_j / (λ m).
        for (int i = 0; i < nAll; i++)
        {
            if (!isSupObj[i]) continue;
            double m = activeVars.Sum(v => v.Codes[i] >= 0 && v.Freq[v.Codes[i]] > 0 ? v.Weight : 0);
            for (int d = 0; d < dim; d++)
                X[i, d] = m > 0 && lambda[d] > 0 ? activeVars.Where(v => v.Codes[i] >= 0 && v.Freq[v.Codes[i]] > 0).Sum(v => v.Weight * v.Y[v.Codes[i], d]) / (lambda[d] * m) : double.NaN;
        }

        double W = activeVars.Sum(v => v.Weight);
        var eigen = Enumerable.Range(0, dim).Select(d => activeVars.Sum(v => v.Weight * v.Discrim[d])).ToArray();
        var history = History(activeVars, act, mObj, trM, dim, n, maxIter, crit, eigen.Sum());

        // Normalization of the reported object scores and category points.
        double ObjScale(int d) => double.IsNaN(q) ? M.Sqrt(eigen[d] / W) : M.Pow(eigen[d] / W, (1 + q) / 4);
        double CatScale(int d) => double.IsNaN(q) ? 1 : M.Pow(eigen[d] / W, -(1 + q) / 4);

        var cps = p.Add(new PivotTable("Case Processing Summary"));
        cps.Headers("N");
        cps.AddRow("Valid Active Cases", Cell.Count(act.Count(i => activeVars.All(v => v.Codes[i] >= 0))));
        cps.AddRow("Active Cases with Missing Values", Cell.Count(act.Count(i => activeVars.Any(v => v.Codes[i] < 0))));
        cps.AddRow("Supplementary Cases", Cell.Count(isSupObj.Count(x => x)));
        cps.AddRow("Total", Cell.Count(nAll)).GroupStart = true;
        cps.AddRow("Cases Used in Analysis", Cell.Count(n));
        if (nAll < groupRows.Count) cps.Footnotes.Add($"{groupRows.Count - nAll} case(s) with missing values on LISTWISE variables were excluded.");

        if (print.ContainsKey("HISTORY"))
        {
            var ht = p.Add(new PivotTable("Iteration History"));
            ht.CornerLabels.Add("Iteration Number");
            ht.HeaderRow(new HeaderCell("Variance Accounted For", 2), new HeaderCell(""));
            ht.Headers("Total", "Increase", "Loss");
            double prev = 0;
            foreach (var (it, vaf) in history.Rows)
            {
                ht.AddRow(it.ToString(), Cell.Num(vaf, 6), Cell.Num(vaf - prev, 6), Cell.Num(dim * trM / n - vaf, 6));
                prev = vaf;
            }
            ht.Footnotes.Add(history.Converged ? $"The iteration process stopped because the convergence test value was reached ({crit:0.#######})." : "The iteration process stopped because the maximum number of iterations was reached.");
        }

        if (print.TryGetValue("DESCRIP", out var dlist))
        {
            var list = dlist == null ? vars : vars.Where(v => ResolveIn(dlist, vars.Select(x => x.V).ToList()).Contains(v.V)).ToList();
            foreach (var v in list)
            {
                var t = p.Add(new PivotTable(v.V.DisplayName));
                t.Headers("Frequency");
                for (int k = 0; k < v.K; k++) t.AddRow(v.Labels[k], Cell.Count(v.Freq[k]).WithMarker(k == v.Mode ? "a" : ""));
                int miss = act.Count(i => v.Codes[i] < 0);
                if (miss > 0) t.AddRow("Missing", Cell.Count(miss));
                t.AddRow("Total", Cell.Count(n)).GroupStart = true;
                t.Footnotes.Add("a. Mode");
                if (v.Supplementary) t.Footnotes.Add("Supplementary variable.");
            }
        }

        var msum = p.Add(new PivotTable("Model Summary"));
        msum.CornerLabels.Add("Dimension");
        msum.HeaderRow(new HeaderCell(""), new HeaderCell("Variance Accounted For", 3));
        msum.Headers("Cronbach's Alpha", "Total (Eigenvalue)", "Inertia", "% of Variance");
        double Alpha(double e) => W > 1 && e > 0 ? W / (W - 1) * (1 - 1 / e) : double.NaN;
        for (int d = 0; d < dim; d++) msum.AddRow((d + 1).ToString(), Cell.Num(Alpha(eigen[d]), 3), Cell.Num(eigen[d], 3), Cell.Num(eigen[d] / W, 3), Cell.Num(100 * eigen[d] / W, 3));
        msum.AddRow("Total", Cell.Empty, Cell.Num(eigen.Sum(), 3), Cell.Num(eigen.Sum() / W, 3), Cell.Empty).GroupStart = true;
        double meanE = eigen.Average();
        msum.AddRow("Mean", Cell.Num(Alpha(meanE), 3).WithMarker("a"), Cell.Num(meanE, 3), Cell.Num(meanE / W, 3), Cell.Num(100 * meanE / W, 3));
        msum.Footnotes.Add("a. Mean Cronbach's Alpha is based on the mean Eigenvalue.");
        msum.Footnotes.Add(history.Converged ? $"Converged after {history.Rows.Count} iteration(s)." : $"The maximum number of iterations ({maxIter}) was reached.");

        if (print.TryGetValue("QUANT", out var qlist))
        {
            var list = qlist == null ? vars : vars.Where(v => ResolveIn(qlist, vars.Select(x => x.V).ToList()).Contains(v.V)).ToList();
            foreach (var v in list)
            {
                var t = p.Add(new PivotTable(v.V.DisplayName + ": Quantifications"));
                t.CornerLabels.Add("Category");
                t.HeaderRow(new HeaderCell(""), new HeaderCell("Centroid Coordinates", dim));
                t.HeaderRow(new HeaderCell(""), new HeaderCell("Dimension", dim));
                t.Headers(Enumerable.Range(1, dim).Select(d => d.ToString()).Prepend("Frequency").ToArray());
                for (int k = 0; k < v.K; k++)
                    t.AddRow(v.Labels[k], Enumerable.Range(0, dim).Select(d => Cell.Num(v.Y[k, d] * CatScale(d), 3)).Prepend(Cell.Count(v.Freq[k])).ToArray());
                t.Footnotes.Add($"Variable Principal Normalization{(q == -1 ? "" : " is not used: " + normName)}.");
                if (v.Supplementary) t.Footnotes.Add("Supplementary variable.");
            }
        }

        if (print.ContainsKey("DISCRIM"))
        {
            var t = p.Add(new PivotTable("Discrimination Measures"));
            t.HeaderRow(new HeaderCell("Dimension", dim), new HeaderCell(""));
            t.Headers(Enumerable.Range(1, dim).Select(d => d.ToString()).Append("Mean").ToArray());
            foreach (var v in vars)
            {
                var row = t.AddRow(v.V.DisplayName, Enumerable.Range(0, dim).Select(d => Cell.Num(v.Discrim[d], 3)).Append(Cell.Num(v.Discrim.Average(), 3)).ToArray());
                if (v.Supplementary) row.Labels[0] += " a";
            }
            t.AddRow("Active Total", eigen.Select(e => Cell.Num(e, 3)).Append(Cell.Num(meanE, 3)).ToArray()).GroupStart = true;
            t.AddRow("% of Variance", eigen.Select(e => Cell.Num(100 * e / W, 3)).Append(Cell.Num(100 * meanE / W, 3)).ToArray());
            if (vars.Any(v => v.Supplementary)) t.Footnotes.Add("a. Supplementary variable.");
        }

        double[] Quantified(Var v, int d) => act.Select(i => v.Codes[i] >= 0 ? v.Y[v.Codes[i], d] : v.Y[v.Mode, d]).ToArray();
        if (print.ContainsKey("CORR"))
            for (int d = 0; d < dim; d++)
                CorrTable(p, $"Correlations Transformed Variables: Dimension {d + 1}", activeVars, activeVars.Select(v => Quantified(v, d)).ToList());
        if (print.ContainsKey("OCORR"))
            CorrTable(p, "Correlations Original Variables", activeVars, activeVars.Select(v => act.Select(i => (double)(v.Codes[i] >= 0 ? v.Codes[i] : v.Mode) + 1).ToArray()).ToList());

        if (print.TryGetValue("OBJECT", out var olist))
        {
            var t = p.Add(new PivotTable("Object Scores"));
            t.CornerLabels.Add("Case Number");
            var show = new List<Variable>();
            Variable? labelVar = null;
            if (olist != null)
            {
                var toks = olist;
                if (toks.Count > 2 && toks[0].IsPunct("(") && toks[2].IsPunct(")")) { labelVar = s.Dataset.Find(toks[1].Text); toks = toks.Skip(3).ToList(); }
                show = VarList.Resolve(s.Dataset, toks);
            }
            t.HeaderRow([.. show.Select(_ => new HeaderCell("")), new HeaderCell("Dimension", dim)]);
            t.Headers([.. show.Select(v => v.DisplayName), .. Enumerable.Range(1, dim).Select(d => d.ToString())]);
            for (int i = 0; i < nAll; i++)
            {
                string lab = labelVar == null ? (rows[i] + 1).ToString() : s.StringValue(labelVar, rows[i]);
                var cells = show.Select(v => Cell.Of(s.StringValue(v, rows[i]))).Concat(Enumerable.Range(0, dim).Select(d => Cell.Num(X[i, d] * ObjScale(d), 3))).ToArray();
                t.AddRow(lab + (isSupObj[i] ? " a" : ""), cells);
            }
            t.Footnotes.Add($"{normName} Normalization.");
            if (isSupObj.Any(x => x)) t.Footnotes.Add("a. Supplementary object.");
        }

        if (dim >= 2)
        {
            if (plot.ContainsKey("OBJECT"))
                p.Add(new ChartItem("Object Points", new XYChartSpec([new XYSeries("Objects", act.Select(i => X[i, 0] * ObjScale(0)).ToList(), act.Select(i => X[i, 1] * ObjScale(1)).ToList(), XYStyle.Points)])
                { Title = "Object Points", XLabel = "Dimension 1", YLabel = "Dimension 2" }));
            if (plot.ContainsKey("DISCRIM"))
                p.Add(new ChartItem("Discrimination Measures", new XYChartSpec(vars.Select(v => new XYSeries(v.V.DisplayName, [v.Discrim[0]], [v.Discrim[1]], XYStyle.Points)).ToList())
                { Title = "Discrimination Measures", XLabel = "Dimension 1", YLabel = "Dimension 2" }));
            if (plot.TryGetValue("JOINTCAT", out var jl))
            {
                var list = jl == null ? vars : vars.Where(v => ResolveIn(jl.Where(t => t.Kind == TokenKind.Identifier).ToList(), vars.Select(x => x.V).ToList()).Contains(v.V)).ToList();
                var series = list.SelectMany(v => Enumerable.Range(0, v.K).Where(k => v.Freq[k] > 0).Select(k => new XYSeries($"{v.V.DisplayName}: {v.Labels[k]}", [v.Y[k, 0] * CatScale(0)], [v.Y[k, 1] * CatScale(1)], XYStyle.Points))).ToList();
                p.Add(new ChartItem("Joint Plot of Category Points", new XYChartSpec(series) { Title = "Joint Plot of Category Points", XLabel = "Dimension 1", YLabel = "Dimension 2" }));
            }
            if (plot.TryGetValue("CATEGORY", out var cl) && cl != null)
                foreach (var v in vars.Where(v => ResolveIn(cl.Where(t => t.Kind == TokenKind.Identifier).ToList(), vars.Select(x => x.V).ToList()).Contains(v.V)))
                    p.Add(new ChartItem($"Category Points: {v.V.DisplayName}", new XYChartSpec(Enumerable.Range(0, v.K).Where(k => v.Freq[k] > 0)
                        .Select(k => new XYSeries(v.Labels[k], [v.Y[k, 0] * CatScale(0)], [v.Y[k, 1] * CatScale(1)], XYStyle.Points)).ToList())
                    { Title = $"Category Points: {v.V.DisplayName}", XLabel = "Dimension 1", YLabel = "Dimension 2" }));
        }

        if (c.Sub("SAVE") is { } save)
        {
            var ds = s.Dataset;
            var adds = new List<(Variable, Column)>();
            double[] Col(Func<int, double> f) { var col = Enumerable.Repeat(double.NaN, ds.CaseCount).ToArray(); for (int i = 0; i < nAll; i++) col[rows[i]] = f(i); return col; }
            string Root(string key, string def) => save.Args(key) is { Count: > 0 } a && a[0].Kind == TokenKind.Identifier ? a[0].Text : def;
            if (save.Has("OBJECT"))
            {
                string root = Root("OBJECT", "OBSCO");
                for (int d = 0; d < dim; d++) { int dd = d; adds.Add((new Variable(KeyValues.FreeName(ds, $"{root}{d + 1}_1")) { Label = $"Object scores dimension {d + 1}", Decimals = 5 }, new NumericColumn(Col(i => X[i, dd] * ObjScale(dd))))); }
            }
            if (save.Has("TRDATA"))
            {
                string root = Root("TRDATA", "TRA");
                for (int j = 0; j < vars.Count; j++)
                    for (int d = 0; d < dim; d++)
                    {
                        var v = vars[j]; int dd = d;
                        adds.Add((new Variable(KeyValues.FreeName(ds, $"{root}{j + 1}_{d + 1}")) { Label = $"Transformed {v.V.DisplayName} dimension {d + 1}", Decimals = 5 },
                            new NumericColumn(Col(i => v.Codes[i] >= 0 ? v.Y[v.Codes[i], dd] : double.NaN))));
                    }
            }
            if (adds.Count > 0) s.Editor.Transform(Proc, () => { foreach (var (v, col) in adds) ds.InsertVariable(ds.VariableCount, v, col); });
        }
    }

    private static void CorrTable(OutputProcedure p, string title, List<Var> vars, List<double[]> cols)
    {
        int m = cols.Count, n = cols[0].Length;
        var z = cols.Select(col =>
        {
            double mean = col.Average(), sd = M.Sqrt(col.Sum(x => (x - mean) * (x - mean)) / n);
            return col.Select(x => sd > 0 ? (x - mean) / sd : 0).ToArray();
        }).ToArray();
        var r = Matrix<double>.Build.Dense(m, m, (a, b) => z[a].Select((x, i) => x * z[b][i]).Sum() / n);
        var t = p.Add(new PivotTable(title));
        t.Headers(vars.Select(v => v.V.DisplayName).ToArray());
        for (int a = 0; a < m; a++) t.AddRow(vars[a].V.DisplayName, Enumerable.Range(0, m).Select(b => Cell.Num(r[a, b], 3)).ToArray());
        var ev = r.Evd(Symmetricity.Symmetric).EigenValues.Select(e => e.Real).OrderByDescending(e => e).ToArray();
        t.AddRow("Eigenvalue", ev.Select(e => Cell.Num(e, 3)).ToArray()).GroupStart = true;
    }

    /// <summary>Alternating least squares (HOMALS) from a fixed start, for the iteration history.</summary>
    private static (List<(int It, double Vaf)> Rows, bool Converged) History(List<Var> vars, int[] act, double[] mObj, double trM, int dim, int n, int maxIter, double crit, double target)
    {
        var rng = new Random(1);
        var X = new double[n, dim];
        for (int a = 0; a < n; a++) for (int d = 0; d < dim; d++) X[a, d] = rng.NextDouble() - 0.5;
        var rows = new List<(int, double)>();
        double prev = double.NegativeInfinity;
        for (int it = 1; it <= maxIter; it++)
        {
            Orthonormalize(X, mObj, trM);
            // Category centroids, then new object scores as the average of the categories they belong to.
            var Z = new double[n, dim];
            double vaf = 0;
            foreach (var v in vars)
            {
                var Y = new double[v.K, dim];
                for (int a = 0; a < n; a++) { int k = v.Codes[act[a]]; if (k >= 0) for (int d = 0; d < dim; d++) Y[k, d] += X[a, d]; }
                for (int k = 0; k < v.K; k++) for (int d = 0; d < dim; d++) { Y[k, d] = v.Freq[k] > 0 ? Y[k, d] / v.Freq[k] : 0; vaf += v.Weight * v.Freq[k] * Y[k, d] * Y[k, d] / n; }
                for (int a = 0; a < n; a++) { int k = v.Codes[act[a]]; if (k >= 0) for (int d = 0; d < dim; d++) Z[a, d] += v.Weight * Y[k, d]; }
            }
            for (int a = 0; a < n; a++) for (int d = 0; d < dim; d++) X[a, d] = Z[a, d] / mObj[a];
            rows.Add((it, vaf));
            if (vaf - prev < crit) return (rows, true);
            prev = vaf;
        }
        return (rows, false);
    }

    /// <summary>M-centered, M-orthonormal columns with X'MX = tr(M)·I (Gram–Schmidt).</summary>
    private static void Orthonormalize(double[,] X, double[] m, double trM)
    {
        int n = m.Length, dim = X.GetLength(1);
        for (int d = 0; d < dim; d++)
        {
            double mean = 0;
            for (int a = 0; a < n; a++) mean += m[a] * X[a, d];
            mean /= trM;
            for (int a = 0; a < n; a++) X[a, d] -= mean;
            for (int e = 0; e < d; e++)
            {
                double dot = 0;
                for (int a = 0; a < n; a++) dot += m[a] * X[a, d] * X[a, e];
                dot /= trM;
                for (int a = 0; a < n; a++) X[a, d] -= dot * X[a, e];
            }
            double norm = 0;
            for (int a = 0; a < n; a++) norm += m[a] * X[a, d] * X[a, d];
            norm = M.Sqrt(norm / trM);
            for (int a = 0; a < n; a++) X[a, d] = norm > 0 ? X[a, d] / norm : 0;
        }
    }
}
