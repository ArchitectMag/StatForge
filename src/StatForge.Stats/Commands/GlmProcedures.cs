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
/// UNIANOVA (and GLM with one dependent variable): univariate general linear model with fixed factors and
/// covariates, Type I / III sums of squares, descriptives, Levene's test, partial eta squared, parameter
/// estimates, estimated marginal means, post hoc tests and profile plots.
/// </summary>
public static class GlmProcedures
{
    public static void RegisterAll()
    {
        Session.Register("UNIANOVA", "Univariate Analysis of Variance", Unianova);
        Session.Register("GLM", "Univariate Analysis of Variance", Glm);
    }

    /// <summary>A model term: one variable (main effect) or several (interaction).</summary>
    private sealed record Term(List<Variable> Vars)
    {
        public string Name => string.Join(" * ", Vars.Select(v => v.Name));
        public bool Matches(Term o) => Vars.Count == o.Vars.Count && Vars.All(v => o.Vars.Contains(v));
    }

    /// <summary>The analysis: cases, coded factors and the design.</summary>
    private sealed class Design
    {
        public required Variable Dep { get; init; }
        public required List<Variable> Factors { get; init; }
        public required List<Variable> Covariates { get; init; }
        public required List<Term> Terms { get; init; }
        public required bool Intercept { get; init; }
        public required List<int> Rows { get; init; }
        public required double[] Y { get; init; }
        public required double[] W { get; init; }
        /// <summary>Per factor: its levels and each case's level index.</summary>
        public required Dictionary<Variable, (List<Category> Levels, int[] Index)> Coding { get; init; }
        public required Dictionary<Variable, double[]> CovValues { get; init; }
        public double N => W.Sum();

        /// <summary>Columns of a term for one case: effect coding (sum to zero) or indicator coding with the last level as reference.</summary>
        public double[] TermColumns(Term t, Func<Variable, int> level, Func<Variable, double> cov, bool indicator)
        {
            var cols = new List<double> { 1 };
            foreach (var v in t.Vars)
            {
                if (Coding.TryGetValue(v, out var c))
                {
                    int k = c.Levels.Count, li = level(v);
                    var code = new double[indicator ? k : k - 1];
                    if (indicator) code[li] = 1;
                    else if (li == k - 1) Array.Fill(code, -1);
                    else code[li] = 1;
                    cols = cols.SelectMany(a => code.Select(b => a * b)).ToList();
                }
                else
                {
                    double x = cov(v);
                    cols = cols.Select(a => a * x).ToList();
                }
            }
            return cols.ToArray();
        }

        /// <summary>Design matrix of the given terms (plus the intercept column when <paramref name="intercept"/>).</summary>
        public Matrix<double> Matrix(IEnumerable<Term> terms, bool intercept)
        {
            var list = terms.ToList();
            int n = Rows.Count;
            var rows = new double[n][];
            for (int i = 0; i < n; i++)
            {
                int ii = i;
                var r = new List<double>();
                if (intercept) r.Add(1);
                foreach (var t in list) r.AddRange(TermColumns(t, v => Coding[v].Index[ii], v => CovValues[v][ii], indicator: false));
                rows[i] = r.ToArray();
            }
            int p = rows.Length == 0 ? 0 : rows[0].Length;
            return Matrix<double>.Build.Dense(n, p, (i, j) => rows[i][j]);
        }

        public int Columns(Term t) => t.Vars.Aggregate(1, (a, v) => a * (Coding.TryGetValue(v, out var c) ? c.Levels.Count - 1 : 1));
    }

    private static void Glm(Session s, Command c, OutputProcedure p)
    {
        var (deps, _, _) = VarList.SplitAt(s.Dataset, c.Main.Tokens, "BY");
        if (deps.Count > 1)
            throw new SyntaxException("GLM: more than one dependent variable (multivariate GLM) is not supported yet. Use one dependent variable.");
        Unianova(s, c, p);
    }

