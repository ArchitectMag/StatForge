using System.Globalization;
using MathNet.Numerics.Distributions;
using MathNet.Numerics.LinearAlgebra;
using StatForge.Core.Data;
using StatForge.Core.Output;
using StatForge.Stats.Syntax;
using static StatForge.Stats.Commands.ProcUtil;
using M = System.Math;

namespace StatForge.Stats.Commands.ComplexSamples;

internal enum CsKind { Glm, Logistic, Ordinal, Cox }

/// <summary>A model effect: one variable or a crossing of variables (factors and/or covariates).</summary>
internal sealed record CsTerm(List<Variable> Vars)
{
    public string Name => string.Join(" * ", Vars.Select(v => v.Name));
    public bool Same(CsTerm o) => Vars.Count == o.Vars.Count && Vars.All(o.Vars.Contains);
}

/// <summary>Options shared by the complex samples model procedures (CRITERIA, STATISTICS, TEST, PRINT, DOMAIN, MISSING).</summary>
internal sealed class CsModelOptions
{
    public double Level = 95;
    public double? Df;
    public double Singular = 1e-12;
    public int MaxIter = 100;
    public int MaxStep = 5;
    public double PConv = 1e-6;
    public bool PConvAbs;
    public double LConv;
    public bool LConvAbs;
    public bool Fisher;
    public bool BreslowTies;
    public HashSet<string> Stats = [];
    public bool StatsGiven;
    public string TestType = "F";
    public string PAdjust = "LSD";
    public HashSet<string>? Print;
    public int History = 1;
    public bool IncludeUser;
    public Variable? DomainVar;
    public string? DomainValue;

    public bool Pr(string key, params string[] defaults) => Print == null ? defaults.Contains(key) : Print.Contains(key);

    public static CsModelOptions Parse(Session s, Command c, string proc, CsKind kind)
    {
        var o = new CsModelOptions();
        var crit = c.Sub("CRITERIA");
        if (crit != null)
        {
            if (KeyValues.Number(crit, "CILEVEL") is { } lv)
            {
                if (!(lv >= 0 && lv < 100)) throw new SyntaxException($"{proc}: CILEVEL must be at least 0 and less than 100.");
                o.Level = lv;
            }
            if (KeyValues.Number(crit, "DF") is { } df)
            {
                if (!(df > 0)) throw new SyntaxException($"{proc}: DF must be positive.");
                o.Df = df;
            }
            if (KeyValues.Number(crit, "SINGULAR") is { } sg) o.Singular = sg;
            if (KeyValues.Number(crit, "MXITER") is { } mi) o.MaxIter = (int)mi;
            if (KeyValues.Number(crit, "MXSTEP") is { } ms) o.MaxStep = M.Max(1, (int)ms);
            (o.PConv, o.PConvAbs) = Conv(crit, "PCONVERGE", 1e-6);
            (o.LConv, o.LConvAbs) = Conv(crit, "LCONVERGE", 0);
            if (KeyValues.Word(crit, "METHOD") == "FISHER") o.Fisher = true;
            if (KeyValues.Word(crit, "TIES") == "BRESLOW") o.BreslowTies = true;
        }
        if (c.Sub("STATISTICS") is { } st)
        {
            o.StatsGiven = true;
            foreach (var t in st.Tokens.Where(t => t.Kind == TokenKind.Identifier)) o.Stats.Add(t.Text.ToUpperInvariant());
        }
        else
        {
            o.Stats = ["PARAMETER", "SE", "TTEST", "CINTERVAL"];
            if (kind is CsKind.Logistic or CsKind.Cox) o.Stats.Add("EXP");
        }
        if (c.Sub("TEST") is { } test)
        {
            var type = KeyValues.Word(test, "TYPE");
            if (type != "") o.TestType = type is "F" or "ADJF" or "CHISQUARE" or "ADJCHISQUARE" ? type : throw new SyntaxException($"{proc}: unknown test type {type}.");
            var adj = KeyValues.Word(test, "PADJUST");
            if (adj != "") o.PAdjust = adj is "LSD" or "BONFERRONI" or "SEQBONFERRONI" or "SIDAK" or "SEQSIDAK" ? adj : throw new SyntaxException($"{proc}: unknown PADJUST method {adj}.");
        }
        if (c.Sub("PRINT") is { } pr)
        {
            o.Print = [];
            foreach (var t in pr.Tokens.Where(t => t.Kind == TokenKind.Identifier)) o.Print.Add(t.Text.ToUpperInvariant());
            if (pr.Args("HISTORY") is { Count: > 0 } h && h[0].Kind == TokenKind.Number) o.History = M.Max(1, (int)h[0].Number);
            if (o.Print.Contains("NONE") && o.Print.Count > 1) o.Print.Remove("NONE");
        }
        if (c.Sub("MISSING") is { } mis) o.IncludeUser = KeyValues.Word(mis, "CLASSMISSING") == "INCLUDE";
        if (c.Sub("DOMAIN") is { } dom)
        {
            var v = KeyValues.Get(dom, "VARIABLE") ?? throw new SyntaxException($"{proc}: DOMAIN needs VARIABLE = varname (value).");
            if (v.Count == 0) throw new SyntaxException($"{proc}: DOMAIN needs VARIABLE = varname (value).");
            o.DomainVar = s.Dataset.Find(v[0].Text) ?? throw new SyntaxException($"{proc}: the DOMAIN variable {v[0].Text} does not exist.");
            var inner = KeyValues.Inner(v);
            if (inner.Count == 0) throw new SyntaxException($"{proc}: DOMAIN needs a value in parentheses after {o.DomainVar.Name}.");
            o.DomainValue = string.Concat(inner.Select(t => t.Text));
        }
        return o;
    }

    private static (double, bool) Conv(Subcommand crit, string key, double def)
    {
        var v = KeyValues.Get(crit, key);
        if (v == null) return (def, false);
        var inner = v.Where(t => !t.IsPunct("[") && !t.IsPunct("]")).ToList();
        double val = inner.FirstOrDefault(t => t.Kind == TokenKind.Number) is { Kind: TokenKind.Number } n ? n.Number : def;
        return (val, inner.Any(t => t.Is("ABSOLUTE")));
    }
}

/// <summary>
/// Indicator coding of a model: per term the full set of indicator columns (products of factor indicators and covariate values),
/// with columns that are linear combinations of earlier ones marked redundant (their parameters are set to zero), as in SPSS.
/// </summary>
internal sealed class CsCoding
{
    public required Session S { get; init; }
    public required List<CsTerm> Terms { get; init; }
    public required Dictionary<Variable, List<Category>> Levels { get; init; }
    /// <summary>Intercept column present (for ordinal and Cox models it only serves the aliasing and is not a parameter).</summary>
    public required bool Intercept { get; init; }
    public required bool InterceptIsParameter { get; init; }
    public List<string> Names { get; } = [];
    public List<int> TermOf { get; } = [];
    public bool[] Redundant { get; set; } = [];
    /// <summary>Full column indices that are parameters and not redundant, in order.</summary>
    public int[] Free { get; set; } = [];
    public int FullCount => Names.Count;

    public bool IsFactor(Variable v) => Levels.ContainsKey(v);

