using MathNet.Numerics.Distributions;
using StatForge.Core.Data;
using StatForge.Core.Output;
using StatForge.Stats.Syntax;
using static StatForge.Stats.Commands.ProcUtil;
using M = System.Math;

namespace StatForge.Stats.Commands;

/// <summary>PROXIMITIES (distance and similarity matrices), WEIGHTED KAPPA and FLEISS MULTIRATER KAPPA.</summary>
public static class ProximityAgreement
{
    public static void RegisterAll()
    {
        Session.Register("PROXIMITIES", "Proximities", Proximities);
        Session.Register("WEIGHTED KAPPA", "Weighted Kappa", WeightedKappa);
        Session.Register("FLEISS MULTIRATER KAPPA", "Fleiss Multirater Kappa", FleissKappa);
    }

    // ---- PROXIMITIES --------------------------------------------------------------------------

    private sealed record Measure(string Name, bool Similarity, Func<double[], double[], double> F);

    private static double Mean(double[] a) => a.Average();

    internal static double Corr(double[] a, double[] b)
    {
        double ma = Mean(a), mb = Mean(b), sab = 0, saa = 0, sbb = 0;
        for (int j = 0; j < a.Length; j++) { sab += (a[j] - ma) * (b[j] - mb); saa += (a[j] - ma) * (a[j] - ma); sbb += (b[j] - mb) * (b[j] - mb); }
        return sab / M.Sqrt(saa * sbb);
    }

    /// <summary>2x2 counts for binary measures: a = both present, b = only first, c = only second, d = both absent.</summary>
    private static (double A, double B, double C, double D) Binary(double[] x, double[] y, double present, double absent)
    {
        double a = 0, b = 0, c = 0, d = 0;
        for (int j = 0; j < x.Length; j++)
        {
            bool px = x[j] == present, py = y[j] == present;
            bool ax = !px && (double.IsNaN(absent) || x[j] == absent), ay = !py && (double.IsNaN(absent) || y[j] == absent);
            if (px && py) a++;
            else if (px && ay) b++;
            else if (ax && py) c++;
            else if (ax && ay) d++;
        }
        return (a, b, c, d);
    }