    private static void Unianova(Session s, Command c, OutputProcedure p)
    {
        var ds = s.Dataset;
        int pos = 0;
        var tokens = c.Main.Tokens;
        var deps = VarList.Resolve(ds, tokens, ref pos);
        if (deps.Count != 1) throw new SyntaxException("UNIANOVA: specify exactly one dependent variable.");
        var factors = new List<Variable>();
        var covs = new List<Variable>();
        if (pos < tokens.Count && tokens[pos].Is("BY")) { pos++; factors = VarList.Resolve(ds, tokens, ref pos); }
        if (pos < tokens.Count && tokens[pos].Is("WITH")) { pos++; covs = VarList.Resolve(ds, tokens, ref pos); }
        if (pos < tokens.Count) throw new SyntaxException($"UNIANOVA: unexpected \"{tokens[pos].Text}\".");
        if (factors.Count == 0 && covs.Count == 0) throw new SyntaxException("UNIANOVA: specify at least one factor (BY) or covariate (WITH).");
        var dep = deps[0];
        RequireNumeric([dep, .. covs], "UNIANOVA");

        int ssType = (int)(c.Sub("METHOD")?.NumberArg("SSTYPE") ?? 3);
        if (ssType is not (1 or 3))
        {
            p.Warn($"UNIANOVA: Type {ssType} sums of squares are not supported yet; Type III is used.");
            ssType = 3;
        }
        if (c.Sub("INTERCEPT")?.Has("EXCLUDE") == true) p.Warn("UNIANOVA: INTERCEPT=EXCLUDE is not supported yet; the intercept is included.");
        var print = c.Subs("PRINT").SelectMany(x => x.Tokens).Where(t => t.Kind == TokenKind.Identifier).Select(t => t.Text.ToUpperInvariant()).ToHashSet();
        foreach (var unsupported in print.Intersect(["OPOWER", "TEST", "LOF", "GEF"]))
            p.Warn($"UNIANOVA: /PRINT {unsupported} is not supported yet.");
        double alpha = c.Sub("CRITERIA")?.NumberArg("ALPHA") ?? 0.05;
        var terms = ParseDesign(c.Sub("DESIGN"), factors, covs);

        ForEachGroup(s, p, g =>
        {
            var design = Prepare(s, g.Rows, dep, factors, covs, terms);
            if (design.Rows.Count == 0) { p.Warn("UNIANOVA: there are no valid cases for this analysis."); return; }

            if (factors.Count > 0) p.Add(BetweenSubjectsFactors(s, design));
            if (print.Contains("DESCRIPTIVE")) p.Add(Descriptives(s, design));

            var full = LinearModel.Fit(design.Matrix(design.Terms, true), design.Y, design.W);
            if (full == null)
            {
                p.Warn("UNIANOVA: the design matrix is singular (for example, a combination of factor levels has no cases). Empty cells are not supported yet.");
                return;
            }
            int pCols = full.B.Count;
            double n = design.N;
            double dfe = n - pCols, mse = full.Sse / dfe;
            if (dfe <= 0) { p.Warn("UNIANOVA: there are no degrees of freedom for error."); return; }

            if (print.Contains("HOMOGENEITY") && factors.Count > 0) p.Add(Levene(design, full));
            p.Add(EffectsTable(design, full, ssType, print.Contains("ETASQ")));
            if (print.Contains("PARAMETER")) p.Add(ParameterEstimates(design, dfe, mse, alpha, print.Contains("ETASQ")));

            var emSubs = c.Subs("EMMEANS").ToList();
            if (emSubs.Count > 0)
            {
                p.Add(new OutputTitle("Estimated Marginal Means"));
                foreach (var em in emSubs) EstimatedMeans(s, design, full, mse, dfe, em, alpha, p);
            }
            if (c.Sub("POSTHOC") is { } post) PostHoc(s, design, post, mse, dfe, alpha, p);
            if (c.Sub("PLOT") is { } plot) ProfilePlots(design, full, plot, p);
        });
    }

    // ---- design ---------------------------------------------------------------------------------

