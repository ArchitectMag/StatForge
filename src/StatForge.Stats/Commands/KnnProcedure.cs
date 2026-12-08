using StatForge.Core.Data;
using StatForge.Core.Output;
using StatForge.Stats.Syntax;
using static StatForge.Stats.Commands.ProcUtil;
using M = System.Math;

namespace StatForge.Stats.Commands;

/// <summary>
/// KNN: k-nearest-neighbor classification and prediction. Covariates are rescaled (adjusted normalization on the training
/// sample), factors are one-of-c coded, the number of neighbors can be chosen by V-fold cross-validation and the features
/// by forward selection. Training cases are never their own neighbors.
/// </summary>
public static class KnnProcedure
{
    public static void RegisterAll() => Session.Register("KNN", "Nearest Neighbor Analysis", Run);

    public enum Metric { Euclid, CityBlock }

    /// <summary>A predictor and the columns of the coded design it occupies.</summary>
    public sealed record Feature(string Name, int[] Columns);

    public static double Distance(double[] a, double[] b, IReadOnlyList<int> cols, Metric m)
    {
        double d = 0;
        foreach (int c in cols)
        {
            double e = a[c] - b[c];
            d += m == Metric.Euclid ? e * e : M.Abs(e);
        }
        return m == Metric.Euclid ? M.Sqrt(d) : d;
    }

    /// <summary>The k nearest of <paramref name="pool"/> to case <paramref name="x"/> (never <paramref name="self"/>); ties keep file order.</summary>
    public static (int Index, double Dist)[] Nearest(double[][] X, IReadOnlyList<int> pool, double[] x, int self, int k, IReadOnlyList<int> cols, Metric m) =>
        pool.Where(i => i != self).Select(i => (Index: i, Dist: Distance(X[i], x, cols, m)))
            .OrderBy(t => t.Dist).ThenBy(t => t.Index).Take(k).ToArray();

    /// <summary>Majority vote; a tie goes to the class of the nearest neighbor among the tied classes.</summary>
    public static (int Class, double[] Prob) Vote((int Index, double Dist)[] nb, int[] y, int classes)
    {
        var counts = new double[classes];
        foreach (var (i, _) in nb) counts[y[i]]++;
        double max = counts.Max();
        int cls = nb.Select(t => y[t.Index]).First(c => counts[c] == max);
        return (cls, counts.Select(c => nb.Length > 0 ? c / nb.Length : 0).ToArray());
    }

    public static double Average((int Index, double Dist)[] nb, double[] y, bool median)
    {
        var v = nb.Select(t => y[t.Index]).OrderBy(z => z).ToArray();
        if (v.Length == 0) return double.NaN;
        if (!median) return v.Average();
        return v.Length % 2 == 1 ? v[v.Length / 2] : (v[v.Length / 2 - 1] + v[v.Length / 2]) / 2;
    }

    private sealed record Problem(double[][] X, int[] YClass, double[] YScale, int Classes, bool Categorical, Metric Metric, bool Median);

    /// <summary>Error of predicting <paramref name="eval"/> from neighbors in <paramref name="pool"/>: proportion misclassified or sum of squares.</summary>
    private static double Error(Problem pr, IReadOnlyList<int> pool, IEnumerable<int> eval, int k, IReadOnlyList<int> cols)
    {
        double err = 0;
        int n = 0;
        foreach (int i in eval)
        {
            var nb = Nearest(pr.X, pool, pr.X[i], i, k, cols, pr.Metric);
            if (pr.Categorical) err += Vote(nb, pr.YClass, pr.Classes).Class == pr.YClass[i] ? 0 : 1;
            else { double e = pr.YScale[i] - Average(nb, pr.YScale, pr.Median); err += e * e; }
            n++;
        }
        return pr.Categorical ? (n > 0 ? err / n : 0) : err;
    }

    private static int[] Columns(IEnumerable<Feature> f) => f.SelectMany(x => x.Columns).ToArray();

