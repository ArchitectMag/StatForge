using MathNet.Numerics.Distributions;
using MathNet.Numerics.LinearAlgebra;
using StatForge.Core.Data;
using StatForge.Core.Output;
using StatForge.Stats.Syntax;
using static StatForge.Stats.Commands.ProcUtil;
using M = System.Math;

namespace StatForge.Stats.Commands;

/// <summary>
/// LOGLINEAR: multinomial loglinear and logit models of a contingency table, fitted by Newton–Raphson.
/// Factors are reparameterized by contrasts (deviation by default); cell weights give structural zeros
/// and offsets, cell covariates enter as cell means, GRESID gives generalized residuals. In a logit model
/// (dependent BY independent) the full crossing of the independent factors is fixed, as in a multinomial
/// response model, and an analysis of dispersion is shown.
/// </summary>
public static class LoglinearCommand
{
    public static void RegisterAll() => Session.Register("LOGLINEAR", "Loglinear Analysis", Run);

    private const string Proc = "LOGLINEAR";

    private sealed record Contrast(string Type, int Ref, double[]? Metric, double[]? Special, bool Basis);

    private sealed class State
    {
        public Dictionary<string, Contrast> Contrasts { get; init; } = new(StringComparer.OrdinalIgnoreCase);
        public double Converge { get; set; } = 0.001;
        public int Iterate { get; set; } = 20;
        public double Delta { get; set; } = 0.5;
        public HashSet<string> Print { get; set; } = ["FREQ", "RESID"];
        public List<Token>? CWeight { get; set; }
        public List<List<Token>> Gresid { get; init; } = [];

        public State Clone() => new()
        {
            Contrasts = new(Contrasts, StringComparer.OrdinalIgnoreCase), Converge = Converge, Iterate = Iterate, Delta = Delta,
            Print = [.. Print], CWeight = CWeight, Gresid = [.. Gresid],
        };
    }

    private sealed record Part(string Name, int Partition);
    private sealed record Term(List<Part> Parts, string Label);

