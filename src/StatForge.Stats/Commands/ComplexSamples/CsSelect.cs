using System.Globalization;
using System.Text;
using StatForge.Core.Data;
using StatForge.Core.Output;
using StatForge.Stats.Syntax;

namespace StatForge.Stats.Commands.ComplexSamples;

/// <summary>
/// CSSELECT: draws a sample from the active dataset (the sampling frame) according to the sample design of a plan file, stage by
/// stage, and writes the stagewise inclusion probabilities, cumulative weights, final sample weights and requested stage variables.
/// </summary>
internal static class CsSelect
{
    private const string Proc = "CSSELECT";

    private sealed class Unit
    {
        public List<int> Rows = [];
        public double Mos;
        public int Hits;
        public double Prob;
    }

    public static void Run(Session s, Command c, OutputProcedure p)
    {
        var ds = s.Dataset;
        var plan = CsUtil.LoadPlan(s, c, Proc);
        if (!plan.HasSample) throw new SyntaxException($"{Proc}: the plan file contains no sample design.");
        foreach (var sub in c.Subcommands.GroupBy(x => x.Name.ToUpperInvariant()))
            if (sub.Count() > 1) throw new SyntaxException($"{Proc}: the {sub.Key} subcommand may be specified only once.");
        if (s.IsWeighted || s.Split != SplitMode.None) p.Warn($"{Proc}: WEIGHT and SPLIT FILE settings are ignored.");

        // ---- options
        var crit = c.Sub("CRITERIA");
        var stageList = KeyValues.Get(crit, "STAGES")?.Where(t => t.Kind == TokenKind.Number).Select(t => (int)t.Number).ToList() ?? [];
        if (stageList.Count == 0) stageList = Enumerable.Range(1, plan.SampleStages.Count).ToList();
        for (int i = 0; i < stageList.Count; i++)
        {
            if (stageList[i] < 1 || stageList[i] > plan.SampleStages.Count) throw new SyntaxException($"{Proc}: stage {stageList[i]} is not defined in the plan file.");
            if (i > 0 && stageList[i] != stageList[i - 1] + 1) throw new SyntaxException($"{Proc}: the stages on STAGES must be consecutive.");
        }
        var seedTok = KeyValues.Get(crit, "SEED");
        Random rng;
        string seedText;
        if (seedTok is { Count: > 0 } && seedTok[0].Kind == TokenKind.Number)
        {
            if (seedTok[0].Number < 1 || seedTok[0].Number != System.Math.Floor(seedTok[0].Number)) throw new SyntaxException($"{Proc}: SEED must be a positive integer.");
            rng = new Random((int)(seedTok[0].Number % int.MaxValue));
            seedText = seedTok[0].Number.ToString("0", CultureInfo.InvariantCulture);
        }
        else
        {
            int seed = Random.Shared.Next(1, int.MaxValue);
            rng = new Random(seed);
            seedText = seed.ToString(CultureInfo.InvariantCulture) + " (random)";
        }
        bool includeUser = c.Sub("CLASSMISSING")?.Has("INCLUDE") == true;
        bool renameVars = c.Sub("DATA")?.Has("RENAMEVARS") == true;
        var sf = c.Sub("SAMPLEFILE");
        string? outFile = null, outDataset = null;
        if (sf != null)
        {
            var o = KeyValues.Get(sf, "OUTFILE");
            if (o is not { Count: > 0 }) throw new SyntaxException($"{Proc}: SAMPLEFILE needs OUTFILE='file' or a dataset name.");
            if (o[0].Kind == TokenKind.String) outFile = s.ResolvePath(o[0].Text);
            else outDataset = o[0].Text;
        }
        var stages = stageList.Select(k => plan.SampleStages[k - 1]).ToList();
        if (stages.Any(x => x.Method is "simple_chromy" or "pps_chromy"))
            throw new SyntaxException($"{Proc}: Chromy sequential selection is not supported yet. Use SIMPLE_SYSTEMATIC or PPS_SYSTEMATIC instead.");
        bool wr = stages.Any(x => x.IsWr);
        if (wr && sf == null) throw new SyntaxException($"{Proc}: the plan specifies sampling with replacement, so the sample must be written with /SAMPLEFILE.");
        if (c.HasSub("JOINTPROB") && !stages.Any(x => x.Method is "pps_wor" or "pps_brewer" or "pps_murthy" or "pps_sampford"))
            p.Warn($"{Proc}: JOINTPROB applies only to PPS without-replacement methods and was ignored.");
        var print = c.Sub("PRINT");
        bool printSel = print == null || print.Has("SELECTION");
        bool printCps = print?.Has("CPS") == true;

        // ---- input variables
        Variable Need(string name, string role) => ds.Find(name) ?? throw new SyntaxException($"{Proc}: the {role} variable {name} does not exist in the active dataset.");
        var classVars = new List<Variable>();
        var measureVars = new List<Variable>();
        int first = stageList[0];
        for (int k = 1; k <= stageList[^1]; k++)
        {
            var st = plan.SampleStages[k - 1];
            classVars.AddRange(st.Strata.Select(n => Need(n, "stratification")));
            classVars.AddRange(st.Clusters.Select(n => Need(n, "cluster")));
            if (k < first) continue;
            if (st.MosVariable != null && st.HasMos && !st.MosFromData) measureVars.Add(Need(st.MosVariable, "measure of size"));
            foreach (var v in new[] { st.Size, st.Rate })
            {
                if (v?.Variable != null) measureVars.Add(Need(v.Variable, "sample size or rate"));
                if (v?.IsMatrix == true) classVars.AddRange(v.MatrixVars.Select(n => Need(n, "matrix")));
            }
        }
        classVars = classVars.Distinct().ToList();
        Variable? prevWeight = null;
        if (first == 1 && plan.PreviousWeight != null) measureVars.Add(prevWeight = Need(plan.PreviousWeight, "previous weight"));
        if (first > 1)
        {
            var cw = plan.SampleStages[first - 2].CumWeightVar;
            prevWeight = ds.Find(cw) ?? throw new SyntaxException($"{Proc}: stage {first} is executed alone, so the active dataset must contain the cumulative weights of stage {first - 1} ({cw}).");
            measureVars.Add(prevWeight);
        }
        foreach (var v in measureVars) if (!v.IsNumeric) throw new SyntaxException($"{Proc}: {v.Name} must be numeric.");

        // ---- frame
        var frame = new List<int>();
        int excluded = 0;
        for (int r = 0; r < ds.CaseCount; r++)
        {
            if (!s.IsSelected(r)) { excluded++; continue; }
            bool ok = true;
            foreach (var v in classVars)
            {
                if (v.IsNumeric) { double d = ds.GetNumeric(v)[r]; ok = !double.IsNaN(d) && (includeUser || !v.Missing.IsUserMissing(d)); }
                else ok = includeUser || !v.Missing.IsUserMissing(ds.GetString(v)[r]);
                if (!ok) break;
            }
            if (ok) foreach (var v in measureVars) { double d = ds.GetNumeric(v)[r]; if (double.IsNaN(d) || v.Missing.IsUserMissing(d)) { ok = false; break; } }
            if (ok) frame.Add(r); else excluded++;
        }
        if (frame.Count == 0) throw new SyntaxException($"{Proc}: no cases in the sampling frame have valid values for the plan variables.");

        // ---- selection, stage by stage
        int nStages = stages.Count;
        var cum = new Dictionary<int, double>();
        foreach (int r in frame) cum[r] = prevWeight == null ? 1 : ds.GetNumeric(prevWeight)[r];
        var stageVals = stages.Select(_ => new Dictionary<int, (double Prob, double N, double n, double Cum)>()).ToList();
        var hits = new Dictionary<int, int>(); // final-stage hits (WR)
        var current = frame;
        var selTable = new List<(int Stage, string Stratum, int N, int Requested, int Selected)>();
        var notes = new List<string>();
        for (int si = 0; si < nStages; si++)
        {
            var st = stages[si];
            int k = st.Number;
            // Strata nest within all design variables of earlier stages.
            var keyVars = new List<Variable>();
            for (int j = 1; j < k; j++)
            {
                keyVars.AddRange(plan.SampleStages[j - 1].Strata.Select(n => ds.Find(n)!));
                keyVars.AddRange(plan.SampleStages[j - 1].Clusters.Select(n => ds.Find(n)!));
            }
            keyVars.AddRange(st.Strata.Select(n => ds.Find(n)!));
            var clusters = st.Clusters.Select(n => ds.Find(n)!).ToList();
            var next = new List<int>();
            foreach (var stratum in current.GroupBy(r => string.Join("\u0001", keyVars.Select(v => s.StringValue(v, r)))))
            {
                var units = new List<Unit>();
                var byKey = new Dictionary<string, Unit>(StringComparer.Ordinal);
                foreach (int r in stratum)
                {
                    string key = clusters.Count == 0 ? r.ToString(CultureInfo.InvariantCulture) : string.Join("\u0001", clusters.Select(v => s.StringValue(v, r)));
                    if (!byKey.TryGetValue(key, out var u)) { byKey[key] = u = new Unit(); units.Add(u); }
                    u.Rows.Add(r);
                }
                int r0 = stratum.First();
                int bigN = units.Count;
                // Measure of size.
                if (st.IsPps)
                {
                    foreach (var u in units)
                    {
                        u.Mos = st.MosFromData ? u.Rows.Count : ds.GetNumeric(ds.Find(st.MosVariable!)!)[u.Rows[0]];
                        if (st.MosMin is { } mn) u.Mos = System.Math.Max(u.Mos, mn);
                        if (st.MosMax is { } mx) u.Mos = System.Math.Min(u.Mos, mx);
                        if (!(u.Mos > 0)) throw new SyntaxException($"{Proc}: measures of size must be positive.");
                    }
                }
                // Sample size.
                int n;
                if (st.Method is "pps_brewer" or "pps_murthy") n = 2;
                else if (st.Size != null) n = (int)System.Math.Round(SpecValue(s, st.Size, r0, "size"));
                else
                {
                    double rate = SpecValue(s, st.Rate!, r0, "rate");
                    if (!(rate > 0 && rate <= 1)) throw new SyntaxException($"{Proc}: sampling rates must be in (0, 1].");
                    n = (int)System.Math.Round(rate * bigN, MidpointRounding.AwayFromZero);
                    if (st.MinSize is { } mn) n = System.Math.Max(n, (int)mn);
                    if (st.MaxSize is { } mx) n = System.Math.Min(n, (int)mx);
                }
                int requested = n;
                if (!st.IsWr && n > bigN)
                {
                    notes.Add($"Stage {k}: the requested sample size exceeds the number of units in a stratum; all {bigN} units were selected.");
                    n = bigN;
                }
                Select(st, units, n, rng);
                int selected = units.Sum(u => u.Hits);
                selTable.Add((k, string.Join(", ", keyVars.Skip(keyVars.Count - st.Strata.Count).Select(v => s.StringValue(v, r0))), bigN, requested, selected));
                foreach (var u in units.Where(u => u.Hits > 0))
                    foreach (int r in u.Rows)
                    {
                        cum[r] *= 1 / u.Prob;
                        stageVals[si][r] = (u.Prob, bigN, n, cum[r]);
                        if (si == nStages - 1) hits[r] = u.Hits;
                        next.Add(r);
                    }
            }
            current = next.OrderBy(r => r).ToList();
        }

        // ---- new variables
        var newVars = new List<(string Name, string Label, Func<int, double> Value)>();
        for (int si = 0; si < nStages; si++)
        {
            var st = stages[si];
            var vals = stageVals[si];
            int k = st.Number;
            newVars.Add((st.IncProbVar, $"Inclusion Probability for Stage {k}", r => vals[r].Prob));
            newVars.Add((st.CumWeightVar, $"Cumulative Sampling Weight for Stage {k}", r => vals[r].Cum));
            if (st.PopSizeVar != null) newVars.Add((st.PopSizeVar, $"Population Size for Stage {k}", r => vals[r].N));
            if (st.SampSizeVar != null) newVars.Add((st.SampSizeVar, $"Sample Size for Stage {k}", r => vals[r].n));
            if (st.RateVar != null) newVars.Add((st.RateVar, $"Sampling Rate for Stage {k}", r => vals[r].n / vals[r].N));
            if (st.WeightVar != null) newVars.Add((st.WeightVar, $"Sample Weight for Stage {k}", r => 1 / vals[r].Prob));
        }
        newVars.Add((plan.SampleWeight, "Final Sampling Weight", r => cum[r]));
        var indexStage = stages[^1].IsWr ? stages[^1] : null;

        var selectedRows = current;
        if (sf == null)
        {
            // Active dataset: all cases stay; unselected cases get system-missing values.
            var cols = newVars.Select(nv => (nv, new NumericColumn(ds.CaseCount))).ToList();
            foreach (var (nv, col) in cols) foreach (int r in selectedRows) col[r] = nv.Value(r);
            var conflicts = newVars.Where(nv => ds.Find(nv.Name) != null).Select(nv => nv.Name).ToList();
            if (conflicts.Count > 0 && !renameVars)
                throw new SyntaxException($"{Proc}: the variable(s) {string.Join(", ", conflicts)} already exist. Use /DATA RENAMEVARS to rename the existing variables.");
            s.Editor.Transform(Proc, () =>
            {
                foreach (var name in conflicts)
                {
                    var old = ds.Find(name)!;
                    string nn = KeyValues.FreeName(ds, name);
                    ds.RenameVariable(old, nn);
                    p.Warn($"{Proc}: the existing variable {name} was renamed to {nn}.");
                }
                foreach (var (nv, col) in cols)
                    ds.InsertVariable(ds.VariableCount, new Variable(nv.Name) { Label = nv.Label, Decimals = Decimals(nv.Name, plan) }, col);
            });
            notes.Add($"Unselected cases have system-missing values for the new variables. To analyze only the sample, use FILTER BY or SELECT IF on {plan.SampleWeight}.");
        }
        else
        {
            var copyVars = SampleFileVars(ds, sf);
            var outRows = new List<(int Row, int Index)>();
            foreach (int r in selectedRows) for (int h = 1; h <= (hits.TryGetValue(r, out var hh) ? hh : 1); h++) outRows.Add((r, h));
            var names = new HashSet<string>(newVars.Select(nv => nv.Name), StringComparer.OrdinalIgnoreCase);
            if (indexStage != null) names.Add(indexStage.IndexVar!);
            var vars = new List<Variable>();
            var columns = new List<Column>();
            foreach (var v in copyVars)
            {
                var meta = v.CloneMetadata();
                if (names.Contains(v.Name))
                {
                    if (!renameVars) throw new SyntaxException($"{Proc}: the variable {v.Name} would be overwritten by a variable created by {Proc}. Use /DATA RENAMEVARS or DROP it.");
                    int i = 1;
                    string nn;
                    do nn = $"{v.Name}_{i++}"; while (names.Contains(nn) || copyVars.Any(x => x.Name.Equals(nn, StringComparison.OrdinalIgnoreCase)));
                    meta = v.CloneMetadata(nn);
                    p.Warn($"{Proc}: the variable {v.Name} was renamed to {nn} in the sample file.");
                }
                vars.Add(meta);
                columns.Add(v.IsString ? new StringColumn(outRows.Select(o => ds.GetString(v)[o.Row])) : new NumericColumn(outRows.Select(o => ds.GetNumeric(v)[o.Row])));
            }
            foreach (var nv in newVars)
            {
                vars.Add(new Variable(nv.Name) { Label = nv.Label, Decimals = Decimals(nv.Name, plan) });
                columns.Add(new NumericColumn(outRows.Select(o => nv.Value(o.Row))));
            }
            if (indexStage != null)
            {
                vars.Add(new Variable(indexStage.IndexVar!) { Label = $"Duplication Index for Stage {indexStage.Number}", Decimals = 0 });
                columns.Add(new NumericColumn(outRows.Select(o => (double)o.Index)));
            }
            var sample = new Dataset { Name = outDataset ?? Path.GetFileNameWithoutExtension(outFile!) };
            sample.RestoreSnapshot(new Dataset.Snapshot(vars, columns, outRows.Count));
            if (outDataset != null) s.NamedDatasets[outDataset] = sample;
            else (Session.FileSaver ?? throw new SyntaxException("Writing data files from syntax is not available here."))(sample, outFile!);
            notes.Add($"{outRows.Count} sampled case(s) were written to {outDataset ?? outFile}.");
        }

        // ---- selection rule
        if (c.Sub("SELECTRULE") is { } sr)
        {
            string file = CsUtil.FileArg(sr, "OUTFILE") ?? throw new SyntaxException($"{Proc}: SELECTRULE needs OUTFILE='file'.");
            File.WriteAllText(s.ResolvePath(file), SelectionRule(s, plan, stages, selectedRows), new UTF8Encoding(false));
        }
        if (stages.Any(x => x.Method is "pps_wor" or "pps_brewer" or "pps_murthy" or "pps_sampford"))
            notes.Add("Joint inclusion probabilities are not written yet; analyze this sample with the with-replacement estimator (CSPLAN SAMPLE ... /METHOD ESTIMATION=WR, or CSPLAN ANALYSIS with ESTIMATOR TYPE=WR).");
        if (stages.Any(x => x.Method == "pps_wor")) notes.Add("PPS_WOR samples are drawn with Sampford's method.");

        // ---- output
        if (printCps)
        {
            var t = p.Add(new PivotTable("Case Processing Summary"));
            t.Headers("N");
            t.AddRow("Cases in Sampling Frame", Cell.Count(frame.Count));
            t.AddRow("Cases Excluded", Cell.Count(excluded));
            t.AddRow("Cases Selected", Cell.Count(selectedRows.Sum(r => hits.TryGetValue(r, out var h) ? h : 1)));
            t.Footnotes.Add($"Plan file: {CsUtil.FileArg(c.Sub("PLAN"))}. Random number seed: {seedText}.");
        }
        if (printSel)
        {
            var t = p.Add(new PivotTable("Stage Summary"));
            t.RowLabelLevels = 2;
            t.CornerLabels.AddRange(["Stage", "Stratum"]);
            t.Headers("Number of Units Available", "Number of Units Requested", "Number of Units Selected", "Proportion of Units Selected");
            foreach (var row in selTable)
                t.AddRow([$"Stage {row.Stage}", row.Stratum.Length == 0 ? "(no strata)" : row.Stratum], Cell.Count(row.N), Cell.Count(row.Requested), Cell.Count(row.Selected),
                    row.N > 0 ? Cell.Pct(100.0 * row.Selected / row.N) : Cell.Empty);
            t.Footnotes.Add($"Random number seed: {seedText}.");
            foreach (var n in notes.Distinct()) t.Footnotes.Add(n);
        }
        else foreach (var n in notes.Distinct()) p.Warn(n);
    }