    public void BuildNames()
    {
        if (Intercept) { Names.Add("(Intercept)"); TermOf.Add(-1); }
        for (int t = 0; t < Terms.Count; t++)
        {
            var labels = new List<string> { "" };
            foreach (var v in Terms[t].Vars)
            {
                if (Levels.TryGetValue(v, out var cats))
                    labels = labels.SelectMany(a => cats.Select(cat => Join(a, $"[{v.Name}={LevelText(cat)}]"))).ToList();
                else labels = labels.Select(a => Join(a, v.Name)).ToList();
            }
            foreach (var l in labels) { Names.Add(l); TermOf.Add(t); }
        }
        static string Join(string a, string b) => a == "" ? b : a + " * " + b;
    }

    public static string LevelText(Category c) => c.Str != null ? c.Str.TrimEnd() : c.Num.ToString("G", CultureInfo.InvariantCulture);

    public int TermColumns(int t, bool effect) =>
        Terms[t].Vars.Aggregate(1, (a, v) => a * (Levels.TryGetValue(v, out var c) ? (effect ? c.Count - 1 : c.Count) : 1));

    /// <summary>Full row of the design (intercept first when present). Returns null when a factor level is unknown.</summary>
    public double[]? Row(Func<Variable, int> level, Func<Variable, double> cov, bool effect = false)
    {
        var row = new List<double>();
        if (Intercept) row.Add(1);
        foreach (var term in Terms)
        {
            var cols = new List<double> { 1 };
            foreach (var v in term.Vars)
            {
                if (Levels.TryGetValue(v, out var cats))
                {
                    int k = cats.Count, li = level(v);
                    if (li < 0) return null;
                    var code = new double[effect ? k - 1 : k];
                    if (!effect) code[li] = 1;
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
            row.AddRange(cols);
        }
        return row.ToArray();
    }

    public int LevelIndex(Variable v, int row)
    {
        var cats = Levels[v];
        var key = Key(S, v, row);
        return cats.FindIndex(c => KeyOf(c).Equals(key));
    }

    public double[]? CaseRow(int row, bool effect = false) => Row(v => LevelIndex(v, row), v => S.Dataset.GetNumeric(v)[row], effect);

    /// <summary>Marks redundant columns by sweeping the weighted cross-product matrix in column order.</summary>
    public void FindRedundant(IReadOnlyList<double[]> rows, IReadOnlyList<double> w, double singular)
    {
        int p = FullCount;
        var a = new double[p, p];
        for (int i = 0; i < rows.Count; i++)
        {
            var x = rows[i];
            for (int j = 0; j < p; j++)
            {
                if (x[j] == 0) continue;
                double wx = w[i] * x[j];
                for (int k = 0; k < p; k++) a[j, k] += wx * x[k];
            }
        }
        var orig = Enumerable.Range(0, p).Select(j => a[j, j]).ToArray();
        Redundant = new bool[p];
        for (int j = 0; j < p; j++)
        {
            if (!(a[j, j] > singular * M.Max(orig[j], 1e-300)) || orig[j] == 0) { Redundant[j] = true; continue; }
            double d = a[j, j];
            for (int k = 0; k < p; k++) a[j, k] /= d;
            for (int i = 0; i < p; i++)
            {
                if (i == j) continue;
                double f = a[i, j];
                if (f == 0) continue;
                for (int k = 0; k < p; k++) a[i, k] -= f * a[j, k];
            }
            // Keep column j's own entries consistent with a sweep (only the residual diagonals matter here).
            for (int i = 0; i < p; i++) if (i != j) a[i, j] = 0;
        }
        Free = Enumerable.Range(0, p).Where(j => !Redundant[j] && (InterceptIsParameter || TermOf[j] >= 0)).ToArray();
    }

    public double[] FreePart(double[] full) => Free.Select(j => full[j]).ToArray();
}

/// <summary>Result of a model fit: parameters, observed information, and per-case unweighted score contributions.</summary>
internal sealed class CsFit
{
    public required double[] B { get; init; }
    public required Matrix<double> Info { get; init; }
    public required double[][] Scores { get; init; }
    public double LogLik { get; init; } = double.NaN;
    public double LogLik0 { get; init; } = double.NaN;
    public int Iterations { get; init; }
    public bool Converged { get; init; } = true;
    public List<(int Iter, double LogLik, double[] B)> History { get; init; } = [];
}

/// <summary>Shared state and output of a complex samples model procedure.</summary>
internal sealed class CsModelContext
{
    public required Session S { get; init; }
    public required string Proc { get; init; }
    public required CsKind Kind { get; init; }
    public required CsDesign Design { get; init; }
    public required CsModelOptions O { get; init; }
    public required CsCoding Coding { get; init; }
    /// <summary>Design-row indices of the analysis cases (valid model data, in the domain).</summary>
    public required int[] Idx { get; init; }
    /// <summary>Design-row indices of all cases with valid model data (any domain).</summary>
    public required int[] ValidIdx { get; init; }
    public required double[][] X { get; init; }
    public required double[] W { get; init; }
    public required List<Variable> ModelVars { get; init; }

    public double Df => O.Df ?? Design.Df;
    public int Dataset(int i) => Design.Rows[Idx[i]];

    // Filled after the fit.
    public double[] B = [];
    public Matrix<double> Cov = null!;
    public Matrix<double> CovSrs = null!;
    /// <summary>Number of parameter blocks (non-reference logits of a multinomial model); 1 otherwise.</summary>
    public int Blocks = 1;
    /// <summary>Leading parameters that are not model columns (thresholds of an ordinal model).</summary>
    public int Lead;
    public List<string> LeadNames = [];
    public List<string> BlockLabels = [""];
    public int P => Coding.Free.Length;

    // ---- preparation --------------------------------------------------------------------------

    /// <summary>Parses the model effects; null when MODEL is absent (default: factors then covariates).</summary>
    public static List<CsTerm> ParseModel(Session s, Command c, string proc, List<Variable> factors, List<Variable> covs)
    {
        var sub = c.Sub("MODEL");
        if (sub == null || sub.Tokens.Count == 0)
            return factors.Concat(covs).Select(v => new CsTerm([v])).ToList();
        var tk = sub.Tokens;
        var terms = new List<CsTerm>();
        int i = 0;
        while (i < tk.Count)
        {
            if (tk[i].IsPunct(",")) { i++; continue; }
            if (tk[i].IsPunct("(") || tk[i].IsPunct(")")) throw new SyntaxException($"{proc}: nested effects are not supported in this version.");
            var vars = new List<Variable>();
            while (true)
            {
                if (tk[i].Kind != TokenKind.Identifier) throw new SyntaxException($"{proc}: unexpected \"{tk[i].Text}\" on MODEL.");
                var v = s.Dataset.Find(tk[i].Text) ?? throw new SyntaxException($"{proc}: the model effect variable {tk[i].Text} does not exist.");
                if (!factors.Contains(v) && !covs.Contains(v)) throw new SyntaxException($"{proc}: {v.Name} on MODEL is not on the factor or covariate list.");
                vars.Add(v);
                i++;
                if (i < tk.Count && tk[i].IsPunct("(")) throw new SyntaxException($"{proc}: nested effects are not supported in this version.");
                if (i + 1 < tk.Count && (tk[i].IsPunct("*") || tk[i].Is("BY"))) { i++; continue; }
                break;
            }
            var facs = vars.Where(factors.Contains).ToList();
            if (facs.Distinct().Count() != facs.Count) throw new SyntaxException($"{proc}: factors in an interaction effect must be distinct.");
            var term = new CsTerm(vars);
            if (terms.Any(t => t.Same(term))) throw new SyntaxException($"{proc}: the effect {term.Name} is specified more than once.");
            terms.Add(term);
        }
        return terms;
    }

    /// <summary>
    /// Builds the coding and the analysis cases. <paramref name="extraValid"/> tells whether the response and other non-model
    /// variables of a design row are valid.
    /// </summary>
    public static CsModelContext Build(Session s, string proc, CsKind kind, CsDesign design, CsModelOptions o, List<Variable> factors,
        List<Variable> covs, List<CsTerm> terms, bool intercept, Func<int, bool> extraValid, IEnumerable<Variable> modelVars)
    {
        var ds = s.Dataset;
        bool FactorValid(Variable v, int r)
        {
            if (v.IsNumeric)
            {
                double d = ds.GetNumeric(v)[r];
                return !double.IsNaN(d) && (o.IncludeUser || !v.Missing.IsUserMissing(d));
            }
            return o.IncludeUser || !v.Missing.IsUserMissing(ds.GetString(v)[r]);
        }
        var valid = new List<int>();
        for (int i = 0; i < design.Rows.Length; i++)
        {
            int r = design.Rows[i];
            if (!factors.All(v => FactorValid(v, r))) continue;
            if (covs.Any(v => s.IsMissing(v, r))) continue;
            if (!extraValid(i)) continue;
            valid.Add(i);
        }
        bool InDomain(int i) => o.DomainVar == null || (FactorValid(o.DomainVar, design.Rows[i]) && CsUtil.SameValue(s, o.DomainVar, design.Rows[i], o.DomainValue!));
        var idx = valid.Where(InDomain).ToArray();
        if (idx.Length == 0) throw new SyntaxException($"{proc}: there are no valid cases{(o.DomainVar != null ? " in the domain" : "")}.");
        var levels = new Dictionary<Variable, List<Category>>();
        foreach (var f in factors)
        {
            var cats = idx.Select(i => CategoryOf(s, f, design.Rows[i])).GroupBy(c => c.Str ?? c.Num.ToString("R")).Select(g => g.First()).OrderBy(c => c).ToList();
            levels[f] = cats;
        }
        bool aliasIntercept = intercept || kind is CsKind.Ordinal or CsKind.Cox;
        var coding = new CsCoding
        {
            S = s, Terms = terms, Levels = levels, Intercept = aliasIntercept,
            InterceptIsParameter = intercept && kind is CsKind.Glm or CsKind.Logistic,
        };
        coding.BuildNames();
        var full = idx.Select(i => coding.CaseRow(design.Rows[i])!).ToList();
        var w = idx.Select(i => design.W[i]).ToArray();
        coding.FindRedundant(full, w, o.Singular);
        return new CsModelContext
        {
            S = s, Proc = proc, Kind = kind, Design = design, O = o, Coding = coding, Idx = idx, ValidIdx = valid.ToArray(),
            X = full.Select(coding.FreePart).ToArray(), W = w, ModelVars = modelVars.ToList(),
        };
    }

    // ---- variance ------------------------------------------------------------------------------

    /// <summary>Design-based covariance from the fit: z_i = w_i I^-1 u_i summed by the design; also the SRS covariance for design effects.</summary>
    public void Finish(CsFit fit)
    {
        B = fit.B;
        int q = B.Length, n = Design.Rows.Length;
        Matrix<double> inv;
        try { inv = fit.Info.Inverse(); }
        catch (Exception) { throw new SyntaxException($"{Proc}: the information matrix is singular; the model cannot be estimated."); }
        if (Enumerable.Range(0, q).Any(j => double.IsNaN(inv[j, j]) || double.IsInfinity(inv[j, j])))
            throw new SyntaxException($"{Proc}: the information matrix is singular; the model cannot be estimated.");
        var z = Enumerable.Range(0, q).Select(_ => new double[n]).ToList();
        var zi = new double[Idx.Length][];
        for (int i = 0; i < Idx.Length; i++)
        {
            var u = fit.Scores[i];
            var row = new double[q];
            for (int a = 0; a < q; a++)
            {
                double sum = 0;
                for (int b = 0; b < q; b++) sum += inv[a, b] * u[b];
                row[a] = W[i] * sum;
                z[a][Idx[i]] = row[a];
            }
            zi[i] = row;
        }
        Cov = Design.Covariance(z);
        // SRS covariance: cases as independent draws with replacement (times 1 - n/N for a WOR SRS estimator).
        int m = Idx.Length;
        var mean = new double[q];
        foreach (var r in zi) for (int a = 0; a < q; a++) mean[a] += r[a] / m;
        CovSrs = Matrix<double>.Build.Dense(q, q);
        double fpc = Design.SrsWor ? 1 - m / W.Sum() : 1;
        double c = m > 1 ? fpc * m / (m - 1.0) : double.NaN;
        foreach (var r in zi)
            for (int a = 0; a < q; a++)
                for (int b = 0; b < q; b++) CovSrs[a, b] += c * (r[a] - mean[a]) * (r[b] - mean[b]);
    }

    // ---- hypothesis tests ---------------------------------------------------------------------

    public sealed record Wald(double Stat, double Df1, double Df2, double Sig, int Rank);

    /// <summary>Wald test of L b = k with the design covariance, as F, adjusted F, chi-square or adjusted chi-square.</summary>
    public Wald Test(Matrix<double> l, double[]? k = null)
    {
        l = Reduce(l, ref k);
        int r = l.RowCount;
        if (r == 0) return new Wald(double.NaN, 0, double.NaN, double.NaN, 0);
        var b = Vector<double>.Build.DenseOfArray(B);
        var d = l * b;
        if (k != null) d -= Vector<double>.Build.DenseOfArray(k);
        var lvl = l * Cov * l.Transpose();
        double w;
        try { w = d * (lvl.Inverse() * d); }
        catch (Exception) { return new Wald(double.NaN, r, double.NaN, double.NaN, r); }
        double df = Df;
        switch (O.TestType)
        {
            case "ADJF":
            {
                double df2 = df - r + 1;
                double f = df2 > 0 ? (df - r + 1) / (df * r) * w : double.NaN;
                return new Wald(f, r, df2, df2 > 0 ? FSig(f, r, df2) : double.NaN, r);
            }
            case "CHISQUARE":
                return new Wald(w, r, double.NaN, 1 - ChiSquared.CDF(r, w), r);
            case "ADJCHISQUARE":
            {
                double adj = df - r + 1 > 0 ? (df - r + 1) / df * w : double.NaN;
                return new Wald(adj, r, double.NaN, double.IsNaN(adj) ? double.NaN : 1 - ChiSquared.CDF(r, adj), r);
            }
            default:
            {
                double f = w / r;
                return new Wald(f, r, df, FSig(f, r, df), r);
            }
        }
    }

    private static double FSig(double f, double d1, double d2) => double.IsNaN(f) ? double.NaN : 1 - FisherSnedecor.CDF(d1, d2, M.Max(f, 0));

    /// <summary>Drops rows of L that are linear combinations of earlier rows (and the matching hypothesized values).</summary>
    public static Matrix<double> Reduce(Matrix<double> l, ref double[]? k)
    {
        var kept = new List<Vector<double>>();
        var keptK = new List<double>();
        var basis = new List<Vector<double>>();
        for (int i = 0; i < l.RowCount; i++)
        {
            var row = l.Row(i);
            var resid = row.Clone();
            foreach (var bv in basis) resid -= (resid * bv) * bv;
            double nr = resid.L2Norm(), n0 = row.L2Norm();
            if (n0 == 0 || nr <= 1e-8 * n0) continue;
            basis.Add(resid / nr);
            kept.Add(row);
            if (k != null) keptK.Add(k[i]);
        }
        if (k != null) k = keptK.ToArray();
        return kept.Count == 0 ? Matrix<double>.Build.Dense(0, l.ColumnCount) : Matrix<double>.Build.DenseOfRowVectors(kept);
    }

    public string TestHeader => O.TestType switch
    {
        "ADJF" => "Adjusted Wald F",
        "CHISQUARE" => "Wald Chi-Square",
        "ADJCHISQUARE" => "Adjusted Wald Chi-Square",
        _ => "Wald F",
    };

    public bool ChiType => O.TestType is "CHISQUARE" or "ADJCHISQUARE";

    public string[] TestHeaders() => ChiType ? [TestHeader, "df", "Sig."] : ["df1", "df2", TestHeader, "Sig."];

    public Cell[] TestCells(Wald t) => ChiType
        ? [Num(t.Stat), Cell.Count(t.Df1), Sig(t.Sig)]
        : [Cell.Count(t.Df1), Num(t.Df2, 0), Num(t.Stat), Sig(t.Sig)];

    public static Cell Num(double v, int dec = 3) => double.IsFinite(v) ? Cell.Num(v, dec) : Cell.Empty;
    public static Cell Sig(double v) => double.IsFinite(v) ? Cell.Sig(M.Min(M.Max(v, 0), 1)) : Cell.Empty;

    /// <summary>
    /// Type III hypothesis matrix of a term (in the parameters of one block): the term's effect-coded coefficients expressed in
    /// the indicator parameters, A = (E'WE)^- E'W X with E the effect-coded design.
    /// </summary>
    public Matrix<double> TypeThree(int term)
    {
        var e = Idx.Select(i => Coding.CaseRow(Design.Rows[i], effect: true)!).ToList();
        int me = e[0].Length;
        var cols = Coding.Intercept && !Coding.InterceptIsParameter ? Coding.Free.Prepend(0).ToArray() : Coding.Free;
        int p = cols.Length;
        var ewe = Matrix<double>.Build.Dense(me, me);
        var ewx = Matrix<double>.Build.Dense(me, p);
        for (int i = 0; i < e.Count; i++)
        {
            var full = Coding.CaseRow(Design.Rows[Idx[i]])!;
            for (int a = 0; a < me; a++)
            {
                if (e[i][a] == 0) continue;
                double we = W[i] * e[i][a];
                for (int b = 0; b < me; b++) ewe[a, b] += we * e[i][b];
                for (int b = 0; b < p; b++) ewx[a, b] += we * full[cols[b]];
            }
        }
        var aMat = ewe.PseudoInverse() * ewx;
        // Effect-coded column range of the term.
        int start = Coding.Intercept ? 1 : 0;
        for (int t = 0; t < term; t++) start += Coding.TermColumns(t, effect: true);
        int count = term < 0 ? 1 : Coding.TermColumns(term, effect: true);
        if (term < 0) start = 0;
        var l = aMat.SubMatrix(start, count, 0, p);
        if (cols.Length != Coding.Free.Length) l = l.SubMatrix(0, count, 1, p - 1);
        for (int i = 0; i < l.RowCount; i++)
            for (int j = 0; j < l.ColumnCount; j++)
                if (M.Abs(l[i, j]) < 1e-10) l[i, j] = 0;
        return l;
    }

    /// <summary>Expands a per-block hypothesis (over model parameters) to the full parameter vector, one copy per block.</summary>
    public Matrix<double> Expand(Matrix<double> l)
    {
        int q = B.Length;
        var full = Matrix<double>.Build.Dense(l.RowCount * Blocks, q);
        for (int k = 0; k < Blocks; k++)
            for (int i = 0; i < l.RowCount; i++)
                for (int j = 0; j < l.ColumnCount; j++) full[k * l.RowCount + i, Lead + k * P + j] = l[i, j];
        return full;
    }

    // ---- standard tables ----------------------------------------------------------------------

    public void SampleInfo(OutputProcedure p)
    {
        var t = p.Add(new PivotTable("Sample Design Information") { RowLabelLevels = 2 });
        t.Headers("N");
        int selected = Enumerable.Range(0, S.Dataset.CaseCount).Count(S.IsSelected);
        t.AddRow(["Unweighted Cases", "Valid"], Cell.Count(ValidIdx.Length));
        t.AddRow(["", "Invalid"], Cell.Count(selected - ValidIdx.Length));
        t.AddRow(["", "Total"], Cell.Count(selected));
        t.AddRow(["Population Size", ""], Cell.Num(ValidIdx.Sum(i => Design.W[i]), 3)).GroupStart = true;
        if (O.DomainVar != null)
        {
            t.AddRow(["Subpopulation", "Unweighted Count"], Cell.Count(Idx.Length)).GroupStart = true;
            t.AddRow(["", "Population Size"], Cell.Num(W.Sum(), 3));
        }
        t.AddRow(["Stage 1", "Strata"], Cell.Count(Design.StrataCount)).GroupStart = true;
        t.AddRow(["", "Units"], Cell.Count(Design.PsuCount));
        t.AddRow(["Sampling Design Degrees of Freedom", ""], Num(Df, 0)).GroupStart = true;
        if (O.DomainVar != null) t.Footnotes.Add($"Subpopulation: {O.DomainVar.Name} = {O.DomainValue}.");
    }

    /// <summary>Variable Information: categories of categorical variables (population size and percent), means of scale variables.</summary>
    public void VariableInfo(OutputProcedure p, IEnumerable<(string Role, Variable V, bool Categorical)> vars)
    {
        var t = p.Add(new PivotTable("Variable Information") { RowLabelLevels = 3 });
        t.Headers("Unweighted Count", "Population Size", "Percent", "Mean");
        double total = W.Sum();
        foreach (var (role, v, cat) in vars)
        {
            bool first = true;
            if (cat)
            {
                var cats = Coding.Levels.TryGetValue(v, out var l) ? l
                    : Enumerable.Range(0, Idx.Length).Select(Dataset).Select(r => CategoryOf(S, v, r)).GroupBy(c => c.Str ?? c.Num.ToString("R")).Select(g => g.First()).OrderBy(c => c).ToList();
                foreach (var c in cats)
                {
                    var key = KeyOf(c);
                    var hit = Enumerable.Range(0, Idx.Length).Where(i => Key(S, v, Dataset(i)).Equals(key)).ToList();
                    double pop = hit.Sum(i => W[i]);
                    t.AddRow([first ? role : "", first ? v.DisplayName : "", c.Label], Cell.Count(hit.Count), Cell.Num(pop, 3), Cell.Pct(100 * pop / total), Cell.Empty).GroupStart = first;
                    first = false;
                }
            }
            else
            {
                double mean = Enumerable.Range(0, Idx.Length).Sum(i => W[i] * S.Dataset.GetNumeric(v)[Dataset(i)]) / total;
                t.AddRow([role, v.DisplayName, ""], Cell.Count(Idx.Length), Cell.Num(total, 3), Cell.Empty, Cell.Num(mean, 3)).GroupStart = true;
            }
        }
    }

    /// <summary>Tests of Model Effects: corrected model (optional), intercept (optional) and each term (Type III hypotheses).</summary>
    public void EffectTests(OutputProcedure p, string depName, bool correctedModel)
    {
        var t = p.Add(new PivotTable("Tests of Model Effects") { RowLabelLevels = 1 });
        t.Headers(TestHeaders());
        t.CornerLabels.Add("Source");
        if (correctedModel)
        {
            var cols = Enumerable.Range(0, P).Where(j => Coding.TermOf[Coding.Free[j]] >= 0).ToList();
            if (cols.Count > 0)
            {
                var l = Matrix<double>.Build.Dense(cols.Count, P);
                for (int i = 0; i < cols.Count; i++) l[i, cols[i]] = 1;
                t.AddRow("(Corrected Model)", TestCells(Test(Expand(l))));
            }
        }
        if (Coding.InterceptIsParameter)
            t.AddRow("(Intercept)", TestCells(Test(Expand(TypeThree(-1)))));
        for (int k = 0; k < Coding.Terms.Count; k++)
            t.AddRow(Coding.Terms[k].Name, TestCells(Test(Expand(TypeThree(k)))));
        t.Footnotes.Add($"Dependent Variable: {depName}.");
        t.Footnotes.Add($"Model: {ModelText()}.");
    }

    public string ModelText()
    {
        var parts = new List<string>();
        if (Kind == CsKind.Ordinal) parts.Add("(Threshold)");
        else if (Coding.InterceptIsParameter) parts.Add("(Intercept)");
        parts.AddRange(Coding.Terms.Select(t => t.Name));
        return string.Join(", ", parts);
    }

    /// <summary>Row descriptors of the parameter table: block, label and parameter index (-1 for a redundant parameter).</summary>
    public IEnumerable<(int Block, string Label, int Index)> ParamRows(bool showIntercept)
    {
        for (int j = 0; j < Lead; j++) yield return (-1, LeadNames[j], j);
        for (int k = 0; k < Blocks; k++)
        {
            for (int c = 0; c < Coding.FullCount; c++)
            {
                bool isParam = Coding.TermOf[c] >= 0 || Coding.InterceptIsParameter;
                if (!isParam) continue;
                int idx = Array.IndexOf(Coding.Free, c);
                if (Coding.TermOf[c] < 0 && !showIntercept) continue;
                yield return (k, Coding.Names[c], idx < 0 ? -1 : Lead + k * P + idx);
            }
        }
    }

    public void ParameterTable(OutputProcedure p, string depName, bool showIntercept, string? note = null)
    {
        var st = O.Stats;
        bool any = st.Overlaps(["PARAMETER", "SE", "TTEST", "CINTERVAL", "DEFF", "DEFFSQRT", "EXP"]);
        if (!any) return;
        var t = p.Add(new PivotTable("Parameter Estimates") { RowLabelLevels = Blocks > 1 ? 2 : 1 });
        var heads = new List<HeaderCell>();
        var leaf = new List<string>();
        void Add(string top, params string[] leaves) { heads.Add(new HeaderCell(top, leaves.Length)); leaf.AddRange(leaves); }
        string lv = $"{O.Level.ToString("0.##", CultureInfo.InvariantCulture)}% Confidence Interval";
        if (st.Contains("PARAMETER")) Add("", "Estimate");
        if (st.Contains("SE")) Add("", "Std. Error");
        if (st.Contains("CINTERVAL")) Add(lv, "Lower", "Upper");
        if (st.Contains("TTEST")) Add("Hypothesis Test", "t", "df", "Sig.");
        if (st.Contains("EXP"))
        {
            Add("", "Exp(B)");
            if (st.Contains("CINTERVAL")) Add($"{lv} for Exp(B)", "Lower", "Upper");
        }
        if (st.Contains("DEFF")) Add("", "Design Effect");
        if (st.Contains("DEFFSQRT")) Add("", "Sqrt Design Effect");
        if (heads.Any(h => h.Text != "")) t.HeaderRow(heads.ToArray());
        t.Headers(leaf.ToArray());
        if (Blocks > 1) t.CornerLabels.AddRange([depName, "Parameter"]); else t.CornerLabels.Add("Parameter");
        double tq = StudentT.InvCDF(0, 1, Df, 0.5 + O.Level / 200);
        bool anyRedundant = false;
        int lastBlock = -2;
        foreach (var (block, label, idx) in ParamRows(showIntercept))
        {
            var cells = new List<Cell>();
            double b = idx >= 0 ? B[idx] : 0, se = idx >= 0 ? M.Sqrt(Cov[idx, idx]) : double.NaN;
            bool red = idx < 0;
            anyRedundant |= red;
            double tv = b / se, sig = 2 * (1 - StudentT.CDF(0, 1, Df, M.Abs(tv)));
            if (st.Contains("PARAMETER")) cells.Add(red ? new Cell { Value = 0, Format = CellFormat.Fixed, Decimals = 3, Marker = "a" } : Num(b));
            if (st.Contains("SE")) cells.Add(red ? Cell.Of(".") : Num(se));
            if (st.Contains("CINTERVAL")) { cells.Add(red ? Cell.Of(".") : Num(b - tq * se)); cells.Add(red ? Cell.Of(".") : Num(b + tq * se)); }
            if (st.Contains("TTEST")) { cells.Add(red ? Cell.Of(".") : Num(tv)); cells.Add(red ? Cell.Of(".") : Num(Df, 0)); cells.Add(red ? Cell.Of(".") : Sig(sig)); }
            if (st.Contains("EXP"))
            {
                cells.Add(red ? Cell.Num(1, 3) : Num(M.Exp(b)));
                if (st.Contains("CINTERVAL")) { cells.Add(red ? Cell.Of(".") : Num(M.Exp(b - tq * se))); cells.Add(red ? Cell.Of(".") : Num(M.Exp(b + tq * se))); }
            }
            double deff = idx >= 0 ? Cov[idx, idx] / CovSrs[idx, idx] : double.NaN;
            if (st.Contains("DEFF")) cells.Add(red ? Cell.Of(".") : Num(deff));
            if (st.Contains("DEFFSQRT")) cells.Add(red ? Cell.Of(".") : Num(M.Sqrt(deff)));
            var labels = Blocks > 1 ? new[] { block != lastBlock && block >= 0 ? BlockLabels[block] : "", label } : [label];
            var row = t.AddRow(labels, cells.ToArray());
            if (Blocks > 1 && block != lastBlock) row.GroupStart = true;
            lastBlock = block;
        }
        t.Footnotes.Add($"Dependent Variable: {depName}.");
        t.Footnotes.Add($"Model: {ModelText()}.");
        if (note != null) t.Footnotes.Add(note);
        if (anyRedundant) t.Footnotes.Add("a. Set to zero because this parameter is redundant.");
    }

    public List<string> ParamLabels()
    {
        var list = new List<string>(new string[B.Length]);
        foreach (var (block, label, idx) in ParamRows(true))
            if (idx >= 0) list[idx] = Blocks > 1 && block >= 0 ? $"{BlockLabels[block]}: {label}" : label;
        return list;
    }

    public void CovTables(OutputProcedure p)
    {
        var labels = ParamLabels();
        foreach (var (key, title) in new[] { ("COVB", "Covariances of Parameter Estimates"), ("CORB", "Correlations of Parameter Estimates") })
        {
            if (!O.Pr(key)) continue;
            var t = p.Add(new PivotTable(title));
            t.Headers(labels.ToArray());
            for (int a = 0; a < B.Length; a++)
                t.AddRow(labels[a], Enumerable.Range(0, B.Length).Select(b => key == "COVB" ? Num(Cov[a, b], 6)
                    : Num(Cov[a, b] / M.Sqrt(Cov[a, a] * Cov[b, b]))).ToArray());
            t.Footnotes.Add("Design-based covariances (Taylor linearization).");
        }
    }

    public void History(OutputProcedure p, CsFit fit)
    {
        if (!O.Pr("HISTORY")) return;
        var labels = ParamLabels();
        var t = p.Add(new PivotTable("Iteration History"));
        t.Headers(new[] { "-2 Log Pseudo-Likelihood" }.Concat(labels).ToArray());
        t.CornerLabels.Add("Iteration");
        foreach (var (it, ll, b) in fit.History)
            if (it % O.History == 0 || it == fit.History[^1].Iter)
                t.AddRow(it.ToString(CultureInfo.InvariantCulture), new[] { Num(-2 * ll) }.Concat(b.Select(v => Num(v))).ToArray());
        t.Footnotes.Add(fit.Converged ? $"Estimation terminated at iteration number {fit.Iterations} because the parameter estimates converged."
            : $"Estimation terminated at iteration number {fit.Iterations} because the maximum number of iterations was reached.");
    }

    public void Unsupported(Command c, OutputProcedure p, params string[] subs)
    {
        foreach (var name in subs)
            if (c.HasSub(name)) p.Warn($"{Proc}: /{name} is not supported in this version; it was ignored.");
        if (c.HasSub("JOINTPROB")) p.Warn($"{Proc}: JOINTPROB is used only for UNEQUAL_WOR estimation, which is not supported yet; it was ignored.");
        if (O.Print != null)
            foreach (var k in new[] { "GEF", "LMATRIX" })
                if (O.Print.Contains(k)) p.Warn($"{Proc}: PRINT {k} is not supported in this version.");
        if (c.Sub("OUTFILE") != null) p.Warn($"{Proc}: /OUTFILE is not supported in this version; nothing was written.");
    }

    // ---- custom tests -------------------------------------------------------------------------

    /// <summary>Parses signed numbers and fractions (1/3, -1/3) from a token list.</summary>
    internal static List<double> Numbers(List<Token> tk, ref int i)
    {
        var list = new List<double>();
        while (i < tk.Count)
        {
            if (tk[i].IsPunct(",")) { i++; continue; }
            double sign = 1;
            int j = i;
            if (tk[j].IsPunct("-") || tk[j].IsPunct("+")) { sign = tk[j].IsPunct("-") ? -1 : 1; j++; }
            if (j >= tk.Count || tk[j].Kind != TokenKind.Number) break;
            double v = tk[j].Number;
            j++;
            if (j + 1 < tk.Count && tk[j].IsPunct("/") && tk[j + 1].Kind == TokenKind.Number) { v /= tk[j + 1].Number; j += 2; }
            list.Add(sign * v);
            i = j;
        }
        return list;
    }

    /// <summary>Full-parameter L row from one LMATRIX row (intercept or leading numbers, effects with coefficient lists, ALL).</summary>
    private double[] LRow(List<Token> tk, Command c)
    {
        int full = Coding.FullCount;
        int leadCount = Kind == CsKind.Ordinal ? Lead : (Coding.InterceptIsParameter ? 1 : 0);
        var row = new double[leadCount + full];
        int i = 0;
        var lead = Numbers(tk, ref i);
        if (lead.Count > 0)
        {
            if (lead.Count != leadCount) throw new SyntaxException($"{Proc}: CUSTOM LMATRIX: {(leadCount == 0 ? "the model has no intercept" : $"expected {leadCount} leading coefficient(s)")}.");
            for (int k = 0; k < leadCount; k++) row[k] = lead[k];
        }
        while (i < tk.Count)
        {
            if (tk[i].IsPunct(",")) { i++; continue; }
            if (tk[i].Is("ALL"))
            {
                i++;
                var nums = Numbers(tk, ref i);
                var paramCols = Enumerable.Range(0, full).Where(col => Coding.TermOf[col] >= 0).ToList();
                int expected = leadCount + paramCols.Count;
                if (nums.Count != expected) throw new SyntaxException($"{Proc}: CUSTOM LMATRIX: ALL needs {expected} coefficients.");
                for (int k = 0; k < leadCount; k++) row[k] = nums[k];
                for (int k = 0; k < paramCols.Count; k++) row[leadCount + paramCols[k]] = nums[leadCount + k];
                continue;
            }
            var vars = new List<Variable>();
            while (i < tk.Count && tk[i].Kind == TokenKind.Identifier && !tk[i].Is("ALL"))
            {
                vars.Add(S.Dataset.Find(tk[i].Text) ?? throw new SyntaxException($"{Proc}: CUSTOM LMATRIX: variable {tk[i].Text} does not exist."));
                i++;
                if (i < tk.Count && (tk[i].IsPunct("*") || tk[i].Is("BY"))) i++; else break;
            }
            if (vars.Count == 0) throw new SyntaxException($"{Proc}: CUSTOM LMATRIX: unexpected \"{tk[i].Text}\".");
            var term = new CsTerm(vars);
            int t = Coding.Terms.FindIndex(x => x.Same(term));
            if (t < 0) throw new SyntaxException($"{Proc}: CUSTOM LMATRIX: {term.Name} is not an effect in the model.");
            var coef = Numbers(tk, ref i);
            int cols = Coding.TermColumns(t, effect: false);
            if (coef.Count != cols) throw new SyntaxException($"{Proc}: CUSTOM LMATRIX: {term.Name} needs {cols} coefficients.");
            int start = Coding.TermOf.IndexOf(t);
            for (int k = 0; k < cols; k++) row[leadCount + start + k] += coef[k];
        }
        return row;
    }

    /// <summary>Maps a full L row (lead + all columns) to the parameters of one block (lead entries kept only for ordinal thresholds).</summary>
    private double[] ToParams(double[] fullRow, int block)
    {
        var r = new double[B.Length];
        int leadCount = Kind == CsKind.Ordinal ? Lead : (Coding.InterceptIsParameter ? 1 : 0);
        if (Kind == CsKind.Ordinal) for (int k = 0; k < Lead; k++) r[k] = fullRow[k];
        for (int j = 0; j < P; j++)
        {
            int col = Coding.Free[j];
            double v = Coding.TermOf[col] < 0 ? (Coding.InterceptIsParameter ? fullRow[0] : 0) : fullRow[leadCount + col];
            r[Lead + block * P + j] = v;
        }
        return r;
    }

    public void CustomTests(Command c, OutputProcedure p)
    {
        int n = 0;
        foreach (var sub in c.Subs("CUSTOM"))
        {
            n++;
            string label = KeyValues.Get(sub, "LABEL") is { Count: > 0 } lb ? lb[0].Text : $"Custom Hypothesis {n}";
            var lt = KeyValues.Get(sub, "LMATRIX");
            var kt = KeyValues.Get(sub, "KMATRIX");
            if (lt == null && kt == null) throw new SyntaxException($"{Proc}: CUSTOM needs LMATRIX or KMATRIX.");
            var fullRows = new List<double[]>();
            if (lt != null)
                foreach (var part in Split(lt)) fullRows.Add(LRow(part, c));
            else
            {
                if (!Coding.InterceptIsParameter) throw new SyntaxException($"{Proc}: CUSTOM KMATRIX without LMATRIX needs the intercept in the model.");
                var r = new double[1 + Coding.FullCount];
                r[0] = 1;
                fullRows.Add(r);
            }
            var kv = new List<double>();
            if (kt != null) foreach (var part in Split(kt)) { int i = 0; var nums = Numbers(part, ref i); if (nums.Count != 1) throw new SyntaxException($"{Proc}: CUSTOM KMATRIX: one number per row."); kv.Add(nums[0]); }
            else kv.AddRange(Enumerable.Repeat(0.0, fullRows.Count));
            if (kv.Count != fullRows.Count) throw new SyntaxException($"{Proc}: CUSTOM: LMATRIX and KMATRIX must have the same number of rows.");
            var rows = new List<(string Label, double[] L, double K)>();
            for (int k = 0; k < Blocks; k++)
                for (int i = 0; i < fullRows.Count; i++)
                    rows.Add((Blocks > 1 ? $"{BlockLabels[k]}: L{i + 1}" : $"L{i + 1}", ToParams(fullRows[i], k), kv[i]));
            ContrastTables(p, $"Custom Hypothesis Test {n}: {label}", rows, null);
        }
    }

    private static IEnumerable<List<Token>> Split(List<Token> tk)
    {
        var cur = new List<Token>();
        foreach (var t in tk)
        {
            if (t.IsPunct(";")) { if (cur.Count > 0) yield return cur; cur = []; continue; }
            if (t.IsPunct("[") || t.IsPunct("]")) continue;
            cur.Add(t);
        }
        if (cur.Count > 0) yield return cur;
    }

    /// <summary>Individual contrast results (estimate, CI, t test with adjusted significance) and the overall Wald test.</summary>
    public void ContrastTables(OutputProcedure p, string title, List<(string Label, double[] L, double K)> rows, Func<double, double>? transform)
    {
        double tq = StudentT.InvCDF(0, 1, Df, 0.5 + O.Level / 200);
        var t = p.Add(new PivotTable($"{title} — Individual Test Results"));
        string lv = $"{O.Level.ToString("0.##", CultureInfo.InvariantCulture)}% Confidence Interval";
        t.HeaderRow(new HeaderCell("", 4), new HeaderCell(lv, 2), new HeaderCell("Hypothesis Test", 3));
        t.Headers("Contrast Estimate", "Hypothesized Value", "Difference (Estimate - Hypothesized)", "Std. Error", "Lower", "Upper", "t", "df", "Sig.");
        var b = Vector<double>.Build.DenseOfArray(B);
        var sig = new List<double>();
        var cells = new List<Cell[]>();
        foreach (var (label, l, k) in rows)
        {
            var lv2 = Vector<double>.Build.DenseOfArray(l);
            double est = lv2 * b, se = M.Sqrt(lv2 * (Cov * lv2)), diff = est - k;
            double tv = diff / se, pv = 2 * (1 - StudentT.CDF(0, 1, Df, M.Abs(tv)));
            sig.Add(pv);
            cells.Add([Num(est), Num(k), Num(diff), Num(se), Num(est - tq * se), Num(est + tq * se), Num(tv), Num(Df, 0), Cell.Empty]);
        }
        var adj = Adjust(sig);
        for (int i = 0; i < rows.Count; i++) { cells[i][8] = Sig(adj[i]); t.AddRow(rows[i].Label, cells[i]); }
        if (O.PAdjust != "LSD") t.Footnotes.Add($"The significance level is adjusted with the {AdjustName()} method.");
        var o = p.Add(new PivotTable($"{title} — Overall Test Results"));
        o.Headers(TestHeaders());
        var lm = Matrix<double>.Build.DenseOfRowArrays(rows.Select(r => r.L));
        o.AddRow("Overall", TestCells(Test(lm, rows.Select(r => r.K).ToArray())));
    }

    public string AdjustName() => O.PAdjust switch
    {
        "BONFERRONI" => "Bonferroni",
        "SEQBONFERRONI" => "sequential Bonferroni",
        "SIDAK" => "Sidak",
        "SEQSIDAK" => "sequential Sidak",
        _ => "least significant difference",
    };

    public double[] Adjust(IReadOnlyList<double> pv)
    {
        int m = pv.Count;
        var r = pv.ToArray();
        switch (O.PAdjust)
        {
            case "BONFERRONI": return r.Select(x => M.Min(1, m * x)).ToArray();
            case "SIDAK": return r.Select(x => 1 - M.Pow(1 - x, m)).ToArray();
            case "SEQBONFERRONI":
            case "SEQSIDAK":
            {
                var order = Enumerable.Range(0, m).OrderBy(i => pv[i]).ToArray();
                double run = 0;
                for (int k = 0; k < m; k++)
                {
                    double x = pv[order[k]];
                    double a = O.PAdjust == "SEQBONFERRONI" ? M.Min(1, (m - k) * x) : 1 - M.Pow(1 - x, m - k);
                    run = M.Max(run, a);
                    r[order[k]] = run;
                }
                return r;
            }
            default: return r;
        }
    }

    // ---- odds ratios --------------------------------------------------------------------------

    private sealed record OrControl(Dictionary<Variable, int> Levels, Dictionary<Variable, double> Covs);

    private int RefLevel(Variable f, List<Token> spec)
    {
        var cats = Coding.Levels[f];
        if (spec.Count == 0 || spec[0].Is("HIGH")) return cats.Count - 1;
        if (spec[0].Is("LOW")) return 0;
        string text = string.Concat(spec.Select(t => t.Text));
        int k = cats.FindIndex(c => c.Str != null ? c.Str.TrimEnd() == text.TrimEnd() : double.TryParse(text, NumberStyles.Float, CultureInfo.InvariantCulture, out var d) && d == c.Num);
        return k >= 0 ? k : cats.Count - 1;
    }

    private double MeanOf(Variable v) => Enumerable.Range(0, Idx.Length).Sum(i => W[i] * S.Dataset.GetNumeric(v)[Dataset(i)]) / W.Sum();

    /// <summary>Elements of KEY=[var(spec) var ...]: variable and the tokens inside its parentheses.</summary>
    private List<(Variable V, List<Token> Spec)> Bracketed(Subcommand sub, string key)
    {
        var list = new List<(Variable, List<Token>)>();
        var tk = KeyValues.Get(sub, key);
        if (tk == null) return list;
        int i = 0;
        while (i < tk.Count)
        {
            if (tk[i].IsPunct("[") || tk[i].IsPunct("]") || tk[i].IsPunct(",")) { i++; continue; }
            var v = S.Dataset.Find(tk[i].Text) ?? throw new SyntaxException($"{Proc}: ODDSRATIOS: variable {tk[i].Text} does not exist.");
            i++;
            var spec = new List<Token>();
            if (i < tk.Count && tk[i].IsPunct("("))
            {
                i++;
                while (i < tk.Count && !tk[i].IsPunct(")")) spec.Add(tk[i++]);
                i++;
            }
            list.Add((v, spec));
        }
        return list;
    }

    /// <summary>ODDSRATIOS: model-based odds ratios exp(L b) for factor levels against a reference level, or covariate changes.</summary>
    public void OddsRatios(Command c, OutputProcedure p, string depName, string? note)
    {
        int n = 0;
        double tq = StudentT.InvCDF(0, 1, Df, 0.5 + O.Level / 200);
        foreach (var sub in c.Subs("ODDSRATIOS"))
        {
            n++;
            var facs = Bracketed(sub, "FACTOR");
            var covs = Bracketed(sub, "COVARIATE");
            if (facs.Count > 0 == covs.Count > 0) throw new SyntaxException($"{Proc}: ODDSRATIOS needs either FACTOR or COVARIATE.");
            var ctl = new OrControl([], []);
            foreach (var f in Coding.Levels.Keys) ctl.Levels[f] = Coding.Levels[f].Count - 1;
            foreach (var v in ModelVars.Where(v => !Coding.IsFactor(v))) ctl.Covs[v] = MeanOf(v);
            foreach (var (v, spec) in Bracketed(sub, "CONTROL"))
            {
                if (Coding.IsFactor(v)) ctl.Levels[v] = RefLevel(v, spec);
                else if (spec.Count > 0 && spec[0].Is("MEAN")) ctl.Covs[v] = MeanOf(v);
                else { int i = 0; var nums = Numbers(spec, ref i); if (nums.Count != 1) throw new SyntaxException($"{Proc}: ODDSRATIOS CONTROL: {v.Name} needs MEAN or a value."); ctl.Covs[v] = nums[0]; }
            }
            var t = p.Add(new PivotTable($"Odds Ratios {n}") { RowLabelLevels = Blocks > 1 ? 2 : 1 });
            string lv = $"{O.Level.ToString("0.##", CultureInfo.InvariantCulture)}% Confidence Interval";
            t.HeaderRow(new HeaderCell("", 1), new HeaderCell(lv, 2));
            t.Headers("Odds Ratio", "Lower", "Upper");
            var rows = new List<(string Label, double[] Diff)>();
            double[] RowAt(Dictionary<Variable, int> lev, Dictionary<Variable, double> cv)
            {
                var full = Coding.Row(v => lev[v], v => cv.TryGetValue(v, out var x) ? x : 0)!;
                return Coding.FreePart(full);
            }
            foreach (var (v, spec) in facs)
            {
                if (!Coding.IsFactor(v)) throw new SyntaxException($"{Proc}: ODDSRATIOS FACTOR: {v.Name} is not a factor.");
                int refL = RefLevel(v, spec);
                var cats = Coding.Levels[v];
                for (int k = 0; k < cats.Count; k++)
                {
                    if (k == refL) continue;
                    var a = new Dictionary<Variable, int>(ctl.Levels) { [v] = k };
                    var b = new Dictionary<Variable, int>(ctl.Levels) { [v] = refL };
                    var ra = RowAt(a, ctl.Covs); var rb = RowAt(b, ctl.Covs);
                    rows.Add(($"{v.Name} ({cats[k].Label} vs. {cats[refL].Label})", ra.Zip(rb, (x, y) => x - y).ToArray()));
                }
            }
            foreach (var (v, spec) in covs)
            {
                if (Coding.IsFactor(v) || !ModelVars.Contains(v)) throw new SyntaxException($"{Proc}: ODDSRATIOS COVARIATE: {v.Name} is not a covariate.");
                int i = 0;
                var deltas = spec.Count == 0 ? [1.0] : Numbers(spec, ref i);
                foreach (var dlt in deltas)
                {
                    var hi = new Dictionary<Variable, double>(ctl.Covs) { [v] = ctl.Covs[v] + dlt };
                    var ra = RowAt(ctl.Levels, hi); var rb = RowAt(ctl.Levels, ctl.Covs);
                    rows.Add(($"{v.Name} (unit change {dlt.ToString("G", CultureInfo.InvariantCulture)})", ra.Zip(rb, (x, y) => x - y).ToArray()));
                }
            }
            for (int k = 0; k < Blocks; k++)
            {
                bool first = true;
                foreach (var (label, diff) in rows)
                {
                    var l = new double[B.Length];
                    for (int j = 0; j < P; j++) l[Lead + k * P + j] = diff[j];
                    var lvv = Vector<double>.Build.DenseOfArray(l);
                    double est = lvv * Vector<double>.Build.DenseOfArray(B), se = M.Sqrt(lvv * (Cov * lvv));
                    var labels = Blocks > 1 ? new[] { first ? BlockLabels[k] : "", label } : [label];
                    var row = t.AddRow(labels, Num(M.Exp(est)), Num(M.Exp(est - tq * se)), Num(M.Exp(est + tq * se)));
                    row.GroupStart = first && Blocks > 1;
                    first = false;
                }
            }
            t.Footnotes.Add($"Dependent Variable: {depName}.");
            if (note != null) t.Footnotes.Add(note);
            var others = string.Join(", ", ctl.Levels.Where(kv => !facs.Any(f => f.V == kv.Key)).Select(kv => $"{kv.Key.Name} = {Coding.Levels[kv.Key][kv.Value].Label}")
                .Concat(ctl.Covs.Where(kv => !covs.Any(f => f.V == kv.Key)).Select(kv => $"{kv.Key.Name} = {kv.Value.ToString("0.###", CultureInfo.InvariantCulture)}")));
            if (others != "") t.Footnotes.Add($"Computed at {others}.");
        }
    }

    // ---- saving ---------------------------------------------------------------------------------

    /// <summary>A SAVE keyword: KEY, KEY(name), KEY(root:n) or KEY(:n).</summary>
    public static (bool Present, string? Name, int Count) SaveSpec(Subcommand? save, string key, int defCount = 25)
    {
        if (save == null) return (false, null, 0);
        var tk = save.Tokens;
        for (int i = 0; i < tk.Count; i++)
        {
            if (!tk[i].Is(key)) continue;
            if (i + 1 < tk.Count && tk[i + 1].IsPunct("("))
            {
                string? name = null;
                int count = defCount;
                int j = i + 2;
                if (j < tk.Count && tk[j].Kind == TokenKind.Identifier) { name = tk[j].Text; j++; }
                if (j + 1 < tk.Count && tk[j].IsPunct(":") && tk[j + 1].Kind == TokenKind.Number) count = (int)tk[j + 1].Number;
                return (true, name, count);
            }
            return (true, null, defCount);
        }
        return (false, null, 0);
    }

    public static string Unique(Dataset ds, string name, HashSet<string> taken)
    {
        string n = name;
        int k = 1;
        while (ds.Find(n) != null || taken.Contains(n.ToUpperInvariant())) n = $"{name}_{k++}";
        taken.Add(n.ToUpperInvariant());
        return n;
    }
}
