using System.Globalization;
using MathNet.Numerics.Distributions;
using StatForge.Core.Data;
using StatForge.Core.Output;
using StatForge.Stats.Syntax;

namespace StatForge.Stats.Commands;

/// <summary>
/// File-level data management: AGGREGATE, RANK, ADD FILES, MATCH FILES, FLIP, VARSTOCASES, CASESTOVARS,
/// SAMPLE, N OF CASES, TEMPORARY, VECTOR, SORT VARIABLES, ALTER TYPE, TITLE / SUBTITLE.
/// Every change of the active file is one undoable step.
/// </summary>
public static class DataManagement
{
    private static Random Rng => StatForge.Stats.Rand.Shared;

    public static void RegisterAll()
    {
        Session.Register("AGGREGATE", "Aggregate", Aggregate);
        Session.Register("RANK", "Rank", Rank);
        Session.Register("ADD FILES", "Add Files", AddFiles, silent: true);
        Session.Register("MATCH FILES", "Match Files", MatchFiles, silent: true);
        Session.Register("FLIP", "Flip", Flip, silent: true);
        Session.Register("VARSTOCASES", "Variables to Cases", VarsToCases);
        Session.Register("CASESTOVARS", "Cases to Variables", CasesToVars);
        Session.Register("SAMPLE", "Sample", Sample, silent: true);
        Session.Register("N OF CASES", "N of Cases", NOfCases, silent: true);
        Session.Register("TEMPORARY", "Temporary", (s, _, _) => s.BeginTemporary(), silent: true);
        Session.Register("VECTOR", "Vector", (s, c, _) => DefineVectors(s, c), silent: true);
        Session.Register("SORT VARIABLES", "Sort Variables", SortVariables, silent: true);
        Session.Register("ALTER TYPE", "Alter Type", AlterType, silent: true);
        Session.Register("TITLE", "Title", (s, c, p) => p.Add(new OutputTitle(TextArg(c))), silent: true);
        Session.Register("SUBTITLE", "Subtitle", (s, c, p) => p.Add(new OutputText("Subtitle", TextArg(c), OutputTextKind.Note)), silent: true);
    }

    // ---- shared helpers -------------------------------------------------------------------------

    private static string TextArg(Command c) =>
        c.Raw.FirstOrDefault(t => t.Kind == TokenKind.String).Text ?? string.Join(" ", c.Raw.Select(t => t.Text));

    private static List<List<Token>> Groups(Command c) => Transforms.SlashGroups(c.Raw);

    /// <summary>Tokens after "KEYWORD =" (or after KEYWORD when there is no '=').</summary>
    private static List<Token> After(List<Token> g) => g.Count > 1 && g[1].IsPunct("=") ? g.Skip(2).ToList() : g.Skip(1).ToList();

    private static Dataset Clone(Dataset ds)
    {
        var d = new Dataset { Name = ds.Name, FilePath = ds.FilePath };
        d.RestoreSnapshot(ds.TakeSnapshot());
        return d;
    }

    /// <summary>Replaces the active file's dictionary and data with <paramref name="nd"/> (inside a Transform).</summary>
    private static void ReplaceActive(Session s, Dataset nd) => s.Dataset.RestoreSnapshot(nd.TakeSnapshot());

    private static Dataset Build(int cases, IEnumerable<(Variable Meta, Column Data)> columns)
    {
        var d = new Dataset();
        d.InsertCases(0, cases);
        foreach (var (meta, data) in columns) d.InsertVariable(d.VariableCount, meta, data);
        return d;
    }

    private static Column MakeColumn(Variable meta, IEnumerable<object?> values) => meta.IsString
        ? new StringColumn(values.Select(v => v as string ?? ""))
        : new NumericColumn(values.Select(v => v is double d ? d : double.NaN));

    private static object Val(Dataset ds, Variable v, int r) => v.IsString ? ds.GetString(v)[r] : ds.GetNumeric(v)[r];

    /// <summary>Sort/group key of a case on several variables: system-missing first, strings ordinal (trailing blanks ignored).</summary>
    private sealed class Key(object[] values) : IComparable<Key>, IEquatable<Key>
    {
        public object[] Values { get; } = values;

        public int CompareTo(Key? o)
        {
            for (int i = 0; i < Values.Length; i++)
            {
                int c = (Values[i], o!.Values[i]) switch
                {
                    (double a, double b) => double.IsNaN(a) ? (double.IsNaN(b) ? 0 : -1) : double.IsNaN(b) ? 1 : a.CompareTo(b),
                    (string a, string b) => string.CompareOrdinal(a.TrimEnd(), b.TrimEnd()),
                    _ => 0,
                };
                if (c != 0) return c;
            }
            return 0;
        }

        public bool Equals(Key? o) => o != null && CompareTo(o) == 0;
        public override bool Equals(object? obj) => Equals(obj as Key);
        public override int GetHashCode()
        {
            var h = new HashCode();
            foreach (var v in Values) h.Add(v is string s ? s.TrimEnd() : v is double d && double.IsNaN(d) ? "\0" : v);
            return h.ToHashCode();
        }
    }

    private static Key KeyOf(Dataset ds, IReadOnlyList<Variable> vars, int r) => new(vars.Select(v => Val(ds, v, r)).ToArray());

    private static string FmtKey(object v) => v is double d ? Session.Fmt(d) : ((string)v).TrimEnd();

    private static List<Variable> Resolve(Dataset ds, List<Token> t) => VarList.Resolve(ds, t.Where(x => !x.IsPunct(",")).ToList());

    // ---- AGGREGATE ------------------------------------------------------------------------------

    private sealed record AggSpec(List<(string Name, string Label)> Targets, string Func, List<Variable> Vars, List<Token> Values);

    private static readonly HashSet<string> AggFunctions = new(StringComparer.OrdinalIgnoreCase)
    {
        "SUM", "MEAN", "MEDIAN", "SD", "MAX", "MIN", "FIRST", "LAST", "N", "NU", "NMISS", "NUMISS",
        "PGT", "PLT", "PIN", "POUT", "FGT", "FLT", "FIN", "FOUT", "CGT", "CLT", "CIN", "COUT",
    };