    private static Measure ParseMeasure(Subcommand? sub)
    {
        var toks = sub?.Tokens ?? [];
        var first = toks.FirstOrDefault(t => t.Kind == TokenKind.Identifier);
        string name = first.Text?.ToUpperInvariant() ?? "EUCLID";
        var args = sub?.Args(name)?.Where(t => t.Kind == TokenKind.Number).Select(t => t.Number).ToList() ?? [];
        double present = args.Count > 0 ? args[0] : 1, absent = args.Count > 1 ? args[1] : 0;
        Func<double[], double[], double> Bin(Func<double, double, double, double, double, double> f) =>
            (x, y) => { var (a, b, c, d) = Binary(x, y, present, absent); return f(a, b, c, d, a + b + c + d); };
        return name switch
        {
            "EUCLID" => new("Euclidean Distance", false, (x, y) => M.Sqrt(x.Zip(y, (u, v) => (u - v) * (u - v)).Sum())),
            "SEUCLID" => new("Squared Euclidean Distance", false, (x, y) => x.Zip(y, (u, v) => (u - v) * (u - v)).Sum()),
            "BLOCK" => new("Block Distance", false, (x, y) => x.Zip(y, (u, v) => M.Abs(u - v)).Sum()),
            "CHEBYCHEV" => new("Chebychev Distance", false, (x, y) => x.Zip(y, (u, v) => M.Abs(u - v)).Max()),
            "MINKOWSKI" => new("Minkowski Distance", false, (x, y) => M.Pow(x.Zip(y, (u, v) => M.Pow(M.Abs(u - v), args.Count > 0 ? args[0] : 2)).Sum(), 1 / (args.Count > 0 ? args[0] : 2))),
            "POWER" => new("Customized Distance", false, (x, y) => M.Pow(x.Zip(y, (u, v) => M.Pow(M.Abs(u - v), args.Count > 0 ? args[0] : 2)).Sum(), 1 / (args.Count > 1 ? args[1] : 2))),
            "COSINE" => new("Cosine of Vectors of Values", true, (x, y) => x.Zip(y, (u, v) => u * v).Sum() / M.Sqrt(x.Sum(u => u * u) * y.Sum(v => v * v))),
            "CORRELATION" => new("Correlation between Vectors of Values", true, Corr),
            "CHISQ" => new("Chi-square between Sets of Frequencies", false, (x, y) => M.Sqrt(ChiSq(x, y))),
            "PH2" => new("Phi-square between Sets of Frequencies", false, (x, y) => M.Sqrt(ChiSq(x, y) / (x.Sum() + y.Sum()))),
            "SM" => new("Simple Matching Measure", true, Bin((a, b, c, d, n) => (a + d) / n)),
            "JACCARD" => new("Jaccard Measure", true, Bin((a, b, c, d, n) => a / (a + b + c))),
            "DICE" => new("Dice Measure", true, Bin((a, b, c, d, n) => 2 * a / (2 * a + b + c))),
            "RR" => new("Russell and Rao Measure", true, Bin((a, b, c, d, n) => a / n)),
            "SS1" => new("Sokal and Sneath Measure 1", true, Bin((a, b, c, d, n) => 2 * (a + d) / (2 * (a + d) + b + c))),
            "SS2" => new("Sokal and Sneath Measure 2", true, Bin((a, b, c, d, n) => a / (a + 2 * (b + c)))),
            "RT" => new("Rogers and Tanimoto Measure", true, Bin((a, b, c, d, n) => (a + d) / (a + d + 2 * (b + c)))),
            "K1" => new("Kulczynski Measure 1", true, Bin((a, b, c, d, n) => a / (b + c))),
            "HAMANN" => new("Hamann Measure", true, Bin((a, b, c, d, n) => (a + d - b - c) / n)),
            "OCHIAI" => new("Ochiai Measure", true, Bin((a, b, c, d, n) => M.Sqrt(a / (a + b) * (a / (a + c))))),
            "PHI" => new("Phi 4-Point Correlation", true, Bin((a, b, c, d, n) => (a * d - b * c) / M.Sqrt((a + b) * (a + c) * (b + d) * (c + d)))),
            "Y" => new("Yule's Y", true, Bin((a, b, c, d, n) => (M.Sqrt(a * d) - M.Sqrt(b * c)) / (M.Sqrt(a * d) + M.Sqrt(b * c)))),
            "Q" => new("Yule's Q", true, Bin((a, b, c, d, n) => (a * d - b * c) / (a * d + b * c))),
            "BEUCLID" => new("Binary Euclidean Distance", false, Bin((a, b, c, d, n) => M.Sqrt(b + c))),
            "BSEUCLID" => new("Binary Squared Euclidean Distance", false, Bin((a, b, c, d, n) => b + c)),
            "SIZE" => new("Size Difference", false, Bin((a, b, c, d, n) => (b - c) * (b - c) / (n * n))),
            "PATTERN" => new("Pattern Difference", false, Bin((a, b, c, d, n) => b * c / (n * n))),
            "VARIANCE" => new("Variance", false, Bin((a, b, c, d, n) => (b + c) / (4 * n))),
            "DISPER" => new("Dispersion", true, Bin((a, b, c, d, n) => (a * d - b * c) / (n * n))),
            _ => throw new SyntaxException($"PROXIMITIES: measure {name} is not supported in this version."),
        };
    }

    private static double ChiSq(double[] x, double[] y)
    {
        double sx = x.Sum(), sy = y.Sum(), n = sx + sy, chi = 0;
        for (int j = 0; j < x.Length; j++)
        {
            double col = x[j] + y[j];
            if (col == 0) continue;
            double ex = sx * col / n, ey = sy * col / n;
            chi += (x[j] - ex) * (x[j] - ex) / ex + (y[j] - ey) * (y[j] - ey) / ey;
        }
        return chi;
    }

