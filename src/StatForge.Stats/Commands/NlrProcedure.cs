using MathNet.Numerics.Distributions;
using MathNet.Numerics.LinearAlgebra;
using StatForge.Core.Data;
using StatForge.Core.Output;
using StatForge.Stats.Syntax;
using static StatForge.Stats.Commands.ProcUtil;
using M = System.Math;

namespace StatForge.Stats.Commands;

/// <summary>The MODEL PROGRAM block that precedes NLR / CNLR: parameters with starting values and the COMPUTE statements of the model.</summary>
public sealed record ModelProgram(List<(string Name, double Start)> Parameters, List<string> Statements, bool HadDerivatives, bool HadConstraints);

/// <summary>
/// NLR and CNLR: nonlinear least squares for a model written as a MODEL PROGRAM, by Levenberg-Marquardt with numerical derivatives
/// (CNLR: simple bounds on the parameters, kept by projection). Iteration history, parameter estimates with asymptotic standard errors and
/// confidence intervals, their correlations and the ANOVA table; /SAVE PRED RESID DERIVATIVES.
/// </summary>
public static class NlrProcedure
{
    public static void RegisterAll()
    {
        Session.Register("NLR", "Nonlinear Regression", (s, c, p) => Run(s, c, p, "NLR"));
        Session.Register("CNLR", "Constrained Nonlinear Regression", (s, c, p) => Run(s, c, p, "CNLR"));
        Session.Register("MODEL PROGRAM", "Model Program", (_, _, p) => p.Warn("MODEL PROGRAM must be followed by its COMPUTE statements and an NLR or CNLR command."), silent: true);
        Session.Register("DERIVATIVES", "Derivatives", (_, _, p) => p.Warn("DERIVATIVES must follow a MODEL PROGRAM block."), silent: true);
    }

    /// <summary>Parses "MODEL PROGRAM a=1 b=.5" into the parameters and starting values.</summary>
    public static List<(string, double)> ParseParameters(Command c)
    {
        var toks = c.Main.Tokens;
        var list = new List<(string, double)>();
        for (int i = 0; i < toks.Count; i++)
        {
            if (toks[i].Kind != TokenKind.Identifier) throw new SyntaxException($"MODEL PROGRAM: unexpected \"{toks[i].Text}\"; write name=start value.");
            string name = toks[i].Text;
            if (i + 1 >= toks.Count || !toks[i + 1].IsPunct("=")) throw new SyntaxException($"MODEL PROGRAM: parameter {name} needs a starting value (name=value).");
            int j = i + 2;
            double sign = 1;
            if (j < toks.Count && toks[j].IsPunct("-")) { sign = -1; j++; }
            else if (j < toks.Count && toks[j].IsPunct("+")) j++;
            if (j >= toks.Count || toks[j].Kind != TokenKind.Number) throw new SyntaxException($"MODEL PROGRAM: parameter {name} needs a numeric starting value.");
            list.Add((name, sign * toks[j].Number));
            i = j;
            if (i + 1 < toks.Count && toks[i + 1].IsPunct(",")) i++;
        }
        if (list.Count == 0) throw new SyntaxException("MODEL PROGRAM: name at least one parameter with its starting value.");
        return list;
    }

