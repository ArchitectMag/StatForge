using MathNet.Numerics.Distributions;
using MathNet.Numerics.LinearAlgebra;
using StatForge.Core.Data;
using StatForge.Core.Output;
using StatForge.Stats.Syntax;
using static StatForge.Stats.Commands.ProcUtil;
using M = System.Math;

namespace StatForge.Stats.Commands;

/// <summary>
/// MIXED: linear mixed models y = Xβ + Zu + e with random-effect covariance structures VC, ID, DIAG, CS and UN (optionally by SUBJECT),
/// fitted by REML or ML with Fisher scoring. Model dimension, information criteria, Type III F tests and parameter estimates with
/// Satterthwaite degrees of freedom, covariance parameter estimates with Wald tests, the G matrices and saved predictions.
/// </summary>
public static class MixedProcedure
{
    private const string Proc = "MIXED";

    public static void RegisterAll() => Session.Register("MIXED", "Mixed Model Analysis", Run);

    /// <summary>A model term: factors and covariates multiplied together (an empty term is the intercept).</summary>
    private sealed record Term(List<Variable> Vars)
    {
        public string Name => Vars.Count == 0 ? "Intercept" : string.Join(" * ", Vars.Select(v => v.Name));
    }

    /// <summary>One /RANDOM subcommand: its terms, subject variables and covariance type.</summary>
    private sealed record RandomSpec(List<Term> Terms, List<Variable> Subject, string CovType);

    /// <summary>A covariance parameter: G = Σ θₖ Eₖ for the random statement it belongs to (Statement = −1 for the residual).</summary>
    private sealed record CovParam(int Statement, Matrix<double>? E, bool IsVariance, string Group, string Label);

    /// <summary>Fisher-scoring result: parameters, (restricted) log-likelihood, asymptotic covariance, iterations, convergence.</summary>
    public sealed record FitResult(double[] Theta, double LogLik, Matrix<double> ThetaCov, int Iterations, bool Converged);

    /// <summary>Data of one independent block of cases (V is block diagonal over blocks).</summary>
    public sealed class Block
    {
        public required Matrix<double> X { get; init; }
        public required Vector<double> Y { get; init; }
        /// <summary>∂V/∂θₖ for each covariance parameter (the residual last: the identity).</summary>
        public required Matrix<double>[] Vk { get; init; }
        public required int[] Rows { get; init; }
    }

    /// <summary>GLS quantities at given covariance parameters.</summary>
    public sealed class Gls
    {
        public required Matrix<double> C { get; init; }       // (X'V⁻¹X)⁻¹
        public required Vector<double> Beta { get; init; }
        public required Matrix<double>[] A { get; init; }     // X'V⁻¹VₖV⁻¹X
        public required double LogDetV { get; init; }
        public required double Quad { get; init; }           // r'V⁻¹r
        public required List<Matrix<double>> Vinv { get; init; }
        public required List<Vector<double>> VinvR { get; init; }
    }

    private static Matrix<double> VOf(Block b, double[] theta)
    {
        var v = Matrix<double>.Build.Dense(b.Y.Count, b.Y.Count);
        for (int k = 0; k < theta.Length; k++) if (theta[k] != 0) v += b.Vk[k] * theta[k];
        return v;
    }

    /// <summary>GLS at θ, or null when V is not positive definite.</summary>
    public static Gls? GlsAt(IReadOnlyList<Block> blocks, double[] theta, Func<Block, Matrix<double>>? xOf = null)
    {
        xOf ??= b => b.X;
        int p = xOf(blocks[0]).ColumnCount, K = theta.Length;
        var xtvx = Matrix<double>.Build.Dense(p, p);
        var xtvy = Vector<double>.Build.Dense(p);
        double logdet = 0;
        var vinvs = new List<Matrix<double>>();
        foreach (var b in blocks)
        {
            var v = VOf(b, theta);
            MathNet.Numerics.LinearAlgebra.Factorization.Cholesky<double> ch;
            try { ch = v.Cholesky(); } catch { return null; }
            var diag = ch.Factor.Diagonal();
            if (diag.Any(d => !(d > 0))) return null;
            logdet += 2 * diag.Sum(d => M.Log(d));
            var vinv = ch.Solve(Matrix<double>.Build.DenseIdentity(v.RowCount));
            vinvs.Add(vinv);
            var x = xOf(b);
            var vx = vinv * x;
            xtvx += x.TransposeThisAndMultiply(vx);
            xtvy += vx.TransposeThisAndMultiply(b.Y);
        }
        Matrix<double> c;
        try { c = xtvx.Inverse(); } catch { return null; }
        if (!c.Enumerate().All(double.IsFinite)) return null;
        var beta = c * xtvy;
        var a = Enumerable.Range(0, K).Select(_ => Matrix<double>.Build.Dense(p, p)).ToArray();
        double quad = 0;
        var vr = new List<Vector<double>>();
        for (int bi = 0; bi < blocks.Count; bi++)
        {
            var b = blocks[bi];
            var x = xOf(b);
            var q = vinvs[bi] * x;
            var r = b.Y - x * beta;
            var vir = vinvs[bi] * r;
            vr.Add(vir);
            quad += r * vir;
            for (int k = 0; k < K; k++) a[k] += q.TransposeThisAndMultiply(b.Vk[k] * q);
        }
        return new Gls { C = c, Beta = beta, A = a, LogDetV = logdet, Quad = quad, Vinv = vinvs, VinvR = vr };
    }