    private static void Run(Session s, Command c, OutputProcedure p)
    {
        var ds = s.Dataset;
        var spec = c.VariablesSpec();
        int with = spec.FindIndex(t => t.Is("WITH"));
        var cat = with < 0 ? spec : spec.Take(with).ToList();
        var covToks = with < 0 ? [] : spec.Skip(with + 1).ToList();
        int depth = 0, by = -1;
        for (int i = 0; i < cat.Count; i++)
        {
            if (cat[i].IsPunct("(")) depth++;
            else if (cat[i].IsPunct(")")) depth--;
            else if (depth == 0 && cat[i].Is("BY")) { by = i; break; }
        }
        int pos = 0;
        var deps = LoglinearProcedures.RangedFactors(ds, by < 0 ? cat : cat.Take(by).ToList(), ref pos, Proc, rangeRequired: true);
        var indeps = new List<LoglinearProcedures.Factor>();
        if (by >= 0)
        {
            pos = 0;
            indeps = LoglinearProcedures.RangedFactors(ds, cat.Skip(by + 1).ToList(), ref pos, Proc, rangeRequired: true);
            if (deps.Count == 0 || indeps.Count == 0) throw new SyntaxException($"{Proc}: a logit model needs factors before and after BY.");
        }
        var factors = deps.Concat(indeps).ToList();
        if (factors.Count == 0) throw new SyntaxException($"{Proc}: specify the factors with their ranges, e.g. a(1,3) b(1,2).");
        if (factors.Count > 10) throw new SyntaxException($"{Proc}: at most 10 factors are allowed.");
        int cp = 0;
        var covs = covToks.Count == 0 ? [] : VarList.Resolve(ds, covToks, ref cp);
        if (covToks.Count > 0 && cp < covToks.Count) throw new SyntaxException($"{Proc}: unexpected \"{covToks[cp].Text}\" after WITH.");
        RequireNumeric(factors.Select(f => f.Var).Concat(covs), Proc);
        if (covs.Any(v => factors.Any(f => f.Var == v))) throw new SyntaxException($"{Proc}: a variable cannot be both a factor and a cell covariate.");
        bool logit = indeps.Count > 0;
        int nf = factors.Count, nd = deps.Count;
        var levels = factors.Select(f => (int)(M.Floor(f.Hi) - M.Ceiling(f.Lo) + 1)).ToArray();
        int cells = levels.Aggregate(1, (a, b) => a * b);
        bool include = c.Sub("MISSING")?.Has("INCLUDE") == true;

        // Subcommands in order: each DESIGN takes a copy of the settings in effect.
        var state = new State();
        var models = new List<(State St, List<Term>? Design)>();
        bool printSeen = false, plotWarned = false, lastDesign = false, anyDesign = false;
        foreach (var sub in c.Subcommands)
        {
            lastDesign = false;
            switch (sub.Name.ToUpperInvariant())
            {
                case "CWEIGHT": state.CWeight = sub.Tokens.Where(t => !t.IsPunct("=")).ToList(); break;
                case "GRESID": state.Gresid.Add(sub.Tokens.Where(t => !t.IsPunct("=")).ToList()); break;
                case "CONTRAST": ParseContrast(sub, factors, levels, state); break;
                case "CRITERIA":
                    if (sub.Has("DEFAULT")) { state.Converge = 0.001; state.Iterate = 20; state.Delta = 0.5; }
                    if (sub.NumberArg("CONVERGE") is { } cv) state.Converge = cv;
                    if ((sub.NumberArg("ITERATE") ?? sub.NumberArg("ITERATION")) is { } it) state.Iterate = (int)it;
                    if (sub.NumberArg("DELTA") is { } de) state.Delta = de;
                    break;
                case "PRINT":
                    if (!printSeen) state.Print = [];
                    printSeen = true;
                    foreach (var t in sub.Tokens.Where(t => t.Kind == TokenKind.Identifier))
                    {
                        string k = t.Text.ToUpperInvariant();
                        if (k == "COV") k = "COR";
                        if (k == "DEFAULT") { state.Print.Add("FREQ"); state.Print.Add("RESID"); }
                        else if (k == "ALL") state.Print.UnionWith(["FREQ", "RESID", "DESIGN", "ESTIM", "COR"]);
                        else if (k == "NONE") state.Print.Add("NONE");
                        else if (k is "FREQ" or "RESID" or "DESIGN" or "ESTIM" or "COR") state.Print.Add(k);
                        else throw new SyntaxException($"{Proc}: unknown /PRINT keyword {t.Text}.");
                    }
                    break;
                case "PLOT":
                    if (!sub.Has("NONE") && sub.Tokens.Count > 0 && !plotWarned) { p.Warn($"{Proc}: /PLOT is not supported; no residual plots are drawn."); plotWarned = true; }
                    break;
                case "MISSING": break;
                case "DESIGN":
                    var design = ParseDesign(sub.Tokens, factors, covs);
                    models.Add((state.Clone(), design.Count == 0 ? null : design));
                    printSeen = false;
                    lastDesign = anyDesign = true;
                    break;
                default: throw new SyntaxException($"{Proc}: unknown subcommand /{sub.Name}.");
            }
        }
        if (!lastDesign)
        {
            var st = state.Clone();
            if (!anyDesign && !printSeen) st.Print.Add("ESTIM");
            models.Add((st, null));
        }

        ForEachGroup(s, p, g =>
        {
            bool Miss(Variable v, int r) => include ? double.IsNaN(Num(s, v, r)) : s.IsMissing(v, r);
            var rows = g.Rows.Where(r => factors.All(f => !Miss(f.Var, r) && Num(s, f.Var, r) >= f.Lo && Num(s, f.Var, r) < M.Floor(f.Hi) + 1)
                && covs.All(v => !Miss(v, r))).ToList();
            var y = new double[cells];
            var cellOf = new Dictionary<int, int>();
            foreach (int r in rows)
            {
                int cell = 0;
                for (int f = 0; f < nf; f++) cell = cell * levels[f] + (int)(M.Floor(Num(s, factors[f].Var, r)) - M.Ceiling(factors[f].Lo));
                cellOf[r] = cell;
                y[cell] += s.Weight(r);
            }
            double total = y.Sum();
            if (total <= 0) { p.Warn($"{Proc}: there are no valid cases."); return; }
            // Cell covariates: weighted cell means (0 in empty cells).
            var covMean = covs.Select(v =>
            {
                var sum = new double[cells];
                foreach (int r in rows) sum[cellOf[r]] += s.Weight(r) * Num(s, v, r);
                return sum.Select((x, i) => y[i] > 0 ? x / y[i] : 0).ToArray();
            }).ToList();
            double[] CellMean(Variable v, double empty)
            {
                var sum = new double[cells];
                foreach (int r in rows) sum[cellOf[r]] += s.Weight(r) * Num(s, v, r);
                return sum.Select((x, i) => y[i] > 0 ? x / y[i] : empty).ToArray();
            }

            var info = p.Add(new PivotTable("Data Information") { RowLabelLevels = 2 });
            info.Headers("N");
            info.AddRow(["Cases", "Valid"], Cell.Count(rows.Count));
            info.AddRow(["Cases", "Out of Range or Missing"], Cell.Count(g.Rows.Count - rows.Count));
            info.AddRow(["Cases", "Weighted Valid"], Cell.Num(total, 0));
            info.AddRow(["Cells", "Defined Cells"], Cell.Count(cells));
            for (int f = 0; f < nf; f++) info.AddRow(["Categories", factors[f].Var.DisplayName], Cell.Count(levels[f]));
            if (logit) info.Footnotes.Add($"Logit model: dependent {string.Join(", ", deps.Select(d => d.Var.Name))}; the crossing of {string.Join(" BY ", indeps.Select(d => d.Var.Name))} is fixed.");

            int mi = 0;
            foreach (var (st, design) in models)
            {
                mi++;
                FitModel(s, p, st, design, factors, nd, logit, levels, cells, y, covs, covMean, CellMean, models.Count > 1 ? mi : 0);
            }
        });
    }

    // ================================================================ parsing