    private static void Aggregate(Session s, Command c, OutputProcedure p)
    {
        var ds = s.Dataset;
        string? outFile = null;
        bool toActive = false, addVariables = false, overwrite = false, columnwise = false, presorted = false;
        var breakVars = new List<Variable>();
        var specs = new List<AggSpec>();
        foreach (var g in Groups(c))
        {
            var k = g[0];
            if (k.Is("OUTFILE"))
            {
                var a = After(g);
                if (a.Count > 0 && a[0].IsPunct("*")) toActive = true;
                else if (a.Count > 0 && a[0].Kind == TokenKind.String) outFile = a[0].Text;
                else throw new SyntaxException("AGGREGATE: OUTFILE must be * or a quoted file name.");
                for (int i = 1; i + 2 < a.Count + 1; i++)
                {
                    if (a[i].Is("MODE") && i + 2 < a.Count) { addVariables = a[i + 2].Is("ADDVARIABLES"); if (!addVariables && !a[i + 2].Is("REPLACE")) throw new SyntaxException("AGGREGATE: MODE must be ADDVARIABLES or REPLACE."); }
                    if (a[i].Is("OVERWRITE") && i + 2 < a.Count) overwrite = a[i + 2].Is("YES");
                }
            }
            else if (k.Is("BREAK")) breakVars = Resolve(ds, After(g));
            else if (k.Is("PRESORTED")) presorted = true;
            else if (k.Is("DOCUMENT")) { }
            else if (k.Is("MISSING")) columnwise = After(g).Any(t => t.Is("COLUMNWISE"));
            else specs.Add(ParseAggSpec(ds, g));
        }
        if (!toActive && outFile == null) throw new SyntaxException("AGGREGATE: the OUTFILE subcommand is required.");
        if (specs.Count == 0) throw new SyntaxException("AGGREGATE: no aggregate variables were specified.");
        if (addVariables && !toActive) throw new SyntaxException("AGGREGATE: MODE=ADDVARIABLES requires OUTFILE=*.");

        // Groups of selected cases, in break-value order (or order of appearance with PRESORTED).
        var rows = Enumerable.Range(0, ds.CaseCount).Where(s.IsSelected).ToList();
        var groupOf = new Dictionary<Key, List<int>>();
        var order = new List<Key>();
        foreach (int r in rows)
        {
            var key = KeyOf(ds, breakVars, r);
            if (!groupOf.TryGetValue(key, out var list)) { groupOf[key] = list = []; order.Add(key); }
            list.Add(r);
        }
        if (!presorted) order.Sort();

        // One result column per target.
        var results = new List<(Variable Meta, object?[] PerGroup)>();
        foreach (var spec in specs)
        {
            var sources = spec.Vars.Count == 0 ? [null] : spec.Vars.Cast<Variable?>().ToList();
            for (int k = 0; k < spec.Targets.Count; k++)
            {
                var src = sources[k];
                var (name, label) = spec.Targets[k];
                var meta = TargetMeta(name, label, spec.Func, src);
                var values = order.Select(key => AggValue(s, spec.Func, src, groupOf[key], spec.Values, columnwise)).ToArray();
                results.Add((meta, values));
            }
        }

        if (addVariables)
        {
            var groupIndex = new Dictionary<int, int>();
            for (int gi = 0; gi < order.Count; gi++) foreach (int r in groupOf[order[gi]]) groupIndex[r] = gi;
            s.Editor.Transform("Aggregate", () =>
            {
                var d = s.Dataset;
                foreach (var (meta, perGroup) in results)
                {
                    if (d.Find(meta.Name) is { } existing)
                    {
                        if (!overwrite) throw new SyntaxException($"AGGREGATE: variable {meta.Name} already exists. Use OVERWRITE=YES to replace it.");
                        d.RemoveVariable(d.IndexOf(existing.Name));
                    }
                    var col = MakeColumn(meta, Enumerable.Range(0, d.CaseCount).Select(r => groupIndex.TryGetValue(r, out int gi) ? perGroup[gi] : null));
                    d.InsertVariable(d.VariableCount, meta, col);
                }
            });
            return;
        }

        var columns = breakVars.Select(v => (v.CloneMetadata(), MakeColumn(v, order.Select(k => (object?)k.Values[breakVars.IndexOf(v)]))))
            .Concat(results.Select(x => (x.Meta, MakeColumn(x.Meta, x.PerGroup))));
        var nd = Build(order.Count, columns);
        if (toActive) s.Editor.Transform("Aggregate", () => ReplaceActive(s, nd));
        else
        {
            var save = Session.FileSaver ?? throw new SyntaxException("Writing data files from syntax is not available here.");
            save(nd, s.ResolvePath(outFile!));
        }
    }

    private static AggSpec ParseAggSpec(Dataset ds, List<Token> g)
    {
        int eq = g.FindIndex(t => t.IsPunct("="));
        if (eq < 1 || eq + 1 >= g.Count) throw new SyntaxException($"AGGREGATE: expected target = function(variables), found '{string.Join(" ", g)}'.");
        var targets = new List<(string, string)>();
        for (int i = 0; i < eq; i++)
        {
            if (g[i].Kind == TokenKind.String && targets.Count > 0) targets[^1] = (targets[^1].Item1, g[i].Text);
            else if (g[i].Kind == TokenKind.Identifier) targets.Add((g[i].Text, ""));
            else throw new SyntaxException($"AGGREGATE: unexpected '{g[i]}' in the target list.");
        }
        string func = g[eq + 1].Text.ToUpperInvariant();
        if (!AggFunctions.Contains(func)) throw new SyntaxException($"AGGREGATE: unknown function {func}.");
        var args = new List<Token>();
        if (eq + 2 < g.Count && g[eq + 2].IsPunct("("))
            args = g.Skip(eq + 3).Take(g.Count - eq - 4).Where(t => !t.IsPunct(",")).ToList();
        int pos = 0;
        var vars = VarList.Resolve(ds, args, ref pos);
        var values = args.Skip(pos).ToList();
        if (vars.Count == 0 && func is not ("N" or "NU")) throw new SyntaxException($"AGGREGATE: {func} requires a variable list.");
        int expected = vars.Count == 0 ? 1 : vars.Count;
        if (targets.Count != expected) throw new SyntaxException($"AGGREGATE: {targets.Count} target variable(s) for {expected} source variable(s).");
        int needValues = func[1..] switch { "GT" or "LT" => 1, "IN" or "OUT" => 2, _ => 0 };
        if (func.Length == 3 && func[0] is 'P' or 'F' or 'C' && values.Count != needValues)
            throw new SyntaxException($"AGGREGATE: {func} requires {needValues} value(s) after the variable list.");
        return new AggSpec(targets, func, vars, values);
    }

    private static Variable TargetMeta(string name, string label, string func, Variable? src)
    {
        bool keepsSource = func is "FIRST" or "LAST" or "MIN" or "MAX";
        Variable v;
        if (keepsSource && src != null)
        {
            v = src.CloneMetadata(name);
            v.Missing = MissingSpec.None;
        }
        else
        {
            v = new Variable(name)
            {
                Decimals = func switch
                {
                    "N" or "NU" or "NMISS" or "NUMISS" or "CGT" or "CLT" or "CIN" or "COUT" => 0,
                    "PGT" or "PLT" or "PIN" or "POUT" => 1,
                    "FGT" or "FLT" or "FIN" or "FOUT" => 3,
                    "SUM" => src?.Decimals ?? 2,
                    _ => 2,
                },
                Measure = MeasureLevel.Scale,
            };
        }
        v.Label = label;
        return v;
    }

    private static object? AggValue(Session s, string func, Variable? v, List<int> rows, List<Token> values, bool columnwise)
    {
        var ds = s.Dataset;
        if (v == null) return func == "NU" ? rows.Count : rows.Sum(s.Weight);
        var valid = rows.Where(r => !s.IsMissing(v, r)).ToList();
        int missing = rows.Count - valid.Count;
        switch (func)
        {
            case "N": return valid.Sum(s.Weight);
            case "NU": return (double)valid.Count;
            case "NMISS": return rows.Where(r => s.IsMissing(v, r)).Sum(s.Weight);
            case "NUMISS": return (double)missing;
        }
        if (columnwise && missing > 0) return null;
        if (valid.Count == 0) return null;