    private static double[] Standardize(double[] v, string method)
    {
        double mean = v.Average(), min = v.Min(), max = v.Max();
        double sd = v.Length > 1 ? M.Sqrt(v.Sum(x => (x - mean) * (x - mean)) / (v.Length - 1)) : 0;
        double range = max - min;
        return method switch
        {
            "Z" => v.Select(x => sd > 0 ? (x - mean) / sd : 0).ToArray(),
            "SD" => v.Select(x => sd > 0 ? x / sd : x).ToArray(),
            "RANGE" => v.Select(x => range > 0 ? x / range : x).ToArray(),
            "RESCALE" => v.Select(x => range > 0 ? (x - min) / range : 0).ToArray(),
            "MAX" => v.Select(x => max != 0 ? x / max : x).ToArray(),
            "MEAN" => v.Select(x => mean != 0 ? x / mean : x).ToArray(),
            _ => v,
        };
    }

    private static void Proximities(Session s, Command c, OutputProcedure p)
    {
        var ds = s.Dataset;
        var vars = VarList.Resolve(ds, c.VariablesSpec());
        if (vars.Count == 0) throw new SyntaxException("PROXIMITIES: no variables are specified.");
        RequireNumeric(vars, "PROXIMITIES");
        bool byVariable = c.Sub("VIEW")?.Has("VARIABLE") == true;
        var stdSub = c.Sub("STANDARDIZE");
        string std = stdSub?.Tokens.Where(t => t.Kind == TokenKind.Identifier && !t.Is("VARIABLE") && !t.Is("CASE")).Select(t => t.Text.ToUpperInvariant()).FirstOrDefault() ?? "NONE";
        bool stdWithinCase = stdSub?.Has("CASE") == true;
        var measureSub = c.Sub("MEASURE");
        var measure = ParseMeasure(measureSub);
        bool absolute = measureSub?.Has("ABSOLUTE") == true, reverse = measureSub?.Has("REVERSE") == true, rescale = measureSub?.Tokens.Skip(1).Any(t => t.Is("RESCALE")) == true;
        bool print = c.Sub("PRINT")?.Has("NONE") != true;
        var idVar = c.Sub("ID")?.Tokens.FirstOrDefault() is { Kind: TokenKind.Identifier } idt ? ds.Find(idt.Text) : null;
        if (c.HasSub("MATRIX")) p.Warn("PROXIMITIES: /MATRIX is not supported yet; the matrix is shown in the output only.");

        var all = s.Groups().SelectMany(g => g.Rows).ToList();
        var rows = Listwise(s, all, vars);
        var cps = p.Add(CaseSummary("Case Processing Summary", [("", rows.Count, all.Count - rows.Count)], false));
        if (rows.Count == 0) { p.Warn("PROXIMITIES: there are no valid cases."); return; }

        var data = rows.Select(r => vars.Select(v => Num(s, v, r)).ToArray()).ToArray();
        if (std != "NONE")
        {
            if (stdWithinCase) data = data.Select(row => Standardize(row, std)).ToArray();
            else
                for (int j = 0; j < vars.Count; j++)
                {
                    var col = Standardize(data.Select(r => r[j]).ToArray(), std);
                    for (int i = 0; i < data.Length; i++) data[i][j] = col[i];
                }
        }
        double[][] items = byVariable ? Enumerable.Range(0, vars.Count).Select(j => data.Select(r => r[j]).ToArray()).ToArray() : data;
        string[] labels = byVariable ? vars.Select(v => v.DisplayName).ToArray()
            : rows.Select(r => idVar != null ? $"{r + 1}:{s.StringValue(idVar, r).Trim()}" : (r + 1).ToString()).ToArray();
        int n = items.Length;
        if (n > 1000) throw new SyntaxException("PROXIMITIES: the proximity matrix is limited to 1,000 items.");
        var d = new double[n, n];
        for (int a = 0; a < n; a++)
            for (int b = 0; b < n; b++)
                d[a, b] = a == b ? (measure.Similarity ? measure.F(items[a], items[a]) : 0) : b < a ? d[b, a] : measure.F(items[a], items[b]);
        if (absolute) for (int a = 0; a < n; a++) for (int b = 0; b < n; b++) d[a, b] = M.Abs(d[a, b]);
        if (reverse) for (int a = 0; a < n; a++) for (int b = 0; b < n; b++) d[a, b] = -d[a, b];
        if (rescale)
        {
            double lo = double.MaxValue, hi = double.MinValue;
            for (int a = 0; a < n; a++) for (int b = 0; b < n; b++) if (a != b) { lo = M.Min(lo, d[a, b]); hi = M.Max(hi, d[a, b]); }
            for (int a = 0; a < n; a++) for (int b = 0; b < n; b++) if (a != b && hi > lo) d[a, b] = (d[a, b] - lo) / (hi - lo);
        }
        if (!print) return;
        var t = p.Add(new PivotTable("Proximity Matrix"));
        t.HeaderRow(new HeaderCell(measure.Name, n));
        t.Headers(labels);
        for (int a = 0; a < n; a++) t.AddRow(labels[a], Enumerable.Range(0, n).Select(b => Cell.Num(d[a, b], 3)).ToArray());
        t.Footnotes.Add(measure.Similarity != reverse ? "This is a similarity matrix" : "This is a dissimilarity matrix");
    }