    private static void ParseContrast(Subcommand sub, List<LoglinearProcedures.Factor> factors, int[] levels, State state)
    {
        var t = sub.Tokens;
        if (t.Count < 4 || !t[0].IsPunct("(") || !t[2].IsPunct(")")) throw new SyntaxException($"{Proc}: /CONTRAST must be written CONTRAST(factor)=type.");
        int fi = factors.FindIndex(f => f.Var.Name.Equals(t[1].Text, StringComparison.OrdinalIgnoreCase));
        if (fi < 0) throw new SyntaxException($"{Proc}: {t[1].Text} on /CONTRAST is not a factor.");
        int k = levels[fi];
        int i = 3;
        if (i < t.Count && t[i].IsPunct("=")) i++;
        bool basis = false;
        if (i < t.Count && t[i].Is("BASIS")) { basis = true; i++; }
        if (i >= t.Count) throw new SyntaxException($"{Proc}: /CONTRAST needs a contrast type.");
        string type = t[i].Text.ToUpperInvariant();
        var arg = Numbers(t.Skip(i + 1).ToList());
        switch (type)
        {
            case "DEVIATION" or "SIMPLE":
                int r = arg.Count > 0 ? (int)arg[0] : k;
                if (r < 1 || r > k) throw new SyntaxException($"{Proc}: the reference category of {t[1].Text} must be between 1 and {k}.");
                state.Contrasts[factors[fi].Var.Name] = new Contrast(type, r - 1, null, null, false);
                break;
            case "DIFFERENCE" or "HELMERT" or "REPEATED":
                state.Contrasts[factors[fi].Var.Name] = new Contrast(type, 0, null, null, false);
                break;
            case "POLYNOMIAL":
                double[] metric = arg.Count == 0 ? Enumerable.Range(1, k).Select(x => (double)x).ToArray() : arg.ToArray();
                if (metric.Length != k) throw new SyntaxException($"{Proc}: POLYNOMIAL for {t[1].Text} needs {k} metric values.");
                state.Contrasts[factors[fi].Var.Name] = new Contrast(type, 0, metric, null, false);
                break;
            case "SPECIAL":
                if (arg.Count != k * k) throw new SyntaxException($"{Proc}: SPECIAL for {t[1].Text} needs {k * k} values ({k} rows of {k}).");
                state.Contrasts[factors[fi].Var.Name] = new Contrast(type, 0, null, arg.ToArray(), basis);
                break;
            default: throw new SyntaxException($"{Proc}: unknown contrast type {t[i].Text}.");
        }
    }

    /// <summary>Numbers in a matrix specification: "(1, 2*0, -1)" with n*value repetitions.</summary>
    private static List<double> Numbers(List<Token> t)
    {
        var list = new List<double>();
        for (int i = 0; i < t.Count; i++)
        {
            if (t[i].IsPunct("(") || t[i].IsPunct(")") || t[i].IsPunct(",") || t[i].IsPunct("=")) continue;
            double sign = 1;
            if (t[i].IsPunct("-") || t[i].IsPunct("+")) { sign = t[i].IsPunct("-") ? -1 : 1; i++; if (i >= t.Count) break; }
            if (t[i].Kind != TokenKind.Number) throw new SyntaxException($"{Proc}: unexpected \"{t[i].Text}\" in a matrix.");
            double v = sign * t[i].Number;
            if (i + 2 < t.Count && t[i + 1].IsPunct("*"))
            {
                int j = i + 2;
                double s2 = 1;
                if (t[j].IsPunct("-") || t[j].IsPunct("+")) { s2 = t[j].IsPunct("-") ? -1 : 1; j++; }
                if (j >= t.Count || t[j].Kind != TokenKind.Number) throw new SyntaxException($"{Proc}: a repetition must be n*value.");
                for (int r = 0; r < (int)v; r++) list.Add(s2 * t[j].Number);
                i = j;
                continue;
            }
            list.Add(v);
        }
        return list;
    }

    private static List<Term> ParseDesign(List<Token> toks, List<LoglinearProcedures.Factor> factors, List<Variable> covs)
    {
        var terms = new List<Term>();
        List<Part>? cur = null;
        var label = new List<string>();
        bool join = false;
        void Close() { if (cur != null) terms.Add(new Term(cur, string.Join(" BY ", label))); cur = null; label = []; }
        for (int i = 0; i < toks.Count; i++)
        {
            var t = toks[i];
            if (t.IsPunct("=") || t.IsPunct(",")) { Close(); join = false; continue; }
            if (t.Is("BY") || t.IsPunct("*")) { join = true; continue; }
            if (t.Kind != TokenKind.Identifier) throw new SyntaxException($"{Proc}: unexpected \"{t.Text}\" on /DESIGN.");
            string name = factors.FirstOrDefault(f => f.Var.Name.Equals(t.Text, StringComparison.OrdinalIgnoreCase))?.Var.Name
                ?? covs.FirstOrDefault(v => v.Name.Equals(t.Text, StringComparison.OrdinalIgnoreCase))?.Name
                ?? throw new SyntaxException($"{Proc}: {t.Text} on /DESIGN is not a factor or a cell covariate.");
            int part = 0;
            string text = name;
            if (i + 3 < toks.Count && toks[i + 1].IsPunct("(") && toks[i + 2].Kind == TokenKind.Number && toks[i + 3].IsPunct(")"))
            {
                part = (int)toks[i + 2].Number;
                if (part < 1) throw new SyntaxException($"{Proc}: a partition number must be 1 or more.");
                text = $"{name}({part})";
                i += 3;
            }
            if (!join) Close();
            cur ??= [];
            cur.Add(new Part(name, part));
            label.Add(text);
            join = false;
        }
        Close();
        return terms;
    }