    private static List<Term> ParseDesign(Subcommand? sub, List<Variable> factors, List<Variable> covs)
    {
        var known = factors.Concat(covs).ToList();
        if (sub == null || sub.Tokens.Count == 0) return DefaultDesign(factors, covs);
        var terms = new List<Term>();
        var current = new List<Variable>();
        bool joined = false;
        foreach (var t in sub.Tokens)
        {
            if (t.IsPunct("*") || t.Is("BY")) { joined = true; continue; }
            if (t.IsPunct(",")) continue;
            if (t.IsPunct("(") || t.Is("WITHIN"))
                throw new SyntaxException("UNIANOVA: nested terms in /DESIGN are not supported yet.");
            if (t.Kind != TokenKind.Identifier) throw new SyntaxException($"UNIANOVA: unexpected \"{t.Text}\" in /DESIGN.");
            if (t.Is("INTERCEPT")) continue;
            var v = known.FirstOrDefault(k => k.Name.Equals(t.Text, StringComparison.OrdinalIgnoreCase))
                    ?? throw new SyntaxException($"UNIANOVA: {t.Text} in /DESIGN is not a factor or covariate of the analysis.");
            if (!joined && current.Count > 0) { terms.Add(new Term(current)); current = []; }
            current.Add(v);
            joined = false;
        }
        if (current.Count > 0) terms.Add(new Term(current));
        var unique = new List<Term>();
        foreach (var t in terms) if (!unique.Any(u => u.Matches(t))) unique.Add(t);
        return unique;
    }

    /// <summary>SPSS default: covariates, then the full factorial of the factors ordered by interaction size.</summary>
    private static List<Term> DefaultDesign(List<Variable> factors, List<Variable> covs)
    {
        var terms = covs.Select(cv => new Term([cv])).ToList();
        var combos = new List<List<Variable>>();
        for (int mask = 1; mask < 1 << factors.Count; mask++)
            combos.Add(factors.Where((_, i) => (mask & (1 << i)) != 0).ToList());
        terms.AddRange(combos.OrderBy(cmb => cmb.Count).ThenBy(cmb => string.Join(",", cmb.Select(v => factors.IndexOf(v).ToString("D3"))))
            .Select(cmb => new Term(cmb)));
        return terms;
    }

    private static Design Prepare(Session s, IReadOnlyList<int> groupRows, Variable dep, List<Variable> factors, List<Variable> covs, List<Term> terms)
    {
        var rows = Listwise(s, groupRows, factors.Concat(covs).Append(dep));
        var coding = new Dictionary<Variable, (List<Category>, int[])>();
        foreach (var f in factors)
        {
            var levels = Categories(s, f, rows);
            var keys = levels.Select(KeyOf).ToList();
            var idx = rows.Select(r => keys.FindIndex(k => k.Equals(Key(s, f, r)))).ToArray();
            coding[f] = (levels, idx);
        }
        return new Design
        {
            Dep = dep, Factors = factors, Covariates = covs, Terms = terms, Intercept = true, Rows = rows,
            Y = rows.Select(r => Num(s, dep, r)).ToArray(), W = rows.Select(s.Weight).ToArray(),
            Coding = coding, CovValues = covs.ToDictionary(v => v, v => rows.Select(r => Num(s, v, r)).ToArray()),
        };
    }

    private static string DesignText(Design d) => "Intercept" + string.Concat(d.Terms.Select(t => " + " + t.Name));

    // ---- tables ---------------------------------------------------------------------------------

    private static PivotTable BetweenSubjectsFactors(Session s, Design d)
    {
        bool labels = d.Factors.Any(f => f.ValueLabels.Count > 0);
        var t = new PivotTable("Between-Subjects Factors") { RowLabelLevels = 2 };
        if (labels) t.Headers("Value Label", "N"); else t.Headers("N");
        foreach (var f in d.Factors)
        {
            var (levels, idx) = d.Coding[f];
            bool first = true;
            for (int li = 0; li < levels.Count; li++)
            {
                double nw = d.W.Where((_, i) => idx[i] == li).Sum();
                var lv = levels[li];
                string value = lv.Str ?? Dataset.FormatNumber(lv.Num, f);
                string? vl = lv.Str != null ? f.ValueLabels.Get(lv.Str) : f.ValueLabels.Get(lv.Num);
                var row = labels ? t.AddRow([first ? f.Name : "", value], Cell.Of(vl ?? ""), Cell.Count(nw)) : t.AddRow([first ? f.Name : "", value], Cell.Count(nw));
                row.GroupStart = first;
                first = false;
            }
        }
        return t;
    }