        if (func is "FIRST" or "LAST") return Val(ds, v, func == "FIRST" ? valid[0] : valid[^1]);
        if (func is "MIN" or "MAX")
        {
            var ordered = valid.Select(r => new Key([Val(ds, v, r)])).OrderBy(k => k).ToList();
            return (func == "MIN" ? ordered[0] : ordered[^1]).Values[0];
        }
        if (func.Length == 3 && func[0] is 'P' or 'F' or 'C')
        {
            object V(int i) => values[i].Kind == TokenKind.String ? values[i].Text : values[i].Number;
            int Cmp(object x, object y) => new Key([x]).CompareTo(new Key([y]));
            Func<object, bool> test = func[1..] switch
            {
                "GT" => x => Cmp(x, V(0)) > 0,
                "LT" => x => Cmp(x, V(0)) < 0,
                "IN" => x => Cmp(x, V(0)) >= 0 && Cmp(x, V(1)) <= 0,
                _ => x => Cmp(x, V(0)) < 0 || Cmp(x, V(1)) > 0,
            };
            double hit = valid.Where(r => test(Val(ds, v, r))).Sum(s.Weight), all = valid.Sum(s.Weight);
            return func[0] switch { 'P' => 100 * hit / all, 'F' => hit / all, _ => hit };
        }
        if (v.IsString) throw new SyntaxException($"AGGREGATE: {func} cannot be used with the string variable {v.Name}.");
        var x = valid.Select(r => ds.GetNumeric(v)[r]).ToArray();
        var w = valid.Select(s.Weight).ToArray();
        double sw = w.Sum(), sum = x.Zip(w, (a, b) => a * b).Sum(), mean = sum / sw;
        switch (func)
        {
            case "SUM": return sum;
            case "MEAN": return mean;
            case "SD":
                if (sw <= 1) return null;
                return System.Math.Sqrt(x.Zip(w, (a, b) => b * (a - mean) * (a - mean)).Sum() / (sw - 1));
            case "MEDIAN":
            {
                var pairs = x.Zip(w).OrderBy(t => t.First).ToList();
                double half = sw / 2, cum = 0;
                for (int i = 0; i < pairs.Count; i++)
                {
                    cum += pairs[i].Second;
                    if (System.Math.Abs(cum - half) < 1e-12 && i + 1 < pairs.Count) return (pairs[i].First + pairs[i + 1].First) / 2;
                    if (cum > half) return pairs[i].First;
                }
                return pairs[^1].First;
            }
        }
        throw new SyntaxException($"AGGREGATE: unknown function {func}.");
    }

    // ---- RANK -----------------------------------------------------------------------------------

    private sealed record RankFunc(string Name, int NTiles, List<string> Into);

    private static void Rank(Session s, Command c, OutputProcedure p)
    {
        var ds = s.Dataset;
        var groups = Groups(c);
        if (groups.Count == 0) throw new SyntaxException("RANK: a variable list is required.");

        // Main specification: [VARIABLES=] var [(A|D)] ... [BY var ...]
        var main = groups[0];
        if (main.Count > 0 && main[0].Is("VARIABLES")) main = After(main);
        var vars = new List<(Variable V, bool Desc)>();
        var by = new List<Variable>();
        int pos = 0;
        while (pos < main.Count && !main[pos].Is("BY"))
        {
            var list = VarList.Resolve(ds, main, ref pos);
            if (list.Count == 0) throw new SyntaxException($"RANK: unexpected '{main[pos]}'.");
            bool desc = false;
            if (pos + 2 < main.Count && main[pos].IsPunct("("))
            {
                desc = main[pos + 1].Is("D");
                pos += 3;
            }
            vars.AddRange(list.Select(v => (v, desc)));
        }
        if (pos < main.Count && main[pos].Is("BY")) { pos++; by = VarList.Resolve(ds, main, ref pos, stopAtKeyword: false); }
        ProcUtil.RequireNumeric(vars.Select(x => x.V), "RANK");

        var funcs = new List<RankFunc>();
        string ties = "MEAN", fraction = "BLOM";
        bool print = true, includeUserMissing = false;
        foreach (var g in groups.Skip(1))
        {
            var k = g[0].Text.ToUpperInvariant();
            switch (k)
            {
                case "TIES": ties = After(g)[0].Text.ToUpperInvariant(); break;
                case "FRACTION": fraction = After(g)[0].Text.ToUpperInvariant(); break;
                case "PRINT": print = !After(g).Any(t => t.Is("NO")); break;
                case "MISSING": includeUserMissing = After(g).Any(t => t.Is("INCLUDE")); break;
                case "RANK" or "NTILES" or "RFRACTION" or "PERCENT" or "N" or "PROPORTION" or "NORMAL" or "SAVAGE":
                {
                    int ntiles = 0, i = 1;
                    if (k == "NTILES")
                    {
                        if (g.Count < 4 || !g[1].IsPunct("(") || g[2].Kind != TokenKind.Number) throw new SyntaxException("RANK: NTILES requires a number of groups, e.g. NTILES(4).");
                        ntiles = (int)g[2].Number;
                        if (ntiles < 2) throw new SyntaxException("RANK: NTILES requires at least 2 groups.");
                        i = 4;
                    }
                    var into = new List<string>();
                    if (i < g.Count && g[i].Is("INTO")) into = g.Skip(i + 1).Where(t => t.Kind == TokenKind.Identifier).Select(t => t.Text).ToList();
                    if (into.Count > vars.Count) throw new SyntaxException("RANK: INTO names more variables than are ranked.");
                    funcs.Add(new RankFunc(k, ntiles, into));
                    break;
                }
                default: throw new SyntaxException($"RANK: unknown subcommand {k}.");
            }
        }
        if (ties is not ("MEAN" or "LOW" or "HIGH" or "CONDENSE")) throw new SyntaxException("RANK: TIES must be MEAN, LOW, HIGH or CONDENSE.");
        if (fraction is not ("BLOM" or "RANKIT" or "TUKEY" or "VW")) throw new SyntaxException("RANK: FRACTION must be BLOM, RANKIT, TUKEY or VW.");
        if (funcs.Count == 0) funcs.Add(new RankFunc("RANK", 0, []));

        bool IsMiss(Variable v, int r) => includeUserMissing ? double.IsNaN(ds.GetNumeric(v)[r]) : s.IsMissing(v, r);

        // Choose names first (deterministic), then compute.
        var taken = new HashSet<string>(ds.Variables.Select(v => v.Name), StringComparer.OrdinalIgnoreCase);
        var created = new List<(Variable Src, RankFunc F, Variable Meta, double[] Data)>();
        foreach (var f in funcs)
        {
            for (int vi = 0; vi < vars.Count; vi++)
            {
                var (v, desc) = vars[vi];
                string name = vi < f.Into.Count ? f.Into[vi] : RankName(f.Name, v.Name, taken);
                if (vi < f.Into.Count && !taken.Add(name)) throw new SyntaxException($"RANK: variable {name} already exists.");
                var meta = new Variable(name)
                {
                    Decimals = f.Name is "NTILES" or "N" ? 0 : f.Name == "RANK" ? 3 : 5,
                    Measure = f.Name == "NTILES" ? MeasureLevel.Ordinal : MeasureLevel.Scale,
                    Label = RankLabel(f, v, by, fraction),
                };
                var data = Enumerable.Repeat(double.NaN, ds.CaseCount).ToArray();
                var byGroups = Enumerable.Range(0, ds.CaseCount).Where(r => s.IsSelected(r) && !IsMiss(v, r) && by.All(b => !s.IsMissing(b, r)))
                    .GroupBy(r => KeyOf(ds, by, r));
                foreach (var grp in byGroups)
                {
                    var rows = grp.OrderBy(r => desc ? -ds.GetNumeric(v)[r] : ds.GetNumeric(v)[r]).ToList();
                    var values = RankValues(rows.Select(r => ds.GetNumeric(v)[r]).ToList(), ties, f, fraction);
                    for (int i = 0; i < rows.Count; i++) data[rows[i]] = values[i];
                }
                created.Add((v, f, meta, data));
            }
        }

        s.Editor.Transform("Rank Cases", () =>
        {
            foreach (var (_, _, meta, data) in created) s.Dataset.InsertVariable(s.Dataset.VariableCount, meta.CloneMetadata(), new NumericColumn(data));
        });

        if (!print) return;
        var t = p.Add(new PivotTable("Created Variables" + (ties == "MEAN" ? "a" : "")));
        t.Headers("Source Variable", "Function", "New Variable", "Label");
        t.CornerLabels.Clear();
        t.RowLabelLevels = 0;
        foreach (var (src, f, meta, _) in created)
            t.AddRow([], Cell.Of(src.Name), Cell.Of(FuncTitle(f)), Cell.Of(meta.Name), Cell.Of(meta.Label));
        if (ties == "MEAN") t.Footnotes.Add("a. Mean rank of tied values is used for ties.");
    }

