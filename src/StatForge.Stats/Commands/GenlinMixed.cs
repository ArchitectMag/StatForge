using MathNet.Numerics.Distributions;
using MathNet.Numerics.LinearAlgebra;
using StatForge.Core.Data;
using StatForge.Core.Output;
using StatForge.Stats.Syntax;
using static StatForge.Stats.Commands.GenlinProcedure;
using static StatForge.Stats.Commands.ProcUtil;
using M = System.Math;

namespace StatForge.Stats.Commands;

/// <summary>
/// GENLINMIXED: generalized linear mixed models fitted by residual pseudo-likelihood (Wolfinger and O'Connell): the model is
/// linearized around the current predictions, the weighted linear mixed model of the working response is fitted by REML Fisher
/// scoring (the MIXED machinery), and the two steps alternate until the fixed effects and covariance parameters settle.
/// Normal, binomial (two-category target or events/trials), Poisson, gamma and inverse Gaussian targets; random effects with
/// variance components, identity, diagonal, compound symmetry or unstructured covariance, optionally by subject.
/// </summary>
public static class GenlinMixed
{
    private const string Proc = "GENLINMIXED";

    public static void RegisterAll() => Session.Register("GENLINMIXED", "Generalized Linear Mixed Models", Run);

    /// <summary>A model effect: factors and covariates multiplied together (an empty effect is the intercept).</summary>
    private sealed record Effect(List<Variable> Vars)
    {
        public string Name => Vars.Count == 0 ? "Intercept" : string.Join("*", Vars.Select(v => v.Name));
    }

    private sealed record RandomBlock(List<Effect> Effects, List<Variable> Subjects, string CovType, bool Solution);

    private sealed record CovParam(int Block, Matrix<double>? E, bool IsVariance, string Group, string Label);

    // ================================================================ syntax

    private static List<Token> Value(Subcommand? sub, string key) => KeyValues.Get(sub, key) ?? [];

    private static bool Flag(Subcommand? sub, string key, bool dflt)
    {
        var v = Value(sub, key);
        return v.Count == 0 ? dflt : v[0].Is("TRUE") || v[0].Is("YES");
    }

    private static List<Variable> FieldList(Dataset ds, List<Token> toks) =>
        toks.Where(t => t.Kind == TokenKind.Identifier && !t.Is("BY"))
            .Select(t => ds.Find(t.Text) ?? throw new SyntaxException($"{Proc}: variable {t.Text} does not exist.")).ToList();

    private static List<Effect> ParseEffects(Dataset ds, List<Token> toks)
    {
        var effects = new List<Effect>();
        var cur = new List<Variable>();
        bool join = false;
        foreach (var t in toks)
        {
            if (t.IsPunct("*") || t.Is("BY")) { join = true; continue; }
            if (t.IsPunct(",")) continue;
            if (t.IsPunct("(") || t.IsPunct(")")) throw new SyntaxException($"{Proc}: nested effects such as A(B) are not supported yet.");
            if (t.Kind != TokenKind.Identifier) throw new SyntaxException($"{Proc}: unexpected \"{t.Text}\" in an effect list.");
            var v = ds.Find(t.Text) ?? throw new SyntaxException($"{Proc}: variable {t.Text} does not exist.");
            if (!join && cur.Count > 0) { effects.Add(new Effect(cur)); cur = []; }
            if (cur.Contains(v)) throw new SyntaxException($"{Proc}: a variable cannot appear twice in an effect.");
            cur.Add(v);
            join = false;
        }
        if (cur.Count > 0) effects.Add(new Effect(cur));
        return effects;
    }

    private static string CovName(string cov) => cov switch
    {
        "IDENTITY" => "Scaled Identity",
        "DIAGONAL" => "Diagonal",
        "COMPOUND_SYMMETRY" => "Compound Symmetry",
        "UNSTRUCTURED" => "Unstructured",
        _ => "Variance Components",
    };

    // ================================================================ command