    private static PivotTable Descriptives(Session s, Design d)
    {
        var t = new PivotTable("Descriptive Statistics") { RowLabelLevels = M.Max(1, d.Factors.Count) };
        t.CornerLabels.AddRange(d.Factors.Select(f => f.Name));
        t.Headers("Mean", "Std. Deviation", "N");
        int dec = Dec(d.Dep, 2), decSd = Dec(d.Dep, 3);
        void Emit(int depth, Func<int, bool> filter, List<string> labels)
        {
            if (depth == d.Factors.Count || d.Factors.Count == 0)
            {
                var m = new Moments();
                for (int i = 0; i < d.Y.Length; i++) if (filter(i)) m.Add(d.Y[i], d.W[i]);
                var row = t.AddRow(labels.Count == 0 ? [d.Dep.Name] : labels, Cell.Num(m.Mean, dec), Cell.Num(m.StdDev, decSd), Cell.Count(m.W));
                row.GroupStart = labels.Count > 0 && labels[0].Length > 0;
                return;
            }
            var f = d.Factors[depth];
            var (levels, idx) = d.Coding[f];
            bool firstChild = true;
            for (int li = 0; li <= levels.Count; li++)
            {
                bool total = li == levels.Count;
                int lic = li;
                Func<int, bool> sub = total ? filter : i => filter(i) && idx[i] == lic;
                if (!Enumerable.Range(0, d.Y.Length).Any(sub)) continue;
                var lab = labels.Select(l => firstChild ? l : "").ToList();
                lab.Add(total ? "Total" : levels[li].Label);
                Emit(depth + 1, sub, lab);
                firstChild = false;
            }
        }
        Emit(0, _ => true, []);
        t.Footnotes.Add($"Dependent Variable: {d.Dep.DisplayName}");
        return t;
    }

    private static PivotTable Levene(Design d, LinearModel full)
    {
        var t = new PivotTable("Levene's Test of Equality of Error Variances(a,b)") { RowLabelLevels = 2 };
        t.Headers("Levene Statistic", "df1", "df2", "Sig.");
        // Cells of all factors; the values are the dependent variable (factor-only designs) or the model residuals.
        bool residuals = d.Covariates.Count > 0;
        var cells = new Dictionary<string, List<(double X, double W)>>();
        for (int i = 0; i < d.Y.Length; i++)
        {
            string key = string.Join("|", d.Factors.Select(f => d.Coding[f].Index[i]));
            if (!cells.TryGetValue(key, out var list)) cells[key] = list = [];
            list.Add((residuals ? full.Residuals[i] : d.Y[i], d.W[i]));
        }
        var groups = cells.Values.ToList();
        var (mf, m1, m2, mp) = MeansProcedures.Levene(groups);
        var (df_, d1, d2, dp) = MeansProcedures.Levene(groups, median: true);
        var trimmed = groups.Select(gr =>
        {
            var m = new Moments();
            foreach (var (x, w) in gr) m.Add(x, w);
            double center = DescriptiveProcedures.TrimmedMean(m, 0.05);
            return gr.Select(e => (X: M.Abs(e.X - center), e.W)).ToList();
        }).ToList();
        var (tf, t1, t2, tp) = MeansProcedures.OneWayF(trimmed);
        t.AddRow([d.Dep.Name, "Based on Mean"], Cell.Num(mf, 3), Cell.Count(m1), Cell.Count(m2), Cell.Sig(mp)).GroupStart = true;
        t.AddRow(["", "Based on Median"], Cell.Num(df_, 3), Cell.Count(d1), Cell.Count(d2), Cell.Sig(dp));
        t.AddRow(["", "Based on trimmed mean"], Cell.Num(tf, 3), Cell.Count(t1), Cell.Count(t2), Cell.Sig(tp));
        t.Footnotes.Add("Tests the null hypothesis that the error variance of the dependent variable is equal across groups.");
        t.Footnotes.Add($"a. Dependent variable: {d.Dep.DisplayName}");
        t.Footnotes.Add($"b. Design: {DesignText(d)}");
        return t;
    }