    /// <summary>Compiles the model statements: returns a function that fills the predicted value of every row for given parameters.</summary>
    private static Func<double[], double[]> CompileModel(Session s, ModelProgram mp, string predName, int nRows)
    {
        var ds = s.Dataset;
        var theta = new double[mp.Parameters.Count];
        var locals = new Dictionary<string, double[]>(StringComparer.OrdinalIgnoreCase);
        var steps = new List<(double[] Target, Func<int, XValue>? Cond, Func<int, XValue> Expr)>();
        Func<int, XValue>? Resolve(string name)
        {
            int pi = mp.Parameters.FindIndex(x => x.Name.Equals(name, StringComparison.OrdinalIgnoreCase));
            if (pi >= 0) return _ => XValue.Num(theta[pi]);
            if (locals.TryGetValue(name, out var arr)) return r => XValue.Num(arr[r]);
            return null;
        }
        foreach (var text in mp.Statements)
        {
            var cmd = Command.Parse(text);
            var raw = cmd.Raw;
            int pos = 0;
            Func<int, XValue>? cond = null;
            if (cmd.Name == "IF")
            {
                if (raw.Count == 0 || !raw[0].IsPunct("(")) throw new SyntaxException("MODEL PROGRAM: IF needs a condition in parentheses.");
                int depth = 0, k = 0;
                for (; k < raw.Count; k++) { if (raw[k].IsPunct("(")) depth++; else if (raw[k].IsPunct(")") && --depth == 0) break; }
                cond = ExpressionCompiler.Compile(ds, raw.Skip(1).Take(k - 1).ToList(), Resolve);
                pos = k + 1;
            }
            else if (cmd.Name != "COMPUTE") throw new SyntaxException($"MODEL PROGRAM: {cmd.Name} is not supported inside a model program; use COMPUTE and IF.");
            if (pos + 1 >= raw.Count || raw[pos].Kind != TokenKind.Identifier || !raw[pos + 1].IsPunct("="))
                throw new SyntaxException("MODEL PROGRAM: write COMPUTE target = expression.");
            string target = raw[pos].Text;
            var expr = ExpressionCompiler.Compile(ds, raw.Skip(pos + 2).ToList(), Resolve);
            if (!locals.TryGetValue(target, out var arr)) { arr = new double[ds.CaseCount]; Array.Fill(arr, double.NaN); locals[target] = arr; }
            steps.Add((arr, cond, expr));
        }
        if (!locals.TryGetValue(predName, out var pred))
            throw new SyntaxException($"The model program does not compute the predicted variable {predName}; name it on /PRED.");
        return th =>
        {
            Array.Copy(th, theta, th.Length);
            foreach (var arr in locals.Values) Array.Fill(arr, double.NaN);
            for (int r = 0; r < nRows; r++)
                foreach (var (target, cond, expr) in steps)
                {
                    if (cond != null && cond(r).N != 1) continue;
                    var v = expr(r);
                    target[r] = v.IsString ? double.NaN : v.N;
                }
            return pred;
        };
    }

    public sealed record FitResult(double[] Theta, double Sse, Matrix<double> JtJ, List<(int Iter, double Sse, double[] Theta)> History, string Stop);

