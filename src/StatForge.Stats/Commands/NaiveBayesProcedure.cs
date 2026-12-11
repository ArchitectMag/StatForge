using StatForge.Core.Data;
using StatForge.Core.Output;
using StatForge.Stats.Syntax;
using static StatForge.Stats.Commands.ProcUtil;
using M = System.Math;

namespace StatForge.Stats.Commands;

/// <summary>
/// NAIVEBAYES: naive Bayes classification. Covariates are discretized into equal-width bins on the training sample,
/// conditional probabilities use Laplace smoothing, and the predictor subset can be chosen by forward selection with
/// the pseudo-BIC criterion.
/// </summary>
public static class NaiveBayesProcedure
{
    public static void RegisterAll() => Session.Register("NAIVEBAYES", "Naive Bayes", Run);

    /// <summary>A coded predictor: a category index per case (−1 = not seen in training) and its number of categories.</summary>
    public sealed record Predictor(string Name, int[] Codes, int Levels);

    /// <summary>Log posterior (unnormalized) of each class for case i using the predictors in <paramref name="set"/>.</summary>
    public static double[] LogScores(int i, IReadOnlyList<Predictor> preds, IEnumerable<int> set, double[] logPrior, double[][][] logCond)
    {
        var s = (double[])logPrior.Clone();
        foreach (int j in set)
        {
            int code = preds[j].Codes[i];
            if (code < 0) continue;
            for (int c = 0; c < s.Length; c++) s[c] += logCond[j][c][code];
        }
        return s;
    }

    public static double[] Posterior(double[] logScores)
    {
        double mx = logScores.Max();
        var e = logScores.Select(x => M.Exp(x - mx)).ToArray();
        double sum = e.Sum();
        return e.Select(x => x / sum).ToArray();
    }