    private static PivotTable EffectsTable(Design d, LinearModel full, int ssType, bool etasq)
    {
        var t = new PivotTable("Tests of Between-Subjects Effects");
        t.CornerLabels.Add("Source");
        string ssHead = ssType == 1 ? "Type I Sum of Squares" : "Type III Sum of Squares";
        if (etasq) t.Headers(ssHead, "df", "Mean Square", "F", "Sig.", "Partial Eta Squared");
        else t.Headers(ssHead, "df", "Mean Square", "F", "Sig.");

        double n = d.N;
        double ybar = d.Y.Select((y, i) => y * d.W[i]).Sum() / n;
        double ssTotal = d.Y.Select((y, i) => d.W[i] * y * y).Sum();
        double ssCTotal = d.Y.Select((y, i) => d.W[i] * (y - ybar) * (y - ybar)).Sum();
        int p = full.B.Count;
        double dfe = n - p, sse = full.Sse, mse = sse / dfe;
        double ssModel = ssCTotal - sse, dfModel = p - 1;

        var rows = new List<(string Label, double Ss, double Df, string Marker)> { ("Corrected Model", ssModel, dfModel, "a") };
        if (ssType == 3)
        {
            var noInt = LinearModel.Fit(d.Matrix(d.Terms, false), d.Y, d.W);
            rows.Add(("Intercept", noInt == null ? double.NaN : noInt.Sse - sse, 1, ""));
            foreach (var term in d.Terms)
            {
                var reduced = LinearModel.Fit(d.Matrix(d.Terms.Where(x => x != term), true), d.Y, d.W);
                rows.Add((term.Name, reduced == null ? double.NaN : reduced.Sse - sse, d.Columns(term), ""));
            }
        }
        else
        {
            rows.Add(("Intercept", n * ybar * ybar, 1, ""));
            double prev = ssCTotal;
            var included = new List<Term>();
            foreach (var term in d.Terms)
            {
                included.Add(term);
                var fit = LinearModel.Fit(d.Matrix(included, true), d.Y, d.W);
                double sseK = fit?.Sse ?? double.NaN;
                rows.Add((term.Name, prev - sseK, d.Columns(term), ""));
                prev = sseK;
            }
        }
        foreach (var (label, ss, df, marker) in rows)
        {
            double ms = ss / df, f = ms / mse, sig = 1 - FisherSnedecor.CDF(df, dfe, f);
            var cells = new List<Cell> { Cell.Num(ss, 3).WithMarker(marker), Cell.Count(df), Cell.Num(ms, 3), Cell.Num(f, 3), Cell.Sig(sig) };
            if (etasq) cells.Add(Cell.Num(ss / (ss + sse), 3));
            t.AddRow(label, cells.ToArray());
        }
        var tail = new List<(string, double, double, bool)> { ("Error", sse, dfe, true), ("Total", ssTotal, n, false), ("Corrected Total", ssCTotal, n - 1, false) };
        foreach (var (label, ss, df, showMs) in tail)
        {
            var cells = new List<Cell> { Cell.Num(ss, 3), Cell.Count(df), showMs ? Cell.Num(ss / df, 3) : Cell.Empty, Cell.Empty, Cell.Empty };
            if (etasq) cells.Add(Cell.Empty);
            t.AddRow(label, cells.ToArray()).GroupStart = label == "Error";
        }
        double r2 = ssModel / ssCTotal, adj = 1 - (1 - r2) * (n - 1) / dfe;
        t.Footnotes.Add($"Dependent Variable: {d.Dep.DisplayName}");
        t.Footnotes.Add($"a. R Squared = {Cell.FormatNumber(r2, 3, OutputSettings.Default)} (Adjusted R Squared = {Cell.FormatNumber(adj, 3, OutputSettings.Default)})");
        return t;
    }