    // ---- WEIGHTED KAPPA -----------------------------------------------------------------------

    internal sealed record KappaResult(double Kappa, double Se, double Se0, double N);

    /// <summary>Cohen's weighted kappa with Fleiss-Cohen-Everitt asymptotic standard errors (weights from category positions).</summary>
    internal static KappaResult WeightedKappaStat(double[,] table, bool quadratic)
    {
        int k = table.GetLength(0);
        double n = 0;
        for (int i = 0; i < k; i++) for (int j = 0; j < k; j++) n += table[i, j];
        var w = new double[k, k];
        for (int i = 0; i < k; i++)
            for (int j = 0; j < k; j++)
            {
                double dlt = k > 1 ? (double)(i - j) / (k - 1) : 0;
                w[i, j] = quadratic ? 1 - dlt * dlt : 1 - M.Abs(dlt);
            }
        var pr = new double[k]; var pc = new double[k];
        for (int i = 0; i < k; i++) for (int j = 0; j < k; j++) { pr[i] += table[i, j] / n; pc[j] += table[i, j] / n; }
        double po = 0, pe = 0;
        for (int i = 0; i < k; i++) for (int j = 0; j < k; j++) { po += w[i, j] * table[i, j] / n; pe += w[i, j] * pr[i] * pc[j]; }
        double kappa = (po - pe) / (1 - pe);
        var wr = new double[k]; var wc = new double[k];
        for (int i = 0; i < k; i++) for (int j = 0; j < k; j++) { wr[i] += pc[j] * w[i, j]; wc[j] += pr[i] * w[i, j]; }
        double s1 = 0, s0 = 0;
        for (int i = 0; i < k; i++)
            for (int j = 0; j < k; j++)
            {
                double a = w[i, j] - (wr[i] + wc[j]) * (1 - kappa);
                s1 += table[i, j] / n * a * a;
                double b = w[i, j] - (wr[i] + wc[j]);
                s0 += pr[i] * pc[j] * b * b;
            }
        double var1 = (s1 - M.Pow(kappa - pe * (1 - kappa), 2)) / (n * M.Pow(1 - pe, 2));
        double var0 = (s0 - pe * pe) / (n * M.Pow(1 - pe, 2));
        return new KappaResult(kappa, M.Sqrt(M.Max(0, var1)), M.Sqrt(M.Max(0, var0)), n);
    }

    private static double CiLevel(Command c) =>
        AdvancedRegression.Numbers(AdvancedRegression.ValueOf(c.Sub("CRITERIA")?.Tokens ?? [], "ASYMPTOTIC_CILEVEL")).FirstOrDefault(95);

    private static bool IgnoreCase(Command c) =>
        AdvancedRegression.ValueOf(c.Sub("CRITERIA")?.Tokens ?? [], "IGNORE_CASE").Any(t => t.Is("TRUE"));

    private static string RatingKey(Session s, Variable v, int r, bool ignoreCase)
    {
        if (!v.IsString) return s.Dataset.GetNumeric(v)[r].ToString("R");
        string x = s.Dataset.GetString(v)[r].TrimEnd();
        return ignoreCase ? x.ToUpperInvariant() : x;
    }

    private static string RatingLabel(Session s, Variable v, string key) =>
        v.IsString ? Session.Label(v, key) : Session.FormatValue(v, double.Parse(key, System.Globalization.CultureInfo.InvariantCulture));