    private static void Run(Session s, Command c, OutputProcedure p)
    {
        const string proc = "NAIVEBAYES";
        var ds = s.Dataset;
        var spec = c.Main.Tokens;
        int by = spec.FindIndex(t => t.Is("BY")), with = spec.FindIndex(t => t.Is("WITH"));
        int firstKw = new[] { by, with }.Where(x => x >= 0).DefaultIfEmpty(spec.Count).Min();
        if (firstKw == 0) throw new SyntaxException($"{proc}: specify the target variable first.");
        var target = ds.Find(spec[0].Text) ?? throw new SyntaxException($"{proc}: the target {spec[0].Text} does not exist.");
        List<Variable> Part(int at)
        {
            if (at < 0) return [];
            int end = new[] { by, with }.Where(x => x > at).DefaultIfEmpty(spec.Count).Min();
            return VarList.Resolve(ds, spec.Skip(at + 1).Take(end - at - 1).ToList());
        }
        var factors = Part(by);
        var covs = Part(with);
        if (c.Sub("EXCEPT") is { } ex && KeyValues.Get(ex, "VARIABLES") is { } exv)
        {
            var drop = VarList.Resolve(ds, exv);
            factors.RemoveAll(drop.Contains);
            covs.RemoveAll(drop.Contains);
        }
        factors.Remove(target);
        covs.Remove(target);
        RequireNumeric(covs, proc);
        if (factors.Count + covs.Count == 0) throw new SyntaxException($"{proc}: specify at least one predictor after BY or WITH.");
        var force = new HashSet<Variable>();
        if (c.Sub("FORCE") is { } fs)
        {
            if (KeyValues.Get(fs, "FACTORS") is { } ff) foreach (var v in VarList.Resolve(ds, ff)) force.Add(v);
            if (KeyValues.Get(fs, "COVARIATES") is { } fc) foreach (var v in VarList.Resolve(ds, fc)) force.Add(v);
        }

        bool includeUser = KeyValues.Word(c.Sub("MISSING"), "USERMISSING") == "INCLUDE";
        bool Miss(Variable v, int r) => v.IsString ? ds.GetString(v)[r].Trim().Length == 0 : includeUser ? double.IsNaN(Num(s, v, r)) : s.IsMissing(v, r);
        var all = s.Groups().SelectMany(g => g.Rows).Distinct().OrderBy(r => r).ToList();
        var predVars = factors.Concat(covs).ToList();
        var valid = all.Where(r => !Miss(target, r)).ToList();
        int n = valid.Count;
        if (n < 2) { p.Warn($"{proc}: there are too few valid cases."); return; }

        // Training sample.
        var ts = c.Sub("TRAININGSAMPLE");
        var training = new HashSet<int>();
        if (KeyValues.Get(ts, "VARIABLE") is { Count: > 0 } tv)
        {
            var tvar = ds.Find(tv[0].Text) ?? throw new SyntaxException($"{proc}: the training sample variable {tv[0].Text} does not exist.");
            foreach (int r in valid) if (!s.IsMissing(tvar, r) && Num(s, tvar, r) > 0) training.Add(r);
        }
        else
        {
            double pct = KeyValues.Number(ts, "PERCENT") ?? 100;
            foreach (int r in valid) if (pct >= 100 || Rand.Shared.NextDouble() * 100 < pct) training.Add(r);
        }
        if (training.Count == 0) { p.Warn($"{proc}: the training sample is empty."); return; }

        int bins = (int)(KeyValues.Number(c.Sub("CRITERIA"), "BINS") ?? 10);
        if (bins < 2) throw new SyntaxException($"{proc}: BINS must be at least 2.");
        var classes = Categories(s, target, valid.Where(training.Contains));
        int J = classes.Count;
        if (J < 2) { p.Warn($"{proc}: the target needs at least two categories in the training sample."); return; }
        var yOf = valid.ToDictionary(r => r, r => classes.FindIndex(k => Equals(KeyOf(k), Key(s, target, r))));

        // Coded predictors over the valid cases (missing or unseen values are skipped in the product).
        var idx = valid.Select((r, i) => (r, i)).ToDictionary(t => t.r, t => t.i);
        var preds = new List<Predictor>();
        foreach (var v in factors)
        {
            var cats = Categories(s, v, valid.Where(training.Contains));
            var keys = cats.Select(KeyOf).ToList();
            preds.Add(new Predictor(v.DisplayName, valid.Select(r => Miss(v, r) ? -1 : keys.FindIndex(k => Equals(k, Key(s, v, r)))).ToArray(), cats.Count));
        }
        foreach (var v in covs)
        {
            var tvals = valid.Where(r => training.Contains(r) && !Miss(v, r)).Select(r => Num(s, v, r)).ToList();
            double lo = tvals.Count > 0 ? tvals.Min() : 0, hi = tvals.Count > 0 ? tvals.Max() : 0;
            double width = (hi - lo) / bins;
            preds.Add(new Predictor(v.DisplayName, valid.Select(r =>
            {
                if (Miss(v, r)) return -1;
                if (width <= 0) return 0;
                return M.Clamp((int)M.Floor((Num(s, v, r) - lo) / width), 0, bins - 1);
            }).ToArray(), width <= 0 ? 1 : bins));
        }

        // Estimates from the training sample.
        var train = valid.Where(training.Contains).Select(r => idx[r]).ToList();
        var test = valid.Where(r => !training.Contains(r)).Select(r => idx[r]).ToList();
        var y = valid.Select(r => yOf[r]).ToArray();
        var nClass = new double[J];
        foreach (int i in train) nClass[y[i]]++;
        var logPrior = nClass.Select(x => M.Log(x / train.Count)).ToArray();
        var logCond = preds.Select(pr =>
        {
            var tab = new double[J][];
            for (int k = 0; k < J; k++) tab[k] = new double[pr.Levels];
            var nk = new double[J];
            foreach (int i in train)
            {
                if (pr.Codes[i] < 0) continue;
                tab[y[i]][pr.Codes[i]]++;
                nk[y[i]]++;
            }
            return tab.Select((row, k) => row.Select(x => M.Log((x + 1) / (nk[k] + pr.Levels))).ToArray()).ToArray();
        }).ToArray();

        double LogLik(IEnumerable<int> set, IEnumerable<int> cases)
        {
            var list = set.ToList();
            double ll = 0;
            foreach (int i in cases)
            {
                var sc = LogScores(i, preds, list, logPrior, logCond);
                double mx = sc.Max();
                ll += sc[y[i]] - (mx + M.Log(sc.Sum(x => M.Exp(x - mx))));
            }
            return ll;
        }
        int Params(IEnumerable<int> set) => (J - 1) + set.Sum(j => J * (preds[j].Levels - 1));

        // Predictor selection.
        var sub = c.Sub("SUBSET");
        bool select = sub == null || !sub.Has("NOSELECTION");
        var forced = Enumerable.Range(0, preds.Count).Where(j => force.Contains(predVars[j])).ToList();
        var chosen = Enumerable.Range(0, preds.Count).ToList();
        var steps = new List<(string Added, double Crit)>();
        if (select)
        {
            bool useTest = KeyValues.Word(sub, "BESTSUBSET") == "TESTDATA";
            if (useTest && test.Count == 0) { p.Warn($"{proc}: BESTSUBSET=TESTDATA needs test cases; PSEUDOBIC is used."); useTest = false; }
            int maxSize = KeyValues.Word(sub, "MAXSIZE") is "" or "AUTO" ? M.Min(50, preds.Count) : (int)(KeyValues.Number(sub, "MAXSIZE") ?? preds.Count);
            int? exact = KeyValues.Number(sub, "EXACTSIZE") is { } es ? (int)es : null;
            maxSize = M.Clamp(exact ?? maxSize, M.Max(1, forced.Count), preds.Count);
            double Crit(List<int> set) => useTest ? -LogLik(set, test) / test.Count : -2 * LogLik(set, train) + Params(set) * M.Log(train.Count);
            var current = forced.ToList();
            var path = new List<(List<int> Set, double Crit)>();
            if (current.Count > 0) path.Add((current.ToList(), Crit(current)));
            while (current.Count < maxSize)
            {
                var best = Enumerable.Range(0, preds.Count).Except(current)
                    .Select(j => (j, ll: LogLik(current.Append(j), train))).OrderByDescending(t => t.ll).First();
                current.Add(best.j);
                double cr = Crit(current);
                path.Add((current.ToList(), cr));
                steps.Add((preds[best.j].Name, cr));
            }
            chosen = exact != null ? path[^1].Set : path.OrderBy(t => t.Crit).ThenBy(t => t.Set.Count).First().Set;
        }

        var predicted = new int[valid.Count];
        var probs = new double[valid.Count][];
        for (int i = 0; i < valid.Count; i++)
        {
            probs[i] = Posterior(LogScores(i, preds, chosen, logPrior, logCond));
            predicted[i] = Array.IndexOf(probs[i], probs[i].Max());
        }

        var print = c.Sub("PRINT");
        bool cps = print == null || print.Has("CPS");
        bool summary = print == null || print.Has("SUMMARY");
        bool classification = print == null || print.Has("CLASSIFICATION");
        if (cps)
        {
            var t = p.Add(new PivotTable("Case Processing Summary"));
            t.Headers("N", "Percent");
            t.AddRow("Training", Cell.Count(train.Count), Cell.Pct(100.0 * train.Count / n));
            if (test.Count > 0) t.AddRow("Test", Cell.Count(test.Count), Cell.Pct(100.0 * test.Count / n));
            t.AddRow("Valid", Cell.Count(n), Cell.Pct(100));
            t.AddRow("Excluded", Cell.Count(all.Count - n), Cell.Empty);
            t.AddRow("Total", Cell.Count(all.Count), Cell.Empty);
        }
        if (summary)
        {
            var t = p.Add(new PivotTable("Model Summary"));
            t.Headers("Value");
            t.AddRow("Target", Cell.Of(target.DisplayName));
            t.AddRow("Predictors Considered", Cell.Count(preds.Count));
            t.AddRow("Predictors Selected", Cell.Of(string.Join(", ", chosen.Select(j => preds[j].Name))));
            t.AddRow("Selection Method", Cell.Of(select ? (KeyValues.Word(sub, "BESTSUBSET") == "TESTDATA" && test.Count > 0 ? "Forward, average log-likelihood of test data" : "Forward, pseudo-BIC") : "None"));
            t.AddRow("Bins for Covariates", Cell.Count(bins));
            t.AddRow("Training Log-Likelihood", Cell.Num(LogLik(chosen, train), 3));
            t.Footnotes.Add("Conditional probabilities use Laplace smoothing; covariates are cut into equal-width bins over their training range.");
            if (steps.Count > 0)
            {
                var st = p.Add(new PivotTable("Predictor Selection Summary"));
                st.CornerLabels.Add("Size");
                st.Headers("Predictor Added", KeyValues.Word(sub, "BESTSUBSET") == "TESTDATA" && test.Count > 0 ? "Test Average −Log-Likelihood" : "Pseudo-BIC");
                int size0 = forced.Count;
                for (int i = 0; i < steps.Count; i++) st.AddRow((size0 + i + 1).ToString(), Cell.Of(steps[i].Added), Cell.Num(steps[i].Crit, 3).WithMarker(chosen.Count == size0 + i + 1 ? "a" : ""));
                st.Footnotes.Add("a. Selected model size.");
            }
        }
        if (classification)
        {
            var ct = p.Add(new PivotTable("Classification") { RowLabelLevels = 2 });
            ct.CornerLabels.Add("Sample");
            ct.CornerLabels.Add("Observed");
            ct.HeaderRow(new HeaderCell("Predicted", J + 1));
            ct.Headers(classes.Select(k => k.Label).Append("Percent Correct").ToArray());
            foreach (var (name, set) in new[] { ("Training", train), ("Test", test) })
            {
                if (set.Count == 0) continue;
                for (int a = 0; a < J; a++)
                {
                    var obs = set.Where(i => y[i] == a).ToList();
                    var cells = Enumerable.Range(0, J).Select(b => Cell.Count(obs.Count(i => predicted[i] == b))).ToList();
                    cells.Add(obs.Count > 0 ? Cell.Pct(100.0 * obs.Count(i => predicted[i] == a) / obs.Count) : Cell.Empty);
                    var row = ct.AddRow([a == 0 ? name : "", classes[a].Label], cells.ToArray());
                    if (a == 0) row.GroupStart = true;
                }
                var over = Enumerable.Range(0, J).Select(b => Cell.Pct(100.0 * set.Count(i => predicted[i] == b) / set.Count)).ToList();
                over.Add(Cell.Pct(100.0 * set.Count(i => predicted[i] == y[i]) / set.Count));
                ct.AddRow(["", "Overall Percent"], over.ToArray());
            }
        }

        if (c.Sub("SAVE") is { } save)
        {
            string NameOf(string key, string stem)
            {
                int at = save.Tokens.FindIndex(t => t.Is(key));
                return at >= 0 && at + 2 < save.Tokens.Count && save.Tokens[at + 1].IsPunct("(") && save.Tokens[at + 2].Kind == TokenKind.Identifier ? save.Tokens[at + 2].Text : KeyValues.FreeName(ds, stem);
            }
            var adds = new List<(Variable V, Column Col)>();
            if (save.Has("PREDVAL"))
            {
                string name = NameOf("PREDVAL", "PredictedValue");
                if (target.IsString)
                {
                    var col = new string[ds.CaseCount];
                    Array.Fill(col, "");
                    for (int i = 0; i < valid.Count; i++) col[valid[i]] = classes[predicted[i]].Str ?? "";
                    adds.Add((new Variable(name, VariableType.String) { Width = target.Width, Label = "Predicted Value" }, new StringColumn(col)));
                }
                else
                {
                    var col = Enumerable.Repeat(double.NaN, ds.CaseCount).ToArray();
                    for (int i = 0; i < valid.Count; i++) col[valid[i]] = classes[predicted[i]].Num;
                    var v = new Variable(name) { Label = "Predicted Value", Decimals = target.Decimals };
                    foreach (var (val, lab) in target.ValueLabels.Numeric) v.ValueLabels.Set(val, lab);
                    adds.Add((v, new NumericColumn(col)));
                }
            }
            if (save.Has("PREDPROB"))
            {
                int at = save.Tokens.FindIndex(t => t.Is("PREDPROB"));
                string stem = at + 2 < save.Tokens.Count && save.Tokens[at + 1].IsPunct("(") && save.Tokens[at + 2].Kind == TokenKind.Identifier ? save.Tokens[at + 2].Text : "PredictedProbability";
                for (int a = 0; a < J && a < 25; a++)
                {
                    var col = Enumerable.Repeat(double.NaN, ds.CaseCount).ToArray();
                    for (int i = 0; i < valid.Count; i++) col[valid[i]] = probs[i][a];
                    adds.Add((new Variable(KeyValues.FreeName(ds, $"{stem}_{a + 1}")) { Label = $"Predicted Probability for {target.DisplayName} = {classes[a].Label}", Decimals = 3 }, new NumericColumn(col)));
                }
            }
            if (adds.Count > 0)
            {
                foreach (var (v, _) in adds) if (ds.Find(v.Name) != null) throw new SyntaxException($"{proc}: the variable {v.Name} already exists.");
                s.Editor.Transform(proc, () => { foreach (var (v, col) in adds) ds.InsertVariable(ds.VariableCount, v, col); });
            }
        }
        if (c.HasSub("OUTFILE")) p.Warn($"{proc}: OUTFILE (model XML) is not supported and was ignored.");
    }
}