    // ================================================================ contrasts

    /// <summary>Design (basis) columns of a factor: columns 2..k of the inverse of [1/k·1'; contrast rows].</summary>
    private static Matrix<double> Basis(Contrast? ct, int k)
    {
        var b = Matrix<double>.Build;
        if (k == 1) return b.Dense(1, 0);
        ct ??= new Contrast("DEVIATION", k - 1, null, null, false);
        if (ct.Type == "SPECIAL")
        {
            var sp = b.Dense(k, k, (i, j) => ct.Special![i * k + j]);
            if (!ct.Basis) return sp.Transpose().SubMatrix(0, k, 1, k - 1);
            return Invert(sp).SubMatrix(0, k, 1, k - 1);
        }
        var rows = new List<double[]>();
        switch (ct.Type)
        {
            case "DEVIATION":
                for (int i = 0; i < k; i++) if (i != ct.Ref) rows.Add(Enumerable.Range(0, k).Select(j => (j == i ? 1 : 0) - 1.0 / k).ToArray());
                break;
            case "SIMPLE":
                for (int i = 0; i < k; i++) if (i != ct.Ref) rows.Add(Enumerable.Range(0, k).Select(j => j == i ? 1.0 : j == ct.Ref ? -1 : 0).ToArray());
                break;
            case "DIFFERENCE":
                for (int i = 1; i < k; i++) rows.Add(Enumerable.Range(0, k).Select(j => j == i ? 1.0 : j < i ? -1.0 / i : 0).ToArray());
                break;
            case "HELMERT":
                for (int i = 0; i < k - 1; i++) rows.Add(Enumerable.Range(0, k).Select(j => j == i ? 1.0 : j > i ? -1.0 / (k - 1 - i) : 0).ToArray());
                break;
            case "REPEATED":
                for (int i = 0; i < k - 1; i++) rows.Add(Enumerable.Range(0, k).Select(j => j == i ? 1.0 : j == i + 1 ? -1 : 0).ToArray());
                break;
            case "POLYNOMIAL":
                return Polynomial(ct.Metric!);
        }
        var L = b.Dense(k, k, (i, j) => i == 0 ? 1.0 / k : rows[i - 1][j]);
        return Invert(L).SubMatrix(0, k, 1, k - 1);
    }

    private static Matrix<double> Invert(Matrix<double> m)
    {
        var inv = m.Inverse();
        if (inv.Enumerate().Any(v => double.IsNaN(v) || double.IsInfinity(v))) throw new SyntaxException($"{Proc}: the contrast matrix is singular.");
        return inv;
    }

    /// <summary>Orthonormal polynomial contrasts for the given metric (Gram–Schmidt of powers).</summary>
    private static Matrix<double> Polynomial(double[] metric)
    {
        int k = metric.Length;
        double mean = metric.Average();
        var cols = new List<double[]>();
        var prev = new List<double[]> { Enumerable.Repeat(1 / M.Sqrt(k), k).ToArray() };
        for (int d = 1; d < k; d++)
        {
            var v = metric.Select(x => M.Pow(x - mean, d)).ToArray();
            foreach (var q in prev)
            {
                double dot = v.Select((x, i) => x * q[i]).Sum();
                for (int i = 0; i < k; i++) v[i] -= dot * q[i];
            }
            double norm = M.Sqrt(v.Sum(x => x * x));
            if (norm < 1e-12) throw new SyntaxException($"{Proc}: POLYNOMIAL metric values must be distinct.");
            v = v.Select(x => x / norm).ToArray();
            prev.Add(v);
            cols.Add(v);
        }
        return Matrix<double>.Build.Dense(k, k - 1, (i, j) => cols[j][i]);
    }

    // ================================================================ fitting

