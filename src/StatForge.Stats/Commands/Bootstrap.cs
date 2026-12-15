using MathNet.Numerics.Distributions;
using StatForge.Core.Data;
using StatForge.Core.Output;
using StatForge.Stats.Syntax;
using M = System.Math;

namespace StatForge.Stats.Commands;

/// <summary>Settings of a pending BOOTSTRAP: applied to the next procedure that reads the data.</summary>
public sealed record BootstrapSpec(string Method, List<string> Strata, List<string> Targets, List<string> Inputs, List<string> Residuals, List<string> Predicted,
    double CiLevel, bool Bca, int Samples, bool IncludeUserMissing);

/// <summary>
/// BOOTSTRAP: the next supported procedure runs on the data and then on resampled copies of it (simple, stratified,
/// residual or wild resampling). Every numeric statistic of its tables is pooled over the samples: bias, standard error
/// and a percentile or BCa confidence interval, shown in a "Bootstrap for …" table after the original table.
/// </summary>
public static class Bootstrap
{
    public static void RegisterAll() => Session.Register("BOOTSTRAP", "Bootstrap", Define, silent: true);

    private const string Proc = "BOOTSTRAP";

    /// <summary>Procedures that support bootstrapping, as in SPSS.</summary>
    private static readonly HashSet<string> Supported = new(StringComparer.OrdinalIgnoreCase)
    {
        "FREQUENCIES", "DESCRIPTIVES", "EXAMINE", "CROSSTABS", "MEANS", "T-TEST", "ONEWAY", "UNIANOVA", "GLM", "CORRELATIONS", "NONPAR CORR",
        "PARTIAL CORR", "REGRESSION", "PLUM", "LOGISTIC REGRESSION", "NOMREG", "DISCRIMINANT", "COXREG", "GENLIN",
    };

    /// <summary>Subcommands that write files or variables are dropped in the resampled runs.</summary>
    private static readonly HashSet<string> SideEffects = new(StringComparer.OrdinalIgnoreCase) { "SAVE", "OUTFILE", "WRITE", "OUTDATASET", "MATRIX", "EXPORT" };

    private static void Define(Session s, Command c, OutputProcedure p)
    {
        if (s.Dataset.Variables.Any(v => v.Name.Equals("Imputation_", StringComparison.OrdinalIgnoreCase)))
            throw new SyntaxException($"{Proc}: bootstrapping does not work with multiply imputed datasets.");
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var sub in c.Subcommands)
            if (!seen.Add(sub.Name)) throw new SyntaxException($"{Proc}: /{sub.Name} may be specified only once.");
            else if (sub.Tokens.Count == 0) throw new SyntaxException($"{Proc}: /{sub.Name} is empty.");