    private static string FuncTitle(RankFunc f) => f.Name switch
    {
        "RANK" => "Rank", "NTILES" => $"Percentile Group ({f.NTiles})", "RFRACTION" => "Fractional Rank", "PERCENT" => "Fractional Rank as %",
        "N" => "Sum of Case Weights", "PROPORTION" => "Proportion Estimate", "NORMAL" => "Normal Score", _ => "Savage Score",
    };

    private static string RankLabel(RankFunc f, Variable v, List<Variable> by, string fraction)
    {
        string formula = fraction switch { "BLOM" => "Blom's", "RANKIT" => "Rankit", "TUKEY" => "Tukey's", _ => "Van der Waerden's" };
        string core = f.Name switch
        {
            "RANK" => $"Rank of {v.Name}",
            "NTILES" => $"Percentile Group of {v.Name}",
            "RFRACTION" => $"Fractional Rank of {v.Name}",
            "PERCENT" => $"Fractional Rank Percent of {v.Name}",
            "N" => $"Sum of Case Weights",
            "PROPORTION" => $"Proportion Estimate of {v.Name} using {formula} Formula",
            "NORMAL" => $"Normal Score of {v.Name} using {formula} Formula",
            _ => $"Savage Score of {v.Name}",
        };
        return by.Count > 0 ? $"{core} by {string.Join(" ", by.Select(b => b.Name))}" : core;
    }

    /// <summary>SPSS naming: first letter of the function + the variable name; then three letters + name; then three letters + a number.</summary>
    private static string RankName(string func, string var, HashSet<string> taken)
    {
        string three = func.Length >= 3 ? func[..3] : func;
        foreach (var cand in new[] { func[0] + var, three + var })
        {
            if (Variable.IsValidName(cand, out _) && taken.Add(cand)) return cand;
        }
        for (int i = 1; ; i++)
        {
            string cand = three + i.ToString("000");
            if (taken.Add(cand)) return cand;
        }
    }

    /// <summary>Values of one rank function for sorted data (ties grouped by equal value).</summary>
    private static double[] RankValues(List<double> sorted, string ties, RankFunc f, string fraction)
    {
        int n = sorted.Count;
        double w = n;
        var rank = new double[n];
        var savage = new double[n];
        // Savage score of integer position j (1-based): sum_{i=n-j+1..n} 1/i - 1.
        double[] posSavage = new double[n + 1];
        for (int j = 1; j <= n; j++) posSavage[j] = posSavage[j - 1] + 1.0 / (n - j + 1);
        int dense = 0;
        for (int i = 0; i < n;)
        {
            int j = i;
            while (j + 1 < n && sorted[j + 1] == sorted[i]) j++;
            dense++;
            double r = ties switch
            {
                "LOW" => i + 1,
                "HIGH" => j + 1,
                "CONDENSE" => dense,
                _ => (i + j + 2) / 2.0,
            };
            double sv = ties switch
            {
                "LOW" => posSavage[i + 1] - 1,
                "HIGH" => posSavage[j + 1] - 1,
                _ => Enumerable.Range(i + 1, j - i + 1).Average(k => posSavage[k] - 1),
            };
            for (int k = i; k <= j; k++) { rank[k] = r; savage[k] = sv; }
            i = j + 1;
        }
        double Prop(double r) => fraction switch
        {
            "BLOM" => (r - 3.0 / 8) / (w + 1.0 / 4),
            "RANKIT" => (r - 0.5) / w,
            "TUKEY" => (r - 1.0 / 3) / (w + 1.0 / 3),
            _ => r / (w + 1),
        };
        return f.Name switch
        {
            "RANK" => rank,
            "N" => rank.Select(_ => w).ToArray(),
            "RFRACTION" => rank.Select(r => r / w).ToArray(),
            "PERCENT" => rank.Select(r => 100 * r / w).ToArray(),
            "NTILES" => rank.Select(r => System.Math.Floor(1 + r * f.NTiles / (w + 1))).ToArray(),
            "PROPORTION" => rank.Select(Prop).ToArray(),
            "NORMAL" => rank.Select(r => Normal.InvCDF(0, 1, Prop(r))).ToArray(),
            _ => savage,
        };
    }

    // ---- ADD FILES / MATCH FILES ----------------------------------------------------------------

    private sealed class Input
    {
        public required Dataset Data { get; init; }
        public bool IsTable { get; init; }
        public string? InVar { get; set; }
    }

    private sealed record MergeSpec(List<Input> Inputs, List<string> By, List<Token>? Keep, List<Token>? Drop, string? First, string? Last);

    private static MergeSpec ParseMerge(Session s, Command c, string cmd)
    {
        var inputs = new List<Input>();
        var by = new List<string>();
        List<Token>? keep = null, drop = null;
        string? first = null, last = null;
        foreach (var g in Groups(c))
        {
            var a = After(g);
            switch (g[0].Text.ToUpperInvariant())
            {
                case "FILE" or "TABLE":
                {
                    Dataset d;
                    if (a.Count > 0 && a[0].IsPunct("*")) d = Clone(s.Dataset);
                    else if (a.Count > 0 && a[0].Kind == TokenKind.String) d = s.LoadFile(a[0].Text);
                    else throw new SyntaxException($"{cmd}: FILE must be * or a quoted file name.");
                    if (g[0].Is("TABLE") && cmd == "ADD FILES") throw new SyntaxException("ADD FILES does not accept TABLE.");
                    inputs.Add(new Input { Data = d, IsTable = g[0].Is("TABLE") });
                    break;
                }
                case "RENAME":
                    if (inputs.Count == 0) throw new SyntaxException($"{cmd}: RENAME must follow a FILE subcommand.");
                    Rename(inputs[^1].Data, a);
                    break;
                case "IN":
                    if (inputs.Count == 0) throw new SyntaxException($"{cmd}: IN must follow a FILE subcommand.");
                    inputs[^1].InVar = a[0].Text;
                    break;
                case "BY": by = a.Where(t => t.Kind == TokenKind.Identifier).Select(t => t.Text).ToList(); break;
                case "KEEP": keep = a; break;
                case "DROP": drop = a; break;
                case "FIRST": first = a[0].Text; break;
                case "LAST": last = a[0].Text; break;
                case "MAP": break;
                default: throw new SyntaxException($"{cmd}: unknown subcommand {g[0].Text}.");
            }
        }
        if (inputs.Count == 0) throw new SyntaxException($"{cmd}: at least one FILE subcommand is required.");
        if ((first != null || last != null) && by.Count == 0) throw new SyntaxException($"{cmd}: FIRST and LAST require BY.");
        if (inputs.Any(i => i.IsTable) && by.Count == 0) throw new SyntaxException("MATCH FILES: TABLE requires BY.");
        foreach (var inp in inputs)
            foreach (var b in by)
                if (inp.Data.Find(b) == null) throw new SyntaxException($"{cmd}: BY variable {b} is not in every file.");
        return new MergeSpec(inputs, by, keep, drop, first, last);
    }