    private static void Run(Session s, Command c, OutputProcedure p)
    {
        var ds = s.Dataset;
        var fields = c.Sub("FIELDS") ?? throw new SyntaxException($"{Proc}: the FIELDS subcommand with TARGET is required.");
        var target = Value(fields, "TARGET") is { Count: > 0 } tt ? ds.Find(tt[0].Text) ?? throw new SyntaxException($"{Proc}: the target {tt[0].Text} does not exist.")
            : throw new SyntaxException($"{Proc}: specify TARGET on the FIELDS subcommand.");
        Variable? trialsVar = null;
        double trialsValue = double.NaN;
        var trialsSpec = Value(fields, "TRIALS");
        if (trialsSpec.Count > 0 && trialsSpec[0].Is("VALUE")) trialsValue = KeyValues.Inner(trialsSpec).FirstOrDefault(t => t.Kind == TokenKind.Number) is { Kind: TokenKind.Number } tv ? tv.Number : throw new SyntaxException($"{Proc}: TRIALS=VALUE needs a number.");
        else if (trialsSpec.Count > 0 && trialsSpec[0].Is("FIELD")) trialsVar = KeyValues.Inner(trialsSpec).FirstOrDefault(t => t.Kind == TokenKind.Identifier) is { } tf ? ds.Find(tf.Text) ?? throw new SyntaxException($"{Proc}: the trials variable {tf.Text} does not exist.") : null;
        bool eventsTrials = trialsVar != null || !double.IsNaN(trialsValue);
        Variable? weightVar = Value(fields, "ANALYSIS_WEIGHT") is { Count: > 0 } wv ? ds.Find(wv[0].Text) ?? throw new SyntaxException($"{Proc}: the analysis weight {wv[0].Text} does not exist.") : null;
        Variable? offsetVar = null;
        double offsetValue = 0;
        var offSpec = Value(fields, "OFFSET");
        if (offSpec.Count > 0 && offSpec[0].Is("VALUE")) offsetValue = KeyValues.Inner(offSpec).FirstOrDefault(t => t.Kind == TokenKind.Number).Number;
        else if (offSpec.Count > 0 && offSpec[0].Is("FIELD")) offsetVar = KeyValues.Inner(offSpec).FirstOrDefault(t => t.Kind == TokenKind.Identifier) is { } of ? ds.Find(of.Text) ?? throw new SyntaxException($"{Proc}: the offset variable {of.Text} does not exist.") : null;

        // Distribution and link: defaults from the target's measurement level.
        var topt = c.Sub("TARGET_OPTIONS");
        string distWord = KeyValues.Word(topt, "DISTRIBUTION");
        bool categoricalTarget = target.IsString || target.Measure != MeasureLevel.Scale;
        if (distWord.Length == 0) distWord = eventsTrials ? "BINOMIAL" : categoricalTarget ? "MULTINOMIAL" : "NORMAL";
        if (distWord == "MULTINOMIAL")
        {
            if (target.Measure == MeasureLevel.Ordinal && !target.IsString) throw new SyntaxException($"{Proc}: ordinal multinomial targets are not supported yet.");
            distWord = "BINOMIAL"; // a nominal target with two categories; more categories are refused below
        }
        Dist dist = distWord switch
        {
            "NORMAL" => Dist.Normal,
            "BINOMIAL" => Dist.Binomial,
            "POISSON" => Dist.Poisson,
            "GAMMA" => Dist.Gamma,
            "INVERSE_GAUSSIAN" => Dist.IGauss,
            "NEGATIVE_BINOMIAL" => throw new SyntaxException($"{Proc}: the negative binomial distribution is not supported yet."),
            _ => throw new SyntaxException($"{Proc}: DISTRIBUTION={distWord} is not recognized."),
        };
        var fam = new Family(dist, 1);
        string linkWord = KeyValues.Word(topt, "LINK");
        double linkPar = KeyValues.Number(topt, "LINK_PARAMETER") ?? KeyValues.Number(topt, "LINKPARAMETER") ?? double.NaN;
        Link link = linkWord switch
        {
            "" => dist switch
            {
                Dist.Binomial => new Link(LinkKind.Logit),
                Dist.Poisson => new Link(LinkKind.Log),
                Dist.Gamma => new Link(LinkKind.Power, -1),
                Dist.IGauss => new Link(LinkKind.Power, -2),
                _ => new Link(LinkKind.Identity),
            },
            "IDENTITY" => new Link(LinkKind.Identity),
            "LOG" => new Link(LinkKind.Log),
            "LOGIT" => new Link(LinkKind.Logit),
            "PROBIT" => new Link(LinkKind.Probit),
            "CLOGLOG" => new Link(LinkKind.Cloglog),
            "NLOGLOG" => new Link(LinkKind.Nloglog),
            "LOGC" => new Link(LinkKind.Logc),
            "POWER" => double.IsNaN(linkPar) ? throw new SyntaxException($"{Proc}: LINK=POWER needs LINK_PARAMETER.")
                : M.Abs(linkPar) < 2.2e-16 ? new Link(LinkKind.Log) : linkPar == 1 ? new Link(LinkKind.Identity) : new Link(LinkKind.Power, linkPar),
            "CAUCHIT" => throw new SyntaxException($"{Proc}: the cauchit link is only valid with ordinal multinomial targets, which are not supported yet."),
            _ => throw new SyntaxException($"{Proc}: LINK={linkWord} is not recognized."),
        };
        if (dist != Dist.Binomial && link.Kind is LinkKind.Logit or LinkKind.Probit or LinkKind.Cloglog or LinkKind.Nloglog or LinkKind.Logc)
            throw new SyntaxException($"{Proc}: the {link.Name} link is only valid with the binomial distribution.");

        // Effects.
        var fixedSub = c.Sub("FIXED");
        bool intercept = Flag(fixedSub, "USE_INTERCEPT", true);
        var fixedEffects = ParseEffects(ds, Value(fixedSub, "EFFECTS"));
        if (!intercept && fixedEffects.Count == 0) throw new SyntaxException($"{Proc}: the model has no fixed effects; null models are not supported.");
        var dataSubjects = FieldList(ds, Value(c.Sub("DATA_STRUCTURE"), "SUBJECTS"));
        if (c.Sub("DATA_STRUCTURE") is { } dsub)
        {
            if (Value(dsub, "REPEATED_MEASURES").Count > 0 || Value(dsub, "KRONECKER_MEASURES").Count > 0)
                throw new SyntaxException($"{Proc}: repeated measures (residual covariance structures) are not supported yet; model the correlation with /RANDOM effects instead.");
        }
        var randoms = new List<RandomBlock>();
        foreach (var rs in c.Subs("RANDOM"))
        {
            var effects = ParseEffects(ds, Value(rs, "EFFECTS"));
            if (Flag(rs, "USE_INTERCEPT", false)) effects.Insert(0, new Effect([]));
            if (effects.Count == 0) throw new SyntaxException($"{Proc}: a RANDOM subcommand has no effects or intercept.");
            var subj = FieldList(ds, Value(rs, "SUBJECTS"));
            if (dataSubjects.Count > 0 && subj.Any(v => !dataSubjects.Contains(v))) throw new SyntaxException($"{Proc}: RANDOM SUBJECTS must be a subset of the DATA_STRUCTURE SUBJECTS.");
            if (Value(rs, "GROUPING").Count > 0) throw new SyntaxException($"{Proc}: GROUPING is not supported yet.");
            string cov = KeyValues.Word(rs, "COVARIANCE_TYPE");
            if (cov.Length == 0) cov = "VARIANCE_COMPONENTS";
            if (cov is not ("VARIANCE_COMPONENTS" or "IDENTITY" or "DIAGONAL" or "COMPOUND_SYMMETRY" or "UNSTRUCTURED"))
                throw new SyntaxException($"{Proc}: COVARIANCE_TYPE={cov} is not supported yet; use VARIANCE_COMPONENTS, IDENTITY, DIAGONAL, COMPOUND_SYMMETRY or UNSTRUCTURED.");
            randoms.Add(new RandomBlock(effects, subj, cov, Flag(rs, "SOLUTION", false)));
        }

        var build = c.Sub("BUILD_OPTIONS");
        int maxIter = (int)(KeyValues.Number(build, "MAX_ITERATIONS") ?? 100);
        double conf = KeyValues.Number(build, "CONFIDENCE_LEVEL") ?? 95;
        double alpha = 1 - conf / 100;
        bool satterthwaite = KeyValues.Word(build, "DF_METHOD") is "SATTERTHWAITE" or "KENWARD_ROGER";
        if (KeyValues.Word(build, "DF_METHOD") == "KENWARD_ROGER") p.Warn($"{Proc}: the Kenward-Roger method is not supported yet; Satterthwaite degrees of freedom are used.");
        bool robust = KeyValues.Word(build, "COVB") == "ROBUST";
        bool descendingInputs = KeyValues.Word(build, "INPUTS_CATEGORY_ORDER") == "DESCENDING";
        bool descendingTarget = KeyValues.Word(build, "TARGET_CATEGORY_ORDER") == "DESCENDING";
        double pconv = KeyValues.Number(build, "PCONVERGE") ?? 1e-6;
        if (s.WeightVariable != null) p.Warn($"{Proc}: case weights (WEIGHT BY) are ignored; use ANALYSIS_WEIGHT for regression weights.");
        if (c.HasSub("OUTFILE")) p.Warn($"{Proc}: OUTFILE (scoring model) is not supported and was ignored.");

        var effectVars = fixedEffects.Concat(randoms.SelectMany(r => r.Effects)).SelectMany(e => e.Vars).Distinct().ToList();
        bool IsFactor(Variable v) => v.IsString || v.Measure != MeasureLevel.Scale;
        var factors = effectVars.Where(IsFactor).ToList();
        var covariates = effectVars.Where(v => !IsFactor(v)).ToList();
        RequireNumeric(covariates, Proc);
        if (offsetVar != null) RequireNumeric([offsetVar], Proc);
        var allVars = effectVars.Append(target).Concat(randoms.SelectMany(r => r.Subjects)).Concat(dataSubjects)
            .Concat(new[] { trialsVar, weightVar, offsetVar }.OfType<Variable>()).Distinct().ToList();

        ForEachGroup(s, p, g =>
        {
            // Valid cases: no missing values; target values inside the distribution's support.
            var rows = new List<int>();
            int excluded = 0;
            foreach (int r in g.Rows)
            {
                bool ok = allVars.All(v => !s.IsMissing(v, r));
                if (ok && !target.IsString && !(eventsTrials || dist == Dist.Binomial && categoricalTarget))
                {
                    double yv = Num(s, target, r);
                    ok = dist switch
                    {
                        Dist.Poisson => yv >= 0 && yv == M.Floor(yv),
                        Dist.Gamma or Dist.IGauss => yv > 0,
                        _ => true,
                    };
                }
                if (ok && eventsTrials)
                {
                    double ev = Num(s, target, r), tr = trialsVar != null ? Num(s, trialsVar, r) : trialsValue;
                    ok = ev >= 0 && ev == M.Floor(ev) && tr > 0 && tr == M.Floor(tr) && tr >= ev;
                }
                if (ok && weightVar != null) ok = Num(s, weightVar, r) > 0;
                if (ok) rows.Add(r); else excluded++;
            }
            int n = rows.Count;
            if (n < 2) { p.Warn($"{Proc}: there are too few valid cases."); return; }

            // Target coding.
            var y = new double[n];
            var trials = new double[n];
            var prior = new double[n];
            var offset = new double[n];
            List<Category>? cats = null;
            int response = 0;
            string? responseNote = null;
            for (int i = 0; i < n; i++)
            {
                trials[i] = eventsTrials ? trialsVar != null ? Num(s, trialsVar, rows[i]) : trialsValue : 1;
                prior[i] = (weightVar != null ? Num(s, weightVar, rows[i]) : 1) * trials[i];
                offset[i] = offsetVar != null ? Num(s, offsetVar, rows[i]) : offsetValue;
            }
            if (dist == Dist.Binomial && !eventsTrials)
            {
                cats = Categories(s, target, rows);
                if (descendingTarget) cats.Reverse();
                if (cats.Count != 2) throw new SyntaxException($"{Proc}: the target must have exactly two categories for a binomial model (it has {cats.Count}); multinomial models with more categories are not supported yet.");
                int reference = cats.Count - 1;
                if (Value(topt, "REFERENCE") is { Count: > 0 } rv)
                {
                    string rtext = rv[0].Text.Trim('\'', '"');
                    reference = cats.FindIndex(cat => cat.Str != null ? cat.Str.TrimEnd() == rtext : double.TryParse(rtext, System.Globalization.NumberStyles.Float, System.Globalization.CultureInfo.InvariantCulture, out var d) && d == cat.Num);
                    if (reference < 0) throw new SyntaxException($"{Proc}: the REFERENCE value {rtext} does not occur in the target.");
                }
                response = 1 - reference;
                var key = KeyOf(cats[response]);
                for (int i = 0; i < n; i++) y[i] = Equals(Key(s, target, rows[i]), key) ? 1 : 0;
                responseNote = $"The procedure models {cats[response].Label} as the response, treating {cats[reference].Label} as the reference category.";
            }
            else
            {
                if (target.IsString) throw new SyntaxException($"{Proc}: a string target needs a binomial (two-category) model.");
                for (int i = 0; i < n; i++) y[i] = Num(s, target, rows[i]) / trials[i];
            }

            // Design: factor levels (last level redundant in the estimates), covariates as they are.
            var levels = factors.ToDictionary(f => f, f => { var l = Categories(s, f, rows); if (descendingInputs) l.Reverse(); return l; });
            var levelIdx = factors.ToDictionary(f => f, f => { var keys = levels[f].Select(KeyOf).ToList(); return rows.Select(r => keys.FindIndex(k => k.Equals(Key(s, f, r)))).ToArray(); });
            var covVals = covariates.ToDictionary(v => v, v => rows.Select(r => Num(s, v, r)).ToArray());
            double[] Cols(Effect e, Func<Variable, int> levelOf, Func<Variable, double> covOf, string coding)
            {
                IEnumerable<double> cols = [1.0];
                foreach (var v in e.Vars)
                {
                    if (levels.TryGetValue(v, out var lv))
                    {
                        int L = lv.Count, li = levelOf(v);
                        double[] code = coding switch
                        {
                            "full" => Enumerable.Range(0, L).Select(j => j == li ? 1.0 : 0).ToArray(),
                            "ind" => Enumerable.Range(0, L - 1).Select(j => j == li ? 1.0 : 0).ToArray(),
                            _ => Enumerable.Range(0, L - 1).Select(j => li == j ? 1.0 : li == L - 1 ? -1 : 0).ToArray(),
                        };
                        var prev = cols.ToList();
                        cols = prev.SelectMany(a => code.Select(b => a * b));
                    }
                    else { double x = covOf(v); cols = cols.Select(a => a * x).ToList(); }
                }
                return cols.ToArray();
            }
            double[] CaseCols(Effect e, int i, string coding) => Cols(e, v => levelIdx[v][i], v => covVals[v][i], coding);
            double[] Row(int i, string coding) => (intercept ? new[] { 1.0 } : []).Concat(fixedEffects.SelectMany(e => CaseCols(e, i, coding))).ToArray();
            Matrix<double> Design(IReadOnlyList<int> idx, string coding) => Matrix<double>.Build.DenseOfRowArrays(idx.Select(i => Row(i, coding)));

            // Covariance parameters of the random blocks (the residual is last).
            var cps = new List<CovParam>();
            var qOf = new List<int>();
            for (int ri = 0; ri < randoms.Count; ri++)
            {
                var r = randoms[ri];
                var widths = r.Effects.Select(e => CaseCols(e, 0, "full").Length).ToList();
                int q = widths.Sum();
                qOf.Add(q);
                string subj = r.Subjects.Count > 0 ? $" (subject = {string.Join("*", r.Subjects.Select(v => v.Name))})" : "";
                string group = $"Block {ri + 1}: " + string.Join(" + ", r.Effects.Select(e => e.Name)) + subj;
                Matrix<double> Unit(int a, int b) { var e = Matrix<double>.Build.Dense(q, q); e[a, b] = 1; e[b, a] = 1; return e; }
                var names = r.Effects.SelectMany(e => FullNames(e, levels)).ToList();
                switch (r.CovType)
                {
                    case "IDENTITY": cps.Add(new(ri, Matrix<double>.Build.DenseIdentity(q), true, group, "Variance")); break;
                    case "DIAGONAL": for (int j = 0; j < q; j++) cps.Add(new(ri, Unit(j, j), true, group, $"Var({names[j]})")); break;
                    case "COMPOUND_SYMMETRY":
                        cps.Add(new(ri, Matrix<double>.Build.DenseIdentity(q), true, group, "CS diagonal offset"));
                        cps.Add(new(ri, Matrix<double>.Build.Dense(q, q, 1), false, group, "CS covariance"));
                        break;
                    case "UNSTRUCTURED":
                        for (int a = 0; a < q; a++)
                            for (int b = 0; b <= a; b++)
                                cps.Add(new(ri, Unit(a, b), a == b, group, a == b ? $"Var({names[a]})" : $"Cov({names[a]}, {names[b]})"));
                        break;
                    default:
                    {
                        int off = 0;
                        for (int ei = 0; ei < r.Effects.Count; ei++)
                        {
                            var e = Matrix<double>.Build.Dense(q, q);
                            for (int j = 0; j < widths[ei]; j++) e[off + j, off + j] = 1;
                            off += widths[ei];
                            cps.Add(new(ri, e, true, group, $"Var({r.Effects[ei].Name})"));
                        }
                        break;
                    }
                }
            }
            bool fixedScale = fam.FixedScale;
            cps.Add(new(-1, null, true, "Residual", fixedScale ? "Scale (fixed)" : "Residual"));
            int K = cps.Count;
            var free = Enumerable.Range(0, K).Select(k => k < K - 1 || !fixedScale).ToArray();

            // Blocks of correlated cases: the subjects when every random block uses the same subjects, else one block.
            var subjSets = randoms.Select(r => string.Join(",", r.Subjects.Select(v => v.Name).OrderBy(x => x))).Distinct().ToList();
            var blockVars = randoms.Count > 0 && subjSets.Count == 1 && randoms[0].Subjects.Count > 0 ? randoms[0].Subjects : randoms.Count == 0 ? dataSubjects : [];
            string KeyOfRow(int i, List<Variable> vars) => string.Join("\u0001", vars.Select(v => Key(s, v, rows[i]).ToString()));
            var blockRows = randoms.Count == 0
                ? Enumerable.Range(0, n).Select(i => new[] { i }).ToList()
                : Enumerable.Range(0, n).GroupBy(i => KeyOfRow(i, blockVars)).Select(gr => gr.ToArray()).ToList();
            if (blockRows.Max(b => b.Length) > 3000) { p.Warn($"{Proc}: a block of more than 3000 correlated cases is not supported yet; specify SUBJECTS on the RANDOM subcommands."); return; }
            var randomVk = new List<Matrix<double>[]>();
            var zOf = new List<Matrix<double>[]>();
            foreach (var b in blockRows)
            {
                int nb = b.Length;
                var vk = new Matrix<double>[K];
                var zs = new Matrix<double>[randoms.Count];
                for (int ri = 0; ri < randoms.Count; ri++)
                {
                    var r = randoms[ri];
                    var z = Matrix<double>.Build.DenseOfRowArrays(b.Select(i => r.Effects.SelectMany(e => CaseCols(e, i, "full")).ToArray()));
                    var subj = b.Select(i => KeyOfRow(i, r.Subjects)).ToArray();
                    var same = Matrix<double>.Build.Dense(nb, nb, (a, bb) => subj[a] == subj[bb] ? 1 : 0);
                    zs[ri] = z;
                    for (int k = 0; k < K; k++) if (cps[k].Block == ri) vk[k] = (z * cps[k].E! * z.Transpose()).PointwiseMultiply(same);
                }
                randomVk.Add(vk);
                zOf.Add(zs);
            }
            var xInd = blockRows.Select(b => Design(b, "ind")).ToList();
            int pCols = xInd[0].ColumnCount;
            var xAll = Matrix<double>.Build.DenseOfRowArrays(Enumerable.Range(0, n).Select(i => Row(i, "ind")));
            int rank = xAll.Rank();
            if (rank < pCols) { p.Warn($"{Proc}: the fixed-effects design is singular (for example, empty cells); such models are not supported yet."); return; }
            if (n - rank <= 0) { p.Warn($"{Proc}: there are no residual degrees of freedom."); return; }

            // Starting values from the data.
            var mu = new double[n];
            double ybar = Enumerable.Range(0, n).Sum(i => prior[i] * y[i]) / prior.Sum();
            for (int i = 0; i < n; i++)
                mu[i] = dist == Dist.Binomial ? (prior[i] * y[i] + 0.5) / (prior[i] + 1) : dist == Dist.Normal ? y[i] : (y[i] + ybar) / 2;
            var eta = mu.Select(link.G).ToArray();
            if (eta.Any(e => !double.IsFinite(e))) throw new SyntaxException($"{Proc}: the {link.Name} link function is not appropriate for the values of the target with the {fam.Name} distribution.");

            double[]? theta = null;
            Vector<double>? beta = null;
            List<MixedProcedure.Block> blocks = [];
            MixedProcedure.Gls? gls = null;
            Matrix<double> thetaCov = Matrix<double>.Build.Dense(K, K);
            bool converged = false;
            int outer = 0;
            for (; outer < maxIter; outer++)
            {
                // Linearization: working response and weights.
                var zw = new double[n];
                var w = new double[n];
                for (int i = 0; i < n; i++)
                {
                    double dm = link.DMu(eta[i]);
                    if (M.Abs(dm) < 1e-300) dm = dm < 0 ? -1e-300 : 1e-300;
                    zw[i] = eta[i] - offset[i] + (y[i] - mu[i]) / dm;
                    w[i] = prior[i] * dm * dm / M.Max(fam.V(mu[i]), 1e-300);
                }
                blocks = blockRows.Select((b, bi) =>
                {
                    var vk = (Matrix<double>[])randomVk[bi].Clone();
                    vk[K - 1] = Matrix<double>.Build.DenseOfDiagonalArray(b.Select(i => 1 / w[i]).ToArray());
                    return new MixedProcedure.Block { X = xInd[bi], Y = Vector<double>.Build.DenseOfEnumerable(b.Select(i => zw[i])), Vk = vk, Rows = b };
                }).ToList();
                if (theta == null)
                {
                    // Weighted least squares residual variance shared between the random and residual parameters.
                    var wx = Matrix<double>.Build.DenseOfRowArrays(Enumerable.Range(0, n).Select(i => Row(i, "ind").Select(v => v * M.Sqrt(w[i])).ToArray()));
                    var wz = Vector<double>.Build.Dense(n, i => zw[i] * M.Sqrt(w[i]));
                    var b0 = MathNet.Numerics.LinearRegression.MultipleRegression.QR(wx, wz);
                    double s2 = (wz - wx * b0).Sum(r => r * r) / (n - rank);
                    int nVar = cps.Count(cp => cp.IsVariance && cp.Block >= 0);
                    theta = cps.Select((cp, k) => k == K - 1 ? (fixedScale ? 1 : s2 / (nVar + 1)) : cp.IsVariance ? M.Max(fixedScale ? s2 / M.Max(nVar, 1) : s2 / (nVar + 1), 0.05) : 0).ToArray();
                }
                var prevTheta = (double[])theta.Clone();
                var prevBeta = beta;
                (theta, thetaCov, bool innerOk) = FitCovariance(blocks, theta, free, cps.Select(cp => cp.IsVariance).ToArray(), maxIter, n, rank);
                gls = MixedProcedure.GlsAt(blocks, theta);
                if (gls == null) throw new SyntaxException($"{Proc}: the covariance matrix of the linearized model is not positive definite.");
                beta = gls.Beta;
                // Predictions: Xβ + Zu + offset, with Zu = Σ θₖ Vₖ V⁻¹ r over the random parameters.
                for (int bi = 0; bi < blocks.Count; bi++)
                {
                    var b = blocks[bi];
                    var xb = b.X * beta;
                    var zu = Vector<double>.Build.Dense(b.Rows.Length);
                    for (int k = 0; k < K - 1; k++) if (theta[k] != 0) zu += b.Vk[k] * (gls.VinvR[bi] * theta[k]);
                    for (int j = 0; j < b.Rows.Length; j++)
                    {
                        int i = b.Rows[j];
                        eta[i] = xb[j] + zu[j] + offset[i];
                        double m = link.Inv(eta[i]);
                        if (dist == Dist.Binomial) m = M.Clamp(m, 1e-10, 1 - 1e-10);
                        else if (dist != Dist.Normal) m = M.Max(m, 1e-10);
                        if (!double.IsFinite(m)) throw new SyntaxException($"{Proc}: the predicted values went out of range; the model may be inappropriate for these data.");
                        mu[i] = m;
                    }
                }
                double change = theta.Select((t, k) => M.Abs(t - prevTheta[k])).Max();
                if (prevBeta != null) change = M.Max(change, (beta - prevBeta).AbsoluteMaximum());
                if (prevBeta != null && change < pconv && innerOk) { converged = true; outer++; break; }
            }
            if (!converged) p.Warn($"{Proc}: the pseudo-likelihood iterations did not converge in {maxIter} iterations; the results may not be valid.");
            var g0 = gls!;
            var th = theta!;
            int dfRes = n - rank;
            var gSum = MixedProcedure.GlsAt(blocks, th, b => Design(b.Rows, "sum"))!;

            // Robust (sandwich) covariance of the fixed effects on the working scale.
            Matrix<double> CovB(MixedProcedure.Gls gl, Func<MixedProcedure.Block, Matrix<double>> xOf)
            {
                if (!robust) return gl.C;
                var meat = Matrix<double>.Build.Dense(gl.C.RowCount, gl.C.RowCount);
                for (int bi = 0; bi < blocks.Count; bi++)
                {
                    var u = xOf(blocks[bi]).TransposeThisAndMultiply(gl.VinvR[bi]);
                    meat += u.OuterProduct(u);
                }
                return gl.C * meat * gl.C;
            }
            var covInd = CovB(g0, b => b.X);
            var covSum = CovB(gSum, b => Design(b.Rows, "sum"));
            double Df(Matrix<double> l, MixedProcedure.Gls gl) => satterthwaite ? MixedProcedure.DenominatorDf(l, gl.C, gl.A, thetaCov) : dfRes;

            // ---- Case Processing Summary
            var cps2 = p.Add(new PivotTable("Case Processing Summary"));
            cps2.Headers("N", "Percent");
            int total = n + excluded;
            cps2.AddRow("Included", Cell.Count(n), Cell.Pct(100.0 * n / total));
            cps2.AddRow("Excluded", Cell.Count(excluded), Cell.Pct(100.0 * excluded / total));
            cps2.AddRow("Total", Cell.Count(total), Cell.Pct(100));

            // ---- Model Summary
            double m2ll = -2 * MixedProcedure.LogLik(g0, n, rank, true);
            int d = free.Count(f => f);
            double nStar = n - rank;
            var msum = p.Add(new PivotTable("Model Summary"));
            msum.Headers("Value");
            msum.AddRow("Target", Cell.Of(eventsTrials ? $"{target.DisplayName} / {(trialsVar?.DisplayName ?? trialsValue.ToString(System.Globalization.CultureInfo.InvariantCulture))}" : target.DisplayName));
            msum.AddRow("Probability Distribution", Cell.Of(fam.Name));
            msum.AddRow("Link Function", Cell.Of(link.Name));
            msum.AddRow("-2 Log Pseudo Likelihood", Cell.Num(m2ll, 3));
            msum.AddRow("Akaike Corrected", Cell.Num(m2ll + 2 * d * nStar / (nStar - d - 1), 3));
            msum.AddRow("Bayesian", Cell.Num(m2ll + d * M.Log(nStar), 3));
            msum.AddRow("Iterations", Cell.Count(outer));
            msum.Footnotes.Add("Information criteria are based on the -2 log pseudo likelihood (residual pseudo-likelihood of the final linearized model) and are used to compare models with the same target. Models with smaller values fit better.");
            if (responseNote != null) msum.Footnotes.Add(responseNote);

            // ---- Classification (binary target)
            if (cats != null)
            {
                var ct = p.Add(new PivotTable("Classification"));
                ct.CornerLabels.Add("Observed");
                ct.HeaderRow(new HeaderCell("Predicted", 3));
                ct.Headers(cats[0].Label, cats[1].Label, "Percent Correct");
                int Pred(int i) => mu[i] >= 0.5 ? response : 1 - response;
                int Obs(int i) => y[i] == 1 ? response : 1 - response;
                for (int a = 0; a < 2; a++)
                {
                    var obs = Enumerable.Range(0, n).Where(i => Obs(i) == a).ToList();
                    ct.AddRow(cats[a].Label, Cell.Count(obs.Count(i => Pred(i) == 0)), Cell.Count(obs.Count(i => Pred(i) == 1)), obs.Count > 0 ? Cell.Pct(100.0 * obs.Count(i => Pred(i) == a) / obs.Count) : Cell.Empty);
                }
                ct.AddRow("Overall Percent", Cell.Pct(100.0 * Enumerable.Range(0, n).Count(i => Pred(i) == 0) / n), Cell.Pct(100.0 * Enumerable.Range(0, n).Count(i => Pred(i) == 1) / n),
                    Cell.Pct(100.0 * Enumerable.Range(0, n).Count(i => Pred(i) == Obs(i)) / n));
                ct.Footnotes.Add($"Target: {target.DisplayName}. Cases are predicted as {cats[response].Label} when the predicted probability (including the random effects) is at least .5.");
            }

            // ---- Fixed Effects (Type III)
            var fe = p.Add(new PivotTable("Fixed Effects"));
            fe.CornerLabels.Add("Source");
            fe.Headers("F", "df1", "df2", "Sig.");
            {
                int col = 0;
                var terms = new List<(string Name, int Start, int Count)>();
                if (intercept) { terms.Add(("Corrected Model", -1, 0)); terms.Add(("Intercept", 0, 1)); col = 1; }
                else terms.Add(("Corrected Model", -1, 0));
                foreach (var e in fixedEffects) { int cnt = CaseCols(e, 0, "sum").Length; terms.Add((e.Name, col, cnt)); col += cnt; }
                foreach (var (name, st, cnt0) in terms)
                {
                    Matrix<double> l;
                    int cnt;
                    if (st < 0)
                    {
                        int first = intercept ? 1 : 0;
                        cnt = pCols - first;
                        if (cnt == 0) continue;
                        l = Matrix<double>.Build.Dense(cnt, pCols, (a, b) => b == first + a ? 1 : 0);
                    }
                    else { cnt = cnt0; l = Matrix<double>.Build.Dense(cnt, pCols, (a, b) => b == st + a ? 1 : 0); }
                    var lb = l * gSum.Beta;
                    var lcl = l * covSum * l.Transpose();
                    double f = lb * (lcl.PseudoInverse() * lb) / cnt;
                    double ddf = Df(l, gSum);
                    double sig = double.IsFinite(ddf) && ddf > 0 ? 1 - FisherSnedecor.CDF(cnt, ddf, f) : double.NaN;
                    fe.AddRow(name, Cell.Num(f, 3), Cell.Count(cnt), satterthwaite ? Cell.Num(ddf, 3) : Cell.Count(ddf), double.IsNaN(sig) ? Cell.Empty : Cell.Sig(sig));
                }
                fe.Footnotes.Add($"Probability distribution: {fam.Name}; link function: {link.Name}. Type III tests.");
                if (robust) fe.Footnotes.Add("Robust covariances are used to compute the tests.");
            }

            // ---- Fixed Coefficients (indicator coding, last category redundant)
            bool expo = link.Kind is LinkKind.Log or LinkKind.Logit;
            var fc = p.Add(new PivotTable("Fixed Coefficients"));
            fc.CornerLabels.Add("Model Term");
            string ciHead = $"{conf:0.##}% Confidence Interval";
            if (expo)
            {
                fc.HeaderRow(new HeaderCell("", 4), new HeaderCell(ciHead, 2), new HeaderCell("", 1), new HeaderCell($"{ciHead} for Exp(Coefficient)", 2));
                fc.Headers("Coefficient", "Std. Error", "t", "Sig.", "Lower", "Upper", "Exp(Coefficient)", "Lower", "Upper");
            }
            else
            {
                fc.HeaderRow(new HeaderCell("", 4), new HeaderCell(ciHead, 2));
                fc.Headers("Coefficient", "Std. Error", "t", "Sig.", "Lower", "Upper");
            }
            {
                int k = 0;
                bool anyRedundant = false;
                void Param(string label)
                {
                    var l = Matrix<double>.Build.Dense(1, pCols, (_, b) => b == k ? 1 : 0);
                    double est = g0.Beta[k], se = M.Sqrt(covInd[k, k]);
                    double df = Df(l, g0);
                    double tv = est / se, sig = 2 * (1 - StudentT.CDF(0, 1, df, M.Abs(tv)));
                    double tq = StudentT.InvCDF(0, 1, df, 1 - alpha / 2);
                    var cells = new List<Cell> { Cell.Num(est, 3), Cell.Num(se, 3), Cell.Num(tv, 3), Cell.Sig(sig), Cell.Num(est - tq * se, 3), Cell.Num(est + tq * se, 3) };
                    if (expo) { cells.Add(Cell.Num(M.Exp(est), 3)); cells.Add(Cell.Num(M.Exp(est - tq * se), 3)); cells.Add(Cell.Num(M.Exp(est + tq * se), 3)); }
                    fc.AddRow(label, cells.ToArray());
                    k++;
                }
                if (intercept) Param("Intercept");
                foreach (var e in fixedEffects)
                {
                    var dims = e.Vars.Select(v => levels.TryGetValue(v, out var l) ? l.Count : 0).ToArray();
                    var combos = new List<int[]> { Array.Empty<int>() };
                    foreach (var dsz in dims) combos = combos.SelectMany(cmb => (dsz == 0 ? new[] { -1 } : Enumerable.Range(0, dsz).ToArray()).Select(x => cmb.Append(x).ToArray())).ToList();
                    foreach (var cmb in combos)
                    {
                        string label = string.Join("*", e.Vars.Select((v, i) => cmb[i] < 0 ? v.Name : $"{v.Name}={levels[v][cmb[i]].Label}"));
                        if (cmb.Select((x, i) => dims[i] > 0 && x == dims[i] - 1).Any(b => b))
                        {
                            fc.AddRow(label, new[] { Cell.Num(0, 3).WithMarker("a") }.Concat(Enumerable.Repeat(Cell.Empty, expo ? 8 : 5)).ToArray());
                            anyRedundant = true;
                        }
                        else Param(label);
                    }
                }
                fc.Footnotes.Add($"Target: {target.DisplayName}. Probability distribution: {fam.Name}; link function: {link.Name}.");
                if (anyRedundant) fc.Footnotes.Add("a. This coefficient is set to zero because it is redundant.");
                if (robust) fc.Footnotes.Add("Robust covariances are used.");
                if (!satterthwaite) fc.Footnotes.Add($"Degrees of freedom: residual method ({dfRes}).");
            }

            // ---- Covariance parameters: residual and random-effect blocks
            Cell[] CovCells(int k)
            {
                double est = th[k], se = M.Sqrt(M.Max(thetaCov[k, k], 0));
                if (!free[k]) return [Cell.Num(est, 3), Cell.Empty, Cell.Empty, Cell.Empty, Cell.Empty, Cell.Empty];
                double z = est / se, sig = 2 * (1 - Normal.CDF(0, 1, M.Abs(z)));
                double zq = Normal.InvCDF(0, 1, 1 - alpha / 2);
                Cell lo, hi;
                if (cps[k].IsVariance && est > 0) { double wd = zq * se / est; lo = Cell.Num(est * M.Exp(-wd), 3); hi = Cell.Num(est * M.Exp(wd), 3); }
                else { lo = Cell.Num(est - zq * se, 3); hi = Cell.Num(est + zq * se, 3); }
                return [Cell.Num(est, 3), Cell.Num(se, 3), se > 0 ? Cell.Num(z, 3) : Cell.Empty, se > 0 ? Cell.Sig(sig) : Cell.Empty, lo, hi];
            }
            void CovHeaders(PivotTable t)
            {
                t.HeaderRow(new HeaderCell("", 4), new HeaderCell(ciHead, 2));
                t.Headers("Estimate", "Std. Error", "Z", "Sig.", "Lower", "Upper");
            }
            if (!fixedScale)
            {
                var re = p.Add(new PivotTable("Residual Effect"));
                re.CornerLabels.Add("Residual Effect");
                CovHeaders(re);
                re.AddRow(dist == Dist.Normal ? "Residual (variance)" : "Scale", CovCells(K - 1));
                re.Footnotes.Add($"Covariance structure: scaled identity. Target: {target.DisplayName}.");
            }
            for (int ri = 0; ri < randoms.Count; ri++)
            {
                var rt = p.Add(new PivotTable($"Random Effect Covariance — Block {ri + 1}"));
                rt.CornerLabels.Add("Random Effect Covariance");
                CovHeaders(rt);
                for (int k = 0; k < K - 1; k++) if (cps[k].Block == ri) rt.AddRow(cps[k].Label, CovCells(k));
                rt.Footnotes.Add($"Covariance structure: {CovName(randoms[ri].CovType)}. Effects: {string.Join(" + ", randoms[ri].Effects.Select(e => e.Name))}" +
                    (randoms[ri].Subjects.Count > 0 ? $"; subject specification: {string.Join("*", randoms[ri].Subjects.Select(v => v.Name))}." : "."));
                if (fixedScale) rt.Footnotes.Add($"The scale parameter of the {fam.Name.ToLowerInvariant()} distribution is fixed at 1.");

                // Empirical best linear unbiased predictions.
                if (randoms[ri].Solution)
                {
                    var gm = Matrix<double>.Build.Dense(qOf[ri], qOf[ri]);
                    for (int k = 0; k < K - 1; k++) if (cps[k].Block == ri) gm += cps[k].E! * th[k];
                    var names = randoms[ri].Effects.SelectMany(e => FullNames(e, levels)).ToArray();
                    var eb = p.Add(new PivotTable($"Empirical Best Linear Unbiased Predictions — Block {ri + 1}"));
                    eb.CornerLabels.Add(randoms[ri].Subjects.Count > 0 ? string.Join("*", randoms[ri].Subjects.Select(v => v.Name)) : "Subject");
                    eb.Headers(names);
                    for (int bi = 0; bi < blocks.Count; bi++)
                    {
                        var b = blocks[bi];
                        var subj = b.Rows.Select(i => KeyOfRow(i, randoms[ri].Subjects)).ToArray();
                        foreach (var key in subj.Distinct())
                        {
                            var idx = Enumerable.Range(0, b.Rows.Length).Where(j => subj[j] == key).ToArray();
                            var zs = Matrix<double>.Build.DenseOfRowVectors(idx.Select(j => zOf[bi][ri].Row(j)));
                            var vr = Vector<double>.Build.DenseOfEnumerable(idx.Select(j => g0.VinvR[bi][j]));
                            var u = gm * zs.TransposeThisAndMultiply(vr);
                            string label = randoms[ri].Subjects.Count > 0 ? string.Join(", ", randoms[ri].Subjects.Select(v => Session.FormatValue(v, v.IsString ? double.NaN : Num(s, v, rows[b.Rows[idx[0]]])) is { Length: > 0 } fv && !v.IsString ? fv : ds.GetString(v)[rows[b.Rows[idx[0]]]].TrimEnd())) : "All";
                            eb.AddRow(label, u.Select(x => Cell.Num(x, 3)).ToArray());
                        }
                    }
                    eb.Footnotes.Add("Predictions of the random effects on the linear predictor scale (G Z′ V⁻¹ r of the final linearized model).");
                }
            }

            // ---- Estimated means
            foreach (var em in c.Subs("EMMEANS"))
            {
                var tabTerm = ParseEffects(ds, Value(em, "TABLES"));
                if (Value(em, "COMPARE").Count > 0) p.Warn($"{Proc}: EMMEANS COMPARE / CONTRAST are not supported yet; only the estimated means are shown.");
                var emo = c.Sub("EMMEANS_OPTIONS");
                bool transformed = KeyValues.Word(emo, "SCALE") == "TRANSFORMED";
                var control = new Dictionary<Variable, double>();
                var ctl = Value(emo, "CONTROL");
                for (int i = 0; i + 1 < ctl.Count; i++)
                    if (ctl[i].Kind == TokenKind.Identifier && ds.Find(ctl[i].Text) is { } cv && ctl[i + 1].Kind == TokenKind.Number) control[cv] = ctl[i + 1].Number;
                var tvars = tabTerm.Count == 0 ? [] : tabTerm[0].Vars;
                if (tabTerm.Count > 1 || tvars.Any(v => !levels.ContainsKey(v)))
                    throw new SyntaxException($"{Proc}: EMMEANS TABLES must name one effect made of factors.");
                if (tvars.Count > 0 && !fixedEffects.Any(e => e.Vars.Count == tvars.Count && e.Vars.All(tvars.Contains)))
                    throw new SyntaxException($"{Proc}: the EMMEANS TABLES effect {string.Join("*", tvars.Select(v => v.Name))} is not a fixed effect.");
                var others = factors.Where(f => !tvars.Contains(f) && fixedEffects.Any(e => e.Vars.Contains(f))).ToList();
                double CovAt(Variable v) => control.TryGetValue(v, out var x) ? x : covVals[v].Average();
                List<int[]> Combos(List<Variable> vs) { var cs = new List<int[]> { Array.Empty<int>() }; foreach (var v in vs) cs = cs.SelectMany(cc => Enumerable.Range(0, levels[v].Count).Select(x => cc.Append(x).ToArray())).ToList(); return cs; }
                var otherCombos = Combos(others);
                if (otherCombos.Count * M.Max(1, Combos(tvars).Count) > 100000) throw new SyntaxException($"{Proc}: EMMEANS would need too many cells.");
                var emt = p.Add(new PivotTable(tvars.Count == 0 ? "Estimated Means: Overall" : $"Estimated Means: {string.Join("*", tvars.Select(v => v.Name))}"));
                foreach (var v in tvars) emt.CornerLabels.Add(v.DisplayName);
                emt.RowLabelLevels = M.Max(1, tvars.Count);
                emt.HeaderRow(new HeaderCell("", 2), new HeaderCell(ciHead, 2));
                emt.Headers(transformed ? "Linear Predictor" : "Mean", "Std. Error", "Lower", "Upper");
                double tqe = StudentT.InvCDF(0, 1, dfRes, 1 - alpha / 2);
                foreach (var combo in Combos(tvars))
                {
                    var lrow = new double[pCols];
                    foreach (var oc in otherCombos)
                    {
                        int LevelOf(Variable v) { int ti = tvars.IndexOf(v); return ti >= 0 ? combo[ti] : oc[others.IndexOf(v)]; }
                        var row = (intercept ? new[] { 1.0 } : []).Concat(fixedEffects.SelectMany(e => Cols(e, LevelOf, CovAt, "ind"))).ToArray();
                        for (int j = 0; j < pCols; j++) lrow[j] += row[j] / otherCombos.Count;
                    }
                    var lv = Vector<double>.Build.DenseOfArray(lrow);
                    double et = lv * g0.Beta, se = M.Sqrt(lv * (covInd * lv));
                    double lo = et - tqe * se, hi = et + tqe * se;
                    double mean = et, mse = se;
                    if (!transformed) { mean = link.Inv(et); mse = M.Abs(link.DMu(et)) * se; (lo, hi) = (link.Inv(lo), link.Inv(hi)); if (lo > hi) (lo, hi) = (hi, lo); }
                    var labels = tvars.Count == 0 ? new[] { "Overall" } : tvars.Select((v, i) => levels[v][combo[i]].Label).ToArray();
                    emt.AddRow(labels, Cell.Num(mean, 3), Cell.Num(mse, 3), Cell.Num(lo, 3), Cell.Num(hi, 3));
                }
                emt.Footnotes.Add((transformed ? "Means of the linear predictor" : "Means on the original scale of the target (the inverse link of the linear predictor; standard errors by the delta method)")
                    + (covariates.Any(v => fixedEffects.Any(e => e.Vars.Contains(v))) ? "; covariates are held at their means unless CONTROL gives a value." : ".")
                    + (eventsTrials && !transformed ? " For events/trials targets the means are proportions." : ""));
            }

            // ---- SAVE
            if (c.Sub("SAVE") is { } save)
            {
                string NameOf(string key, string stem)
                {
                    int at = save.Tokens.FindIndex(t => t.Is(key));
                    return at >= 0 && at + 2 < save.Tokens.Count && save.Tokens[at + 1].IsPunct("(") ? save.Tokens[at + 2].Text : KeyValues.FreeName(ds, stem);
                }
                var adds = new List<(Variable V, Column Col)>();
                NumericColumn NewCol(Func<int, double> f) { var col = Enumerable.Repeat(double.NaN, ds.CaseCount).ToArray(); for (int i = 0; i < n; i++) col[rows[i]] = f(i); return new NumericColumn(col); }
                if (save.Has("PREDICTED_VALUES"))
                {
                    string name = NameOf("PREDICTED_VALUES", "PredictedValue");
                    if (cats != null)
                    {
                        int Pred(int i) => mu[i] >= 0.5 ? response : 1 - response;
                        if (target.IsString)
                        {
                            var col = new string[ds.CaseCount];
                            Array.Fill(col, "");
                            for (int i = 0; i < n; i++) col[rows[i]] = cats[Pred(i)].Str ?? "";
                            adds.Add((new Variable(name, VariableType.String) { Width = target.Width, Label = "Predicted Value" }, new StringColumn(col)));
                        }
                        else
                        {
                            var v = new Variable(name) { Label = "Predicted Value", Decimals = target.Decimals };
                            foreach (var (val, lab) in target.ValueLabels.Numeric) v.ValueLabels.Set(val, lab);
                            adds.Add((v, NewCol(i => cats[Pred(i)].Num)));
                        }
                    }
                    else adds.Add((new Variable(name) { Label = "Predicted Value", Decimals = 4 }, NewCol(i => mu[i] * trials[i])));
                }
                if (save.Has("PREDICTED_PROBABILITY"))
                {
                    if (cats == null) p.Warn($"{Proc}: PREDICTED_PROBABILITY needs a categorical target and was ignored.");
                    else
                    {
                        string root = NameOf("PREDICTED_PROBABILITY", "PredictedProbability");
                        for (int a = 0; a < 2; a++)
                        {
                            int cat = a;
                            adds.Add((new Variable(KeyValues.FreeName(ds, $"{root}_{a + 1}")) { Label = $"Predicted Probability for {target.DisplayName} = {cats[a].Label}", Decimals = 4 },
                                NewCol(i => cat == response ? mu[i] : 1 - mu[i])));
                        }
                    }
                }
                if (save.Has("CONFIDENCE") && cats != null)
                {
                    bool improvement = KeyValues.Word(save, "CONFIDENCE_METHOD") == "PROBABILITYIMPROVEMENT";
                    adds.Add((new Variable(NameOf("CONFIDENCE", "Confidence")) { Label = "Confidence", Decimals = 4 },
                        NewCol(i => improvement ? M.Abs(2 * mu[i] - 1) : M.Max(mu[i], 1 - mu[i]))));
                }
                if (save.Has("PEARSON_RESIDUALS"))
                {
                    double phi = fixedScale ? 1 : th[K - 1];
                    adds.Add((new Variable(NameOf("PEARSON_RESIDUALS", "PearsonResidual")) { Label = "Pearson Residual", Decimals = 4 },
                        NewCol(i => (y[i] - mu[i]) / M.Sqrt(phi * fam.V(mu[i]) / prior[i]))));
                }
                if (save.Has("CONFIDENCE_INTERVALS"))
                {
                    // Interval for the mean from the fixed part's standard error of the linear predictor (random effects as predicted).
                    string root = NameOf("CONFIDENCE_INTERVALS", "CI");
                    double tq = StudentT.InvCDF(0, 1, dfRes, 1 - alpha / 2);
                    var lo = new double[n];
                    var hi = new double[n];
                    for (int i = 0; i < n; i++)
                    {
                        var xr = Vector<double>.Build.DenseOfArray(Row(i, "ind"));
                        double se = M.Sqrt(xr * (covInd * xr));
                        double a1 = link.Inv(eta[i] - tq * se) * trials[i], a2 = link.Inv(eta[i] + tq * se) * trials[i];
                        (lo[i], hi[i]) = a1 <= a2 ? (a1, a2) : (a2, a1);
                    }
                    adds.Add((new Variable(KeyValues.FreeName(ds, root + "_Lower")) { Label = "Lower Confidence Limit", Decimals = 4 }, NewCol(i => lo[i])));
                    adds.Add((new Variable(KeyValues.FreeName(ds, root + "_Upper")) { Label = "Upper Confidence Limit", Decimals = 4 }, NewCol(i => hi[i])));
                }
                if (adds.Count > 0)
                {
                    foreach (var (v, _) in adds) if (ds.Find(v.Name) != null) throw new SyntaxException($"{Proc}: the variable {v.Name} already exists.");
                    s.Editor.Transform(Proc, () => { foreach (var (v, col) in adds) ds.InsertVariable(ds.VariableCount, v, col); });
                }
            }
        });
    }