    private static void FitModel(Session s, OutputProcedure p, State st, List<Term>? design, List<LoglinearProcedures.Factor> factors, int nd, bool logit,
        int[] levels, int cells, double[] yObs, List<Variable> covs, List<double[]> covMean, Func<Variable, double, double[]> cellMean, int number)
    {
        int nf = factors.Count;
        string suffix = number > 0 ? $" (Design {number})" : "";
        var bases = factors.Select((f, i) => Basis(st.Contrasts.GetValueOrDefault(f.Var.Name), levels[i])).ToArray();
        int[] Index(int cell)
        {
            var idx = new int[nf];
            for (int f = nf - 1; f >= 0; f--) { idx[f] = cell % levels[f]; cell /= levels[f]; }
            return idx;
        }
        var idxs = Enumerable.Range(0, cells).Select(Index).ToArray();

        // Saturated design: all factor interactions.
        if (design == null)
        {
            design = [];
            for (int mask = 1; mask < (1 << nf); mask++)
            {
                var parts = Enumerable.Range(0, nf).Where(f => (mask >> f & 1) == 1).Select(f => new Part(factors[f].Var.Name, 0)).ToList();
                design.Add(new Term(parts, string.Join(" BY ", parts.Select(x => x.Name))));
            }
            design = design.OrderBy(t => t.Parts.Count).ToList();
        }

        // Columns of a term: products of factor basis columns (or one partition) and covariate values.
        List<double[]> TermColumns(Term term)
        {
            var cols = new List<double[]> { Enumerable.Repeat(1.0, cells).ToArray() };
            foreach (var part in term.Parts)
            {
                int fi = factors.FindIndex(f => f.Var.Name.Equals(part.Name, StringComparison.OrdinalIgnoreCase));
                List<double[]> pc;
                if (fi < 0)
                {
                    int ci = covs.FindIndex(v => v.Name.Equals(part.Name, StringComparison.OrdinalIgnoreCase));
                    pc = [covMean[ci]];
                }
                else
                {
                    var bm = bases[fi];
                    var which = part.Partition > 0 ? [part.Partition - 1] : Enumerable.Range(0, bm.ColumnCount).ToList();
                    if (which.Any(w => w >= bm.ColumnCount)) throw new SyntaxException($"{Proc}: {part.Name}({part.Partition}) exceeds the {bm.ColumnCount} contrasts of {part.Name}.");
                    pc = which.Select(w => idxs.Select(ix => bm[ix[fi], w]).ToArray()).ToList();
                }
                cols = cols.SelectMany(a => pc.Select(b => a.Select((x, i) => x * b[i]).ToArray())).ToList();
            }
            return cols;
        }

        // Cell weights: structural zeros and offsets.
        double[] z = Enumerable.Repeat(1.0, cells).ToArray();
        if (st.CWeight is { Count: > 0 } cw)
        {
            if (cw.Count == 1 && cw[0].Kind == TokenKind.Identifier)
            {
                var v = s.Dataset.Find(cw[0].Text) ?? throw new SyntaxException($"{Proc}: unknown /CWEIGHT variable {cw[0].Text}.");
                z = cellMean(v, 1);
            }
            else
            {
                var nums = Numbers(cw);
                if (nums.Count != cells) throw new SyntaxException($"{Proc}: /CWEIGHT needs {cells} values, one per cell.");
                z = nums.ToArray();
            }
            if (z.Any(w => w < 0 || double.IsNaN(w))) throw new SyntaxException($"{Proc}: cell weights must be nonnegative.");
        }
        var active = Enumerable.Range(0, cells).Where(i => z[i] > 0).ToArray();
        int na = active.Length;

        // Model matrix: nuisance columns (constant, and the crossing of the independent factors in a logit model), then design.
        var nuis = new List<double[]> { Enumerable.Repeat(1.0, cells).ToArray() };
        if (logit)
        {
            var ind = Enumerable.Range(nd, nf - nd).ToList();
            for (int mask = 1; mask < (1 << ind.Count); mask++)
            {
                var parts = ind.Where((f, j) => (mask >> j & 1) == 1).Select(f => new Part(factors[f].Var.Name, 0)).ToList();
                nuis.AddRange(TermColumns(new Term(parts, "")));
            }
        }
        var kept = new List<double[]>();
        bool Add(double[] col)
        {
            var v = active.Select(i => col[i]).ToArray();
            double norm0 = M.Sqrt(v.Sum(x => x * x));
            if (norm0 < 1e-10) return false;
            foreach (var q in kept)
            {
                double dot = v.Select((x, i) => x * q[i]).Sum();
                for (int i = 0; i < na; i++) v[i] -= dot * q[i];
            }
            double norm = M.Sqrt(v.Sum(x => x * x));
            if (norm < 1e-9 * M.Max(1, norm0)) return false;
            kept.Add(v.Select(x => x / norm).ToArray());
            return true;
        }
        var xCols = new List<double[]>();
        foreach (var col in nuis) if (Add(col)) xCols.Add(col);
        int nNuis = xCols.Count;
        var parms = new List<(string Effect, int Number, bool Aliased, bool Assoc)>();
        foreach (var term in design)
        {
            var tc = TermColumns(term);
            bool hasDep = term.Parts.Any(pt => factors.FindIndex(f => f.Var.Name.Equals(pt.Name, StringComparison.OrdinalIgnoreCase)) is int fi && fi >= 0 && fi < nd);
            bool hasOther = term.Parts.Any(pt => factors.FindIndex(f => f.Var.Name.Equals(pt.Name, StringComparison.OrdinalIgnoreCase)) is int fi && (fi < 0 || fi >= nd));
            for (int j = 0; j < tc.Count; j++)
            {
                bool ok = Add(tc[j]);
                if (ok) xCols.Add(tc[j]);
                parms.Add((term.Label, j + 1, !ok, hasDep && hasOther));
            }
        }
        int pcount = xCols.Count;
        bool saturated = pcount == na;
        var X = Matrix<double>.Build.Dense(na, pcount, (i, j) => xCols[j][active[i]]);
        var y = active.Select(i => yObs[i] + (saturated ? st.Delta : 0)).ToArray();
        var offset = active.Select(i => M.Log(z[i])).ToArray();

        // Newton–Raphson; the first iteration starts from log(n + delta).
        var beta = Vector<double>.Build.Dense(pcount);
        try
        {
            var start = active.Select((c, i) => M.Log(yObs[c] + st.Delta) - offset[i]).ToArray();
            beta = X.TransposeThisAndMultiply(X).Solve(X.TransposeThisAndMultiply(Vector<double>.Build.DenseOfArray(start)));
        }
        catch { }
        var mu = new double[na];
        void Mu() { var e = X * beta; for (int i = 0; i < na; i++) mu[i] = M.Exp(M.Min(e[i] + offset[i], 700)); }
        Mu();
        int reported = 0, iter = 0;
        bool converged = false;
        Matrix<double>? cov = null;
        for (iter = 1; iter <= M.Max(st.Iterate, 100); iter++)
        {
            var w = X.Clone();
            for (int i = 0; i < na; i++) w.SetRow(i, X.Row(i) * mu[i]);
            var infoM = X.TransposeThisAndMultiply(w);
            var score = X.TransposeThisAndMultiply(Vector<double>.Build.Dense(na, i => y[i] - mu[i]));
            var step = infoM.Solve(score);
            if (step.Enumerate().Any(double.IsNaN)) break;
            var old = (double[])mu.Clone();
            beta += step;
            Mu();
            double change = mu.Select((m, i) => M.Abs(m - old[i])).Max();
            if (reported == 0 && change < st.Converge) reported = iter;
            if (step.AbsoluteMaximum() < 1e-12 * (1 + beta.AbsoluteMaximum())) { converged = true; break; }
        }
        if (reported == 0) reported = M.Min(iter, st.Iterate);
        bool userConverged = reported <= st.Iterate && converged;
        {
            var w = X.Clone();
            for (int i = 0; i < na; i++) w.SetRow(i, X.Row(i) * mu[i]);
            cov = X.TransposeThisAndMultiply(w).Inverse();
        }
        bool samplingZero = mu.Any(m => m < 1e-8);

        // Design information.
        var di = p.Add(new PivotTable("Design Information" + suffix));
        di.Headers("Value");
        di.AddRow("Model", logit ? "Logit" : "Multinomial loglinear");
        di.AddRow("Design", "Constant + " + string.Join(" + ", design.Select(t => t.Label)));
        di.AddRow("Structural Zeros", Cell.Count(cells - na));
        di.AddRow("Parameters", Cell.Count(pcount - nNuis));
        di.AddRow("Iterations", Cell.Count(reported));
        if (saturated) di.Footnotes.Add($"The model is saturated: delta = {st.Delta:0.###} was added to every cell.");
        di.Footnotes.Add(userConverged ? $"Convergence was achieved (criterion {st.Converge:0.#####})." : $"Convergence was not achieved within {st.Iterate} iterations.");

        bool none = st.Print.Contains("NONE");
        double totalObs = y.Sum();
        var h = new double[na];
        for (int i = 0; i < na; i++) h[i] = mu[i] * (X.Row(i) * cov * X.Row(i));
        string CellLabel(int f, int k) => Session.FormatValue(factors[f].Var, M.Ceiling(factors[f].Lo) + k);

        if (!none && (st.Print.Contains("FREQ") || st.Print.Contains("RESID")))
        {
            bool fq = st.Print.Contains("FREQ"), rs = st.Print.Contains("RESID");
            var ct = p.Add(new PivotTable("Cell Counts and Residuals" + suffix) { RowLabelLevels = nf });
            foreach (var f in factors) ct.CornerLabels.Add(f.Var.DisplayName);
            var heads = new List<HeaderCell>();
            var leaves = new List<string>();
            if (fq) { heads.Add(new HeaderCell("Observed", 2)); heads.Add(new HeaderCell("Expected", 2)); leaves.AddRange(["Count", "%", "Count", "%"]); }
            if (rs) { heads.Add(new HeaderCell("", 3)); leaves.AddRange(["Residual", "Standardized Residual", "Adjusted Residual"]); }
            ct.HeaderRow([.. heads]);
            ct.Headers([.. leaves]);
            var pos = active.Select((c, i) => (c, i)).ToDictionary(x => x.c, x => x.i);
            for (int c = 0; c < cells; c++)
            {
                var lab = Enumerable.Range(0, nf).Select(f => CellLabel(f, idxs[c][f])).ToList();
                var row = new List<Cell>();
                if (!pos.TryGetValue(c, out int i))
                {
                    if (fq) row.AddRange([Cell.Num(yObs[c], 3), Cell.Empty, Cell.Num(0, 3), Cell.Empty]);
                    if (rs) row.AddRange([Cell.Empty, Cell.Empty, Cell.Empty]);
                    ct.AddRow(lab, [.. row]).Cells[0] = Cell.Num(yObs[c], 3).WithMarker("a");
                    continue;
                }
                double r = y[i] - mu[i];
                if (fq) row.AddRange([Cell.Num(y[i], 3), Cell.Pct(100 * y[i] / totalObs), Cell.Num(mu[i], 3), Cell.Pct(100 * mu[i] / totalObs)]);
                if (rs) row.AddRange([Cell.Num(r, 3), Cell.Num(mu[i] > 0 ? r / M.Sqrt(mu[i]) : double.NaN, 3),
                    Cell.Num(mu[i] * (1 - h[i]) > 1e-12 ? r / M.Sqrt(mu[i] * (1 - h[i])) : double.NaN, 3)]);
                ct.AddRow(lab, [.. row]);
            }
            if (cells > na) ct.Footnotes.Add("a. Structural zero (cell weight 0).");
            if (saturated) ct.Footnotes.Add($"Observed counts include delta = {st.Delta:0.###}.");
        }

        // Goodness of fit.
        int df = na - pcount;
        double lr = 2 * y.Select((o, i) => o > 0 ? o * M.Log(o / mu[i]) : 0).Sum();
        double x2 = y.Select((o, i) => (o - mu[i]) * (o - mu[i]) / mu[i]).Sum();
        var gf = p.Add(new PivotTable("Goodness-of-Fit Tests" + suffix));
        gf.Headers("Value", "df", "Sig.");
        Cell SigOf(double v) => df > 0 ? Cell.Sig(ChiSquared.CDF(df, v) is var cdf ? 1 - cdf : double.NaN) : Cell.Empty;
        gf.AddRow("Likelihood Ratio", Cell.Num(M.Max(lr, 0), 3), Cell.Count(df), SigOf(M.Max(lr, 0)));
        gf.AddRow("Pearson Chi-Square", Cell.Num(x2, 3), Cell.Count(df), SigOf(x2));

        if (logit) Dispersion(p, suffix, factors, nd, levels, active, y, mu, parms.Count(q => !q.Aliased && q.Assoc), idxs);

        if (!none && st.Print.Contains("DESIGN"))
        {
            var dm = p.Add(new PivotTable("Design Matrix" + suffix) { RowLabelLevels = nf });
            foreach (var f in factors) dm.CornerLabels.Add(f.Var.DisplayName);
            var labels = parms.Where(q => !q.Aliased).Select(q => $"{q.Effect} [{q.Number}]").ToList();
            dm.Headers(labels.Prepend("Constant").ToArray());
            for (int i = 0; i < na; i++)
            {
                var lab = Enumerable.Range(0, nf).Select(f => CellLabel(f, idxs[active[i]][f])).ToList();
                var cellsRow = new List<Cell> { Cell.Num(1, 3) };
                for (int j = nNuis; j < pcount; j++) cellsRow.Add(Cell.Num(X[i, j], 3));
                dm.AddRow(lab, [.. cellsRow]);
            }
            if (nNuis > 1) dm.Footnotes.Add("Columns of the fixed crossing of the independent factors are not shown.");
        }

        if (!none && (st.Print.Contains("ESTIM") || st.Print.Contains("COR")))
        {
            if (samplingZero) p.Warn($"{Proc}: there are sampling zeros in the expected table; parameter estimates are not displayed{suffix}.");
            else
            {
                if (st.Print.Contains("ESTIM"))
                {
                    var pe = p.Add(new PivotTable("Parameter Estimates" + suffix) { RowLabelLevels = 2 });
                    pe.CornerLabels.AddRange(["Effect", "Parameter"]);
                    pe.HeaderRow(new HeaderCell("", 4), new HeaderCell("95% Confidence Interval", 2));
                    pe.Headers("Estimate", "Std. Error", "Z", "Sig.", "Lower Bound", "Upper Bound");
                    double zc = Normal.InvCDF(0, 1, 0.975);
                    int col = nNuis;
                    int pn = 0;
                    foreach (var q in parms)
                    {
                        pn++;
                        if (q.Aliased) { pe.AddRow([q.Effect, pn.ToString()], Cell.Num(0, 3).WithMarker("a"), Cell.Empty, Cell.Empty, Cell.Empty, Cell.Empty, Cell.Empty); continue; }
                        double b = beta[col], se = M.Sqrt(cov[col, col]);
                        col++;
                        pe.AddRow([q.Effect, pn.ToString()], Cell.Num(b, 3), Cell.Num(se, 3), Cell.Num(b / se, 3),
                            Cell.Sig(2 * (1 - Normal.CDF(0, 1, M.Abs(b / se)))), Cell.Num(b - zc * se, 3), Cell.Num(b + zc * se, 3));
                    }
                    if (parms.Any(q => q.Aliased)) pe.Footnotes.Add("a. This parameter is redundant (aliased) and is set to zero.");
                    var contrasts = factors.Select(f => (f.Var.Name, st.Contrasts.GetValueOrDefault(f.Var.Name))).Select(x => $"{x.Name}: {ContrastName(x.Item2, x.Name, levels, factors)}");
                    pe.Footnotes.Add("Contrasts: " + string.Join("; ", contrasts) + ".");
                }
                if (st.Print.Contains("COR"))
                {
                    var idx = Enumerable.Range(nNuis, pcount - nNuis).ToList();
                    var labels = parms.Where(q => !q.Aliased).Select(q => $"{q.Effect} [{q.Number}]").ToList();
                    var cr = p.Add(new PivotTable("Correlations of Parameter Estimates" + suffix));
                    cr.Headers([.. labels]);
                    for (int a = 0; a < idx.Count; a++)
                        cr.AddRow(labels[a], idx.Select(b => Cell.Num(cov[idx[a], b] / M.Sqrt(cov[idx[a], idx[a]] * cov[b, b]), 3)).ToArray());
                }
            }
        }

        if (st.Gresid.Count > 0)
        {
            var gr = p.Add(new PivotTable("Generalized Residuals" + suffix));
            gr.CornerLabels.Add("Contrast");
            gr.Headers("Observed", "Expected", "Residual", "Adjusted Residual");
            // Var(o − e) = E − E X (X'EX)⁻¹ X'E.
            var E = Matrix<double>.Build.DenseOfDiagonalArray(mu);
            var V = E - E * X * cov * X.Transpose() * E;
            int k = 0;
            foreach (var spec in st.Gresid)
            {
                k++;
                double[] coef;
                if (spec.Count == 1 && spec[0].Kind == TokenKind.Identifier)
                {
                    var v = s.Dataset.Find(spec[0].Text) ?? throw new SyntaxException($"{Proc}: unknown /GRESID variable {spec[0].Text}.");
                    coef = cellMean(v, 0);
                }
                else
                {
                    var nums = Numbers(spec);
                    if (nums.Count != cells) throw new SyntaxException($"{Proc}: /GRESID needs {cells} values, one per cell.");
                    coef = nums.ToArray();
                }
                var ca = Vector<double>.Build.Dense(na, i => coef[active[i]]);
                double o = ca * Vector<double>.Build.DenseOfArray(y), e = ca * Vector<double>.Build.DenseOfArray(mu);
                double var = ca * (V * ca);
                gr.AddRow(k.ToString(), Cell.Num(o, 3), Cell.Num(e, 3), Cell.Num(o - e, 3), Cell.Num(var > 1e-12 ? (o - e) / M.Sqrt(var) : double.NaN, 3));
            }
        }
    }