    /// <summary>Levenberg-Marquardt on the residuals y − f(θ) of the given rows, with central-difference derivatives and optional bounds.</summary>
    public static FitResult Fit(Func<double[], double[]> model, double[] y, int[] rows, double[] start, double[]? lower, double[]? upper,
        int maxIter, double sscon, double pcon)
    {
        int p = start.Length, n = rows.Length;
        double[] Clamp(double[] th) => th.Select((v, i) => M.Min(upper?[i] ?? double.PositiveInfinity, M.Max(lower?[i] ?? double.NegativeInfinity, v))).ToArray();
        double[] Resid(double[] th) { var f = model(th); return rows.Select((r, i) => y[i] - f[r]).ToArray(); }
        double Sse(double[] r) => r.Sum(v => v * v);
        Matrix<double> Jac(double[] th)
        {
            var j = Matrix<double>.Build.Dense(n, p);
            for (int k = 0; k < p; k++)
            {
                double h = 1e-6 * M.Max(1, M.Abs(th[k]));
                var up = (double[])th.Clone(); up[k] += h;
                var dn = (double[])th.Clone(); dn[k] -= h;
                var fu = (double[])model(up).Clone();
                var fd = model(dn);
                for (int i = 0; i < n; i++) j[i, k] = (fu[rows[i]] - fd[rows[i]]) / (2 * h);
            }
            return j;
        }
        var theta = Clamp(start);
        var res = Resid(theta);
        double sse = Sse(res);
        if (!double.IsFinite(sse)) throw new SyntaxException("The model cannot be evaluated at the starting values (missing or infinite predictions).");
        var history = new List<(int, double, double[])> { (0, sse, (double[])theta.Clone()) };
        double lambda = 1e-3;
        string stop = $"Iteration was terminated because the maximum number of iterations ({maxIter}) was reached.";
        for (int it = 1; it <= maxIter; it++)
        {
            var j = Jac(theta);
            var jtj = j.TransposeThisAndMultiply(j);
            var g = j.TransposeThisAndMultiply(Vector<double>.Build.DenseOfArray(res));
            // Active set: a parameter held at a bound that the gradient pushes outward stays fixed this iteration.
            var fixedAt = Enumerable.Range(0, p).Select(k => lower != null && theta[k] <= lower[k] && g[k] <= 0 || upper != null && theta[k] >= upper[k] && g[k] >= 0).ToArray();
            for (int k = 0; k < p; k++)
                if (fixedAt[k])
                {
                    g[k] = 0;
                    for (int m2 = 0; m2 < p; m2++) { jtj[k, m2] = m2 == k ? 1 : 0; jtj[m2, k] = m2 == k ? 1 : 0; }
                }
            bool improved = false;
            double[] next = theta;
            double nextSse = sse;
            for (int tries = 0; tries < 30; tries++)
            {
                var a = jtj.Clone();
                for (int k = 0; k < p; k++) a[k, k] += lambda * M.Max(jtj[k, k], 1e-12);
                Vector<double> step;
                try { step = a.Solve(g); } catch { lambda *= 10; continue; }
                var cand = Clamp(theta.Select((v, k) => v + step[k]).ToArray());
                var r2 = Resid(cand);
                double s2 = Sse(r2);
                if (double.IsFinite(s2) && s2 <= sse)
                {
                    next = cand; nextSse = s2; res = r2; improved = true;
                    lambda = M.Max(lambda / 10, 1e-12);
                    break;
                }
                lambda *= 10;
            }
            if (!improved) { stop = "Run stopped because the residual sum of squares could not be reduced further."; break; }
            double relSse = (sse - nextSse) / M.Max(sse, 1e-300);
            double relPar = theta.Select((v, k) => M.Abs(next[k] - v) / (M.Abs(v) + 1e-8)).Max();
            theta = next; sse = nextSse;
            history.Add((it, sse, (double[])theta.Clone()));
            if (relSse <= sscon) { stop = $"Run stopped after {it} model evaluations and {it} derivative evaluations because the relative reduction between successive residual sums of squares is at most SSCON = {sscon:G3}."; break; }
            if (relPar <= pcon) { stop = $"Run stopped after {it} iterations because the relative change in the parameters is at most PCON = {pcon:G3}."; break; }
        }
        var jf = Jac(theta);
        return new FitResult(theta, sse, jf.TransposeThisAndMultiply(jf), history, stop);
    }