    public static double LogLik(Gls g, int n, int p, bool reml) => reml
        ? -0.5 * (g.LogDetV - M.Log(g.C.Determinant()) + g.Quad + (n - p) * M.Log(2 * M.PI))
        : -0.5 * (g.LogDetV + g.Quad + n * M.Log(2 * M.PI));

    /// <summary>Score and expected information of the covariance parameters.</summary>
    internal static (Vector<double> Score, Matrix<double> Info) ScoreInfo(IReadOnlyList<Block> blocks, Gls g, int K, bool reml)
    {
        var score = Vector<double>.Build.Dense(K);
        var info = Matrix<double>.Build.Dense(K, K);
        var trW = new double[K];
        for (int bi = 0; bi < blocks.Count; bi++)
        {
            var b = blocks[bi];
            var w = b.Vk.Select(vk => g.Vinv[bi] * vk).ToArray();
            for (int k = 0; k < K; k++)
            {
                trW[k] += w[k].Trace();
                score[k] += 0.5 * (g.VinvR[bi] * (b.Vk[k] * g.VinvR[bi]));
                for (int l = 0; l <= k; l++)
                {
                    double t = TraceProduct(w[k], w[l]);
                    info[k, l] += 0.5 * t;
                }
            }
            if (reml)
            {
                var q = g.Vinv[bi] * b.X;
                for (int k = 0; k < K; k++)
                    for (int l = 0; l <= k; l++)
                    {
                        // tr(C X'V⁻¹VₖV⁻¹VₗV⁻¹X)
                        var bkl = q.TransposeThisAndMultiply(b.Vk[k] * (w[l] * q));
                        info[k, l] -= TraceProduct(g.C, bkl);
                    }
            }
        }
        for (int k = 0; k < K; k++)
        {
            score[k] -= 0.5 * (trW[k] - (reml ? TraceProduct(g.C, g.A[k]) : 0));
            if (reml)
                for (int l = 0; l <= k; l++) info[k, l] += 0.5 * TraceProduct(g.C * g.A[k], g.C * g.A[l]);
            for (int l = 0; l < k; l++) info[l, k] = info[k, l];
        }
        return (score, info);
    }

    /// <summary>tr(AB) without forming the product.</summary>
    private static double TraceProduct(Matrix<double> a, Matrix<double> b)
    {
        double s = 0;
        for (int i = 0; i < a.RowCount; i++) for (int j = 0; j < a.ColumnCount; j++) s += a[i, j] * b[j, i];
        return s;
    }

    /// <summary>Fisher scoring with step halving; variance parameters are kept non-negative.</summary>
    public static FitResult Fit(IReadOnlyList<Block> blocks, double[] start, bool[] isVariance, bool reml, int maxIter = 100, double converge = 1e-10)
    {
        int n = blocks.Sum(b => b.Y.Count), p = blocks[0].X.ColumnCount, K = start.Length;
        var theta = (double[])start.Clone();
        var g = GlsAt(blocks, theta) ?? throw new SyntaxException($"{Proc}: the starting covariance matrix is not positive definite.");
        double ll = LogLik(g, n, p, reml);
        bool conv = false;
        int it = 0;
        Matrix<double> info = Matrix<double>.Build.DenseIdentity(K);
        for (; it < maxIter; it++)
        {
            var (score, inf) = ScoreInfo(blocks, g, K, reml);
            info = inf;
            var step = info.PseudoInverse() * score;
            double factor = 1;
            bool moved = false;
            for (int h = 0; h < 30; h++, factor /= 2)
            {
                var cand = theta.Select((t, k) => isVariance[k] ? M.Max(t + factor * step[k], 0) : t + factor * step[k]).ToArray();
                if (cand[K - 1] <= 1e-12) cand[K - 1] = theta[K - 1] / 2;
                var gc = GlsAt(blocks, cand);
                if (gc == null) continue;
                double llc = LogLik(gc, n, p, reml);
                if (llc >= ll - 1e-12 * M.Abs(ll))
                {
                    double change = M.Abs(llc - ll);
                    double pchange = cand.Select((c, k) => M.Abs(c - theta[k]) / M.Max(1, M.Abs(theta[k]))).Max();
                    theta = cand; g = gc; ll = llc; moved = true;
                    if (change < converge * M.Max(1, M.Abs(ll)) && pchange < 1e-6) conv = true;
                    break;
                }
            }
            if (!moved) { conv = true; break; }
            if (conv) { it++; break; }
        }
        info = ScoreInfo(blocks, g, K, reml).Info;
        return new FitResult(theta, ll, info.PseudoInverse(), it, conv);
    }