    private static void Run(Session s, Command c, OutputProcedure p)
    {
        const string proc = "KNN";
        var ds = s.Dataset;
        var spec = c.Main.Tokens;

        // KNN [target[(MLEVEL=x)]] [BY factors] [WITH covariates]; a level may follow any variable.
        Variable? target = null;
        string? targetLevel = null;
        var factors = new List<Variable>();
        var covs = new List<Variable>();
        var levels = new Dictionary<Variable, string>();
        int part = 0;
        for (int i = 0; i < spec.Count; i++)
        {
            var t = spec[i];
            if (t.Is("BY")) { part = 1; continue; }
            if (t.Is("WITH")) { part = 2; continue; }
            if (t.IsPunct("("))
            {
                int close = spec.FindIndex(i, x => x.IsPunct(")"));
                var lv = KeyValues.Word(spec.Skip(i + 1).Take(close - i - 1).ToList(), "MLEVEL");
                if (part == 0 && target != null) targetLevel = lv;
                else if (part == 1 && factors.Count > 0) levels[factors[^1]] = lv;
                i = close < 0 ? spec.Count : close;
                continue;
            }
            if (t.Kind != TokenKind.Identifier) continue;
            int pos = i;
            var vars = VarList.Resolve(ds, spec, ref pos);
            if (vars.Count == 0) throw new SyntaxException($"{proc}: variable {t.Text} does not exist.");
            if (part == 0)
            {
                if (target != null || vars.Count > 1) throw new SyntaxException($"{proc}: specify at most one target variable before BY / WITH.");
                target = vars[0];
            }
            else if (part == 1) factors.AddRange(vars);
            else covs.AddRange(vars);
            i = pos - 1;
        }
        if (c.Sub("EXCEPT") is { } ex && KeyValues.Get(ex, "VARIABLES") is { } exv)
        {
            var drop = VarList.Resolve(ds, exv);
            factors.RemoveAll(drop.Contains);
            covs.RemoveAll(drop.Contains);
        }
        if (factors.Count + covs.Count == 0) throw new SyntaxException($"{proc}: specify at least one feature after BY or WITH.");
        RequireNumeric(covs, proc);
        bool categorical = target != null && (target.IsString || (targetLevel ?? (target.Measure == MeasureLevel.Scale ? "S" : "N")) is "N" or "O");

        var crit = c.Sub("CRITERIA");
        var model = c.Sub("MODEL");
        Metric metric = KeyValues.Word(model, "METRIC") == "CITYBLOCK" ? Metric.CityBlock : Metric.Euclid;
        bool median = KeyValues.Word(crit, "PREDICTED") == "MEDIAN";
        bool rescale = KeyValues.Word(c.Sub("RESCALE"), "COVARIATE") != "NONE";
        if (KeyValues.Word(crit, "WEIGHTFEATURES") == "YES") p.Warn($"{proc}: WEIGHTFEATURES=YES is not supported; features are weighted equally.");
        var nbSpec = KeyValues.Get(model, "NEIGHBORS");
        bool autoK = nbSpec is { Count: > 0 } && nbSpec[0].Is("AUTO");
        var nbInner = KeyValues.Inner(nbSpec);
        int kFixed = (int)(KeyValues.Number(nbInner, "K") ?? 3);
        int kMin = (int)(KeyValues.Number(nbInner, "KMIN") ?? 3), kMax = (int)(KeyValues.Number(nbInner, "KMAX") ?? 5);
        var featSpec = KeyValues.Get(model, "FEATURES");
        bool autoFeatures = featSpec is { Count: > 0 } && featSpec[0].Is("AUTO");
        var forced = autoFeatures && KeyValues.Get(KeyValues.Inner(featSpec), "FORCE") is { } fv ? VarList.Resolve(ds, fv) : [];
        bool userMissingValid = KeyValues.Word(c.Sub("MISSING"), "USERMISSING") == "INCLUDE";
        if (target == null && (autoK || autoFeatures)) { p.Warn($"{proc}: automatic k or feature selection needs a target; the fixed settings are used."); autoK = autoFeatures = false; }

        bool Miss(Variable v, int r) => v.IsString ? ds.GetString(v)[r].Trim().Length == 0 : userMissingValid ? double.IsNaN(Num(s, v, r)) : s.IsMissing(v, r);
        var all = s.Groups().SelectMany(g => g.Rows).Distinct().OrderBy(r => r).ToList();
        var preds = factors.Concat(covs).ToList();
        var scoring = all.Where(r => preds.All(v => !Miss(v, r))).ToList();
        var valid = scoring.Where(r => target == null || !Miss(target, r)).ToList();
        if (valid.Count < 2) { p.Warn($"{proc}: there are too few valid cases."); return; }

        // Partition: a variable (positive = training) or random percentages.
        var partSub = c.Sub("PARTITION");
        var training = new HashSet<int>();
        if (KeyValues.Get(partSub, "VARIABLE") is { Count: > 0 } pv)
        {
            var pvar = ds.Find(pv[0].Text) ?? throw new SyntaxException($"{proc}: the partition variable {pv[0].Text} does not exist.");
            foreach (int r in valid) if (Num(s, pvar, r) > 0) training.Add(r);
        }
        else
        {
            double tr = KeyValues.Number(partSub, "TRAINING") ?? (partSub == null ? 70 : 100), ho = KeyValues.Number(partSub, "HOLDOUT") ?? (partSub == null ? 30 : 0);
            if (tr + ho <= 0) throw new SyntaxException($"{proc}: the partition percentages must sum to more than zero.");
            foreach (int r in valid) if (ho <= 0 || Rand.Shared.NextDouble() < tr / (tr + ho)) training.Add(r);
        }
        if (training.Count < 1) { p.Warn($"{proc}: the training sample is empty."); return; }

        // Coded design over the scoring rows: rescaled covariates, one-of-c factors.
        var index = scoring.Select((r, i) => (r, i)).ToDictionary(t => t.r, t => t.i);
        var features = new List<Feature>();
        var columns = new List<double[]>();
        foreach (var v in factors)
        {
            var cats = Categories(s, v, valid.Where(training.Contains));
            var cols = new List<int>();
            foreach (var cat in cats)
            {
                cols.Add(columns.Count);
                var key = KeyOf(cat);
                columns.Add(scoring.Select(r => Equals(Key(s, v, r), key) ? 1.0 : 0.0).ToArray());
            }
            features.Add(new Feature(v.DisplayName, cols.ToArray()));
        }
        var scaling = new List<(Variable V, double Min, double Max)>();
        foreach (var v in covs)
        {
            var tv = valid.Where(training.Contains).Select(r => Num(s, v, r)).ToList();
            double mn = tv.Min(), mx = tv.Max();
            scaling.Add((v, mn, mx));
            features.Add(new Feature(v.DisplayName, [columns.Count]));
            columns.Add(scoring.Select(r => !rescale || mx == mn ? (rescale ? 0 : Num(s, v, r)) : 2 * (Num(s, v, r) - mn) / (mx - mn) - 1).ToArray());
        }
        var X = Enumerable.Range(0, scoring.Count).Select(i => columns.Select(col => col[i]).ToArray()).ToArray();

        // Target coding.
        List<Category> classes = target != null && categorical ? Categories(s, target, valid) : [];
        var yClass = new int[scoring.Count];
        var yScale = new double[scoring.Count];
        if (target != null)
            for (int i = 0; i < scoring.Count; i++)
            {
                int r = scoring[i];
                if (Miss(target, r)) { yClass[i] = -1; yScale[i] = double.NaN; continue; }
                if (categorical) yClass[i] = classes.FindIndex(cat => Equals(KeyOf(cat), Key(s, target, r)));
                else yScale[i] = Num(s, target, r);
            }
        var pr = new Problem(X, yClass, yScale, classes.Count, categorical, metric, median);
        var trainIdx = valid.Where(training.Contains).Select(r => index[r]).ToList();
        var holdIdx = valid.Where(r => !training.Contains(r)).Select(r => index[r]).ToList();

        // Cross-validation folds over the training sample (used to choose k).
        var cv = c.Sub("CROSSVALIDATION");
        int folds = (int)(KeyValues.Number(cv, "FOLDS") ?? 10);
        var foldOf = new Dictionary<int, int>();
        if (KeyValues.Get(cv, "VARIABLE") is { Count: > 0 } fvar)
        {
            var fv2 = ds.Find(fvar[0].Text) ?? throw new SyntaxException($"{proc}: the fold variable {fvar[0].Text} does not exist.");
            var keys = trainIdx.Select(i => Num(s, fv2, scoring[i])).Distinct().OrderBy(x => x).ToList();
            foreach (int i in trainIdx) foldOf[i] = keys.IndexOf(Num(s, fv2, scoring[i])) + 1;
            folds = keys.Count;
        }
        else
        {
            var order = trainIdx.OrderBy(_ => Rand.Shared.Next()).ToList();
            for (int j = 0; j < order.Count; j++) foldOf[order[j]] = j % M.Max(1, folds) + 1;
        }

        int k = M.Max(1, kFixed);
        var selected = features.ToList();
        var kErrors = new List<(int K, double Err)>();
        var featureSteps = new List<(int K, string Name, double Err)>();
        if (target != null && (autoK || autoFeatures))
        {
            if (kMin < 1 || kMax < kMin) throw new SyntaxException($"{proc}: KMIN and KMAX must satisfy 1 <= KMIN <= KMAX.");
            var ks = autoK ? Enumerable.Range(kMin, kMax - kMin + 1).ToList() : [k];
            double best = double.PositiveInfinity;
            foreach (int kk in ks)
            {
                List<Feature> chosen;
                double err;
                if (autoFeatures)
                {
                    (chosen, err, var steps) = SelectFeatures(pr, trainIdx, kk, features, forced.Select(v => v.DisplayName).ToHashSet(), crit);
                    if (!autoK || err < best) { featureSteps = steps.Select(t => (kk, t.Name, t.Err)).ToList(); }
                }
                else
                {
                    chosen = features;
                    var cols = Columns(chosen);
                    err = 0;
                    if (folds < 2) err = Error(pr, trainIdx, trainIdx, kk, cols);
                    else
                        for (int f = 1; f <= folds; f++)
                        {
                            var test = trainIdx.Where(i => foldOf[i] == f).ToList();
                            var pool = trainIdx.Where(i => foldOf[i] != f).ToList();
                            if (test.Count > 0 && pool.Count > 0) err += Error(pr, pool, test, kk, cols) * (categorical ? test.Count : 1);
                        }
                    if (categorical && folds >= 2) err /= trainIdx.Count;
                }
                kErrors.Add((kk, err));
                if (err < best) { best = err; k = kk; selected = chosen; }
            }
        }
        var selCols = Columns(selected);

        // Predictions for every scoring case: training cases use the other training cases.
        var predClass = new int[scoring.Count];
        var predProb = new double[scoring.Count][];
        var predScale = new double[scoring.Count];
        var nearest = new (int Index, double Dist)[scoring.Count][];
        for (int i = 0; i < scoring.Count; i++)
        {
            nearest[i] = Nearest(X, trainIdx, X[i], i, k, selCols, metric);
            if (target == null) continue;
            if (categorical) (predClass[i], predProb[i]) = Vote(nearest[i], yClass, classes.Count);
            else predScale[i] = Average(nearest[i], yScale, median);
        }

        // Case processing summary.
        var cps = p.Add(new PivotTable("Case Processing Summary") { RowLabelLevels = 2 });
        cps.Headers("N", "Percent");
        double nValid = valid.Count;
        cps.AddRow(["Sample", "Training"], Cell.Count(trainIdx.Count), Cell.Pct(100 * trainIdx.Count / nValid));
        cps.AddRow(["", "Holdout"], Cell.Count(holdIdx.Count), Cell.Pct(100 * holdIdx.Count / nValid));
        cps.AddRow(["Valid", ""], Cell.Count(nValid), Cell.Pct(100));
        cps.AddRow(["Excluded", ""], Cell.Count(all.Count - valid.Count), Cell.Empty);
        cps.AddRow(["Total", ""], Cell.Count(all.Count), Cell.Empty);

        var ms = p.Add(new PivotTable("Model Summary"));
        ms.Headers("Value");
        ms.AddRow("Target", Cell.Of(target?.DisplayName ?? "None"));
        ms.AddRow("Number of Nearest Neighbors (k)", Cell.Count(k));
        ms.AddRow("Distance Computation", Cell.Of(metric == Metric.Euclid ? "Euclidean Metric" : "City Block Metric"));
        ms.AddRow("Rescaling of Covariates", Cell.Of(rescale ? "Adjusted Normalized" : "None"));
        ms.AddRow("Features", Cell.Of(string.Join(", ", selected.Select(f => f.Name))));
        if (target != null && !categorical) ms.AddRow("Prediction", Cell.Of(median ? "Median of Nearest Neighbors" : "Mean of Nearest Neighbors"));
        if (target != null)
        {
            double Err(List<int> idx) => idx.Count == 0 ? double.NaN : categorical
                ? 100.0 * idx.Count(i => predClass[i] != yClass[i]) / idx.Count
                : idx.Sum(i => (yScale[i] - predScale[i]) * (yScale[i] - predScale[i]));
            string label = categorical ? "Percent Incorrect" : "Sum of Squares Error";
            ms.AddRow($"Training {label}", Cell.Num(Err(trainIdx), categorical ? 1 : 3));
            if (holdIdx.Count > 0) ms.AddRow($"Holdout {label}", Cell.Num(Err(holdIdx), categorical ? 1 : 3));
        }
        ms.Footnotes.Add("Training cases are not counted as their own neighbors.");

        if (kErrors.Count > 1 || (autoK && kErrors.Count > 0))
        {
            var ke = p.Add(new PivotTable("Error Summary for k Selection"));
            ke.CornerLabels.Add("k");
            ke.Headers(categorical ? "Error Rate" : "Sum of Squares Error");
            foreach (var (kk, e) in kErrors) ke.AddRow(kk.ToString(), Cell.Num(e, 4).WithMarker(kk == k ? "a" : ""));
            ke.Footnotes.Add($"a. Selected k. {(autoFeatures ? "Errors are those of the features selected for each k on the training sample." : folds >= 2 ? $"Errors are from {folds}-fold cross-validation on the training sample." : "Errors are on the training sample.")}");
        }
        if (featureSteps.Count > 0)
        {
            var fs = p.Add(new PivotTable("Feature Selection"));
            fs.CornerLabels.Add("Step");
            fs.Headers("Feature Added", categorical ? "Error Rate" : "Sum of Squares Error");
            for (int i = 0; i < featureSteps.Count; i++) fs.AddRow((i + 1).ToString(), Cell.Of(featureSteps[i].Name), Cell.Num(featureSteps[i].Err, 4));
            fs.Footnotes.Add($"Forward selection with k = {k}; errors are on the training sample.");
        }

        if (target != null && categorical)
        {
            var ct = p.Add(new PivotTable("Classification Table") { RowLabelLevels = 2 });
            ct.CornerLabels.Add("Partition");
            ct.CornerLabels.Add("Observed");
            ct.HeaderRow(new HeaderCell("Predicted", classes.Count + 1));
            ct.Headers(classes.Select(x => x.Label).Append("Percent Correct").ToArray());
            foreach (var (name, idx) in new[] { ("Training", trainIdx), ("Holdout", holdIdx) })
            {
                if (idx.Count == 0) continue;
                for (int a = 0; a < classes.Count; a++)
                {
                    var obs = idx.Where(i => yClass[i] == a).ToList();
                    var cells = Enumerable.Range(0, classes.Count).Select(b => Cell.Count(obs.Count(i => predClass[i] == b))).ToList();
                    cells.Add(obs.Count > 0 ? Cell.Pct(100.0 * obs.Count(i => predClass[i] == a) / obs.Count) : Cell.Empty);
                    var row = ct.AddRow([a == 0 ? name : "", classes[a].Label], cells.ToArray());
                    if (a == 0) row.GroupStart = true;
                }
                var over = Enumerable.Range(0, classes.Count).Select(b => Cell.Pct(100.0 * idx.Count(i => predClass[i] == b) / idx.Count)).ToList();
                over.Add(Cell.Pct(100.0 * idx.Count(i => predClass[i] == yClass[i]) / idx.Count));
                ct.AddRow(["", "Overall Percent"], over.ToArray());
            }
        }

        // Focal cases: their nearest neighbors and distances.
        if (KeyValues.Get(c.Sub("FOCALCASES"), "VARIABLE") is { Count: > 0 } fcv)
        {
            var focal = ds.Find(fcv[0].Text) ?? throw new SyntaxException($"{proc}: the focal case variable {fcv[0].Text} does not exist.");
            Variable? labels = KeyValues.Get(c.Sub("CASELABELS"), "VARIABLE") is { Count: > 0 } lv ? ds.Find(lv[0].Text) : null;
            string CaseName(int r) => labels == null ? (r + 1).ToString() : labels.IsString ? ds.GetString(labels)[r].TrimEnd() : Session.FormatValue(labels, Num(s, labels, r));
            var peers = p.Add(new PivotTable("Peers"));
            peers.CornerLabels.Add("Focal Case");
            peers.HeaderRow(new HeaderCell("Nearest Neighbors", k), new HeaderCell("Nearest Distances", k));
            peers.Headers(Enumerable.Range(1, k).Select(j => j.ToString()).Concat(Enumerable.Range(1, k).Select(j => j.ToString())).ToArray());
            foreach (int r in scoring.Where(r => !s.IsMissing(focal, r) && Num(s, focal, r) != 0))
            {
                var nb = nearest[index[r]];
                peers.AddRow(CaseName(r), nb.Select(t => Cell.Of(CaseName(scoring[t.Index])))
                    .Concat(Enumerable.Repeat(Cell.Empty, k - nb.Length))
                    .Concat(nb.Select(t => Cell.Num(t.Dist, 3))).Concat(Enumerable.Repeat(Cell.Empty, k - nb.Length)).ToArray());
            }
        }

        // SAVE PREDVAL[(name)] PREDPROB PARTITION FOLD.
        if (c.Sub("SAVE") is { } save)
        {
            string NameOf(string key, string stem)
            {
                int at = save.Tokens.FindIndex(t => t.Is(key));
                return at >= 0 && at + 2 < save.Tokens.Count && save.Tokens[at + 1].IsPunct("(") ? save.Tokens[at + 2].Text : KeyValues.FreeName(ds, stem);
            }
            var adds = new List<(Variable V, Column Col)>();
            if (save.Has("PREDVAL") && target != null)
            {
                string name = NameOf("PREDVAL", "KNN_PredictedValue");
                if (categorical && target.IsString)
                {
                    var col = new string[ds.CaseCount];
                    Array.Fill(col, "");
                    for (int i = 0; i < scoring.Count; i++) col[scoring[i]] = classes[predClass[i]].Str ?? "";
                    adds.Add((new Variable(name, VariableType.String) { Width = target.Width, Label = "Predicted Value" }, new StringColumn(col)));
                }
                else
                {
                    var col = Enumerable.Repeat(double.NaN, ds.CaseCount).ToArray();
                    for (int i = 0; i < scoring.Count; i++) col[scoring[i]] = categorical ? classes[predClass[i]].Num : predScale[i];
                    var v = new Variable(name) { Label = "Predicted Value", Decimals = categorical ? target.Decimals : target.Decimals + 2 };
                    if (categorical) foreach (var (val, lab) in target.ValueLabels.Numeric) v.ValueLabels.Set(val, lab);
                    adds.Add((v, new NumericColumn(col)));
                }
            }
            if (save.Has("PREDPROB") && target != null && categorical)
                for (int a = 0; a < classes.Count && a < 25; a++)
                {
                    var col = Enumerable.Repeat(double.NaN, ds.CaseCount).ToArray();
                    for (int i = 0; i < scoring.Count; i++) col[scoring[i]] = predProb[i][a];
                    adds.Add((new Variable(KeyValues.FreeName(ds, $"KNN_PredictedProbability_{a + 1}")) { Label = $"Predicted Probability for {target.DisplayName} = {classes[a].Label}", Decimals = 3 }, new NumericColumn(col)));
                }
            if (save.Has("PARTITION"))
            {
                var col = Enumerable.Repeat(double.NaN, ds.CaseCount).ToArray();
                foreach (int r in valid) col[r] = training.Contains(r) ? 1 : 0;
                var v = new Variable(NameOf("PARTITION", "KNN_Partition")) { Label = "Partition", Decimals = 0 };
                v.ValueLabels.Set(1, "Training");
                v.ValueLabels.Set(0, "Holdout");
                adds.Add((v, new NumericColumn(col)));
            }
            if (save.Has("FOLD"))
            {
                var col = Enumerable.Repeat(double.NaN, ds.CaseCount).ToArray();
                foreach (var (i, f) in foldOf) col[scoring[i]] = f;
                adds.Add((new Variable(NameOf("FOLD", "KNN_Fold")) { Label = "Cross-validation Fold", Decimals = 0 }, new NumericColumn(col)));
            }
            if (adds.Count > 0)
            {
                foreach (var (v, _) in adds) if (ds.Find(v.Name) != null) throw new SyntaxException($"{proc}: the variable {v.Name} already exists.");
                s.Editor.Transform(proc, () => { foreach (var (v, col) in adds) ds.InsertVariable(ds.VariableCount, v, col); });
            }
        }
        if (c.HasSub("OUTFILE")) p.Warn($"{proc}: OUTFILE (model XML) is not supported and was ignored.");
    }