    private static List<string> SortedKeys(IEnumerable<string> keys, bool numeric) =>
        numeric ? keys.Distinct().OrderBy(k => double.Parse(k, System.Globalization.CultureInfo.InvariantCulture)).ToList() : keys.Distinct().OrderBy(k => k, StringComparer.Ordinal).ToList();

    private static void WeightedKappa(Session s, Command c, OutputProcedure p)
    {
        var ds = s.Dataset;
        var spec = c.VariablesSpec();
        var (left, right, _) = spec.Any(t => t.Is("BY")) ? VarList.SplitAt(ds, spec, "BY") : (VarList.Resolve(ds, spec), new List<Variable>(), new List<Token>());
        var pairs = new List<(Variable A, Variable B)>();
        if (right.Count > 0) foreach (var a in left) foreach (var b in right) { if (a != b) pairs.Add((a, b)); }
        else for (int i = 0; i < left.Count; i++) for (int j = i + 1; j < left.Count; j++) pairs.Add((left[i], left[j]));
        if (pairs.Count == 0) throw new SyntaxException("WEIGHTED KAPPA: specify at least two rater variables.");
        if (pairs.Any(x => x.A.IsString != x.B.IsString)) throw new SyntaxException("WEIGHTED KAPPA: paired raters must both be numeric or both be string variables.");
        bool quadratic = AdvancedRegression.ValueOf(c.Sub("CRITERIA")?.Tokens ?? [], "WEIGHTING").Any(t => t.Is("QUADRATIC"));
        double cil = CiLevel(c);
        bool ignoreCase = IgnoreCase(c);
        bool listwise = AdvancedRegression.ValueOf(c.Sub("MISSING")?.Tokens ?? [], "SCOPE").Any(t => t.Is("LISTWISE"));
        bool includeUser = AdvancedRegression.ValueOf(c.Sub("MISSING")?.Tokens ?? [], "CLASSMISSING").Any(t => t.Is("INCLUDE"));
        var print = c.Sub("PRINT");
        bool tabulate = print?.Has("TABULATION") == true;
        double z = Normal.InvCDF(0, 1, 1 - (1 - cil / 100) / 2);
        var raters = pairs.SelectMany(x => new[] { x.A, x.B }).Distinct().ToList();

        bool Missing(Variable v, int r) => includeUser ? (v.IsString ? false : double.IsNaN(s.Dataset.GetNumeric(v)[r])) : s.IsMissing(v, r);

        ForEachGroup(s, p, g =>
        {
            var baseRows = listwise ? g.Rows.Where(r => raters.All(v => !Missing(v, r))).ToList() : g.Rows.ToList();
            var results = new List<(Variable A, Variable B, KappaResult R)>();
            foreach (var (a, b) in pairs)
            {
                var rows = baseRows.Where(r => !Missing(a, r) && !Missing(b, r)).ToList();
                var keys = SortedKeys(rows.Select(r => RatingKey(s, a, r, ignoreCase)).Concat(rows.Select(r => RatingKey(s, b, r, ignoreCase))), !a.IsString);
                var table = new double[keys.Count, keys.Count];
                foreach (int r in rows) table[keys.IndexOf(RatingKey(s, a, r, ignoreCase)), keys.IndexOf(RatingKey(s, b, r, ignoreCase))] += s.Weight(r);
                if (keys.Count < 2) { p.Warn($"WEIGHTED KAPPA: {a.Name} and {b.Name} have fewer than two rating categories; kappa cannot be computed."); continue; }
                results.Add((a, b, WeightedKappaStat(table, quadratic)));
                if (tabulate)
                {
                    var ct = p.Add(new PivotTable($"{a.DisplayName} * {b.DisplayName} Crosstabulation"));
                    ct.CornerLabels.Add(a.DisplayName);
                    ct.HeaderRow(new HeaderCell(b.DisplayName, keys.Count), new HeaderCell(""));
                    ct.Headers(keys.Select(k => RatingLabel(s, b, k)).Append("Total").ToArray());
                    for (int i = 0; i < keys.Count; i++)
                        ct.AddRow(RatingLabel(s, a, keys[i]), Enumerable.Range(0, keys.Count).Select(j => Cell.Count(table[i, j])).Append(Cell.Count(Enumerable.Range(0, keys.Count).Sum(j => table[i, j]))).ToArray());
                    ct.AddRow("Total", Enumerable.Range(0, keys.Count).Select(j => Cell.Count(Enumerable.Range(0, keys.Count).Sum(i => table[i, j]))).Append(Cell.Count(rows.Sum(s.Weight))).ToArray()).GroupStart = true;
                }
            }
            if (results.Count == 0) return;
            var t = p.Add(new PivotTable("Weighted Kappa(a)"));
            t.HeaderRow(new HeaderCell(""), new HeaderCell(""), new HeaderCell(""), new HeaderCell(""), new HeaderCell($"Asymptotic {cil:0}% Confidence Interval", 2));
            t.Headers("Weighted Kappa(b)", "Asymptotic Std. Error", "Z", "Sig.", "Lower Bound", "Upper Bound");
            t.CornerLabels.Add("Ratings");
            foreach (var (a, b, r) in results)
            {
                double zz = r.Se0 > 0 ? r.Kappa / r.Se0 : double.NaN;
                t.AddRow($"{a.DisplayName} - {b.DisplayName}", Cell.Num(r.Kappa, 3), Cell.Num(r.Se, 3), Cell.Num(zz, 3), Cell.Sig(2 * (1 - Normal.CDF(0, 1, M.Abs(zz)))),
                    Cell.Num(r.Kappa - z * r.Se, 3), Cell.Num(r.Kappa + z * r.Se, 3));
            }
            t.Footnotes.Add($"a. The estimation of the weighted kappa uses {(quadratic ? "quadratic" : "linear")} weights.");
            t.Footnotes.Add("b. The Z statistic uses the standard error under the null hypothesis that kappa is 0.");
        });
    }