    private static int Decimals(string name, CsPlan plan) =>
        plan.SampleStages.Any(st => name == st.PopSizeVar || name == st.SampSizeVar) ? 0 : 6;

    private static double SpecValue(Session s, CsValue v, int row, string what)
    {
        if (v.Single is { } d) return d;
        if (v.Variable != null) return s.Dataset.GetNumeric(s.Dataset.Find(v.Variable)!)[row];
        double result = double.NaN;
        var vars = v.MatrixVars.Select(n => s.Dataset.Find(n)!).ToList();
        foreach (var (cats, value) in v.Matrix)
            if (vars.Select((x, j) => CsUtil.SameValue(s, x, row, cats[j])).All(b => b)) result = value;
        if (double.IsNaN(result)) throw new SyntaxException($"{Proc}: no {what} is specified for the stratum {string.Join(", ", vars.Select(x => s.StringValue(x, row)))}.");
        return result;
    }

    private static List<Variable> SampleFileVars(Dataset ds, Subcommand sf)
    {
        var vars = ds.Variables.ToList();
        if (KeyValues.Get(sf, "KEEP") is { } keep)
        {
            if (keep.Count == 0) throw new SyntaxException($"{Proc}: KEEP needs at least one variable.");
            var list = VarList.Resolve(ds, keep);
            if (keep.Any(t => t.Is("ALL"))) list = list.Concat(vars.Where(v => !list.Contains(v))).ToList();
            vars = list;
        }
        if (KeyValues.Get(sf, "DROP") is { } drop)
        {
            if (drop.Count == 0) throw new SyntaxException($"{Proc}: DROP needs at least one variable.");
            if (drop.Any(t => t.Is("ALL"))) return [];
            var list = VarList.Resolve(ds, drop);
            vars = vars.Where(v => !list.Contains(v)).ToList();
        }
        return vars;
    }