    private static void Rename(Dataset d, List<Token> a)
    {
        // (old = new) (a b = c d) ...
        int i = 0;
        while (i < a.Count)
        {
            if (!a[i].IsPunct("(")) { i++; continue; }
            int close = a.FindIndex(i, t => t.IsPunct(")"));
            var inner = a.Skip(i + 1).Take(close - i - 1).ToList();
            int eq = inner.FindIndex(t => t.IsPunct("="));
            var olds = inner.Take(eq).Select(t => t.Text).ToList();
            var news = inner.Skip(eq + 1).Select(t => t.Text).ToList();
            if (eq < 0 || olds.Count != news.Count) throw new SyntaxException("RENAME: expected (old = new).");
            var vars = olds.Select(o => d.Find(o) ?? throw new SyntaxException($"RENAME: variable {o} does not exist.")).ToList();
            for (int k = 0; k < vars.Count; k++) d.RenameVariable(vars[k], "#tmp" + k);      // allows swapping names
            for (int k = 0; k < vars.Count; k++) d.RenameVariable(vars[k], news[k]);
            i = close + 1;
        }
    }

    /// <summary>Output dictionary: variables in order of first appearance; metadata from the first file that has them.</summary>
    private static List<Variable> UnionDictionary(List<Input> inputs, string cmd)
    {
        var result = new List<Variable>();
        foreach (var inp in inputs)
        {
            foreach (var v in inp.Data.Variables)
            {
                var existing = result.FirstOrDefault(x => x.Name.Equals(v.Name, StringComparison.OrdinalIgnoreCase));
                if (existing == null) { result.Add(v.CloneMetadata()); continue; }
                if (existing.IsString != v.IsString) throw new SyntaxException($"{cmd}: variable {v.Name} is string in one file and numeric in another.");
                if (existing.IsString) existing.Width = System.Math.Max(existing.Width, v.Width);
            }
        }
        return result;
    }

    private static Dataset Finish(Dataset nd, MergeSpec m, string cmd)
    {
        var names = nd.Variables.Select(v => v.Name).ToList();
        if (m.Drop != null)
            foreach (var v in VarList.Resolve(nd, m.Drop)) nd.RemoveVariable(nd.IndexOf(v.Name));
        if (m.Keep != null)
        {
            var keep = VarList.Resolve(nd, m.Keep);
            var snap = nd.TakeSnapshot();
            var idx = keep.Select(v => nd.IndexOf(v.Name)).ToList();
            nd.RestoreSnapshot(new Dataset.Snapshot(idx.Select(i => snap.Variables[i]).ToList(), idx.Select(i => snap.Columns[i]).ToList(), snap.CaseCount));
        }
        if (nd.VariableCount == 0) throw new SyntaxException($"{cmd}: all variables were dropped.");
        return nd;
    }

    private static void AddFiles(Session s, Command c, OutputProcedure p)
    {
        var m = ParseMerge(s, c, "ADD FILES");
        var dict = UnionDictionary(m.Inputs, "ADD FILES");
        var source = new List<(Input In, int Row)>();
        foreach (var inp in m.Inputs) for (int r = 0; r < inp.Data.CaseCount; r++) source.Add((inp, r));
        if (m.By.Count > 0)
        {
            source = source.Select((x, i) => (x, i, key: KeyOf(x.In.Data, m.By.Select(b => x.In.Data.Find(b)!).ToList(), x.Row)))
                .OrderBy(t => t.key).ThenBy(t => t.i).Select(t => t.x).ToList();
        }
        var cols = dict.Select(v => (v, MakeColumn(v, source.Select(x => x.In.Data.Find(v.Name) is { } sv ? (object?)Val(x.In.Data, sv, x.Row) : null))))
            .Concat(m.Inputs.Where(i => i.InVar != null).Select(i => ((Variable)new Variable(i.InVar!) { Decimals = 0 },
                (Column)new NumericColumn(source.Select(x => x.In == i ? 1.0 : 0.0)))))
            .ToList();
        cols.AddRange(FirstLast(m, source.Select(x => KeyOf(x.In.Data, m.By.Select(b => x.In.Data.Find(b)!).ToList(), x.Row)).ToList()));
        var nd = Finish(Build(source.Count, cols), m, "ADD FILES");
        s.Editor.Transform("Add Files", () => ReplaceActive(s, nd));
    }

    private static IEnumerable<(Variable, Column)> FirstLast(MergeSpec m, List<Key> keys)
    {
        if (m.First != null)
            yield return (new Variable(m.First) { Decimals = 0 }, new NumericColumn(keys.Select((k, i) => i == 0 || !keys[i - 1].Equals(k) ? 1.0 : 0.0)));
        if (m.Last != null)
            yield return (new Variable(m.Last) { Decimals = 0 }, new NumericColumn(keys.Select((k, i) => i == keys.Count - 1 || !keys[i + 1].Equals(k) ? 1.0 : 0.0)));
    }

    private static void MatchFiles(Session s, Command c, OutputProcedure p)
    {
        var m = ParseMerge(s, c, "MATCH FILES");
        var dict = UnionDictionary(m.Inputs, "MATCH FILES");
        // Each output case: for every input, the row it contributes (-1 = none).
        var outRows = new List<int[]>();
        var outKeys = new List<Key>();
        int nIn = m.Inputs.Count;
        if (m.By.Count == 0)
        {
            int n = m.Inputs.Max(i => i.Data.CaseCount);
            for (int r = 0; r < n; r++) outRows.Add(m.Inputs.Select(i => r < i.Data.CaseCount ? r : -1).ToArray());
        }
        else
        {
            var byKey = m.Inputs.Select(inp =>
            {
                var bv = m.By.Select(b => inp.Data.Find(b)!).ToList();
                var d = new Dictionary<Key, List<int>>();
                for (int r = 0; r < inp.Data.CaseCount; r++)
                {
                    var k = KeyOf(inp.Data, bv, r);
                    if (!d.TryGetValue(k, out var l)) d[k] = l = [];
                    l.Add(r);
                }
                if (inp.IsTable && d.Values.Any(l => l.Count > 1))
                    throw new SyntaxException("MATCH FILES: a TABLE file has duplicate keys.");
                return d;
            }).ToList();
            var keys = m.Inputs.Select((inp, i) => (inp, i)).Where(x => !x.inp.IsTable).SelectMany(x => byKey[x.i].Keys).Distinct().OrderBy(k => k).ToList();
            foreach (var key in keys)
            {
                int count = m.Inputs.Select((inp, i) => !inp.IsTable && byKey[i].TryGetValue(key, out var l) ? l.Count : 0).Max();
                for (int j = 0; j < count; j++)
                {
                    outRows.Add(m.Inputs.Select((inp, i) =>
                        byKey[i].TryGetValue(key, out var l) ? (inp.IsTable ? l[0] : j < l.Count ? l[j] : -1) : -1).ToArray());
                    outKeys.Add(key);
                }
            }
        }

        var cols = new List<(Variable, Column)>();
        foreach (var v in dict)
        {
            var srcVars = m.Inputs.Select(i => i.Data.Find(v.Name)).ToArray();
            cols.Add((v, MakeColumn(v, outRows.Select(rows =>
            {
                for (int i = 0; i < nIn; i++)
                    if (srcVars[i] != null && rows[i] >= 0) return (object?)Val(m.Inputs[i].Data, srcVars[i]!, rows[i]);
                return null;
            }))));
        }
        for (int i = 0; i < nIn; i++)
            if (m.Inputs[i].InVar is { } iv)
            {
                int k = i;
                cols.Add((new Variable(iv) { Decimals = 0 }, new NumericColumn(outRows.Select(r => r[k] >= 0 ? 1.0 : 0.0))));
            }
        cols.AddRange(FirstLast(m, outKeys));
        var nd = Finish(Build(outRows.Count, cols), m, "MATCH FILES");
        s.Editor.Transform("Match Files", () => ReplaceActive(s, nd));
    }