    private static IEnumerable<string> FullNames(Effect e, Dictionary<Variable, List<Category>> levels)
    {
        var names = new List<string> { "" };
        foreach (var v in e.Vars)
            names = levels.TryGetValue(v, out var l)
                ? names.SelectMany(nm => l.Select(cat => (nm.Length > 0 ? nm + "*" : "") + $"{v.Name}={cat.Label}")).ToList()
                : names.Select(nm => (nm.Length > 0 ? nm + "*" : "") + v.Name).ToList();
        return e.Vars.Count == 0 ? ["Intercept"] : names;
    }

    /// <summary>REML Fisher scoring of the covariance parameters of the linearized model; fixed parameters (the binomial / Poisson scale) keep their values.</summary>
    private static (double[] Theta, Matrix<double> Cov, bool Converged) FitCovariance(List<MixedProcedure.Block> blocks, double[] start, bool[] free, bool[] isVariance, int maxIter, int n, int p)
    {
        int K = start.Length;
        var idx = Enumerable.Range(0, K).Where(k => free[k]).ToArray();
        var theta = (double[])start.Clone();
        var g = MixedProcedure.GlsAt(blocks, theta);
        if (g == null)
        {
            for (int k = 0; k < K; k++) if (free[k] && isVariance[k]) theta[k] = M.Max(theta[k], 0.1); else if (free[k]) theta[k] = 0;
            g = MixedProcedure.GlsAt(blocks, theta) ?? throw new SyntaxException($"{Proc}: the starting covariance matrix is not positive definite.");
        }
        double ll = MixedProcedure.LogLik(g, n, p, true);
        bool conv = idx.Length == 0;
        for (int it = 0; it < maxIter && idx.Length > 0; it++)
        {
            var (score, info) = MixedProcedure.ScoreInfo(blocks, g, K, true);
            var si = Vector<double>.Build.DenseOfEnumerable(idx.Select(k => score[k]));
            var ii = Matrix<double>.Build.Dense(idx.Length, idx.Length, (a, b) => info[idx[a], idx[b]]);
            var step = ii.PseudoInverse() * si;
            double factor = 1;
            bool moved = false;
            for (int h = 0; h < 30; h++, factor /= 2)
            {
                var cand = (double[])theta.Clone();
                for (int a = 0; a < idx.Length; a++)
                {
                    int k = idx[a];
                    cand[k] = theta[k] + factor * step[a];
                    if (isVariance[k] && cand[k] < 0) cand[k] = 0;
                }
                if (free[K - 1] && cand[K - 1] <= 1e-12) cand[K - 1] = theta[K - 1] / 2;
                var gc = MixedProcedure.GlsAt(blocks, cand);
                if (gc == null) continue;
                double llc = MixedProcedure.LogLik(gc, n, p, true);
                if (llc >= ll - 1e-12 * M.Abs(ll))
                {
                    double change = M.Abs(llc - ll);
                    double pchange = idx.Select(k => M.Abs(cand[k] - theta[k]) / M.Max(1, M.Abs(theta[k]))).Max();
                    theta = cand; g = gc; ll = llc; moved = true;
                    if (change < 1e-10 * M.Max(1, M.Abs(ll)) && pchange < 1e-8) conv = true;
                    break;
                }
            }
            if (!moved) { conv = true; break; }
            if (conv) break;
        }
        var cov = Matrix<double>.Build.Dense(K, K);
        if (idx.Length > 0)
        {
            var info = MixedProcedure.ScoreInfo(blocks, g, K, true).Info;
            var inv = Matrix<double>.Build.Dense(idx.Length, idx.Length, (a, b) => info[idx[a], idx[b]]).PseudoInverse();
            for (int a = 0; a < idx.Length; a++) for (int b = 0; b < idx.Length; b++) cov[idx[a], idx[b]] = inv[a, b];
        }
        return (theta, cov, conv);
    }
}