    // ---- FLEISS MULTIRATER KAPPA ----------------------------------------------------------------

    internal sealed record FleissResult(double Kappa, double Se0, double[] CatKappa, double[] CatSe0, double[] CondProb);

    /// <summary>Fleiss' kappa for <c>counts[i, j]</c> = raters assigning subject i to category j; null standard errors of Fleiss, Nee and Landis (1979).</summary>
    internal static FleissResult FleissStat(double[,] counts, double[] weights)
    {
        int n = counts.GetLength(0), k = counts.GetLength(1);
        double m = 0;
        for (int j = 0; j < k; j++) m += counts[0, j];
        double N = weights.Sum();
        var pj = new double[k];
        for (int i = 0; i < n; i++) for (int j = 0; j < k; j++) pj[j] += weights[i] * counts[i, j] / (N * m);
        double pBar = 0;
        for (int i = 0; i < n; i++)
        {
            double si = 0;
            for (int j = 0; j < k; j++) si += counts[i, j] * (counts[i, j] - 1);
            pBar += weights[i] * si / (m * (m - 1));
        }
        pBar /= N;
        double pe = pj.Sum(x => x * x);
        double kappa = (pBar - pe) / (1 - pe);
        double spq = pj.Sum(x => x * (1 - x));
        double sq = pj.Sum(x => x * (1 - x) * (1 - 2 * x));
        double se0 = M.Sqrt(2) / (spq * M.Sqrt(N * m * (m - 1))) * M.Sqrt(M.Max(0, spq * spq - sq));
        var ck = new double[k]; var cse = new double[k]; var cp = new double[k];
        for (int j = 0; j < k; j++)
        {
            double dis = 0, agree = 0, tot = 0;
            for (int i = 0; i < n; i++)
            {
                dis += weights[i] * counts[i, j] * (m - counts[i, j]);
                agree += weights[i] * counts[i, j] * (counts[i, j] - 1);
                tot += weights[i] * counts[i, j];
            }
            double pq = pj[j] * (1 - pj[j]);
            ck[j] = pq > 0 ? 1 - dis / (N * m * (m - 1) * pq) : double.NaN;
            cse[j] = M.Sqrt(2 / (N * m * (m - 1)));
            cp[j] = tot > 0 ? agree / ((m - 1) * tot) : double.NaN;
        }
        return new FleissResult(kappa, se0, ck, cse, cp);
    }