    private static void Run(Session s, Command c, OutputProcedure p, string proc)
    {
        var mp = s.ModelProgram ?? throw new SyntaxException($"{proc}: a MODEL PROGRAM must precede {proc}.");
        var ds = s.Dataset;
        var deps = VarList.Resolve(ds, c.Main.Tokens);
        if (deps.Count != 1) throw new SyntaxException($"{proc}: specify one dependent variable.");
        var dep = deps[0];
        RequireNumeric([dep], proc);
        string? predName = c.Sub("PRED")?.Tokens.Where(t => t.Kind == TokenKind.Identifier).Select(t => t.Text).FirstOrDefault();
        // Without /PRED the model program computes PRED or PRED_.
        predName ??= mp.Statements.Select(st => Command.Parse(st).Raw).Where(r => r.Count > 0 && r[0].Kind == TokenKind.Identifier)
            .Select(r => r[0].Text).LastOrDefault(t => t.Equals("PRED", StringComparison.OrdinalIgnoreCase) || t.Equals("PRED_", StringComparison.OrdinalIgnoreCase)) ?? "PRED_";
        var crit = c.Sub("CRITERIA");
        int maxIter = (int)(crit?.NumberArg("ITER") ?? crit?.NumberArg("MITER") ?? 100);
        double sscon = crit?.NumberArg("SSCON") ?? 1e-8;
        double pcon = crit?.NumberArg("PCON") ?? 1e-8;
        if (mp.HadDerivatives) p.Warn($"{proc}: DERIVATIVES are not used; derivatives are computed numerically.");
        if (mp.HadConstraints) p.Warn($"{proc}: CONSTRAINED FUNCTIONS are not supported yet and were ignored.");
        if (c.HasSub("LOSS")) throw new SyntaxException($"{proc}: /LOSS (a user-defined loss function) is not supported yet.");
        if (c.HasSub("BOOTSTRAP")) p.Warn($"{proc}: /BOOTSTRAP is not supported yet; asymptotic standard errors are shown.");
        if (c.HasSub("OUTFILE") || c.HasSub("FILE")) p.Warn($"{proc}: /OUTFILE and /FILE are not supported yet.");
        if (s.WeightVariable != null) p.Warn($"{proc}: case weights are ignored.");

        int k = mp.Parameters.Count;
        double[]? lower = null, upper = null;
        foreach (var b in c.Subs("BOUNDS"))
        {
            if (proc == "NLR") throw new SyntaxException("NLR: /BOUNDS needs CNLR.");
            lower ??= Enumerable.Repeat(double.NegativeInfinity, k).ToArray();
            upper ??= Enumerable.Repeat(double.PositiveInfinity, k).ToArray();
            // "a >= 0; b <= 10; 0 <= c <= 1" : simple bounds only.
            var parts = new List<List<Token>> { new() };
            foreach (var t in b.Tokens) { if (t.IsPunct(";")) parts.Add([]); else parts[^1].Add(t); }
            foreach (var part in parts.Where(x => x.Count > 0))
            {
                var items = new List<object>();
                for (int i = 0; i < part.Count; i++)
                {
                    var t = part[i];
                    if (IsCmp(t)) { string op = t.Text; while (i + 1 < part.Count && IsCmp(part[i + 1])) op += part[++i].Text; items.Add(op); }
                    else if (t.Kind == TokenKind.Number) items.Add(t.Number);
                    else if (t.IsPunct("-") && i + 1 < part.Count && part[i + 1].Kind == TokenKind.Number) items.Add(-part[++i].Number);
                    else if (t.Kind == TokenKind.Identifier) items.Add(t.Text);
                    else if (t.Text is "GE" or "LE" or "GT" or "LT" or "EQ") items.Add(t.Text);
                    else throw new SyntaxException($"{proc}: only simple bounds on single parameters are supported on /BOUNDS (e.g. a >= 0; 0 <= b <= 1).");
                }
                for (int i = 0; i + 2 < items.Count; i += 2)
                {
                    if (items[i + 1] is not string op) throw new SyntaxException($"{proc}: malformed /BOUNDS.");
                    op = op.ToUpperInvariant() switch { "GE" => ">=", "LE" => "<=", "GT" => ">", "LT" => "<", "EQ" => "=", var o => o };
                    (string name, double val, bool paramLeft) = items[i] is string n && items[i + 2] is double v ? (n, v, true)
                        : items[i] is double v2 && items[i + 2] is string n2 ? (n2, v2, false)
                        : throw new SyntaxException($"{proc}: only simple bounds on single parameters are supported on /BOUNDS (e.g. a >= 0; 0 <= b <= 1).");
                    int pi = mp.Parameters.FindIndex(x => x.Name.Equals(name, StringComparison.OrdinalIgnoreCase));
                    if (pi < 0) throw new SyntaxException($"{proc}: {name} on /BOUNDS is not a parameter of the model program.");
                    bool lowerBound = paramLeft ? op.StartsWith('>') : op.StartsWith('<');
                    if (op == "=") { lower[pi] = val; upper[pi] = val; }
                    else if (lowerBound) lower[pi] = M.Max(lower[pi], val);
                    else upper[pi] = M.Min(upper[pi], val);
                }
            }
        }

        ForEachGroup(s, p, g =>
        {
            var model = CompileModel(s, mp, predName, ds.CaseCount);
            var start = mp.Parameters.Select(x => x.Start).ToArray();
            var f0 = model(start);
            var rows = g.Rows.Where(r => !s.IsMissing(dep, r) && double.IsFinite(f0[r])).ToArray();
            if (rows.Length <= k) { p.Warn($"{proc}: there are too few valid cases (cases with a missing dependent or prediction are excluded)."); return; }
            var y = rows.Select(r => Num(s, dep, r)).ToArray();
            var fit = Fit(model, y, rows, start, lower, upper, maxIter, sscon, pcon);
            int n = rows.Length;
            var names = mp.Parameters.Select(x => x.Name).ToArray();

            var ht = p.Add(new PivotTable("Iteration History(b)") { RowLabelLevels = 1 });
            ht.HeaderRow(new HeaderCell("", 1), new HeaderCell("Parameter", k));
            ht.Headers(["Residual Sum of Squares", .. names]);
            ht.CornerLabels.Add("Iteration Number(a)");
            foreach (var (it, sse, th) in fit.History) ht.AddRow($"{it}.1", [Cell.Num(sse, 3), .. th.Select(v => Cell.Num(v, 3))]);
            ht.Footnotes.Add("Derivatives are calculated numerically.");
            ht.Footnotes.Add("a. Major iteration number is displayed to the left of the decimal, and minor iteration number is to the right of the decimal.");
            ht.Footnotes.Add("b. " + fit.Stop);

            // Parameters at a bound are not free: their standard errors are not computed.
            var free = Enumerable.Range(0, k).Where(i => !(lower != null && fit.Theta[i] <= lower[i] + 1e-10 || upper != null && fit.Theta[i] >= upper[i] - 1e-10)).ToArray();
            double dfe = n - free.Length, mse = fit.Sse / dfe;
            var cov = Matrix<double>.Build.Dense(k, k, double.NaN);
            if (free.Length > 0)
            {
                var sub = Matrix<double>.Build.Dense(free.Length, free.Length, (a, b) => fit.JtJ[free[a], free[b]]);
                var inv = sub.PseudoInverse() * mse;
                for (int a = 0; a < free.Length; a++) for (int b = 0; b < free.Length; b++) cov[free[a], free[b]] = inv[a, b];
            }
            double tq = StudentT.InvCDF(0, 1, dfe, 0.975);
            var pt = p.Add(new PivotTable("Parameter Estimates") { RowLabelLevels = 1 });
            pt.HeaderRow(new HeaderCell("", 2), new HeaderCell("95% Confidence Interval", 2));
            pt.Headers("Estimate", "Std. Error", "Lower Bound", "Upper Bound");
            pt.CornerLabels.Add("Parameter");
            for (int i = 0; i < k; i++)
            {
                double se = M.Sqrt(cov[i, i]);
                pt.AddRow(names[i], Cell.Num(fit.Theta[i], 3), double.IsNaN(se) ? Cell.Empty : Cell.Num(se, 3),
                    double.IsNaN(se) ? Cell.Empty : Cell.Num(fit.Theta[i] - tq * se, 3), double.IsNaN(se) ? Cell.Empty : Cell.Num(fit.Theta[i] + tq * se, 3));
            }
            if (free.Length < k) pt.Footnotes.Add("Parameters at a bound have no standard error.");

            var ct = p.Add(new PivotTable("Correlations of Parameter Estimates") { RowLabelLevels = 1 });
            ct.Headers(names);
            for (int i = 0; i < k; i++)
                ct.AddRow(names[i], Enumerable.Range(0, k).Select(j => double.IsNaN(cov[i, j]) ? Cell.Empty : Cell.Num(cov[i, j] / M.Sqrt(cov[i, i] * cov[j, j]), 3)).ToArray());

            double ybar = y.Average();
            double ssUnc = y.Sum(v => v * v), ssCor = y.Sum(v => (v - ybar) * (v - ybar));
            var at = p.Add(new PivotTable("ANOVA(a)") { RowLabelLevels = 1 });
            at.Headers("Sum of Squares", "df", "Mean Squares");
            at.CornerLabels.Add("Source");
            at.AddRow("Regression", Cell.Num(ssUnc - fit.Sse, 3), Cell.Count(free.Length), Cell.Num((ssUnc - fit.Sse) / free.Length, 3));
            at.AddRow("Residual", Cell.Num(fit.Sse, 3), Cell.Count(dfe), Cell.Num(mse, 3));
            at.AddRow("Uncorrected Total", Cell.Num(ssUnc, 3), Cell.Count(n), Cell.Empty);
            at.AddRow("Corrected Total", Cell.Num(ssCor, 3), Cell.Count(n - 1), Cell.Empty);
            at.Footnotes.Add($"Dependent variable: {dep.DisplayName}");
            at.Footnotes.Add($"a. R squared = 1 - (Residual Sum of Squares) / (Corrected Sum of Squares) = {Cell.FormatNumber(1 - fit.Sse / ssCor, 3, OutputSettings.Default)}.");

            if (c.Sub("SAVE") is { } save) Save(s, save, model, fit.Theta, names, rows, y);
        });
        s.ModelProgram = null;
    }