    /// <summary>Parameter estimates with indicator coding, the last level of each factor redundant (as SPSS reports them).</summary>
    private static PivotTable ParameterEstimates(Design d, double dfe, double mse, double alpha, bool etasq)
    {
        var t = new PivotTable("Parameter Estimates");
        t.CornerLabels.Add("Parameter");
        string ci = $"{(1 - alpha) * 100:0.#}% Confidence Interval";
        if (etasq)
        {
            t.HeaderRow(new HeaderCell(""), new HeaderCell(""), new HeaderCell(""), new HeaderCell(""), new HeaderCell(ci, 2), new HeaderCell(""));
            t.Headers("B", "Std. Error", "t", "Sig.", "Lower Bound", "Upper Bound", "Partial Eta Squared");
        }
        else
        {
            t.HeaderRow(new HeaderCell(""), new HeaderCell(""), new HeaderCell(""), new HeaderCell(""), new HeaderCell(ci, 2));
            t.Headers("B", "Std. Error", "t", "Sig.", "Lower Bound", "Upper Bound");
        }
        // Parameters: intercept, then every combination of levels of each term (with covariates as multipliers).
        var labels = new List<string> { "Intercept" };
        var redundant = new List<bool> { false };
        var termLevels = new List<(Term Term, List<int[]> Combos)>();
        foreach (var term in d.Terms)
        {
            var facs = term.Vars.Where(d.Coding.ContainsKey).ToList();
            var combos = new List<int[]> { Array.Empty<int>() };
            foreach (var f in facs) combos = combos.SelectMany(cmb => Enumerable.Range(0, d.Coding[f].Levels.Count).Select(li => cmb.Append(li).ToArray())).ToList();
            termLevels.Add((term, combos));
            foreach (var cmb in combos)
            {
                int fi = 0;
                var parts = term.Vars.Select(v => d.Coding.ContainsKey(v) ? $"[{v.Name}={LevelText(d, v, cmb[fi++])}]" : v.Name).ToList();
                labels.Add(string.Join(" * ", parts));
                fi = 0;
                redundant.Add(facs.Select((f, k) => cmb[k] == d.Coding[f].Levels.Count - 1).Any(x => x));
            }
        }
        int n = d.Rows.Count;
        var keep = Enumerable.Range(0, labels.Count).Where(j => !redundant[j]).ToList();
        var x = Matrix<double>.Build.Dense(n, keep.Count, (i, jj) =>
        {
            int j = keep[jj];
            if (j == 0) return 1;
            int offset = 1;
            foreach (var (term, combos) in termLevels)
            {
                if (j < offset + combos.Count)
                {
                    var cmb = combos[j - offset];
                    double val = 1;
                    int fi = 0;
                    foreach (var v in term.Vars)
                        val *= d.Coding.TryGetValue(v, out var c) ? (c.Index[i] == cmb[fi++] ? 1 : 0) : d.CovValues[v][i];
                    return val;
                }
                offset += combos.Count;
            }
            return 0;
        });
        var fit = LinearModel.Fit(x, d.Y, d.W);
        double tc = StudentT.InvCDF(0, 1, dfe, 1 - alpha / 2);
        for (int j = 0, jj = 0; j < labels.Count; j++)
        {
            if (redundant[j])
            {
                var cells = new List<Cell> { Cell.Of("0").WithMarker("a"), Cell.Empty, Cell.Empty, Cell.Empty, Cell.Empty, Cell.Empty };
                if (etasq) cells.Add(Cell.Empty);
                t.AddRow(labels[j], cells.ToArray());
                continue;
            }
            double b = fit?.B[jj] ?? double.NaN;
            double se = fit == null ? double.NaN : M.Sqrt(fit.XtwxInverse[jj, jj] * mse);
            double tv = b / se, sig = 2 * StudentT.CDF(0, 1, dfe, -M.Abs(tv));
            int dec = 3;
            var row = new List<Cell> { Cell.Num(b, dec), Cell.Num(se, dec), Cell.Num(tv, 3), Cell.Sig(sig), Cell.Num(b - tc * se, dec), Cell.Num(b + tc * se, dec) };
            if (etasq) row.Add(Cell.Num(tv * tv / (tv * tv + dfe), 3));
            t.AddRow(labels[j], row.ToArray());
            jj++;
        }
        t.Footnotes.Add($"Dependent Variable: {d.Dep.DisplayName}");
        if (redundant.Any(r => r)) t.Footnotes.Add("a. This parameter is set to zero because it is redundant.");
        return t;
    }

    private static string LevelText(Design d, Variable f, int li)
    {
        var lv = d.Coding[f].Levels[li];
        return lv.Str ?? Dataset.FormatNumber(lv.Num, f);
    }

    // ---- estimated marginal means ---------------------------------------------------------------