    // ================================================================ selection methods

    /// <summary>Selects units, setting each unit's number of hits and inclusion probability (expected hits for WR methods).</summary>
    private static void Select(SampleStage st, List<Unit> units, int n, Random rng)
    {
        int bigN = units.Count;
        if (bigN == 0 || n <= 0) return;
        switch (st.Method)
        {
            case "simple_wor":
            {
                var idx = Enumerable.Range(0, bigN).ToArray();
                for (int i = 0; i < n; i++) { int j = i + rng.Next(bigN - i); (idx[i], idx[j]) = (idx[j], idx[i]); }
                foreach (var u in units) u.Prob = (double)n / bigN;
                for (int i = 0; i < n; i++) units[idx[i]].Hits = 1;
                return;
            }
            case "simple_wr":
                foreach (var u in units) u.Prob = (double)n / bigN;
                for (int i = 0; i < n; i++) units[rng.Next(bigN)].Hits++;
                return;
            case "simple_systematic":
            {
                double step = (double)bigN / n;
                double start = rng.NextDouble() * step;
                foreach (var u in units) u.Prob = (double)n / bigN;
                for (int i = 0; i < n; i++) units[System.Math.Min(bigN - 1, (int)System.Math.Floor(start + i * step))].Hits = 1;
                return;
            }
            case "pps_wr":
            {
                double total = units.Sum(u => u.Mos);
                foreach (var u in units) u.Prob = n * u.Mos / total;
                for (int i = 0; i < n; i++) units[Draw(units.Select(u => u.Mos).ToArray(), rng)].Hits++;
                return;
            }
        }
        // PPS without replacement: units whose expected number of hits reaches 1 are taken with certainty.
        var rest = units.ToList();
        int m = System.Math.Min(n, bigN);
        while (true)
        {
            double tot = rest.Sum(u => u.Mos);
            var certain = rest.Where(u => m * u.Mos / tot >= 1 - 1e-12).ToList();
            if (certain.Count == 0) break;
            foreach (var u in certain) { u.Hits = 1; u.Prob = 1; rest.Remove(u); m--; }
            if (m <= 0 || rest.Count == 0) break;
        }
        foreach (var u in rest) u.Prob = 0;
        if (m <= 0 || rest.Count == 0) return;
        if (m >= rest.Count) { foreach (var u in rest) { u.Hits = 1; u.Prob = 1; } return; }
        double sum = rest.Sum(u => u.Mos);
        var pr = rest.Select(u => u.Mos / sum).ToArray();
        string method = st.Method;
        if (method is "pps_brewer" or "pps_murthy" && m != 2) method = "pps_sampford"; // after certainty units, fewer than two remain
        switch (method)
        {
            case "pps_systematic":
            {
                double step = 1.0 / m, start = rng.NextDouble() * step, c = 0;
                int next = 0;
                for (int i = 0; i < rest.Count; i++)
                {
                    rest[i].Prob = m * pr[i];
                    double lo = c;
                    c += pr[i];
                    while (next < m && start + next * step < c && start + next * step >= lo) { rest[i].Hits = 1; next++; }
                }
                return;
            }
            case "pps_brewer":
            {
                var w1 = pr.Select(x => x * (1 - x) / (1 - 2 * x)).ToArray();
                int a = Draw(w1, rng);
                int b = Draw(pr.Select((x, i) => i == a ? 0 : x).ToArray(), rng);
                for (int i = 0; i < rest.Count; i++) rest[i].Prob = 2 * pr[i];
                rest[a].Hits = rest[b].Hits = 1;
                return;
            }
            case "pps_murthy":
            {
                int a = Draw(pr, rng);
                int b = Draw(pr.Select((x, i) => i == a ? 0 : x).ToArray(), rng);
                double sumRatio = pr.Sum(x => x / (1 - x));
                for (int i = 0; i < rest.Count; i++) rest[i].Prob = pr[i] * (1 + sumRatio - pr[i] / (1 - pr[i]));
                rest[a].Hits = rest[b].Hits = 1;
                return;
            }
            default: // Sampford (also PPS_WOR)
            {
                var lambda = pr.Select(x => x / (1 - m * x)).ToArray();
                for (int attempt = 0; attempt < 100000; attempt++)
                {
                    var chosen = new HashSet<int> { Draw(pr, rng) };
                    bool ok = true;
                    for (int j = 1; j < m && ok; j++) ok = chosen.Add(Draw(lambda, rng));
                    if (!ok) continue;
                    for (int i = 0; i < rest.Count; i++) rest[i].Prob = m * pr[i];
                    foreach (int i in chosen) rest[i].Hits = 1;
                    return;
                }
                throw new SyntaxException($"{Proc}: Sampford selection did not succeed; reduce the sample size or the spread of the measures of size.");
            }
        }
    }