    private static string ContrastName(Contrast? c, string name, int[] levels, List<LoglinearProcedures.Factor> factors)
    {
        int k = levels[factors.FindIndex(f => f.Var.Name == name)];
        if (c == null) return $"Deviation (reference category {k})";
        return c.Type switch
        {
            "DEVIATION" => $"Deviation (reference category {c.Ref + 1})",
            "SIMPLE" => $"Simple (reference category {c.Ref + 1})",
            "SPECIAL" => c.Basis ? "Basis special" : "Special",
            _ => char.ToUpperInvariant(c.Type[0]) + c.Type[1..].ToLowerInvariant(),
        };
    }

    /// <summary>Analysis of dispersion of a logit model (entropy and concentration; Haberman 1982).</summary>
    private static void Dispersion(OutputProcedure p, string suffix, List<LoglinearProcedures.Factor> factors, int nd, int[] levels,
        int[] active, double[] y, double[] mu, int dfModel, int[][] idxs)
    {
        int nf = factors.Count;
        int Dep(int cell) { int k = 0; for (int f = 0; f < nd; f++) k = k * levels[f] + idxs[cell][f]; return k; }
        int Ind(int cell) { int k = 0; for (int f = nd; f < nf; f++) k = k * levels[f] + idxs[cell][f]; return k; }
        int J = levels.Take(nd).Aggregate(1, (a, b) => a * b), I = levels.Skip(nd).Aggregate(1, (a, b) => a * b);
        var yj = new double[J];
        var yi = new double[I];
        var mi = new double[I];
        for (int a = 0; a < active.Length; a++) { yj[Dep(active[a])] += y[a]; yi[Ind(active[a])] += y[a]; mi[Ind(active[a])] += mu[a]; }
        double N = y.Sum();
        double entTotal = -yj.Where(v => v > 0).Sum(v => v * M.Log(v / N));
        double entResid = 0, conResid = N / 2;
        for (int a = 0; a < active.Length; a++)
        {
            double pij = mu[a] / mi[Ind(active[a])];
            if (y[a] > 0) entResid -= y[a] * M.Log(pij);
            conResid -= y[a] * pij / 2;
        }
        double conTotal = N / 2 - yj.Sum(v => v * v) / (2 * N);
        int dfTotal = (J - 1) * (I - 1);
        var t = p.Add(new PivotTable("Analysis of Dispersion" + suffix));
        t.CornerLabels.Add("Source of Dispersion");
        t.Headers("Entropy", "Concentration", "df");
        t.AddRow("Model", Cell.Num(entTotal - entResid, 3), Cell.Num(conTotal - conResid, 3), Cell.Count(dfModel));
        t.AddRow("Residual", Cell.Num(entResid, 3), Cell.Num(conResid, 3), Cell.Count(M.Max(dfTotal - dfModel, 0)));
        t.AddRow("Total", Cell.Num(entTotal, 3), Cell.Num(conTotal, 3), Cell.Count(dfTotal)).GroupStart = true;
        var m = p.Add(new PivotTable("Measures of Association" + suffix));
        m.Headers("Value");
        m.AddRow("Entropy", Cell.Num(entTotal > 0 ? (entTotal - entResid) / entTotal : double.NaN, 3));
        m.AddRow("Concentration", Cell.Num(conTotal > 0 ? (conTotal - conResid) / conTotal : double.NaN, 3));
    }
}