    private static void Save(Session s, Subcommand save, Func<double[], double[]> model, double[] theta, string[] names, int[] rows, double[] y)
    {
        var pred = (double[])model(theta).Clone();
        var cols = new List<(string Stem, string Label, Func<int, double> Value)>();
        if (save.Has("PRED")) cols.Add(("PRED_", "Predicted Values", i => pred[rows[i]]));
        if (save.Has("RESID")) cols.Add(("RESID", "Residuals", i => y[i] - pred[rows[i]]));
        if (save.Has("DERIVATIVES"))
            for (int k = 0; k < theta.Length; k++)
            {
                double h = 1e-6 * M.Max(1, M.Abs(theta[k]));
                var up = (double[])theta.Clone(); up[k] += h;
                var dn = (double[])theta.Clone(); dn[k] -= h;
                var fu = (double[])model(up).Clone();
                var fd = (double[])model(dn).Clone();
                cols.Add(("d." + names[k], $"Derivative with respect to {names[k]}", i => (fu[rows[i]] - fd[rows[i]]) / (2 * h)));
            }
        if (cols.Count == 0) return;
        s.Editor.Transform("Save nonlinear regression values", () =>
        {
            var ds = s.Dataset;
            foreach (var (stem, label, value) in cols)
            {
                var v = ds.AddVariable(UniqueName(ds, stem));
                v.Label = label;
                v.Decimals = 5;
                v.Width = 11;
                v.Measure = MeasureLevel.Scale;
                var col = new NumericColumn(ds.CaseCount);
                for (int i = 0; i < rows.Length; i++) col[rows[i]] = value(i);
                ds.ReplaceColumn(v, col);
            }
        });
    }

    private static bool IsCmp(Token t) => t.Kind == TokenKind.Punct && t.Text.Length > 0 && t.Text.Trim('<', '>', '=').Length == 0;

    private static string UniqueName(Dataset ds, string stem)
    {
        if (ds.Find(stem) == null) return stem;
        for (int i = 1; ; i++) if (ds.Find(stem + "_" + i) == null) return stem + "_" + i;
    }
}