    // ---- FLIP -----------------------------------------------------------------------------------

    private static void Flip(Session s, Command c, OutputProcedure p)
    {
        var ds = s.Dataset;
        Variable? newNames = null;
        List<Variable>? vars = null;
        foreach (var g in Groups(c))
        {
            if (g[0].Is("VARIABLES")) vars = VarList.Resolve(ds, After(g));
            else if (g[0].Is("NEWNAMES")) newNames = ds.Find(After(g)[0].Text) ?? throw new SyntaxException($"FLIP: variable {After(g)[0].Text} does not exist.");
            else throw new SyntaxException($"FLIP: unknown subcommand {g[0].Text}.");
        }
        vars ??= ds.Variables.ToList();
        vars = vars.Where(v => v != newNames).ToList();
        var strings = vars.Where(v => v.IsString).ToList();
        if (strings.Count > 0) p.Warn($"String variables are not transposed and were dropped: {string.Join(", ", strings.Select(v => v.Name))}.");
        vars = vars.Where(v => v.IsNumeric).ToList();
        if (vars.Count == 0) throw new SyntaxException("FLIP: there are no numeric variables to transpose.");

        var rows = Enumerable.Range(0, ds.CaseCount).ToList();
        var taken = new HashSet<string>(StringComparer.OrdinalIgnoreCase) { "CASE_LBL" };
        var names = rows.Select(r =>
        {
            if (newNames == null) return Variable.MakeValidName($"VAR{r + 1:000}", taken);
            string raw = newNames.IsString ? ds.GetString(newNames)[r].Trim() : "V" + Session.Fmt(ds.GetNumeric(newNames)[r]).Replace("-", "_");
            return Variable.MakeValidName(raw.Length == 0 ? $"VAR{r + 1:000}" : raw, taken);
        }).ToList();

        var label = new Variable("CASE_LBL", VariableType.String) { Width = System.Math.Max(8, vars.Max(v => v.Name.Length)) };
        var cols = new List<(Variable, Column)> { (label, new StringColumn(vars.Select(v => v.Name))) };
        for (int r = 0; r < rows.Count; r++)
        {
            int row = r;
            cols.Add((new Variable(names[r]) { Decimals = vars.Max(v => v.Decimals) }, new NumericColumn(vars.Select(v => ds.GetNumeric(v)[row]))));
        }
        var nd = Build(vars.Count, cols);
        s.Editor.Transform("Transpose", () => ReplaceActive(s, nd));
    }

    // ---- VARSTOCASES ----------------------------------------------------------------------------

    private static void VarsToCases(Session s, Command c, OutputProcedure p)
    {
        var ds = s.Dataset;
        var makes = new List<(string Name, string Label, List<Variable> From)>();
        (string Name, int Count, string? NamesFrom)? index = null;
        List<Variable>? keep = null;
        var drop = new List<Variable>();
        bool keepNulls = false;
        string? countVar = null, idVar = null;
        foreach (var g in Groups(c))
        {
            var a = After(g);
            switch (g[0].Text.ToUpperInvariant())
            {
                case "MAKE":
                {
                    int from = a.FindIndex(t => t.Is("FROM"));
                    if (from < 1) throw new SyntaxException("VARSTOCASES: MAKE requires a new name and FROM variable list.");
                    string label = a.Take(from).FirstOrDefault(t => t.Kind == TokenKind.String).Text ?? "";
                    var list = new List<Variable>();
                    var rest = a.Skip(from + 1).ToList();
                    int pos = 0;
                    list = VarList.Resolve(ds, rest, ref pos, stopAtKeyword: false);
                    makes.Add((a[0].Text, label, list));
                    break;
                }
                case "INDEX":
                {
                    string name = a[0].Text;
                    int n = 0; string? from = null;
                    if (a.Count >= 4 && a[1].IsPunct("("))
                    {
                        if (a[2].Kind == TokenKind.Number) n = (int)a[2].Number;
                        else from = a[2].Text;
                    }
                    index = (name, n, from);
                    break;
                }
                case "KEEP": keep = VarList.Resolve(ds, a); break;
                case "DROP": drop = VarList.Resolve(ds, a); break;
                case "NULL": keepNulls = a.Any(t => t.Is("KEEP")); break;
                case "COUNT": countVar = a[0].Text; break;
                case "ID": idVar = a[0].Text; break;
                default: throw new SyntaxException($"VARSTOCASES: unknown subcommand {g[0].Text}.");
            }
        }
        if (makes.Count == 0) throw new SyntaxException("VARSTOCASES: at least one MAKE subcommand is required.");
        int k = makes[0].From.Count;
        if (makes.Any(m => m.From.Count != k)) throw new SyntaxException("VARSTOCASES: every MAKE list must have the same number of variables.");
        foreach (var m in makes)
            if (m.From.Any(v => v.IsString) && m.From.Any(v => v.IsNumeric)) throw new SyntaxException($"VARSTOCASES: MAKE {m.Name} mixes string and numeric variables.");
        if (index is { Count: > 0 } ix && ix.Count != k) throw new SyntaxException($"VARSTOCASES: INDEX={ix.Name}({ix.Count}) does not match the {k} variables in MAKE.");

        var used = makes.SelectMany(m => m.From).ToHashSet();
        var fixedVars = keep ?? ds.Variables.Where(v => !used.Contains(v) && !drop.Contains(v)).ToList();

        // New cases: (source row, position in the MAKE lists).
        var cases = new List<(int Row, int Pos)>();
        var counts = new double[ds.CaseCount];
        for (int r = 0; r < ds.CaseCount; r++)
        {
            for (int j = 0; j < k; j++)
            {
                bool allNull = makes.All(m => m.From[j].IsString ? ds.GetString(m.From[j])[r].Trim().Length == 0 : double.IsNaN(ds.GetNumeric(m.From[j])[r]));
                if (allNull && !keepNulls) continue;
                cases.Add((r, j));
                counts[r]++;
            }
        }

        var cols = new List<(Variable, Column)>();
        if (idVar != null) cols.Add((new Variable(idVar) { Decimals = 0, Label = "Case number of the original file" }, new NumericColumn(cases.Select(x => x.Row + 1.0))));
        foreach (var v in fixedVars) cols.Add((v.CloneMetadata(), MakeColumn(v, cases.Select(x => (object?)Val(ds, v, x.Row)))));
        if (index is { } idx)
        {
            if (idx.NamesFrom != null)
            {
                var src = makes.FirstOrDefault(m => m.Name.Equals(idx.NamesFrom, StringComparison.OrdinalIgnoreCase)).From
                    ?? throw new SyntaxException($"VARSTOCASES: INDEX refers to unknown MAKE variable {idx.NamesFrom}.");
                var iv = new Variable(idx.Name, VariableType.String) { Width = System.Math.Max(8, src.Max(v => v.Name.Length)) };
                cols.Add((iv, new StringColumn(cases.Select(x => src[x.Pos].Name))));
            }
            else cols.Add((new Variable(idx.Name) { Decimals = 0, Measure = MeasureLevel.Ordinal }, new NumericColumn(cases.Select(x => x.Pos + 1.0))));
        }
        foreach (var m in makes)
        {
            var meta = m.From[0].CloneMetadata(m.Name);
            meta.Label = m.Label;
            if (meta.IsString) meta.Width = m.From.Max(v => v.Width);
            cols.Add((meta, MakeColumn(meta, cases.Select(x => (object?)Val(ds, m.From[x.Pos], x.Row)))));
        }
        if (countVar != null) cols.Add((new Variable(countVar) { Decimals = 0, Label = "Number of new cases" }, new NumericColumn(cases.Select(x => counts[x.Row]))));

        var nd = Build(cases.Count, cols);
        s.Editor.Transform("Restructure", () => ReplaceActive(s, nd));
        var t = p.Add(new PivotTable("Generated Variables"));
        t.Headers("Result");
        t.CornerLabels.Add("Name");
        if (index is { } i2) t.AddRow(i2.Name, Cell.Of("Index"));
        foreach (var m in makes) t.AddRow(m.Name, Cell.Of(string.Join(", ", m.From.Select(v => v.Name))));
        var info = p.Add(new PivotTable("Processing Statistics"));
        info.Headers("Value");
        info.AddRow("Variables In", Cell.Count(ds.VariableCount));
        info.AddRow("Variables Out", Cell.Count(nd.VariableCount));
        info.AddRow("Cases In", Cell.Count(ds.CaseCount));
        info.AddRow("Cases Out", Cell.Count(cases.Count));
    }