        string method = "SIMPLE";
        List<string> strata = [], resid = [], pred = [], targets = [], inputs = [];
        List<string> Names(List<Token>? t)
        {
            if (t == null) return [];
            var toks = t.Where(x => !x.IsPunct("=")).ToList();
            return VarList.Resolve(s.Dataset, toks).Select(v => v.Name).ToList();
        }
        if (c.Sub("SAMPLING") is { } smp)
        {
            var t = smp.Tokens;
            int at = t.FindIndex(x => x.Is("METHOD"));
            var m = at >= 0 ? t.Skip(at + 1).FirstOrDefault(x => x.Kind == TokenKind.Identifier) : default;
            method = m.Text?.ToUpperInvariant() ?? "SIMPLE";
            switch (method)
            {
                case "SIMPLE": break;
                case "STRATIFIED":
                    strata = Names(KeyValues.Get(smp.Args("STRATIFIED"), "STRATA"));
                    if (strata.Count == 0) throw new SyntaxException($"{Proc}: STRATIFIED needs STRATA=varlist.");
                    break;
                case "RESIDUAL" or "WILD":
                    var args = smp.Args(method);
                    resid = Names(KeyValues.Get(args, "RESIDUALS"));
                    pred = Names(KeyValues.Get(args, "PREDICTED"));
                    if (resid.Count + pred.Count == 0) throw new SyntaxException($"{Proc}: {method} needs RESIDUALS=varlist or PREDICTED=varlist.");
                    if (resid.Count > 0 && pred.Count > 0) throw new SyntaxException($"{Proc}: specify either RESIDUALS or PREDICTED for {method}.");
                    break;
                default: throw new SyntaxException($"{Proc}: unknown sampling method {m.Text}.");
            }
        }
        if (c.Sub("VARIABLES") is { } vs)
        {
            targets = Names(KeyValues.Get(vs, "TARGET") ?? KeyValues.Get(vs.Args("ANALYSIS"), "TARGET") ?? KeyValues.Get(vs.Args("ANALYSIS"), "TARGETS"));
            inputs = Names(KeyValues.Get(vs, "INPUT") ?? KeyValues.Get(vs.Args("ANALYSIS"), "INPUT") ?? KeyValues.Get(vs.Args("ANALYSIS"), "INPUTS"));
            if (vs.Args("SAMPLING") is { } sv) { var st = Names(KeyValues.Get(sv, "STRATA")); if (st.Count > 0) { strata = st; if (method == "SIMPLE") method = "STRATIFIED"; } }
        }
        if (method is "RESIDUAL" or "WILD")
        {
            if (targets.Count == 0) throw new SyntaxException($"{Proc}: {method} resampling needs /VARIABLES TARGET=varlist.");
            if (resid.Count + pred.Count != targets.Count) throw new SyntaxException($"{Proc}: {method} needs one residual or predicted variable per target.");
        }
        if (s.SplitVariables.Any(v => strata.Concat(targets).Concat(inputs).Contains(v.Name, StringComparer.OrdinalIgnoreCase)))
            throw new SyntaxException($"{Proc}: a SPLIT FILE variable cannot be used on BOOTSTRAP.");
        var crit = c.Sub("CRITERIA");
        double ci = KeyValues.Number(crit, "CILEVEL") ?? 95;
        if (ci <= 0 || ci >= 100) throw new SyntaxException($"{Proc}: CILEVEL must be greater than 0 and less than 100.");
        bool bca = KeyValues.Word(crit, "CITYPE") == "BCA";
        int samples = (int)(KeyValues.Number(crit, "NSAMPLES") ?? 1000);
        if (samples < 1) throw new SyntaxException($"{Proc}: NSAMPLES must be a positive integer.");
        bool include = KeyValues.Word(c.Sub("MISSING"), "USERMISSING") == "INCLUDE";
        s.PendingBootstrap = new BootstrapSpec(method, strata, targets, inputs, resid, pred, ci, bca, samples, include);
    }

    // ================================================================ execution

    /// <summary>Runs <paramref name="cmd"/> on the data and on the bootstrap samples, then adds the pooled tables.</summary>
    internal static void Execute(Session s, Command cmd, Action<Session, Command, OutputProcedure> run, OutputProcedure p, BootstrapSpec spec)
    {
        if (!Supported.Contains(cmd.Name))
        {
            p.Warn($"{Proc}: {cmd.Name} does not support bootstrapping; it was run on the original data only.");
            run(s, cmd, p);
            return;
        }
        var ds = s.Dataset;
        Variable Find(string n) => ds.Find(n) ?? throw new SyntaxException($"{Proc}: variable {n} no longer exists.");
        var basisVars = spec.Strata.Concat(spec.Targets).Concat(spec.Inputs).Concat(spec.Residuals).Concat(spec.Predicted).Distinct(StringComparer.OrdinalIgnoreCase).Select(Find).ToList();
        bool Missing(Variable v, int r) => spec.IncludeUserMissing ? (v.IsString ? false : double.IsNaN(ds.GetNumeric(v)[r])) : s.IsMissing(v, r);
        var groups = s.Groups().Select(g => g.Rows.Where(r => basisVars.All(v => !Missing(v, r))).ToList()).ToList();
        int excluded = s.Groups().Sum(g => g.Rows.Count) - groups.Sum(g => g.Count);

        int start = p.Items.Count;
        run(s, cmd, p);
        var original = Collect(p.Items.Skip(start));
        if (original.Count == 0) return;

        var rng = Rand.Shared;
        var stratVars = spec.Strata.Select(Find).ToList();
        var reps = new Dictionary<string, List<double>>();
        int failed = 0;

        // Residual and wild bootstraps keep the cases and perturb the targets.
        var targetVars = spec.Targets.Select(Find).ToList();
        var residVars = spec.Residuals.Select(Find).ToList();
        var predVars = spec.Predicted.Select(Find).ToList();

        List<int> Resample()
        {
            var order = new List<int>();
            foreach (var g in groups)
            {
                if (stratVars.Count == 0) { for (int i = 0; i < g.Count; i++) order.Add(g[rng.Next(g.Count)]); continue; }
                foreach (var st in g.GroupBy(r => string.Join("\u0001", stratVars.Select(v => s.StringValue(v, r)))))
                {
                    var rows = st.ToList();
                    for (int i = 0; i < rows.Count; i++) order.Add(rows[rng.Next(rows.Count)]);
                }
            }
            return order;
        }

        Dataset Replicate()
        {
            var copy = FileUtilities.Copy(ds);
            if (spec.Method is "RESIDUAL" or "WILD")
            {
                var basis = groups.SelectMany(g => g).ToList();
                for (int t = 0; t < targetVars.Count; t++)
                {
                    var y = ds.GetNumeric(targetVars[t]);
                    double Pred(int r) => predVars.Count > 0 ? ds.GetNumeric(predVars[t])[r] : y[r] - ds.GetNumeric(residVars[t])[r];
                    double Res(int r) => predVars.Count > 0 ? y[r] - ds.GetNumeric(predVars[t])[r] : ds.GetNumeric(residVars[t])[r];
                    var col = new NumericColumn(Enumerable.Range(0, ds.CaseCount).Select(r => y[r]));
                    foreach (var g in groups)
                        foreach (int r in g)
                            col[r] = spec.Method == "WILD" ? Pred(r) + Res(r) * (rng.Next(2) == 0 ? -1 : 1) : Pred(r) + Res(g[rng.Next(g.Count)]);
                    copy.ReplaceColumn(copy.Find(targetVars[t].Name)!, col);
                }
                return copy;
            }
            copy.ReorderCases(Resample());
            return copy;
        }

        for (int b = 0; b < spec.Samples; b++)
        {
            var values = RunOn(s, cmd, run, Replicate(), spec.Method is "RESIDUAL" or "WILD");
            if (values == null) { failed++; continue; }
            foreach (var (k, v) in values) { if (!reps.TryGetValue(k, out var list)) reps[k] = list = []; list.Add(v); }
        }

        // BCa acceleration from the jackknife (leave one case out).
        Dictionary<string, List<double>>? jack = null;
        if (spec.Bca)
        {
            jack = [];
            var all = groups.SelectMany(g => g).ToList();
            foreach (int drop in all)
            {
                var copy = FileUtilities.Copy(ds);
                copy.ReorderCases(all.Where(r => r != drop).ToList());
                var values = RunOn(s, cmd, run, copy, false);
                if (values == null) continue;
                foreach (var (k, v) in values) { if (!jack.TryGetValue(k, out var list)) jack[k] = list = []; list.Add(v); }
            }
        }

        // Specifications, then a pooled table after each original table that has bootstrapped statistics.
        var specTable = new PivotTable("Bootstrap Specifications");
        specTable.Headers("Value");
        specTable.AddRow("Sampling Method", spec.Method switch { "STRATIFIED" => "Stratified", "RESIDUAL" => "Residual", "WILD" => "Wild", _ => "Simple" });
        if (stratVars.Count > 0) specTable.AddRow("Strata Variables", string.Join(", ", stratVars.Select(v => v.DisplayName)));
        if (targetVars.Count > 0) specTable.AddRow("Target Variables", string.Join(", ", targetVars.Select(v => v.DisplayName)));
        specTable.AddRow("Number of Samples", Cell.Count(spec.Samples));
        specTable.AddRow("Confidence Interval Level", $"{spec.CiLevel:0.##}%");
        specTable.AddRow("Confidence Interval Type", spec.Bca ? "Bias-corrected and accelerated (BCa)" : "Percentile");
        if (excluded > 0) specTable.Footnotes.Add($"{excluded} case(s) with missing values on the bootstrap variables were not resampled.");
        if (failed > 0) specTable.Footnotes.Add($"{failed} sample(s) could not be analyzed and were left out.");
        int titleAt = p.Items.FindIndex(start, i => i is OutputTitle);
        p.Items.Insert(titleAt >= 0 ? titleAt + 1 : start, specTable);

        double alpha = (100 - spec.CiLevel) / 200;
        foreach (var table in original.Select(o => o.Table).Distinct().ToList())
        {
            var cells = original.Where(o => o.Table == table && reps.TryGetValue(o.Key, out var l) && l.Count > 1 && l.Any(x => M.Abs(x - l[0]) > 1e-12 * M.Max(1, M.Abs(l[0])))).ToList();
            if (cells.Count == 0) continue;
            var bt = new PivotTable("Bootstrap for " + table.Title) { RowLabelLevels = table.RowLabelLevels + 1 };
            bt.HeaderRow(new HeaderCell("", 4), new HeaderCell($"{spec.CiLevel:0.##}% Confidence Interval", 2));
            bt.Headers("Statistic", "Bias", "Std. Error", "N of Samples", "Lower", "Upper");
            foreach (var o in cells)
            {
                var l = reps[o.Key];
                double mean = l.Average(), se = M.Sqrt(l.Sum(x => (x - mean) * (x - mean)) / (l.Count - 1));
                var sorted = l.OrderBy(x => x).ToArray();
                double lo, hi;
                if (spec.Bca && jack != null && jack.TryGetValue(o.Key, out var jl) && jl.Count > 2)
                {
                    double less = l.Count(x => x < o.Value) + 0.5 * l.Count(x => x == o.Value);
                    double z0 = Normal.InvCDF(0, 1, M.Clamp(less / l.Count, 1.0 / (l.Count + 1), l.Count / (l.Count + 1.0)));
                    double jm = jl.Average();
                    double num = jl.Sum(x => M.Pow(jm - x, 3)), den = 6 * M.Pow(jl.Sum(x => (jm - x) * (jm - x)), 1.5);
                    double acc = den > 0 ? num / den : 0;
                    double Adj(double a) { double z = Normal.InvCDF(0, 1, a); return Normal.CDF(0, 1, z0 + (z0 + z) / (1 - acc * (z0 + z))); }
                    lo = Quantile(sorted, Adj(alpha));
                    hi = Quantile(sorted, Adj(1 - alpha));
                }
                else { lo = Quantile(sorted, alpha); hi = Quantile(sorted, 1 - alpha); }
                int dec = M.Max(o.Decimals, 3);
                bt.AddRow([.. o.Labels, o.Column], Cell.Num(o.Value, dec), Cell.Num(mean - o.Value, dec), Cell.Num(se, dec), Cell.Count(l.Count), Cell.Num(lo, dec), Cell.Num(hi, dec));
            }
            bt.Footnotes.Add($"Unless otherwise noted, bootstrap results are based on {spec.Samples} {(spec.Method == "STRATIFIED" ? "stratified " : "")}bootstrap samples.");
            p.Items.Insert(p.Items.IndexOf(table) + 1, bt);
        }
    }

    /// <summary>Type-7 sample quantile of sorted values.</summary>
    private static double Quantile(double[] sorted, double prob)
    {
        double h = (sorted.Length - 1) * M.Clamp(prob, 0, 1);
        int lo = (int)M.Floor(h);
        return lo + 1 < sorted.Length ? sorted[lo] + (h - lo) * (sorted[lo + 1] - sorted[lo]) : sorted[lo];
    }

    /// <summary>Runs the procedure on a copy of the data in a separate session; null if it failed.</summary>
    private static Dictionary<string, double>? RunOn(Session s, Command cmd, Action<Session, Command, OutputProcedure> run, Dataset data, bool keepFilter)
    {
        var sub = new Session(new DataEditor(data), new OutputDocument());
        foreach (var (k, v) in s.Settings) sub.Settings[k] = v;
        foreach (var (k, v) in s.MultipleResponseSets) sub.MultipleResponseSets[k] = v;
        sub.WeightVariable = s.WeightVariable is { } w ? data.Find(w.Name) : null;
        if (keepFilter) sub.FilterVariable = s.FilterVariable is { } f ? data.Find(f.Name) : null;
        sub.SetSplit(s.Split, s.SplitVariables.Select(v => data.Find(v.Name)).OfType<Variable>());
        var copy = Command.Parse(cmd.Text);
        copy.Subcommands.RemoveAll(x => SideEffects.Contains(x.Name));
        var p = new OutputProcedure(cmd.Name, cmd.Text);
        try { run(sub, copy, p); }
        catch (Exception ex) when (ex is SyntaxException or ArgumentException or InvalidOperationException or KeyNotFoundException or IndexOutOfRangeException) { return null; }
        if (p.Items.OfType<OutputText>().Any(t => t.Kind == OutputTextKind.Error)) return null;
        return Collect(p.Items).ToDictionary(x => x.Key, x => x.Value);
    }

    private sealed record Stat(PivotTable Table, string Key, List<string> Labels, string Column, double Value, int Decimals);

    /// <summary>Numeric statistics of the tables, keyed by table title and occurrence, row labels and column headers.</summary>
    private static List<Stat> Collect(IEnumerable<OutputItem> items)
    {
        var result = new List<Stat>();
        var seen = new Dictionary<string, int>();
        foreach (var t in items.OfType<PivotTable>())
        {
            int occ = seen[t.Title] = seen.GetValueOrDefault(t.Title) + 1;
            var cols = ColumnPaths(t);
            var carried = new string[M.Max(t.RowLabelLevels, 1)];
            var keys = new HashSet<string>();
            foreach (var r in t.Rows)
            {
                for (int i = 0; i < carried.Length; i++)
                {
                    string l = i < r.Labels.Count ? r.Labels[i] : "";
                    if (l != "") { carried[i] = l; for (int j = i + 1; j < carried.Length; j++) carried[j] = ""; }
                }
                for (int ci = 0; ci < r.Cells.Count && ci < cols.Count; ci++)
                {
                    var cell = r.Cells[ci];
                    if (cell.Value is not double v || double.IsNaN(v) || double.IsInfinity(v)) continue;
                    if (cell.Format is CellFormat.Count or CellFormat.Sig) continue;
                    string leaf = cols[ci].Leaf;
                    if (leaf is "N" or "df" or "df1" or "df2" or "Frequency" or "Count" or "Valid N" || leaf.StartsWith("Sig", StringComparison.Ordinal)) continue;
                    string key = $"{t.Title}#{occ}|{string.Join("\u0001", carried)}|{cols[ci].Path}";
                    if (!keys.Add(key)) continue;
                    result.Add(new Stat(t, key, carried.ToList(), cols[ci].Leaf, v, cell.Decimals));
                }
            }
        }
        return result;
    }

    private static List<(string Path, string Leaf)> ColumnPaths(PivotTable t)
    {
        int n = t.DataColumnCount;
        var paths = Enumerable.Range(0, n).Select(_ => new List<string>()).ToList();
        foreach (var row in t.ColumnHeaders)
        {
            int c = 0;
            foreach (var h in row)
            {
                for (int k = 0; k < h.Span && c < n; k++, c++) paths[c].Add(h.Text);
            }
        }
        return paths.Select(p => (string.Join("\u0001", p), p.LastOrDefault(x => x != "") ?? "")).ToList();
    }
}