    /// <summary>Forward selection on the training sample: add the feature that lowers the error most.</summary>
    private static (List<Feature> Chosen, double Err, List<(string Name, double Err)> Steps) SelectFeatures(
        Problem pr, List<int> train, int k, List<Feature> features, HashSet<string> forced, Subcommand? crit)
    {
        var chosen = features.Where(f => forced.Contains(f.Name)).ToList();
        var nf = KeyValues.Get(crit, "NUMFEATURES");
        int max = M.Min(20, features.Count);
        double minChange = double.NaN;
        if (nf is { Count: > 0 } && nf[0].Is("FIXED")) max = (int)(KeyValues.Number(KeyValues.Inner(nf), "N") ?? KeyValues.Inner(nf).FirstOrDefault(t => t.Kind == TokenKind.Number).Number);
        else if (nf is { Count: > 0 } && nf[0].Is("ERRORRATIO")) { max = features.Count; minChange = KeyValues.Number(KeyValues.Inner(nf), "MINCHANGE") ?? 0.01; }
        max = M.Clamp(max, M.Max(1, chosen.Count), features.Count);
        var steps = new List<(string, double)>();
        double err = chosen.Count > 0 ? Error(pr, train, train, k, Columns(chosen)) : double.PositiveInfinity;
        while (chosen.Count < max)
        {
            var (best, bestErr) = features.Except(chosen)
                .Select(f => (f, e: Error(pr, train, train, k, Columns(chosen.Append(f)))))
                .OrderBy(t => t.e).First();
            if (!double.IsNaN(minChange) && chosen.Count > 0 && (err - bestErr) / M.Max(err, 1e-300) < minChange) break;
            chosen.Add(best);
            err = bestErr;
            steps.Add((best.Name, err));
        }
        return (chosen, err, steps);
    }
}