    /// <summary>Satterthwaite (1 df) or Fai-Cornelius (q df) denominator degrees of freedom for the contrast rows of L.</summary>
    public static double DenominatorDf(Matrix<double> l, Matrix<double> c, Matrix<double>[] a, Matrix<double> thetaCov)
    {
        int K = a.Length;
        var dc = a.Select(ak => c * ak * c).ToArray();
        var lcl = l * c * l.Transpose();
        var evd = lcl.Evd(Symmetricity.Symmetric);
        double e = 0;
        int q = 0;
        for (int m = 0; m < lcl.RowCount; m++)
        {
            double d = evd.EigenValues[m].Real;
            if (d <= 1e-12 * M.Max(1, lcl.Diagonal().AbsoluteMaximum())) continue;
            var u = evd.EigenVectors.Column(m) * l;
            var grad = Vector<double>.Build.Dense(K, k => u * (dc[k] * u));
            double v = 2 * d * d / (grad * (thetaCov * grad));
            q++;
            if (lcl.RowCount == 1) return v;
            if (v > 2) e += v / (v - 2);
        }
        return e > q ? 2 * e / (e - q) : double.NaN;
    }

    // ================================================================ command

    private static List<Term> ParseTerms(IEnumerable<Token> toks, List<Variable> known, string where, bool allowIntercept, out bool hasIntercept)
    {
        var terms = new List<Term>();
        var cur = new List<Variable>();
        bool join = false;
        hasIntercept = false;
        void Flush() { if (cur.Count > 0) { terms.Add(new Term(cur)); cur = []; } }
        foreach (var t in toks)
        {
            if (t.IsPunct("*") || t.Is("BY")) { join = true; continue; }
            if (t.IsPunct(",")) continue;
            if (t.IsPunct("(") || t.IsPunct(")") || t.Is("WITHIN")) throw new SyntaxException($"{Proc}: nested terms on {where} are not supported yet.");
            if (t.Is("INTERCEPT"))
            {
                if (!allowIntercept) throw new SyntaxException($"{Proc}: INTERCEPT is not allowed here.");
                Flush(); hasIntercept = true; join = false; continue;
            }
            if (t.Kind != TokenKind.Identifier) throw new SyntaxException($"{Proc}: unexpected \"{t.Text}\" on {where}.");
            var v = known.FirstOrDefault(k => k.Name.Equals(t.Text, StringComparison.OrdinalIgnoreCase))
                ?? throw new SyntaxException($"{Proc}: {t.Text} on {where} is not a factor or covariate of the analysis.");
            if (!join) Flush();
            cur.Add(v);
            join = false;
        }
        Flush();
        return terms;
    }

