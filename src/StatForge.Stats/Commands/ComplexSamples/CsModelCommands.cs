using System.Globalization;
using MathNet.Numerics.Distributions;
using MathNet.Numerics.LinearAlgebra;
using StatForge.Core.Data;
using StatForge.Core.Output;
using StatForge.Stats.Syntax;
using static StatForge.Stats.Commands.ProcUtil;
using Link = StatForge.Stats.Commands.AdvancedRegression.Link;
using M = System.Math;

namespace StatForge.Stats.Commands.ComplexSamples;

/// <summary>
/// CSGLM, CSLOGISTIC, CSORDINAL and CSCOXREG: linear, logistic (binary and multinomial), cumulative link and Cox regression for
/// complex samples. Parameters are pseudo-maximum-likelihood estimates with the sample weights; their covariance is the
/// Taylor-linearization (sandwich) estimate over the analysis design, and all tests use the design degrees of freedom.
/// </summary>
internal static class CsModelCommands
{
    private sealed record VarSpec(List<Variable> Lead, List<Token> Opts, List<Variable> Factors, List<Variable> Covs);

    private static VarSpec ParseVars(Session s, Command c, string proc, bool times)
    {
        var tk = c.Main.Tokens;
        int pos = 0;
        var lead = VarList.Resolve(s.Dataset, tk, ref pos);
        if (times ? lead.Count is < 1 or > 2 : lead.Count != 1)
            throw new SyntaxException(times ? $"{proc}: specify an end time variable, optionally preceded by a start time variable." : $"{proc}: specify exactly one dependent variable first.");
        var opts = new List<Token>();
        if (pos < tk.Count && tk[pos].IsPunct("("))
        {
            pos++;
            while (pos < tk.Count && !tk[pos].IsPunct(")")) opts.Add(tk[pos++]);
            pos++;
        }
        var factors = new List<Variable>();
        var covs = new List<Variable>();
        while (pos < tk.Count)
        {
            if (tk[pos].Is("BY")) { pos++; factors.AddRange(VarList.Resolve(s.Dataset, tk, ref pos)); }
            else if (tk[pos].Is("WITH")) { pos++; covs.AddRange(VarList.Resolve(s.Dataset, tk, ref pos)); }
            else throw new SyntaxException($"{proc}: unexpected \"{tk[pos].Text}\" in the variable list.");
        }
        RequireNumeric(covs, proc);
        var all = lead.Concat(factors).Concat(covs).ToList();
        if (all.Distinct().Count() != all.Count) throw new SyntaxException($"{proc}: a variable may be specified only once on the variable list.");
        return new VarSpec(lead, opts, factors, covs);
    }

    private static void CheckPlanVars(CsDesign design, CsModelOptions o, IEnumerable<Variable> vars, string proc)
    {
        var plan = design.DesignVars.ToHashSet();
        foreach (var v in vars)
        {
            if (plan.Contains(v)) throw new SyntaxException($"{proc}: the plan variable {v.Name} cannot be an analysis variable.");
            if (v == o.DomainVar) throw new SyntaxException($"{proc}: the DOMAIN variable {v.Name} cannot be an analysis variable.");
        }
        if (o.DomainVar != null && plan.Contains(o.DomainVar) && design.Plan.AnalysisWeight.Equals(o.DomainVar.Name, StringComparison.OrdinalIgnoreCase))
            throw new SyntaxException($"{proc}: the sample weight cannot be the DOMAIN variable.");
    }

    private static (bool Include, bool Only, bool Show) Intercept(Command c, string proc)
    {
        var sub = c.Sub("INTERCEPT");
        string inc = KeyValues.Word(sub, "INCLUDE"), show = KeyValues.Word(sub, "SHOW");
        if (inc is not ("" or "YES" or "NO" or "ONLY")) throw new SyntaxException($"{proc}: INTERCEPT INCLUDE must be YES, NO or ONLY.");
        if (inc == "ONLY" && c.HasSub("MODEL")) throw new SyntaxException($"{proc}: INTERCEPT INCLUDE=ONLY cannot be combined with MODEL.");
        return (inc != "NO", inc == "ONLY", show != "NO" || inc is "NO" or "ONLY");
    }

    private static string DfNote(CsModelContext ctx) => ctx.O.Df != null
        ? $"Sampling design degrees of freedom: {ctx.Df.ToString("G", CultureInfo.InvariantCulture)} (CRITERIA DF)."
        : $"Sampling design degrees of freedom: {ctx.Design.Df} (first-stage units {ctx.Design.PsuCount} minus strata {ctx.Design.StrataCount}).";

    private static string CatText(Category c) => c.Label;

    // ==== CSGLM ====================================================================================