    private static int Draw(double[] w, Random rng)
    {
        double total = w.Sum(), u = rng.NextDouble() * total, c = 0;
        for (int i = 0; i < w.Length; i++) { c += w[i]; if (u < c && w[i] > 0) return i; }
        for (int i = w.Length - 1; i >= 0; i--) if (w[i] > 0) return i;
        return 0;
    }

    private static string SelectionRule(Session s, CsPlan plan, List<SampleStage> stages, List<int> rows)
    {
        // One clause per selected combination of design values: (strata and clusters of the executed stages).
        var vars = stages.SelectMany(st => st.Strata.Concat(st.Clusters)).Distinct(StringComparer.OrdinalIgnoreCase).Select(n => s.Dataset.Find(n)!).ToList();
        if (vars.Count == 0) return "";
        string Lit(Variable v, int r) => v.IsString ? "'" + s.Dataset.GetString(v)[r].TrimEnd().Replace("'", "''") + "'" : Session.Fmt(s.Dataset.GetNumeric(v)[r]);
        var clauses = rows.Select(r => "(" + string.Join(" AND ", vars.Select(v => $"({v.Name} EQ {Lit(v, r)})")) + ")").Distinct().ToList();
        return string.Join(" OR\r\n", clauses) + "\r\n";
    }
}