    /// <summary>Contrast row for the population marginal mean at a combination of levels of <paramref name="fixedVars"/>:
    /// the average design row over all levels of the other factors, covariates at their means.</summary>
    private static double[] MarginalRow(Design d, Dictionary<Variable, int> fixedLevels)
    {
        var others = d.Factors.Where(f => !fixedLevels.ContainsKey(f)).ToList();
        var combos = new List<int[]> { Array.Empty<int>() };
        foreach (var f in others) combos = combos.SelectMany(cmb => Enumerable.Range(0, d.Coding[f].Levels.Count).Select(li => cmb.Append(li).ToArray())).ToList();
        var covMeans = d.Covariates.ToDictionary(v => v, v => d.CovValues[v].Select((x, i) => x * d.W[i]).Sum() / d.N);
        double[]? sum = null;
        foreach (var cmb in combos)
        {
            var row = new List<double> { 1 };
            foreach (var t in d.Terms)
                row.AddRange(d.TermColumns(t, v => fixedLevels.TryGetValue(v, out int li) ? li : cmb[others.IndexOf(v)], v => covMeans[v], indicator: false));
            sum ??= new double[row.Count];
            for (int j = 0; j < row.Count; j++) sum[j] += row[j] / combos.Count;
        }
        return sum!;
    }

    private static void EstimatedMeans(Session s, Design d, LinearModel full, double mse, double dfe, Subcommand em, double alpha, OutputProcedure p)
    {
        var spec = em.Args("TABLES") ?? throw new SyntaxException("UNIANOVA: /EMMEANS requires TABLES(...).");
        if (em.Has("COMPARE")) p.Warn("UNIANOVA: EMMEANS COMPARE (pairwise comparisons of estimated marginal means) is not supported yet.");
        var names = spec.Where(t => t.Kind == TokenKind.Identifier).Select(t => t.Text).ToList();
        bool overall = names.Count == 1 && names[0].Equals("OVERALL", StringComparison.OrdinalIgnoreCase);
        var vars = overall ? [] : names.Select(nm => d.Factors.FirstOrDefault(f => f.Name.Equals(nm, StringComparison.OrdinalIgnoreCase))
                                                    ?? throw new SyntaxException($"UNIANOVA: {nm} in EMMEANS is not a factor of the analysis.")).ToList();
        string ciHead = $"{(1 - alpha) * 100:0.#}% Confidence Interval";
        var t = new PivotTable(overall ? "Grand Mean" : string.Join(" * ", vars.Select(v => v.Name))) { RowLabelLevels = M.Max(1, vars.Count) };
        t.CornerLabels.AddRange(vars.Select(v => v.Name));
        t.HeaderRow(new HeaderCell(""), new HeaderCell(""), new HeaderCell(ciHead, 2));
        t.Headers("Mean", "Std. Error", "Lower Bound", "Upper Bound");
        double tc = StudentT.InvCDF(0, 1, dfe, 1 - alpha / 2);
        var cov = full.XtwxInverse * mse;
        int dec = Dec(d.Dep, 3);
        var combos = new List<int[]> { Array.Empty<int>() };
        foreach (var f in vars) combos = combos.SelectMany(cmb => Enumerable.Range(0, d.Coding[f].Levels.Count).Select(li => cmb.Append(li).ToArray())).ToList();
        int[]? prev = null;
        foreach (var cmb in combos)
        {
            var fixedLevels = vars.Select((v, k) => (v, cmb[k])).ToDictionary(x => x.v, x => x.Item2);
            var L = Vector<double>.Build.DenseOfArray(MarginalRow(d, fixedLevels));
            double mean = L.DotProduct(full.B), se = M.Sqrt(L.DotProduct(cov * L));
            var labels = vars.Select((v, k) => prev != null && k < vars.Count - 1 && Enumerable.Range(0, k + 1).All(q => prev[q] == cmb[q]) ? "" : d.Coding[v].Levels[cmb[k]].Label).ToList();
            var row = t.AddRow(labels.Count == 0 ? ["Mean"] : labels, Cell.Num(mean, dec), Cell.Num(se, dec), Cell.Num(mean - tc * se, dec), Cell.Num(mean + tc * se, dec));
            row.GroupStart = vars.Count > 1 && labels[0].Length > 0;
            prev = cmb;
        }
        t.Footnotes.Add($"Dependent Variable: {d.Dep.DisplayName}");
        if (d.Covariates.Count > 0)
            t.Footnotes.Add("a. Covariates appearing in the model are evaluated at the following values: " +
                            string.Join(", ", d.Covariates.Select(v => $"{v.Name} = {Cell.FormatNumber(d.CovValues[v].Select((x, i) => x * d.W[i]).Sum() / d.N, 4, OutputSettings.Default)}")) + ".");
        p.Add(t);
    }

    // ---- post hoc and plots ---------------------------------------------------------------------