    public static void Glm(Session s, Command c, OutputProcedure p)
    {
        const string Proc = "CSGLM";
        var ds = s.Dataset;
        var plan = CsUtil.LoadPlan(s, c, Proc);
        var o = CsModelOptions.Parse(s, c, Proc, CsKind.Glm);
        var spec = ParseVars(s, c, Proc, false);
        var dep = spec.Lead[0];
        if (spec.Opts.Count > 0) throw new SyntaxException($"{Proc}: unexpected parenthesized options after the dependent variable.");
        RequireNumeric([dep], Proc);
        var design = new CsDesign(s, plan, Proc, o.IncludeUser);
        CheckPlanVars(design, o, spec.Lead.Concat(spec.Factors).Concat(spec.Covs), Proc);
        var (inc, only, show) = Intercept(c, Proc);
        var terms = only ? [] : CsModelContext.ParseModel(s, c, Proc, spec.Factors, spec.Covs);
        if (!inc && terms.Count == 0) throw new SyntaxException($"{Proc}: the model has no intercept and no effects.");
        var ctx = CsModelContext.Build(s, Proc, CsKind.Glm, design, o, spec.Factors, spec.Covs, terms, inc,
            i => !s.IsMissing(dep, design.Rows[i]), spec.Covs);
        ctx.Unsupported(c, p);
        var y = ctx.Idx.Select(i => ds.GetNumeric(dep)[design.Rows[i]]).ToArray();
        var fit = CsModelFits.Linear(ctx.X, y, ctx.W, Proc, out var resid);
        ctx.Finish(fit);

        if (o.Pr("SAMPLEINFO", "SAMPLEINFO", "VARIABLEINFO", "SUMMARY")) ctx.SampleInfo(p);
        if (o.Pr("VARIABLEINFO", "SAMPLEINFO", "VARIABLEINFO", "SUMMARY"))
            ctx.VariableInfo(p, new[] { ("Dependent Variable", dep, false) }.Concat(spec.Factors.Select(f => ("Factor", f, true)))
                .Concat(spec.Covs.Select(v => ("Covariate", v, false))));
        if (o.Pr("SUMMARY", "SAMPLEINFO", "VARIABLEINFO", "SUMMARY"))
        {
            double sw = ctx.W.Sum();
            double ybar = inc ? ctx.W.Zip(y, (w, v) => w * v).Sum() / sw : 0;
            double sse = 0, sst = 0;
            for (int i = 0; i < y.Length; i++) { sse += ctx.W[i] * resid[i] * resid[i]; sst += ctx.W[i] * (y[i] - ybar) * (y[i] - ybar); }
            var t = p.Add(new PivotTable("Model Summary"));
            t.Headers("R Square");
            t.AddRow("", CsModelContext.Num(sst > 0 ? 1 - sse / sst : double.NaN));
            t.Footnotes.Add($"Dependent Variable: {dep.DisplayName}.");
            t.Footnotes.Add($"Model: {ctx.ModelText()}.");
        }
        ctx.EffectTests(p, dep.DisplayName, true);
        ctx.ParameterTable(p, dep.DisplayName, show, DfNote(ctx));
        ctx.CustomTests(c, p);
        EstimatedMeans(ctx, c, p, spec.Covs);
        ctx.CovTables(p);

        var save = c.Sub("SAVE");
        var pred = CsModelContext.SaveSpec(save, "PRED");
        var res = CsModelContext.SaveSpec(save, "RESID");
        if (pred.Present || res.Present)
        {
            var taken = new HashSet<string>();
            var cols = new List<(string, string, double[], int)>();
            var pv = new double[ds.CaseCount];
            var rv = new double[ds.CaseCount];
            Array.Fill(pv, double.NaN);
            Array.Fill(rv, double.NaN);
            for (int r = 0; r < ds.CaseCount; r++)
            {
                if (spec.Covs.Any(v => s.IsMissing(v, r))) continue;
                var full = ctx.Coding.CaseRow(r);
                if (full == null) continue;
                var x = ctx.Coding.FreePart(full);
                double f = 0;
                for (int j = 0; j < x.Length; j++) f += x[j] * ctx.B[j];
                pv[r] = f;
                if (!s.IsMissing(dep, r)) rv[r] = ds.GetNumeric(dep)[r] - f;
            }
            if (pred.Present) cols.Add((CsModelContext.Unique(ds, pred.Name ?? "Predicted", taken), $"Predicted Values: {dep.Name}", pv, 2));
            if (res.Present) cols.Add((CsModelContext.Unique(ds, res.Name ?? "Residual", taken), $"Residuals: {dep.Name}", rv, 2));
            ClassifyProcedures.SaveColumns(s, Proc, cols);
        }
    }

    // ---- estimated marginal means (CSGLM) ---------------------------------------------------------

    private static List<(string Label, double[] Coef)> ContrastCoefs(string type, List<Category> cats, int refIdx, List<double> metric)
    {
        int k = cats.Count;
        var list = new List<(string, double[])>();
        string L(int j) => cats[j].Label;
        switch (type)
        {
            case "DEVIATION":
                for (int j = 0; j < k; j++)
                {
                    if (j == refIdx) continue;
                    var v = Enumerable.Repeat(-1.0 / k, k).ToArray();
                    v[j] += 1;
                    list.Add(($"{L(j)} vs. Mean", v));
                }
                break;
            case "DIFFERENCE":
                for (int j = 1; j < k; j++)
                {
                    var v = new double[k];
                    for (int i = 0; i < j; i++) v[i] = -1.0 / j;
                    v[j] = 1;
                    list.Add(($"{L(j)} vs. Previous", v));
                }
                break;
            case "HELMERT":
                for (int j = 0; j < k - 1; j++)
                {
                    var v = new double[k];
                    v[j] = 1;
                    for (int i = j + 1; i < k; i++) v[i] = -1.0 / (k - j - 1);
                    list.Add(($"{L(j)} vs. Later", v));
                }
                break;
            case "REPEATED":
                for (int j = 0; j < k - 1; j++)
                {
                    var v = new double[k];
                    v[j] = 1; v[j + 1] = -1;
                    list.Add(($"{L(j)} vs. {L(j + 1)}", v));
                }
                break;
            case "POLYNOMIAL":
            {
                var mt = metric.Count == k ? metric : Enumerable.Range(1, k).Select(i => (double)i).ToList();
                if (mt.Distinct().Count() != k) throw new SyntaxException("CSGLM: POLYNOMIAL metric values must be unique.");
                var basis = new List<double[]> { Enumerable.Repeat(1.0, k).ToArray() };
                for (int d = 1; d < k; d++)
                {
                    var v = mt.Select(x => M.Pow(x, d)).ToArray();
                    foreach (var bv in basis)
                    {
                        double dot = v.Zip(bv, (a, b) => a * b).Sum();
                        for (int i = 0; i < k; i++) v[i] -= dot * bv[i];
                    }
                    double nrm = M.Sqrt(v.Sum(a => a * a));
                    for (int i = 0; i < k; i++) v[i] /= nrm;
                    if (basis.Count == 1) { double n0 = M.Sqrt(k); basis[0] = basis[0].Select(a => a / n0).ToArray(); }
                    basis.Add(v);
                    list.Add((d switch { 1 => "Linear", 2 => "Quadratic", 3 => "Cubic", _ => $"Order {d}" }, v));
                }
                break;
            }
            default: // SIMPLE
                for (int j = 0; j < k; j++)
                {
                    if (j == refIdx) continue;
                    var v = new double[k];
                    v[j] = 1; v[refIdx] = -1;
                    list.Add(($"{L(j)} vs. {L(refIdx)}", v));
                }
                break;
        }
        return list;
    }