    private static void Run(Session s, Command c, OutputProcedure p)
    {
        var ds = s.Dataset;
        var toks = c.Main.Tokens;
        int pos = 0;
        var deps = VarList.Resolve(ds, toks, ref pos);
        var factors = new List<Variable>();
        var covs = new List<Variable>();
        if (pos < toks.Count && toks[pos].Is("BY")) { pos++; factors = VarList.Resolve(ds, toks, ref pos); }
        if (pos < toks.Count && toks[pos].Is("WITH")) { pos++; covs = VarList.Resolve(ds, toks, ref pos); }
        if (pos < toks.Count) throw new SyntaxException($"{Proc}: unexpected \"{toks[pos].Text}\".");
        if (deps.Count != 1) throw new SyntaxException($"{Proc}: specify one dependent variable.");
        var dep = deps[0];
        RequireNumeric(covs.Append(dep), Proc);
        var known = factors.Concat(covs).ToList();

        foreach (var name in new[] { "REPEATED", "EMMEANS", "TEST", "REGWGT" })
            if (c.HasSub(name)) p.Warn($"{Proc}: /{name} is not supported yet and was ignored.");
        if (s.WeightVariable != null) p.Warn($"{Proc}: case weights are ignored.");

        // /FIXED = terms [| NOINT SSTYPE(3)]
        bool intercept = true;
        var fixedTerms = new List<Term>();
        if (c.Sub("FIXED") is { } fx)
        {
            var ft = fx.Tokens.Where(t => !t.IsPunct("=")).ToList();
            int bar = ft.FindIndex(t => t.IsPunct("|"));
            var opts = bar < 0 ? [] : ft.Skip(bar + 1).ToList();
            if (opts.Any(t => t.Is("NOINT"))) intercept = false;
            if (opts.Any(t => t.Is("SSTYPE")) && fx.NumberArg("SSTYPE") is { } st && st != 3) p.Warn($"{Proc}: only Type III tests are supported; Type III is used.");
            fixedTerms = ParseTerms(bar < 0 ? ft : ft.Take(bar), known, "/FIXED", false, out _);
        }
        if (!intercept && fixedTerms.Count == 0) throw new SyntaxException($"{Proc}: the model has no fixed effects.");

        // /RANDOM = terms | SUBJECT(a*b) COVTYPE(UN)
        var randoms = new List<RandomSpec>();
        foreach (var rs in c.Subs("RANDOM"))
        {
            var rt = rs.Tokens.Where(t => !t.IsPunct("=")).ToList();
            int bar = rt.FindIndex(t => t.IsPunct("|"));
            var opts = bar < 0 ? new List<Token>() : rt.Skip(bar + 1).ToList();
            var terms = ParseTerms(bar < 0 ? rt : rt.Take(bar), known, "/RANDOM", true, out bool rint);
            if (rint) terms.Insert(0, new Term([]));
            if (terms.Count == 0) throw new SyntaxException($"{Proc}: /RANDOM names no effects.");
            var subject = new List<Variable>();
            var sub = new Subcommand("RANDOM", opts);
            if (sub.Args("SUBJECT") is { } sa)
                subject = sa.Where(t => t.Kind == TokenKind.Identifier && !t.Is("BY")).Select(t => ds.Find(t.Text) ?? throw new SyntaxException($"{Proc}: subject variable {t.Text} does not exist.")).ToList();
            string cov = sub.Args("COVTYPE") is { Count: > 0 } ca ? ca[0].Text.ToUpperInvariant() : "VC";
            if (cov is not ("VC" or "ID" or "DIAG" or "UN" or "CS"))
                throw new SyntaxException($"{Proc}: COVTYPE({cov}) is not supported yet; use VC, ID, DIAG, CS or UN.");
            randoms.Add(new RandomSpec(terms, subject, cov));
        }

        var ms = c.Sub("METHOD");
        bool reml = ms?.Has("ML") != true;
        var crit = c.Sub("CRITERIA");
        int maxIter = (int)(crit?.NumberArg("MXITER") ?? 100);
        double alpha = 1 - (crit?.NumberArg("CIN") ?? 95) / 100;
        var print = c.Subs("PRINT").SelectMany(x => x.Tokens).Where(t => t.Kind == TokenKind.Identifier).Select(t => t.Text.ToUpperInvariant()).ToHashSet();
        bool include = c.Sub("MISSING")?.Has("INCLUDE") == true;

        var allVars = known.Append(dep).Concat(randoms.SelectMany(r => r.Subject)).Distinct().ToList();
        ForEachGroup(s, p, g =>
        {
            var rows = g.Rows.Where(r => allVars.All(v => include ? !(v.IsString ? false : double.IsNaN(Num(s, v, r))) : !s.IsMissing(v, r))).ToList();
            int n = rows.Count;
            if (n < 2) { p.Warn($"{Proc}: there are too few valid cases."); return; }
            var levels = factors.ToDictionary(f => f, f => Categories(s, f, rows));
            var levelIdx = factors.ToDictionary(f => f, f => { var keys = levels[f].Select(KeyOf).ToList(); return rows.Select(r => keys.FindIndex(k => k.Equals(Key(s, f, r)))).ToArray(); });
            var covVals = covs.ToDictionary(v => v, v => rows.Select(r => Num(s, v, r)).ToArray());

            // Columns of a term for case i: coding "sum" (effect coding), "ind" (indicator, last level dropped) or "full" (every level).
            double[] TermCols(Term t, int i, string coding)
            {
                IEnumerable<double> cols = [1.0];
                foreach (var v in t.Vars)
                {
                    if (levelIdx.TryGetValue(v, out var idx))
                    {
                        int L = levels[v].Count, li = idx[i];
                        double[] code = coding switch
                        {
                            "full" => Enumerable.Range(0, L).Select(j => j == li ? 1.0 : 0).ToArray(),
                            "ind" => Enumerable.Range(0, L - 1).Select(j => j == li ? 1.0 : 0).ToArray(),
                            _ => Enumerable.Range(0, L - 1).Select(j => li == j ? 1.0 : li == L - 1 ? -1 : 0).ToArray(),
                        };
                        var prev = cols.ToList();
                        cols = prev.SelectMany(a => code.Select(b => a * b));
                    }
                    else { double x = covVals[v][i]; cols = cols.Select(a => a * x).ToList(); }
                }
                return cols.ToArray();
            }
            Matrix<double> Design(IReadOnlyList<int> idxs, string coding) =>
                Matrix<double>.Build.DenseOfRowArrays(idxs.Select(i => (intercept ? new[] { 1.0 } : []).Concat(fixedTerms.SelectMany(t => TermCols(t, i, coding))).ToArray()));

            // Covariance parameters.
            var cps = new List<CovParam>();
            var qOf = new List<int>();
            for (int ri = 0; ri < randoms.Count; ri++)
            {
                var r = randoms[ri];
                var colGroups = r.Terms.Select(t => TermCols(t, 0, "full").Length).ToList();
                int q = colGroups.Sum();
                qOf.Add(q);
                string group = string.Join(" + ", r.Terms.Select(t => t.Name)) + (r.Subject.Count > 0 ? $" [subject = {string.Join(" * ", r.Subject.Select(v => v.Name))}]" : "");
                Matrix<double> Unit(int a, int b) { var e = Matrix<double>.Build.Dense(q, q); e[a, b] = 1; e[b, a] = 1; return e; }
                switch (r.CovType)
                {
                    case "ID":
                        cps.Add(new(ri, Matrix<double>.Build.DenseIdentity(q), true, group, "Variance"));
                        break;
                    case "VC":
                    {
                        int off = 0;
                        for (int ti = 0; ti < r.Terms.Count; ti++)
                        {
                            var e = Matrix<double>.Build.Dense(q, q);
                            for (int j = 0; j < colGroups[ti]; j++) e[off + j, off + j] = 1;
                            off += colGroups[ti];
                            string sg = r.Terms[ti].Name + (r.Subject.Count > 0 ? $" [subject = {string.Join(" * ", r.Subject.Select(v => v.Name))}]" : "");
                            cps.Add(new(ri, e, true, sg, "Variance"));
                        }
                        break;
                    }
                    case "DIAG":
                        for (int j = 0; j < q; j++) cps.Add(new(ri, Unit(j, j), true, group, $"Var({j + 1})"));
                        break;
                    case "CS":
                    {
                        cps.Add(new(ri, Matrix<double>.Build.DenseIdentity(q), true, group, "CS diagonal offset"));
                        cps.Add(new(ri, Matrix<double>.Build.Dense(q, q, 1), false, group, "CS covariance"));
                        break;
                    }
                    default: // UN
                        for (int a = 0; a < q; a++)
                            for (int b = 0; b <= a; b++)
                                cps.Add(new(ri, Unit(a, b), a == b, group, $"UN ({a + 1},{b + 1})"));
                        break;
                }
            }
            cps.Add(new(-1, null, true, "Residual", ""));
            int K = cps.Count;

            // Blocks: subjects of the random statements when all of them use the same subject, else one block.
            var subjSets = randoms.Select(r => string.Join(",", r.Subject.Select(v => v.Name).OrderBy(x => x))).Distinct().ToList();
            var blockVars = randoms.Count > 0 && subjSets.Count == 1 && randoms[0].Subject.Count > 0 ? randoms[0].Subject : [];
            string KeyOfRow(int i, List<Variable> vars) => string.Join("\u0001", vars.Select(v => Key(s, v, rows[i]).ToString()));
            var blockGroups = Enumerable.Range(0, n).GroupBy(i => KeyOfRow(i, blockVars)).Select(gr => gr.ToArray()).ToList();
            if (blockGroups.Max(b => b.Length) > 3000) { p.Warn($"{Proc}: a block of more than 3000 correlated cases is not supported yet."); return; }

            var blocks = new List<Block>();
            var zOf = new List<List<(int[] Rows, Matrix<double> Z)>>(); // per block, per random statement: subject rows and Z
            foreach (var bRows in blockGroups)
            {
                int nb = bRows.Length;
                var vk = new Matrix<double>[K];
                var zs = new List<(int[], Matrix<double>)>();
                for (int ri = 0; ri < randoms.Count; ri++)
                {
                    var r = randoms[ri];
                    var z = Matrix<double>.Build.DenseOfRowArrays(bRows.Select(i => r.Terms.SelectMany(t => TermCols(t, i, "full")).ToArray()));
                    // Cases of the same subject level share the random effects.
                    var subj = bRows.Select(i => KeyOfRow(i, r.Subject)).ToArray();
                    var same = Matrix<double>.Build.Dense(nb, nb, (a, b) => subj[a] == subj[b] ? 1 : 0);
                    zs.Add((bRows, z));
                    for (int k = 0; k < K; k++)
                        if (cps[k].Statement == ri) vk[k] = (z * cps[k].E! * z.Transpose()).PointwiseMultiply(same);
                }
                vk[K - 1] = Matrix<double>.Build.DenseIdentity(nb);
                blocks.Add(new Block { X = Design(bRows, "sum"), Y = Vector<double>.Build.DenseOfEnumerable(bRows.Select(i => Num(s, dep, rows[i]))), Vk = vk, Rows = bRows });
                zOf.Add(zs);
            }
            int pCols = blocks[0].X.ColumnCount;
            var xAll = Matrix<double>.Build.DenseOfRowVectors(blocks.SelectMany(b => b.X.EnumerateRows()));
            int rank = xAll.Rank();
            if (rank < pCols) { p.Warn($"{Proc}: the fixed-effects design is singular (for example, empty cells); such models are not supported yet."); return; }
            if (n - rank <= 0) { p.Warn($"{Proc}: there are no residual degrees of freedom."); return; }

            // Starting values: OLS residual variance split between the residual and each variance parameter.
            var ols = MathNet.Numerics.LinearRegression.MultipleRegression.QR(xAll, Vector<double>.Build.DenseOfEnumerable(blocks.SelectMany(b => b.Y)));
            double olsVar = (Vector<double>.Build.DenseOfEnumerable(blocks.SelectMany(b => b.Y)) - xAll * ols).Sum(r => r * r) / (n - rank);
            int nVar = cps.Count(cp => cp.IsVariance);
            var start = cps.Select(cp => cp.IsVariance ? olsVar / nVar : 0).ToArray();
            FitResult fit;
            try { fit = Fit(blocks, start, cps.Select(cp => cp.IsVariance && cp.Label is not "CS covariance").ToArray(), reml, maxIter); }
            catch (SyntaxException ex) { p.Warn(ex.Message); return; }
            if (!fit.Converged) p.Warn($"{Proc}: iteration was terminated but convergence has not been achieved after {maxIter} iterations. The results are not valid.");
            var gls = GlsAt(blocks, fit.Theta)!;
            // Indicator coding (last level redundant), as SPSS parameterizes the model; the REML likelihood depends on the coding through log|X'V⁻¹X|.
            var gInd = GlsAt(blocks, fit.Theta, b => Design(b.Rows, "ind"))!;

            // ---- Model Dimension
            var md = p.Add(new PivotTable("Model Dimension(a)") { RowLabelLevels = 2 });
            md.Headers("Number of Levels", "Covariance Structure", "Number of Parameters", "Subject Variables");
            bool firstRow = true;
            if (intercept) { md.AddRow(["Fixed Effects", "Intercept"], Cell.Count(1), Cell.Empty, Cell.Count(1), Cell.Empty).GroupStart = true; firstRow = false; }
            foreach (var t in fixedTerms)
            {
                int lv = t.Vars.Aggregate(1, (a, v) => a * (levels.TryGetValue(v, out var l) ? l.Count : 1));
                md.AddRow([firstRow ? "Fixed Effects" : "", t.Name], Cell.Count(lv), Cell.Empty, Cell.Count(TermCols(t, 0, "sum").Length), Cell.Empty).GroupStart = firstRow;
                firstRow = false;
            }
            firstRow = true;
            for (int ri = 0; ri < randoms.Count; ri++)
            {
                var r = randoms[ri];
                md.AddRow([firstRow ? "Random Effects" : "", string.Join(" + ", r.Terms.Select(t => t.Name)) + (r.Terms.Count > 1 || r.Terms[0].Vars.Count == 0 ? "(b)" : "")],
                    Cell.Count(qOf[ri]), Cell.Of(CovName(r.CovType)), Cell.Count(cps.Count(cp => cp.Statement == ri)),
                    Cell.Of(string.Join(" * ", r.Subject.Select(v => v.Name)))).GroupStart = firstRow;
                firstRow = false;
            }
            md.AddRow(["Residual", ""], Cell.Empty, Cell.Empty, Cell.Count(1), Cell.Empty).GroupStart = true;
            md.AddRow(["Total", ""], Cell.Count((intercept ? 1 : 0) + fixedTerms.Sum(t => t.Vars.Aggregate(1, (a, v) => a * (levels.TryGetValue(v, out var l) ? l.Count : 1))) + qOf.Sum()),
                Cell.Empty, Cell.Count(pCols + K), Cell.Empty).GroupStart = true;
            md.Footnotes.Add($"a. Dependent Variable: {dep.DisplayName}.");
            if (randoms.Any(r => r.Terms.Count > 1 || r.Terms[0].Vars.Count == 0)) md.Footnotes.Add("b. As of version 11.5, the syntax rules for the RANDOM subcommand have changed.");

            // ---- Iteration History (summary)
            if (print.Contains("HISTORY")) p.Add(new OutputText("Iteration History", $"Fisher scoring converged after {fit.Iterations} iterations.", OutputTextKind.Note));

            // ---- Information Criteria
            double m2ll = -2 * LogLik(gInd, n, rank, reml);
            double d = reml ? K : K + pCols;
            double nStar = reml ? n - rank : n;
            var ic = p.Add(new PivotTable("Information Criteria(a)") { RowLabelLevels = 1 });
            ic.Headers("Value");
            ic.AddRow(reml ? "-2 Restricted Log Likelihood" : "-2 Log Likelihood", Cell.Num(m2ll, 3));
            ic.AddRow("Akaike's Information Criterion (AIC)", Cell.Num(m2ll + 2 * d, 3));
            ic.AddRow("Hurvich and Tsai's Criterion (AICC)", Cell.Num(m2ll + 2 * d * nStar / (nStar - d - 1), 3));
            ic.AddRow("Bozdogan's Criterion (CAIC)", Cell.Num(m2ll + d * (M.Log(nStar) + 1), 3));
            ic.AddRow("Schwarz's Bayesian Criterion (BIC)", Cell.Num(m2ll + d * M.Log(nStar), 3));
            ic.Footnotes.Add("The information criteria are displayed in smaller-is-better form.");
            ic.Footnotes.Add($"a. Dependent Variable: {dep.DisplayName}.");

            // ---- Type III Tests of Fixed Effects (effect coding)
            var tt = p.Add(new PivotTable("Type III Tests of Fixed Effects(a)") { RowLabelLevels = 1 });
            tt.Headers("Numerator df", "Denominator df", "F", "Sig.");
            tt.CornerLabels.Add("Source");
            int col = 0;
            var testTerms = new List<(string Name, int Start, int Count)>();
            if (intercept) { testTerms.Add(("Intercept", 0, 1)); col = 1; }
            foreach (var t in fixedTerms) { int cnt = TermCols(t, 0, "sum").Length; testTerms.Add((t.Name, col, cnt)); col += cnt; }
            foreach (var (name, st, cnt) in testTerms)
            {
                var l = Matrix<double>.Build.Dense(cnt, pCols, (a, b) => b == st + a ? 1 : 0);
                var lb = l * gls.Beta;
                var lcl = l * gls.C * l.Transpose();
                double f = lb * (lcl.Inverse() * lb) / cnt;
                double ddf = DenominatorDf(l, gls.C, gls.A, fit.ThetaCov);
                double sig = double.IsFinite(ddf) && ddf > 0 ? 1 - FisherSnedecor.CDF(cnt, ddf, f) : double.NaN;
                tt.AddRow(name, Cell.Count(cnt), Cell.Num(ddf, 3), Cell.Num(f, 3), double.IsNaN(sig) ? Cell.Empty : Cell.Sig(sig));
            }
            tt.Footnotes.Add($"a. Dependent Variable: {dep.DisplayName}.");

            // ---- Estimates of Fixed Effects (indicator coding, last level redundant)
            if (print.Contains("SOLUTION"))
            {
                var gi = gInd;
                var ft = p.Add(new PivotTable("Estimates of Fixed Effects(a)") { RowLabelLevels = 1 });
                string ci = $"{(1 - alpha) * 100:0.##}% Confidence Interval";
                ft.HeaderRow(new HeaderCell("", 5), new HeaderCell(ci, 2));
                ft.Headers("Estimate", "Std. Error", "df", "t", "Sig.", "Lower Bound", "Upper Bound");
                ft.CornerLabels.Add("Parameter");
                int k = 0;
                bool anyRedundant = false;
                void Param(string label)
                {
                    var l = Matrix<double>.Build.Dense(1, gi.Beta.Count, (_, b) => b == k ? 1 : 0);
                    double est = gi.Beta[k], se = M.Sqrt(gi.C[k, k]);
                    double df = DenominatorDf(l, gi.C, gi.A, fit.ThetaCov);
                    double tv = est / se, sig = 2 * (1 - StudentT.CDF(0, 1, df, M.Abs(tv)));
                    double tq = StudentT.InvCDF(0, 1, df, 1 - alpha / 2);
                    ft.AddRow(label, Cell.Num(est, 3), Cell.Num(se, 3), Cell.Num(df, 3), Cell.Num(tv, 3), Cell.Sig(sig), Cell.Num(est - tq * se, 3), Cell.Num(est + tq * se, 3));
                    k++;
                }
                if (intercept) Param("Intercept");
                foreach (var t in fixedTerms)
                {
                    // Every combination of levels; any last level makes the parameter redundant.
                    var dims = t.Vars.Select(v => levels.TryGetValue(v, out var l) ? l.Count : 0).ToArray();
                    var combos = new List<int[]> { Array.Empty<int>() };
                    foreach (var dsz in dims) combos = combos.SelectMany(cmb => (dsz == 0 ? new[] { -1 } : Enumerable.Range(0, dsz).ToArray()).Select(x => cmb.Append(x).ToArray())).ToList();
                    foreach (var cmb in combos)
                    {
                        string label = string.Join(" * ", t.Vars.Select((v, i) => cmb[i] < 0 ? v.Name : $"[{v.Name}={levels[v][cmb[i]].Label}]"));
                        if (cmb.Select((x, i) => dims[i] > 0 && x == dims[i] - 1).Any(b => b))
                        {
                            ft.AddRow(label, Cell.Num(0, 3).WithMarker("b"), Cell.Num(0, 3), Cell.Empty, Cell.Empty, Cell.Empty, Cell.Empty, Cell.Empty);
                            anyRedundant = true;
                        }
                        else Param(label);
                    }
                }
                ft.Footnotes.Add($"a. Dependent Variable: {dep.DisplayName}.");
                if (anyRedundant) ft.Footnotes.Add("b. This parameter is set to zero because it is redundant.");
            }

            // ---- Estimates of Covariance Parameters
            var ct = p.Add(new PivotTable("Estimates of Covariance Parameters(a)") { RowLabelLevels = 2 });
            bool testcov = print.Contains("TESTCOV");
            string ciCov = $"{(1 - alpha) * 100:0.##}% Confidence Interval";
            if (testcov)
            {
                ct.HeaderRow(new HeaderCell("", 4), new HeaderCell(ciCov, 2));
                ct.Headers("Estimate", "Std. Error", "Wald Z", "Sig.", "Lower Bound", "Upper Bound");
            }
            else ct.Headers("Estimate", "Std. Error");
            ct.CornerLabels.Add("Parameter");
            var order = Enumerable.Range(0, K).OrderBy(k => cps[k].Statement < 0 ? -1 : cps[k].Statement).ToList();
            string? lastGroup = null;
            foreach (int kk in order)
            {
                var cp = cps[kk];
                double est = fit.Theta[kk], se = M.Sqrt(M.Max(fit.ThetaCov[kk, kk], 0));
                var cells = new List<Cell> { Cell.Num(est, 3), Cell.Num(se, 3) };
                if (testcov)
                {
                    double z = est / se, sig = 2 * (1 - Normal.CDF(0, 1, M.Abs(z)));
                    double zq = Normal.InvCDF(0, 1, 1 - alpha / 2);
                    cells.Add(Cell.Num(z, 3));
                    cells.Add(Cell.Sig(sig));
                    if (cp.IsVariance && est > 0)
                    {
                        // Variances: interval from the log scale (always positive); covariances: symmetric.
                        double w = zq * se / est;
                        cells.Add(Cell.Num(est * M.Exp(-w), 3)); cells.Add(Cell.Num(est * M.Exp(w), 3));
                    }
                    else { cells.Add(Cell.Num(est - zq * se, 3)); cells.Add(Cell.Num(est + zq * se, 3)); }
                }
                ct.AddRow([cp.Group == lastGroup ? "" : cp.Group, cp.Label], cells.ToArray()).GroupStart = cp.Group != lastGroup;
                lastGroup = cp.Group;
            }
            ct.Footnotes.Add($"a. Dependent Variable: {dep.DisplayName}.");

            // ---- G matrices
            if (print.Contains("G"))
                for (int ri = 0; ri < randoms.Count; ri++)
                {
                    var gm = GOf(cps, fit.Theta, ri, qOf[ri]);
                    var names = randoms[ri].Terms.SelectMany(t => FullColumnNames(t, levels)).ToArray();
                    var gt = p.Add(new PivotTable("Random Effect Covariance Structure (G)(a)") { RowLabelLevels = 1 });
                    gt.Headers(names);
                    for (int a = 0; a < names.Length; a++) gt.AddRow(names[a], Enumerable.Range(0, names.Length).Select(b => Cell.Num(gm[a, b], 3)).ToArray());
                    gt.Footnotes.Add($"{CovName(randoms[ri].CovType)}" + (randoms[ri].Subject.Count > 0 ? $"; subject = {string.Join(" * ", randoms[ri].Subject.Select(v => v.Name))}" : ""));
                    gt.Footnotes.Add($"a. Dependent Variable: {dep.DisplayName}.");
                }

            // ---- /SAVE FIXPRED PRED RESID
            if (c.Sub("SAVE") is { } save)
            {
                var fixPred = new double[n];
                var pred = new double[n];
                for (int bi = 0; bi < blocks.Count; bi++)
                {
                    var b = blocks[bi];
                    var xb = b.X * gls.Beta;
                    var blup = Vector<double>.Build.Dense(b.Y.Count);
                    for (int ri = 0; ri < randoms.Count; ri++)
                    {
                        // Z G Z' V⁻¹ r restricted to cases of the same subject: Σₖ θₖ Vₖ V⁻¹ r over the statement's parameters.
                        var vg = Matrix<double>.Build.Dense(b.Y.Count, b.Y.Count);
                        for (int k = 0; k < K; k++) if (cps[k].Statement == ri) vg += b.Vk[k] * fit.Theta[k];
                        blup += vg * gls.VinvR[bi];
                    }
                    for (int j = 0; j < b.Rows.Length; j++) { fixPred[b.Rows[j]] = xb[j]; pred[b.Rows[j]] = xb[j] + blup[j]; }
                }
                var y = rows.Select(r => Num(s, dep, r)).ToArray();
                var cols = new List<(string Stem, string Label, double[] Vals)>();
                if (save.Has("FIXPRED")) cols.Add(("FXPRED", "Fixed Predicted Values", fixPred));
                if (save.Has("PRED")) cols.Add(("PRED", "Predicted Values", pred));
                if (save.Has("RESID")) cols.Add(("RESID", "Residuals", y.Select((v, i) => v - pred[i]).ToArray()));
                foreach (var kw in new[] { "SEFIXP", "SEPRED", "DFFIXP", "DFPRED" }) if (save.Has(kw)) p.Warn($"{Proc}: /SAVE {kw} is not supported yet.");
                if (cols.Count > 0)
                    s.Editor.Transform("Save mixed model values", () =>
                    {
                        foreach (var (stem, label, vals) in cols)
                        {
                            int k = 1;
                            while (ds.Find($"{stem}_{k}") != null) k++;
                            var v = ds.AddVariable($"{stem}_{k}");
                            v.Label = label; v.Decimals = 5; v.Width = 11; v.Measure = MeasureLevel.Scale;
                            var colv = new NumericColumn(ds.CaseCount);
                            for (int i = 0; i < n; i++) colv[rows[i]] = vals[i];
                            ds.ReplaceColumn(v, colv);
                        }
                    });
            }
        });
    }

    private static Matrix<double> GOf(List<CovParam> cps, double[] theta, int statement, int q)
    {
        var g = Matrix<double>.Build.Dense(q, q);
        for (int k = 0; k < cps.Count; k++) if (cps[k].Statement == statement) g += cps[k].E! * theta[k];
        return g;
    }

    private static IEnumerable<string> FullColumnNames(Term t, Dictionary<Variable, List<Category>> levels)
    {
        IEnumerable<string> names = [""];
        foreach (var v in t.Vars)
            names = levels.TryGetValue(v, out var l)
                ? names.SelectMany(a => l.Select(c => (a == "" ? "" : a + " * ") + $"[{v.Name}={c.Label}]")).ToList()
                : names.Select(a => (a == "" ? "" : a + " * ") + v.Name).ToList();
        return t.Vars.Count == 0 ? ["Intercept"] : names;
    }

    private static string CovName(string cov) => cov switch
    {
        "VC" => "Variance Components", "ID" => "Identity", "DIAG" => "Diagonal", "CS" => "Compound Symmetry", _ => "Unstructured",
    };
}