    // ---- CASESTOVARS ----------------------------------------------------------------------------

    private static void CasesToVars(Session s, Command c, OutputProcedure p)
    {
        var ds = s.Dataset;
        var id = new List<Variable>();
        var index = new List<Variable>();
        var fixedVars = new List<Variable>();
        var drop = new List<Variable>();
        bool groupByIndex = false, autofix = true;
        string sep = ".";
        string? countVar = null;
        foreach (var g in Groups(c))
        {
            var a = After(g);
            switch (g[0].Text.ToUpperInvariant())
            {
                case "ID": id = VarList.Resolve(ds, a); break;
                case "INDEX": index = VarList.Resolve(ds, a); break;
                case "FIXED": fixedVars = VarList.Resolve(ds, a); break;
                case "DROP": drop = VarList.Resolve(ds, a); break;
                case "GROUPBY": groupByIndex = a.Any(t => t.Is("INDEX")); break;
                case "SEPARATOR": sep = a.FirstOrDefault(t => t.Kind == TokenKind.String).Text ?? "."; break;
                case "AUTOFIX": autofix = !a.Any(t => t.Is("NO")); break;
                case "COUNT": countVar = a[0].Text; break;
                case "VIEW" or "RENAME": break;
                default: throw new SyntaxException($"CASESTOVARS: unknown subcommand {g[0].Text}.");
            }
        }
        // The active file is sorted by ID (and INDEX), as the Restructure wizard does.
        var rows = Enumerable.Range(0, ds.CaseCount).OrderBy(r => KeyOf(ds, id, r)).ThenBy(r => KeyOf(ds, index, r)).ToList();
        var idGroups = new List<(Key Key, List<int> Rows)>();
        foreach (int r in rows)
        {
            var k = KeyOf(ds, id, r);
            if (idGroups.Count == 0 || !idGroups[^1].Key.Equals(k)) idGroups.Add((k, []));
            idGroups[^1].Rows.Add(r);
        }

        // Index value of each case: INDEX variable(s) or the sequence number within its ID group.
        var indexOf = new Dictionary<int, Key>();
        foreach (var (_, grp) in idGroups)
            for (int j = 0; j < grp.Count; j++)
                indexOf[grp[j]] = index.Count > 0 ? KeyOf(ds, index, grp[j]) : new Key([(double)(j + 1)]);
        var indexValues = indexOf.Values.Distinct().OrderBy(k => k).ToList();
        foreach (var (_, grp) in idGroups)
            if (grp.Select(r => indexOf[r]).Distinct().Count() != grp.Count)
                throw new SyntaxException("CASESTOVARS: an ID has more than one case with the same index value.");

        var others = ds.Variables.Where(v => !id.Contains(v) && !index.Contains(v) && !drop.Contains(v) && !fixedVars.Contains(v)).ToList();
        if (autofix)
        {
            var constant = others.Where(v => idGroups.All(g => g.Rows.Select(r => new Key([Val(ds, v, r)])).Distinct().Count() <= 1)).ToList();
            fixedVars.AddRange(constant);
            others = others.Except(constant).ToList();
        }

        var cols = new List<(Variable, Column)>();
        foreach (var v in id.Concat(fixedVars))
            cols.Add((v.CloneMetadata(), MakeColumn(v, idGroups.Select(g => (object?)Val(ds, v, g.Rows[0])))));
        string Suffix(Key k) => string.Join("_", k.Values.Select(FmtKey));
        var taken = new HashSet<string>(cols.Select(x => x.Item1.Name), StringComparer.OrdinalIgnoreCase);
        var pairs = groupByIndex
            ? indexValues.SelectMany(ix => others.Select(v => (v, ix)))
            : others.SelectMany(v => indexValues.Select(ix => (v, ix)));
        foreach (var (v, ix) in pairs)
        {
            string name = Variable.MakeValidName(v.Name + sep + Suffix(ix), taken);
            var meta = v.CloneMetadata(name);
            cols.Add((meta, MakeColumn(v, idGroups.Select(g =>
            {
                int r = g.Rows.FirstOrDefault(rr => indexOf[rr].Equals(ix), -1);
                return r < 0 ? null : (object?)Val(ds, v, r);
            }))));
        }
        if (countVar != null) cols.Add((new Variable(countVar) { Decimals = 0 }, new NumericColumn(idGroups.Select(g => (double)g.Rows.Count))));

        var nd = Build(idGroups.Count, cols);
        s.Editor.Transform("Restructure", () => ReplaceActive(s, nd));
        var info = p.Add(new PivotTable("Processing Statistics"));
        info.Headers("Value");
        info.AddRow("Cases In", Cell.Count(ds.CaseCount));
        info.AddRow("Cases Out", Cell.Count(idGroups.Count));
        info.AddRow("Variables In", Cell.Count(ds.VariableCount));
        info.AddRow("Variables Out", Cell.Count(nd.VariableCount));
        info.AddRow("Index Values", Cell.Count(indexValues.Count));
    }

    // ---- case selection -------------------------------------------------------------------------