    private static void EstimatedMeans(CsModelContext ctx, Command c, OutputProcedure p, List<Variable> covs)
    {
        var s = ctx.S;
        var coding = ctx.Coding;
        int n = 0;
        double tq = StudentT.InvCDF(0, 1, ctx.Df, 0.5 + ctx.O.Level / 200);
        foreach (var sub in c.Subs("EMMEANS"))
        {
            n++;
            var tables = new List<Variable>();
            if (KeyValues.Get(sub, "TABLES") is { } tt)
                foreach (var t in tt.Where(t => t.Kind == TokenKind.Identifier && !t.Is("BY")))
                {
                    var v = s.Dataset.Find(t.Text) ?? throw new SyntaxException($"CSGLM: EMMEANS: variable {t.Text} does not exist.");
                    if (!coding.IsFactor(v)) throw new SyntaxException($"CSGLM: EMMEANS TABLES: {v.Name} is not a factor.");
                    if (tables.Contains(v)) throw new SyntaxException($"CSGLM: EMMEANS TABLES: factors must be unique.");
                    tables.Add(v);
                }
            var covVal = covs.ToDictionary(v => v, v => Enumerable.Range(0, ctx.Idx.Length).Sum(i => ctx.W[i] * s.Dataset.GetNumeric(v)[ctx.Dataset(i)]) / ctx.W.Sum());
            if (KeyValues.Get(sub, "OTHER") is { } other)
            {
                int i = 0;
                while (i < other.Count)
                {
                    if (other[i].IsPunct("[") || other[i].IsPunct("]") || other[i].IsPunct(",")) { i++; continue; }
                    var v = s.Dataset.Find(other[i].Text);
                    if (v == null || !covs.Contains(v)) throw new SyntaxException($"CSGLM: EMMEANS OTHER: {other[i].Text} is not a covariate.");
                    i++;
                    if (i < other.Count && other[i].IsPunct("("))
                    {
                        i++;
                        var inner = new List<Token>();
                        while (i < other.Count && !other[i].IsPunct(")")) inner.Add(other[i++]);
                        i++;
                        if (inner.Count > 0 && !inner[0].Is("MEAN"))
                        {
                            int j = 0;
                            var nums = CsModelContext.Numbers(inner, ref j);
                            if (nums.Count != 1) throw new SyntaxException($"CSGLM: EMMEANS OTHER: {v.Name} needs a value or MEAN.");
                            covVal[v] = nums[0];
                        }
                    }
                }
            }
            var others = coding.Levels.Keys.Where(f => !tables.Contains(f)).ToList();
            // All level combinations of a factor list (last factor fastest).
            static List<int[]> Combos(List<int> counts)
            {
                var res = new List<int[]> { Array.Empty<int>() };
                foreach (var k in counts) res = res.SelectMany(a => Enumerable.Range(0, k).Select(l => a.Append(l).ToArray())).ToList();
                return res;
            }
            var otherCombos = Combos(others.Select(f => coding.Levels[f].Count).ToList());
            double[] CellL(int[] tl)
            {
                var acc = new double[coding.FullCount];
                foreach (var oc in otherCombos)
                {
                    var lev = new Dictionary<Variable, int>();
                    for (int k = 0; k < tables.Count; k++) lev[tables[k]] = tl[k];
                    for (int k = 0; k < others.Count; k++) lev[others[k]] = oc[k];
                    var row = coding.Row(v => lev[v], v => covVal.TryGetValue(v, out var x) ? x : 0)!;
                    for (int j = 0; j < acc.Length; j++) acc[j] += row[j] / otherCombos.Count;
                }
                return coding.FreePart(acc);
            }
            var b = Vector<double>.Build.DenseOfArray(ctx.B);
            var cells = Combos(tables.Select(f => coding.Levels[f].Count).ToList());
            string name = tables.Count == 0 ? "Overall" : string.Join(" * ", tables.Select(f => f.Name));
            var t2 = p.Add(new PivotTable($"Estimated Marginal Means {n}: {name}") { RowLabelLevels = M.Max(1, tables.Count) });
            string lv = $"{ctx.O.Level.ToString("0.##", CultureInfo.InvariantCulture)}% Confidence Interval";
            t2.HeaderRow(new HeaderCell("", 2), new HeaderCell(lv, 2));
            t2.Headers("Mean", "Std. Error", "Lower", "Upper");
            t2.CornerLabels.AddRange(tables.Count == 0 ? [""] : tables.Select(f => f.DisplayName));
            foreach (var cell in cells)
            {
                var l = Vector<double>.Build.DenseOfArray(CellL(cell));
                double est = l * b, se = M.Sqrt(l * (ctx.Cov * l));
                var labels = tables.Count == 0 ? new[] { "Overall" } : tables.Select((f, k) => coding.Levels[f][cell[k]].Label).ToArray();
                t2.AddRow(labels, CsModelContext.Num(est), CsModelContext.Num(se), CsModelContext.Num(est - tq * se), CsModelContext.Num(est + tq * se));
            }
            var covNote = string.Join(", ", covVal.Select(kv => $"{kv.Key.Name} = {kv.Value.ToString("0.###", CultureInfo.InvariantCulture)}"));
            if (covNote != "") t2.Footnotes.Add($"Covariates appearing in the model are evaluated at: {covNote}.");

            var cmpTok = KeyValues.Get(sub, "COMPARE");
            if (cmpTok is not { Count: > 0 }) continue;
            var f0 = s.Dataset.Find(cmpTok[0].Text);
            if (f0 == null || !tables.Contains(f0)) throw new SyntaxException("CSGLM: EMMEANS COMPARE must name a factor on TABLES.");
            var ct = KeyValues.Get(sub, "CONTRAST");
            string type = ct is { Count: > 0 } ? ct[0].Text.ToUpperInvariant() : "SIMPLE";
            if (type is not ("SIMPLE" or "DEVIATION" or "DIFFERENCE" or "HELMERT" or "REPEATED" or "POLYNOMIAL"))
                throw new SyntaxException($"CSGLM: unknown CONTRAST type {type}.");
            var inner2 = KeyValues.Inner(ct);
            var fc = coding.Levels[f0];
            int refIdx = fc.Count - 1;
            var metric = new List<double>();
            if (inner2.Count > 0)
            {
                if (type == "POLYNOMIAL") { int j = 0; metric = CsModelContext.Numbers(inner2, ref j); }
                else
                {
                    string text = string.Concat(inner2.Select(x => x.Text));
                    int k = fc.FindIndex(cat => cat.Str != null ? cat.Str.TrimEnd() == text.TrimEnd() : double.TryParse(text, NumberStyles.Float, CultureInfo.InvariantCulture, out var d) && d == cat.Num);
                    if (k >= 0) refIdx = k; else p.Warn($"CSGLM: the reference value {text} does not exist for {f0.Name}; the highest level is used.");
                }
            }
            var coefs = ContrastCoefs(type, fc, refIdx, metric);
            int fi = tables.IndexOf(f0);
            var rest = tables.Where(f => f != f0).ToList();
            foreach (var rc in Combos(rest.Select(f => coding.Levels[f].Count).ToList()))
            {
                var rows = new List<(string, double[], double)>();
                foreach (var (label, cv) in coefs)
                {
                    var l = new double[ctx.B.Length];
                    for (int lvl = 0; lvl < fc.Count; lvl++)
                    {
                        if (cv[lvl] == 0) continue;
                        var tl = new int[tables.Count];
                        int ri = 0;
                        for (int k = 0; k < tables.Count; k++) tl[k] = k == fi ? lvl : rc[ri++];
                        var cl = CellL(tl);
                        for (int j = 0; j < l.Length; j++) l[j] += cv[lvl] * cl[j];
                    }
                    rows.Add((label, l, 0));
                }
                string at = rest.Count == 0 ? "" : " (" + string.Join(", ", rest.Select((f, k) => $"{f.Name} = {coding.Levels[f][rc[k]].Label}")) + ")";
                ctx.ContrastTables(p, $"Estimated Marginal Means {n}: {f0.Name} comparisons{at}", rows, null);
            }
        }
    }

    // ==== categorical responses ==================================================================

    private static void PseudoR2(OutputProcedure p, CsFit fit, double n, string depName, string? linkNote)
    {
        double cs = 1 - M.Exp(2 * (fit.LogLik0 - fit.LogLik) / n);
        double nk = cs / (1 - M.Exp(2 * fit.LogLik0 / n));
        double mf = 1 - fit.LogLik / fit.LogLik0;
        var t = p.Add(new PivotTable("Pseudo R Squares"));
        t.AddRow("Cox and Snell", CsModelContext.Num(cs));
        t.AddRow("Nagelkerke", CsModelContext.Num(nk));
        t.AddRow("McFadden", CsModelContext.Num(mf));
        t.Footnotes.Add($"Dependent Variable: {depName}.");
        if (linkNote != null) t.Footnotes.Add(linkNote);
        t.Footnotes.Add("Computed from the weighted pseudo-log-likelihoods of the fitted and the intercept-only models.");
    }

    private static void ClassTable(OutputProcedure p, List<Category> cats, int[] y, Func<int, double[]> probs, double[] w, string depName)
    {
        int J = cats.Count;
        var tab = new double[J, J];
        for (int i = 0; i < y.Length; i++)
        {
            var pr = probs(i);
            int best = 0;
            for (int j = 1; j < J; j++) if (pr[j] > pr[best]) best = j;
            tab[y[i], best] += w[i];
        }
        var t = p.Add(new PivotTable("Classification"));
        t.HeaderRow(new HeaderCell("Predicted", J + 1));
        t.Headers(cats.Select(CatText).Append("Percent Correct").ToArray());
        t.CornerLabels.Add("Observed");
        double total = 0, correct = 0;
        var colSum = new double[J];
        for (int a = 0; a < J; a++)
        {
            double rowSum = 0;
            for (int b = 0; b < J; b++) { rowSum += tab[a, b]; colSum[b] += tab[a, b]; }
            total += rowSum;
            correct += tab[a, a];
            t.AddRow(CatText(cats[a]), Enumerable.Range(0, J).Select(b => Cell.Num(tab[a, b], 3)).Append(rowSum > 0 ? Cell.Pct(100 * tab[a, a] / rowSum) : Cell.Empty).ToArray());
        }
        t.AddRow("Overall Percent", Enumerable.Range(0, J).Select(b => Cell.Pct(100 * colSum[b] / total)).Append(Cell.Pct(100 * correct / total)).ToArray()).GroupStart = true;
        t.Footnotes.Add($"Dependent Variable: {depName}. Cell entries are estimated population sizes.");
    }

    private static int RefCategory(List<Category> cats, List<Token> opts, OutputProcedure p, string proc, Variable dep)
    {
        if (opts.Count == 0 || opts[0].Is("HIGH")) return cats.Count - 1;
        if (opts[0].Is("LOW")) return 0;
        string text = string.Concat(opts.Select(t => t.Text));
        int k = cats.FindIndex(c => c.Str != null ? c.Str.TrimEnd() == text.TrimEnd() : double.TryParse(text, NumberStyles.Float, CultureInfo.InvariantCulture, out var d) && d == c.Num);
        if (k < 0) { p.Warn($"{proc}: the reference category {text} does not occur for {dep.Name}; the highest category is used."); return cats.Count - 1; }
        return k;
    }

    // ==== CSLOGISTIC ===============================================================================

    public static void Logistic(Session s, Command c, OutputProcedure p)
    {
        const string Proc = "CSLOGISTIC";
        var ds = s.Dataset;
        var plan = CsUtil.LoadPlan(s, c, Proc);
        var o = CsModelOptions.Parse(s, c, Proc, CsKind.Logistic);
        var spec = ParseVars(s, c, Proc, false);
        var dep = spec.Lead[0];
        var design = new CsDesign(s, plan, Proc, o.IncludeUser);
        CheckPlanVars(design, o, spec.Lead.Concat(spec.Factors).Concat(spec.Covs), Proc);
        var (inc, only, show) = Intercept(c, Proc);
        var terms = only ? [] : CsModelContext.ParseModel(s, c, Proc, spec.Factors, spec.Covs);
        if (!inc && terms.Count == 0) throw new SyntaxException($"{Proc}: the model has no intercept and no effects.");
        var ctx = CsModelContext.Build(s, Proc, CsKind.Logistic, design, o, spec.Factors, spec.Covs, terms, inc,
            i => !s.IsMissing(dep, design.Rows[i]), spec.Covs);
        ctx.Unsupported(c, p);
        var cats = Categories(s, dep, ctx.Idx.Select(i => design.Rows[i]));
        if (cats.Count < 2) throw new SyntaxException($"{Proc}: the dependent variable {dep.Name} must have at least two categories.");
        int refCat = RefCategory(cats, spec.Opts, p, Proc, dep);
        var y = ctx.Idx.Select(i => cats.FindIndex(cat => KeyOf(cat).Equals(Key(s, dep, design.Rows[i])))).ToArray();
        int J = cats.Count;
        int interceptCol = ctx.Coding.InterceptIsParameter && ctx.Coding.Free.Length > 0 && ctx.Coding.Free[0] == 0 ? 0 : -1;
        var fit = CsModelFits.Logistic(ctx.X, y, ctx.W, J, refCat, interceptCol, o, Proc);
        ctx.Blocks = J - 1;
        ctx.BlockLabels = Enumerable.Range(0, J).Where(j => j != refCat).Select(j => CatText(cats[j])).ToList();
        ctx.Finish(fit);
        if (!fit.Converged) p.Warn($"{Proc}: the maximum number of iterations was reached before convergence. The results may not be valid.");
        string note = $"The reference category is {CatText(cats[refCat])}.";

        string[] defs = ["SAMPLEINFO", "VARIABLEINFO", "SUMMARY"];
        if (o.Pr("SAMPLEINFO", defs)) ctx.SampleInfo(p);
        if (o.Pr("VARIABLEINFO", defs))
            ctx.VariableInfo(p, new[] { ("Dependent Variable", dep, true) }.Concat(spec.Factors.Select(f => ("Factor", f, true)))
                .Concat(spec.Covs.Select(v => ("Covariate", v, false))));
        if (o.Pr("SUMMARY", defs)) PseudoR2(p, fit, ctx.W.Sum(), dep.DisplayName, null);
        ctx.History(p, fit);
        ctx.EffectTests(p, dep.DisplayName, true);
        ctx.ParameterTable(p, dep.DisplayName, show, note);
        ctx.OddsRatios(c, p, dep.DisplayName, note);
        if (o.Pr("CLASSTABLE")) ClassTable(p, cats, y, i => CsModelFits.LogisticProbs(fit.B, ctx.X[i], J, refCat), ctx.W, dep.DisplayName);
        ctx.CustomTests(c, p);
        ctx.CovTables(p);

        var save = c.Sub("SAVE");
        var pp = CsModelContext.SaveSpec(save, "PREDPROB");
        var pvSpec = CsModelContext.SaveSpec(save, "PREDVAL");
        if (pp.Present || pvSpec.Present)
        {
            var taken = new HashSet<string>();
            var cols = new List<(string, string, double[], int)>();
            int np = M.Min(pp.Count, J);
            var probs = Enumerable.Range(0, np).Select(_ => Fill(ds.CaseCount)).ToArray();
            var pred = Fill(ds.CaseCount);
            for (int r = 0; r < ds.CaseCount; r++)
            {
                if (spec.Covs.Any(v => s.IsMissing(v, r))) continue;
                var full = ctx.Coding.CaseRow(r);
                if (full == null) continue;
                var pr = CsModelFits.LogisticProbs(fit.B, ctx.Coding.FreePart(full), J, refCat);
                for (int j = 0; j < np; j++) probs[j][r] = pr[j];
                int best = 0;
                for (int j = 1; j < J; j++) if (pr[j] > pr[best]) best = j;
                pred[r] = dep.IsNumeric ? cats[best].Num : best + 1;
            }
            if (pp.Present)
                for (int j = 0; j < np; j++)
                    cols.Add((CsModelContext.Unique(ds, $"{pp.Name ?? "PredictedProbability"}_{j + 1}", taken), $"Predicted Probability: {dep.Name} = {CatText(cats[j])}", probs[j], 3));
            if (pvSpec.Present)
            {
                if (!dep.IsNumeric) p.Warn($"{Proc}: PREDVAL for a string dependent variable saves the category number.");
                cols.Add((CsModelContext.Unique(ds, pvSpec.Name ?? "PredictedValue", taken), $"Predicted Value: {dep.Name}", pred, 0));
            }
            ClassifyProcedures.SaveColumns(s, Proc, cols);
        }
    }

    private static double[] Fill(int n) { var a = new double[n]; Array.Fill(a, double.NaN); return a; }

    // ==== CSORDINAL ================================================================================

    public static void Ordinal(Session s, Command c, OutputProcedure p)
    {
        const string Proc = "CSORDINAL";
        var ds = s.Dataset;
        var plan = CsUtil.LoadPlan(s, c, Proc);
        var o = CsModelOptions.Parse(s, c, Proc, CsKind.Ordinal);
        var spec = ParseVars(s, c, Proc, false);
        var dep = spec.Lead[0];
        bool descending = spec.Opts.Any(t => t.Is("DESCENDING"));
        if (c.HasSub("INTERCEPT")) throw new SyntaxException($"{Proc}: the INTERCEPT subcommand is not available; the model always has thresholds.");
        var linkWord = KeyValues.Word(c.Sub("LINK"), "FUNCTION");
        var link = linkWord switch
        {
            "" or "LOGIT" => Link.Logit,
            "PROBIT" => Link.Probit,
            "CLOGLOG" => Link.Cloglog,
            "NLOGLOG" => Link.Nloglog,
            "CAUCHIT" => Link.Cauchit,
            _ => throw new SyntaxException($"{Proc}: unknown link function {linkWord}."),
        };
        string linkName = link switch { Link.Logit => "Logit", Link.Probit => "Probit", Link.Cloglog => "Complementary Log-log", Link.Nloglog => "Negative Log-log", _ => "Cauchit" };
        var design = new CsDesign(s, plan, Proc, o.IncludeUser);
        CheckPlanVars(design, o, spec.Lead.Concat(spec.Factors).Concat(spec.Covs), Proc);
        var terms = CsModelContext.ParseModel(s, c, Proc, spec.Factors, spec.Covs);
        var ctx = CsModelContext.Build(s, Proc, CsKind.Ordinal, design, o, spec.Factors, spec.Covs, terms, false,
            i => !s.IsMissing(dep, design.Rows[i]), spec.Covs);
        ctx.Unsupported(c, p, "NONPARALLEL");
        var cats = Categories(s, dep, ctx.Idx.Select(i => design.Rows[i]));
        if (descending) cats.Reverse();
        if (cats.Count < 2) throw new SyntaxException($"{Proc}: the dependent variable {dep.Name} must have at least two categories.");
        int J = cats.Count;
        var y = ctx.Idx.Select(i => cats.FindIndex(cat => KeyOf(cat).Equals(Key(s, dep, design.Rows[i])))).ToArray();
        var fit = CsModelFits.Ordinal(ctx.X, y, ctx.W, J, link, o, Proc);
        ctx.Lead = J - 1;
        ctx.LeadNames = Enumerable.Range(0, J - 1).Select(j => $"Threshold [{dep.Name}={CatText(cats[j])}]").ToList();
        ctx.Finish(fit);
        if (!fit.Converged) p.Warn($"{Proc}: the maximum number of iterations was reached before convergence. The results may not be valid.");
        string linkNote = $"Link function: {linkName}.";

        string[] defs = ["SAMPLEINFO", "VARIABLEINFO", "SUMMARY"];
        if (o.Pr("SAMPLEINFO", defs)) ctx.SampleInfo(p);
        if (o.Pr("VARIABLEINFO", defs))
            ctx.VariableInfo(p, new[] { ("Dependent Variable", dep, true) }.Concat(spec.Factors.Select(f => ("Factor", f, true)))
                .Concat(spec.Covs.Select(v => ("Covariate", v, false))));
        if (o.Pr("SUMMARY", defs)) PseudoR2(p, fit, ctx.W.Sum(), dep.DisplayName, linkNote);
        ctx.History(p, fit);
        ctx.EffectTests(p, dep.DisplayName, true);
        ctx.ParameterTable(p, dep.DisplayName, false, linkNote);
        ctx.OddsRatios(c, p, dep.DisplayName, $"{linkNote} Odds ratios refer to the odds of a higher category (exp of the location contrast).");
        double[] Probs(double[] xi)
        {
            var cum = CsModelFits.OrdinalCum(fit.B, xi, J, link);
            return Enumerable.Range(0, J).Select(j => cum[j] - (j > 0 ? cum[j - 1] : 0)).ToArray();
        }
        if (o.Pr("CLASSTABLE")) ClassTable(p, cats, y, i => Probs(ctx.X[i]), ctx.W, dep.DisplayName);
        ctx.CustomTests(c, p);
        ctx.CovTables(p);

        var save = c.Sub("SAVE");
        var cp = CsModelContext.SaveSpec(save, "CUMPROB");
        var pp = CsModelContext.SaveSpec(save, "PREDPROB");
        var pv = CsModelContext.SaveSpec(save, "PREDVAL");
        var pvp = CsModelContext.SaveSpec(save, "PREDVALPROB");
        var ovp = CsModelContext.SaveSpec(save, "OBSVALPROB");
        if (cp.Present || pp.Present || pv.Present || pvp.Present || ovp.Present)
        {
            var taken = new HashSet<string>();
            int nc = M.Min(cp.Count, J - 1), np = M.Min(pp.Count, J);
            var cum = Enumerable.Range(0, nc).Select(_ => Fill(ds.CaseCount)).ToArray();
            var prb = Enumerable.Range(0, np).Select(_ => Fill(ds.CaseCount)).ToArray();
            var pred = Fill(ds.CaseCount); var predP = Fill(ds.CaseCount); var obsP = Fill(ds.CaseCount);
            for (int r = 0; r < ds.CaseCount; r++)
            {
                if (spec.Covs.Any(v => s.IsMissing(v, r))) continue;
                var full = ctx.Coding.CaseRow(r);
                if (full == null) continue;
                var xi = ctx.Coding.FreePart(full);
                var cu = CsModelFits.OrdinalCum(fit.B, xi, J, link);
                var pr = Probs(xi);
                for (int j = 0; j < nc; j++) cum[j][r] = cu[j];
                for (int j = 0; j < np; j++) prb[j][r] = pr[j];
                int best = 0;
                for (int j = 1; j < J; j++) if (pr[j] > pr[best]) best = j;
                pred[r] = dep.IsNumeric ? cats[best].Num : best + 1;
                predP[r] = pr[best];
                if (!s.IsMissing(dep, r))
                {
                    int yo = cats.FindIndex(cat => KeyOf(cat).Equals(Key(s, dep, r)));
                    if (yo >= 0) obsP[r] = pr[yo];
                }
            }
            var cols = new List<(string, string, double[], int)>();
            for (int j = 0; j < nc; j++) cols.Add((CsModelContext.Unique(ds, $"{cp.Name ?? "CumulativeProbability"}_{j + 1}", taken), $"Cumulative Probability: {dep.Name} <= {CatText(cats[j])}", cum[j], 3));
            for (int j = 0; j < np; j++) cols.Add((CsModelContext.Unique(ds, $"{pp.Name ?? "PredictedProbability"}_{j + 1}", taken), $"Predicted Probability: {dep.Name} = {CatText(cats[j])}", prb[j], 3));
            if (pv.Present) cols.Add((CsModelContext.Unique(ds, pv.Name ?? "PredictedValue", taken), $"Predicted Value: {dep.Name}", pred, 0));
            if (pvp.Present) cols.Add((CsModelContext.Unique(ds, pvp.Name ?? "PredictedValueProbability", taken), "Predicted Value Probability", predP, 3));
            if (ovp.Present) cols.Add((CsModelContext.Unique(ds, ovp.Name ?? "ObservedValueProbability", taken), "Observed Value Probability", obsP, 3));
            ClassifyProcedures.SaveColumns(s, Proc, cols);
        }
    }

    // ==== CSCOXREG =================================================================================

    private static Func<int, bool> StatusTest(Session s, Variable status, List<Token> spec, string proc)
    {
        var singles = new List<string>();
        var ranges = new List<(double Lo, double Hi)>();
        int i = 0;
        while (i < spec.Count)
        {
            if (spec[i].IsPunct(",")) { i++; continue; }
            if (status.IsString)
            {
                if (spec[i].Kind != TokenKind.String) throw new SyntaxException($"{proc}: STATUS values of a string variable must be quoted.");
                singles.Add(spec[i++].Text.TrimEnd());
                continue;
            }
            var a = CsModelContext.Numbers(spec, ref i);
            if (a.Count == 0) throw new SyntaxException($"{proc}: unexpected \"{spec[i].Text}\" in the STATUS value list.");
            for (int k = 0; k < a.Count - 1; k++) ranges.Add((a[k], a[k]));
            double last = a[^1];
            if (i < spec.Count && spec[i].Is("THRU"))
            {
                i++;
                var b = CsModelContext.Numbers(spec, ref i);
                if (b.Count == 0) throw new SyntaxException($"{proc}: THRU needs an upper value.");
                ranges.Add((last, b[0]));
                for (int k = 1; k < b.Count; k++) ranges.Add((b[k], b[k]));
            }
            else ranges.Add((last, last));
        }
        if (singles.Count == 0 && ranges.Count == 0) throw new SyntaxException($"{proc}: STATUS needs a value list in parentheses.");
        return r =>
        {
            if (status.IsString) return singles.Contains(s.Dataset.GetString(status)[r].TrimEnd());
            double v = s.Dataset.GetNumeric(status)[r];
            return ranges.Any(x => v >= x.Lo && v <= x.Hi);
        };
    }

    public static void Cox(Session s, Command c, OutputProcedure p)
    {
        const string Proc = "CSCOXREG";
        var ds = s.Dataset;
        var plan = CsUtil.LoadPlan(s, c, Proc);
        var o = CsModelOptions.Parse(s, c, Proc, CsKind.Cox);
        var spec = ParseVars(s, c, Proc, true);
        RequireNumeric(spec.Lead, Proc);
        if (spec.Opts.Count > 0) throw new SyntaxException($"{Proc}: unexpected parenthesized options after the time variables.");
        var vs = c.Sub("VARIABLES") ?? throw new SyntaxException($"{Proc}: /VARIABLES STATUS = varname(values) is required.");
        var stTok = KeyValues.Get(vs, "STATUS") ?? throw new SyntaxException($"{Proc}: /VARIABLES STATUS = varname(values) is required.");
        var status = ds.Find(stTok.FirstOrDefault().Text ?? "") ?? throw new SyntaxException($"{Proc}: the STATUS variable does not exist.");
        var isEvent = StatusTest(s, status, KeyValues.Inner(stTok), Proc);
        Variable? idVar = KeyValues.Get(vs, "ID") is { Count: > 0 } it ? ds.Find(it[0].Text) ?? throw new SyntaxException($"{Proc}: the ID variable {it[0].Text} does not exist.") : null;
        Variable? bsVar = KeyValues.Get(vs, "BASELINESTRATA") is { Count: > 0 } bt ? ds.Find(bt[0].Text) ?? throw new SyntaxException($"{Proc}: the BASELINESTRATA variable {bt[0].Text} does not exist.") : null;
        var design = new CsDesign(s, plan, Proc, o.IncludeUser);
        var extraVars = new[] { status, idVar, bsVar }.Where(v => v != null).Select(v => v!).ToList();
        CheckPlanVars(design, o, spec.Lead.Concat(spec.Factors).Concat(spec.Covs).Concat(extraVars), Proc);
        foreach (var v in extraVars)
            if (spec.Lead.Concat(spec.Factors).Concat(spec.Covs).Contains(v)) throw new SyntaxException($"{Proc}: {v.Name} cannot be on the variable list.");
        if (c.HasSub("INTERCEPT")) throw new SyntaxException($"{Proc}: the INTERCEPT subcommand is not available.");

        var endVar = spec.Lead[^1];
        var startVar = spec.Lead.Count == 2 ? spec.Lead[0] : null;
        // Start times: given, implied by ID (previous end time of the subject in file order), or 0.
        var start = new double[ds.CaseCount];
        if (startVar == null && idVar == null) Array.Fill(start, double.NegativeInfinity);
        if (startVar != null) for (int r = 0; r < ds.CaseCount; r++) start[r] = s.IsMissing(startVar, r) ? double.NaN : ds.GetNumeric(startVar)[r];
        else if (idVar != null)
        {
            var last = new Dictionary<object, double>();
            for (int r = 0; r < ds.CaseCount; r++)
            {
                if (!s.IsSelected(r) || s.IsMissing(endVar, r)) continue;
                var key = Key(s, idVar, r);
                start[r] = last.TryGetValue(key, out var prev) ? prev : 0;
                last[key] = ds.GetNumeric(endVar)[r];
            }
        }
        bool TimeValid(int r)
        {
            if (s.IsMissing(endVar, r) || s.IsMissing(status, r)) return false;
            double e = ds.GetNumeric(endVar)[r], b = start[r];
            if (double.IsNaN(b) || e < 0 || !(e > b) || (startVar != null && b < 0)) return false;
            if (bsVar != null && s.IsMissing(bsVar, r)) return false;
            if (idVar != null && s.IsMissing(idVar, r)) return false;
            return true;
        }
        var terms = CsModelContext.ParseModel(s, c, Proc, spec.Factors, spec.Covs);
        if (o.Print != null && o.Print.Contains("BASELINE")) p.Warn($"{Proc}: PRINT BASELINE is not supported in this version.");
        if (o.Print != null && o.Print.Contains("RISKINFO")) p.Warn($"{Proc}: PRINT RISKINFO is not supported in this version.");
        var ctx = CsModelContext.Build(s, Proc, CsKind.Cox, design, o, spec.Factors, spec.Covs, terms, false,
            i => TimeValid(design.Rows[i]), spec.Covs);
        ctx.Unsupported(c, p, "TESTASSUMPTIONS", "PLOT", "PATTERN");
        if (ctx.P == 0) p.Warn($"{Proc}: the model has no effects; only the baseline is estimated.");

        var bsKeys = new Dictionary<string, int>();
        var data = new CsModelFits.CoxData
        {
            Start = ctx.Idx.Select(i => start[design.Rows[i]]).ToArray(),
            Stop = ctx.Idx.Select(i => ds.GetNumeric(endVar)[design.Rows[i]]).ToArray(),
            Event = ctx.Idx.Select(i => isEvent(design.Rows[i])).ToArray(),
            Stratum = ctx.Idx.Select(i =>
            {
                if (bsVar == null) return 0;
                string k = s.StringValue(bsVar, design.Rows[i]);
                if (!bsKeys.TryGetValue(k, out int id)) bsKeys[k] = id = bsKeys.Count;
                return id;
            }).ToArray(),
            X = ctx.X,
            W = ctx.W,
            Efron = !o.BreslowTies,
        };
        if (!data.Event.Any()) throw new SyntaxException($"{Proc}: there are no events among the valid cases.");
        var fit = CsModelFits.Cox(data, o, Proc, out var mart);
        if (ctx.P > 0) ctx.Finish(fit);
        if (!fit.Converged) p.Warn($"{Proc}: the maximum number of iterations was reached before convergence. The results may not be valid.");
        string tiesNote = $"Ties are handled by the {(o.BreslowTies ? "Breslow" : "Efron")} method.";

        string[] defs = ["SAMPLEINFO", "EVENTINFO"];
        if (o.Pr("SAMPLEINFO", defs)) ctx.SampleInfo(p);
        if (o.Pr("EVENTINFO", defs))
        {
            var t = p.Add(new PivotTable("Event Information"));
            t.Headers("Unweighted Count", "Population Size", "Percent");
            double tot = ctx.W.Sum(), ev = 0;
            int nev = 0;
            for (int i = 0; i < data.Event.Length; i++) if (data.Event[i]) { ev += ctx.W[i]; nev++; }
            t.AddRow("Event", Cell.Count(nev), Cell.Num(ev, 3), Cell.Pct(100 * ev / tot));
            t.AddRow("Censored", Cell.Count(data.Event.Length - nev), Cell.Num(tot - ev, 3), Cell.Pct(100 * (tot - ev) / tot));
            t.AddRow("Total", Cell.Count(data.Event.Length), Cell.Num(tot, 3), Cell.Pct(100)).GroupStart = true;
            if (bsVar != null) t.Footnotes.Add($"Baseline strata: {bsVar.Name} ({bsKeys.Count} strata).");
        }
        if (ctx.P == 0) return;
        ctx.History(p, fit);
        ctx.EffectTests(p, endVar.DisplayName, false);
        ctx.ParameterTable(p, endVar.DisplayName, false, tiesNote);
        ctx.CustomTests(c, p);
        ctx.CovTables(p);

        var save = c.Sub("SAVE");
        if (save == null) return;
        foreach (var k in new[] { "SCHOENFELD", "DEVIANCE", "AGGMARTINGALE", "AGGDEVIANCE", "AGGCOXSNELL", "AGGSCORE", "AGGDFBETA", "SURVIVAL", "LCL_SURVIVAL", "UCL_SURVIVAL", "CUMHAZARD", "LCL_CUMHAZARD", "UCL_CUMHAZARD" })
            if (save.Has(k)) p.Warn($"{Proc}: SAVE {k} is not supported in this version.");
        var taken = new HashSet<string>();
        var cols = new List<(string, string, double[], int)>();
        double[] PerCase(Func<int, double> f) { var a = Fill(ds.CaseCount); for (int i = 0; i < ctx.Idx.Length; i++) a[ctx.Dataset(i)] = f(i); return a; }
        var labels = ctx.ParamLabels();
        var xb = CsModelContext.SaveSpec(save, "XBETA");
        if (xb.Present)
        {
            var a = Fill(ds.CaseCount);
            for (int r = 0; r < ds.CaseCount; r++)
            {
                if (spec.Covs.Any(v => s.IsMissing(v, r)) || ctx.Coding.CaseRow(r) is not { } full) continue;
                var x = ctx.Coding.FreePart(full);
                a[r] = x.Select((v, j) => v * ctx.B[j]).Sum();
            }
            cols.Add((CsModelContext.Unique(ds, xb.Name ?? "XBeta", taken), "Linear Predictor", a, 3));
        }
        var mg = CsModelContext.SaveSpec(save, "MARTINGALE");
        if (mg.Present) cols.Add((CsModelContext.Unique(ds, mg.Name ?? "Martingale", taken), "Martingale Residual", PerCase(i => mart[i]), 3));
        var cs = CsModelContext.SaveSpec(save, "COXSNELL");
        if (cs.Present) cols.Add((CsModelContext.Unique(ds, cs.Name ?? "CoxSnell", taken), "Cox-Snell Residual", PerCase(i => (data.Event[i] ? 1 : 0) - mart[i]), 3));
        var sc = CsModelContext.SaveSpec(save, "SCORE");
        if (sc.Present)
            for (int j = 0; j < M.Min(sc.Count, ctx.P); j++)
            {
                int jj = j;
                cols.Add((CsModelContext.Unique(ds, $"{sc.Name ?? "Score"}_{j + 1}", taken), $"Score Residual: {labels[j]}", PerCase(i => fit.Scores[i][jj]), 3));
            }
        var dfb = CsModelContext.SaveSpec(save, "DFBETA");
        if (dfb.Present)
        {
            var inv = fit.Info.Inverse();
            for (int j = 0; j < M.Min(dfb.Count, ctx.P); j++)
            {
                int jj = j;
                cols.Add((CsModelContext.Unique(ds, $"{dfb.Name ?? "DFBeta"}_{j + 1}", taken), $"DFBETA: {labels[j]}",
                    PerCase(i => ctx.W[i] * Enumerable.Range(0, ctx.P).Sum(k => inv[jj, k] * fit.Scores[i][k])), 5));
            }
        }
        if (cols.Count > 0) ClassifyProcedures.SaveColumns(s, Proc, cols);
    }
}