    private static void FleissKappa(Session s, Command c, OutputProcedure p)
    {
        var raters = VarList.Resolve(s.Dataset, c.VariablesSpec());
        if (raters.Count < 2) throw new SyntaxException("FLEISS MULTIRATER KAPPA: specify at least two rater variables.");
        if (raters.Select(v => v.IsString).Distinct().Count() > 1) throw new SyntaxException("FLEISS MULTIRATER KAPPA: raters must all be numeric or all be string variables.");
        double cil = CiLevel(c);
        bool ignoreCase = IgnoreCase(c);
        bool includeUser = AdvancedRegression.ValueOf(c.Sub("MISSING")?.Tokens ?? [], "CLASSMISSING").Any(t => t.Is("INCLUDE"));
        bool category = c.Sub("PRINT")?.Has("CATEGORY") == true;
        double z = Normal.InvCDF(0, 1, 1 - (1 - cil / 100) / 2);
        bool numeric = !raters[0].IsString;

        ForEachGroup(s, p, g =>
        {
            bool Missing(Variable v, int r) => includeUser ? (!v.IsString && double.IsNaN(s.Dataset.GetNumeric(v)[r])) : s.IsMissing(v, r);
            var rows = g.Rows.Where(r => raters.All(v => !Missing(v, r))).ToList();
            var keys = SortedKeys(rows.SelectMany(r => raters.Select(v => RatingKey(s, v, r, ignoreCase))), numeric);
            if (rows.Count == 0 || keys.Count < 2) { p.Warn("FLEISS MULTIRATER KAPPA: at least two rating categories and one valid case are needed."); return; }
            var counts = new double[rows.Count, keys.Count];
            for (int i = 0; i < rows.Count; i++) foreach (var v in raters) counts[i, keys.IndexOf(RatingKey(s, v, rows[i], ignoreCase))]++;
            var w = rows.Select(s.Weight).ToArray();
            var r = FleissStat(counts, w);
            Cell Sg(double k, double se) { double zz = k / se; return Cell.Sig(2 * (1 - Normal.CDF(0, 1, M.Abs(zz)))); }
            var t = p.Add(new PivotTable("Overall Kappa(a)"));
            t.HeaderRow(new HeaderCell(""), new HeaderCell(""), new HeaderCell(""), new HeaderCell(""), new HeaderCell($"Asymptotic {cil:0}% Confidence Interval", 2));
            t.Headers("Kappa", "Asymptotic Std. Error", "Z", "Sig.", "Lower Bound", "Upper Bound");
            t.AddRow("Overall Agreement", Cell.Num(r.Kappa, 3), Cell.Num(r.Se0, 3), Cell.Num(r.Kappa / r.Se0, 3), Sg(r.Kappa, r.Se0), Cell.Num(r.Kappa - z * r.Se0, 3), Cell.Num(r.Kappa + z * r.Se0, 3));
            t.Footnotes.Add($"a. Sample data contains {w.Sum():0} effective subjects and {raters.Count} raters.");
            if (!category) return;
            var ct = p.Add(new PivotTable("Kappas for Individual Categories"));
            ct.HeaderRow(new HeaderCell(""), new HeaderCell(""), new HeaderCell(""), new HeaderCell(""), new HeaderCell(""), new HeaderCell($"Asymptotic {cil:0}% Confidence Interval", 2));
            ct.Headers("Conditional Probability", "Kappa", "Asymptotic Std. Error", "Z", "Sig.", "Lower Bound", "Upper Bound");
            ct.CornerLabels.Add("Rating Category");
            for (int j = 0; j < keys.Count; j++)
                ct.AddRow(RatingLabel(s, raters[0], keys[j]), Cell.Num(r.CondProb[j], 3), Cell.Num(r.CatKappa[j], 3), Cell.Num(r.CatSe0[j], 3), Cell.Num(r.CatKappa[j] / r.CatSe0[j], 3),
                    Sg(r.CatKappa[j], r.CatSe0[j]), Cell.Num(r.CatKappa[j] - z * r.CatSe0[j], 3), Cell.Num(r.CatKappa[j] + z * r.CatSe0[j], 3));
        });
    }
}