    private static void Sample(Session s, Command c, OutputProcedure p)
    {
        var t = c.Raw;
        List<int> keep;
        int n = s.Dataset.CaseCount;
        if (t.Count == 1 && t[0].Kind == TokenKind.Number && t[0].Number is > 0 and < 1)
        {
            double prob = t[0].Number;
            keep = Enumerable.Range(0, n).Where(_ => Rng.NextDouble() < prob).ToList();
        }
        else if (t.Count == 3 && t[0].Kind == TokenKind.Number && t[1].Is("FROM") && t[2].Kind == TokenKind.Number)
        {
            int want = (int)t[0].Number, from = System.Math.Min((int)t[2].Number, n);
            if (want > from) throw new SyntaxException("SAMPLE: the sample size is larger than the number of cases.");
            keep = Enumerable.Range(0, from).OrderBy(_ => Rng.Next()).Take(want).OrderBy(r => r).ToList();
        }
        else throw new SyntaxException("SAMPLE: expected a proportion between 0 and 1, or \"n FROM m\".");
        s.Editor.Transform("Sample", () => s.Dataset.ReorderCases(keep));
    }

    private static void NOfCases(Session s, Command c, OutputProcedure p)
    {
        if (c.Raw.Count != 1 || c.Raw[0].Kind != TokenKind.Number || c.Raw[0].Number < 1) throw new SyntaxException("N OF CASES: expected a positive whole number.");
        int n = (int)c.Raw[0].Number;
        if (n >= s.Dataset.CaseCount) return;
        s.Editor.Transform("N of Cases", () => s.Dataset.ReorderCases(Enumerable.Range(0, n).ToList()));
    }

    // ---- VECTOR ---------------------------------------------------------------------------------

    /// <summary>VECTOR v = a TO d / w(5) / x y (3, A8). Short-form vectors create their element variables.</summary>
    public static void DefineVectors(Session s, Command c)
    {
        var defs = new List<(string Name, List<string> Elements, VariableType Type, int Width)>();
        foreach (var g in Transforms.SlashGroups(c.Raw))
        {
            int eq = g.FindIndex(t => t.IsPunct("="));
            if (eq > 0)
            {
                var elems = VarList.Resolve(s.Dataset, g.Skip(eq + 1).ToList()).Select(v => v.Name).ToList();
                if (elems.Count == 0) throw new SyntaxException("VECTOR: the variable list is empty.");
                foreach (var name in g.Take(eq)) defs.Add((name.Text, elems, VariableType.Numeric, 8));
                continue;
            }
            int open = g.FindIndex(t => t.IsPunct("("));
            if (open < 1 || g[open + 1].Kind != TokenKind.Number) throw new SyntaxException("VECTOR: expected name = variable list, or name(n).");
            int n = (int)g[open + 1].Number;
            var (type, width) = (VariableType.Numeric, 8);
            var fmt = g.Skip(open + 2).TakeWhile(t => !t.IsPunct(")")).Where(t => !t.IsPunct(",")).ToList();
            if (fmt.Count > 0)
            {
                var (ft, fw, _) = Transforms.ParseFormat(string.Concat(fmt.Select(t => t.Text)));
                (type, width) = (ft, fw);
            }
            foreach (var name in g.Take(open))
                defs.Add((name.Text, Enumerable.Range(1, n).Select(i => name.Text + i).ToList(), type, width));
        }

        var missing = defs.SelectMany(d => d.Elements.Select(e => (e, d.Type, d.Width))).Where(x => s.Dataset.Find(x.e) == null).ToList();
        void Create()
        {
            foreach (var (e, type, width) in missing)
            {
                if (s.Dataset.Find(e) != null) continue;
                if (!Variable.IsValidName(e, out var err)) throw new SyntaxException(err);
                var v = s.Dataset.InsertVariable(s.Dataset.VariableCount, new Variable(e, type));
                v.Width = width;
                if (type.IsString()) v.Decimals = 0;
            }
        }
        if (missing.Count > 0)
        {
            // Inside a DO IF / LOOP structure the enclosing transformation is already undoable.
            if (InsideBlock) Create();
            else s.Editor.Transform("Vector", Create);
        }
        foreach (var d in defs) s.Vectors[d.Name] = d.Elements;
    }

    [ThreadStatic] internal static bool InsideBlock;

    // ---- dictionary -----------------------------------------------------------------------------

    private static void SortVariables(Session s, Command c, OutputProcedure p)
    {
        var t = c.Main.Tokens;
        int pos = t.Count > 0 && t[0].Is("BY") ? 1 : 0;
        if (pos >= t.Count) throw new SyntaxException("SORT VARIABLES: expected BY NAME, LABEL, TYPE, FORMAT, MEASURE or ROLE.");
        string by = t[pos].Text.ToUpperInvariant();
        bool desc = pos + 2 < t.Count && t[pos + 1].IsPunct("(") && t[pos + 2].Is("D");
        Func<Variable, IComparable> key = by switch
        {
            "NAME" => v => v.Name.ToUpperInvariant(),
            "LABEL" => v => v.Label,
            "TYPE" => v => (v.IsString ? 1 : 0, v.Width).ToString(),
            "FORMAT" => v => ((int)v.Type * 1000 + v.Width).ToString("000000") + v.Decimals.ToString("00"),
            "MEASURE" or "MEASUREMENT" => v => (int)v.Measure,
            "ROLE" => v => (int)v.Role,
            "COLUMNS" => v => v.Columns,
            "ALIGNMENT" => v => (int)v.Align,
            _ => throw new SyntaxException($"SORT VARIABLES: cannot sort by {by}."),
        };
        s.Editor.Transform("Sort Variables", () =>
        {
            var ds = s.Dataset;
            var snap = ds.TakeSnapshot();
            var idx = Enumerable.Range(0, ds.VariableCount);
            var order = (desc ? idx.OrderByDescending(i => key(ds.Variables[i])) : idx.OrderBy(i => key(ds.Variables[i]))).ToList();
            ds.RestoreSnapshot(new Dataset.Snapshot(order.Select(i => snap.Variables[i]).ToList(), order.Select(i => snap.Columns[i]).ToList(), snap.CaseCount));
        });
    }

    private static void AlterType(Session s, Command c, OutputProcedure p)
    {
        var raw = c.Raw;
        var specs = new List<(List<Variable> Vars, string Format)>();
        int pos = 0;
        while (pos < raw.Count)
        {
            if (raw[pos].IsPunct("/")) { pos++; continue; }
            var vars = VarList.Resolve(s.Dataset, raw, ref pos);
            if (vars.Count == 0 || pos >= raw.Count || !raw[pos].IsPunct("(")) throw new SyntaxException("ALTER TYPE: expected variables (format).");
            int close = raw.FindIndex(pos, t => t.IsPunct(")"));
            var inner = raw.Skip(pos + 1).Take(close - pos - 1).ToList();
            int eq = inner.FindIndex(t => t.IsPunct("="));
            if (eq >= 0) inner = inner.Skip(eq + 1).ToList();
            specs.Add((vars, string.Concat(inner.Select(t => t.Text))));
            pos = close + 1;
        }
        s.Editor.Transform("Alter Type", () =>
        {
            var ds = s.Dataset;
            foreach (var (vars, fmt) in specs)
            {
                var (type, w, d) = Transforms.ParseFormat(fmt);
                foreach (var v0 in vars)
                {
                    var v = ds.Find(v0.Name)!;
                    if (v.Type != type) ds.ChangeType(v, type);
                    v.Width = w;
                    v.Decimals = type.IsString() ? 0 : d;
                    if (v.IsString)
                    {
                        var col = ds.GetString(v);
                        ds.ReplaceColumn(v, new StringColumn(col.Values.Select(x => x.Length > w ? x[..w] : x)));
                    }
                }
            }
            ds.NotifyReset();
        });
    }
}