    private static void PostHoc(Session s, Design d, Subcommand post, double mse, double dfe, double alpha, OutputProcedure p)
    {
        // POSTHOC = A B (TUKEY BONFERRONI) ; tests in parentheses apply to the factors before them.
        var tokens = post.Tokens;
        var facs = new List<Variable>();
        var tests = new List<string>();
        int i = 0;
        for (; i < tokens.Count && !tokens[i].IsPunct("("); i++)
            if (tokens[i].Kind == TokenKind.Identifier)
                facs.Add(d.Factors.FirstOrDefault(f => f.Name.Equals(tokens[i].Text, StringComparison.OrdinalIgnoreCase))
                         ?? throw new SyntaxException($"UNIANOVA: {tokens[i].Text} in /POSTHOC is not a factor of the analysis."));
        for (; i < tokens.Count; i++) if (tokens[i].Kind == TokenKind.Identifier) tests.Add(tokens[i].Text.ToUpperInvariant());
        var supported = new HashSet<string> { "TUKEY", "BONFERRONI", "SCHEFFE", "LSD", "SIDAK", "GH" };
        foreach (var u in tests.Where(x => !supported.Contains(x))) p.Warn($"UNIANOVA: post hoc test {u} is not supported yet.");
        tests = tests.Where(supported.Contains).ToList();
        if (facs.Count == 0 || tests.Count == 0) return;
        if (d.Covariates.Count > 0)
        {
            p.Warn("UNIANOVA: post hoc tests are not performed because there are covariates in the model. Use estimated marginal means instead.");
            return;
        }
        string note = $"Based on observed means. The error term is Mean Square(Error) = {Cell.FormatNumber(mse, 3, OutputSettings.Default)}.";
        bool title = false;
        foreach (var f in facs)
        {
            var (levels, idx) = d.Coding[f];
            if (levels.Count < 3)
            {
                p.Warn($"UNIANOVA: post hoc tests are not performed for {f.Name} because there are fewer than three groups.");
                continue;
            }
            var groups = levels.Select((lv, li) =>
            {
                var m = new Moments();
                for (int k = 0; k < d.Y.Length; k++) if (idx[k] == li) m.Add(d.Y[k], d.W[k]);
                return new MeansProcedures.GroupStats(lv.Label, m.W, m.Mean, m.StdDev, m.Variance, m.SeMean, m.Min, m.Max, m.Data.ToList());
            }).ToList();
            if (!title) { p.Add(new OutputTitle("Post Hoc Tests")); title = true; }
            p.Add(new OutputTitle(f.Name));
            p.Add(MeansProcedures.MultipleComparisons(d.Dep, f, groups, mse, dfe, tests, alpha, note));
        }
    }

    private static void ProfilePlots(Design d, LinearModel full, Subcommand plot, OutputProcedure p)
    {
        var spec = plot.Args("PROFILE");
        if (spec == null) return;
        // PROFILE(A B*C): terms separated by spaces, interactions joined by '*'.
        var terms = new List<List<string>>();
        bool joined = false;
        foreach (var tok in spec)
        {
            if (tok.IsPunct("*")) { joined = true; continue; }
            if (tok.Kind != TokenKind.Identifier) continue;
            if (joined && terms.Count > 0) terms[^1].Add(tok.Text); else terms.Add([tok.Text]);
            joined = false;
        }
        foreach (var term in terms)
        {
            if (term.Count > 1) { p.Warn("UNIANOVA: profile plots of interactions are not supported yet."); continue; }
            var f = d.Factors.FirstOrDefault(x => x.Name.Equals(term[0], StringComparison.OrdinalIgnoreCase))
                    ?? throw new SyntaxException($"UNIANOVA: {term[0]} in /PLOT is not a factor of the analysis.");
            var levels = d.Coding[f].Levels;
            var means = levels.Select((_, li) => Vector<double>.Build.DenseOfArray(MarginalRow(d, new() { [f] = li })).DotProduct(full.B)).ToList();
            p.Add(new ChartItem("Profile Plot", new LineChartSpec(levels.Select(l => l.Label).ToList(), means)
            { Title = $"Estimated Marginal Means of {d.Dep.DisplayName}", XLabel = f.DisplayName, YLabel = "Estimated Marginal Means" }));
        }
    }
}