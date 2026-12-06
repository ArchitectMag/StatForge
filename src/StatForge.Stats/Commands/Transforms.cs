using System.Globalization;
using StatForge.Core.Data;
using StatForge.Core.Output;
using StatForge.Stats.Syntax;

namespace StatForge.Stats.Commands;

/// <summary>Data and dictionary transformation commands. They are executed immediately (like the SPSS GUI default).</summary>
public static class Transforms
{
    public static void RegisterAll()
    {
        Session.Register("COMPUTE", "Compute", Compute, silent: true);
        Session.Register("IF", "If", If, silent: true);
        Session.Register("RECODE", "Recode", Recode, silent: true);
        Session.Register("COUNT", "Count", Count, silent: true);
        Session.Register("SELECT IF", "Select If", SelectIf, silent: true);
        Session.Register("FILTER", "Filter", Filter, silent: true);
        Session.Register("USE", "Use", (s, _, _) => s.FilterVariable = null, silent: true);
        Session.Register("WEIGHT", "Weight", Weight, silent: true);
        Session.Register("SPLIT FILE", "Split File", SplitFile, silent: true);
        Session.Register("SORT CASES", "Sort Cases", SortCases, silent: true);
        Session.Register("VARIABLE LABELS", "Variable Labels", VariableLabels, silent: true);
        Session.Register("VALUE LABELS", "Value Labels", (s, c, p) => ValueLabels(s, c, replace: true), silent: true);
        Session.Register("ADD VALUE LABELS", "Add Value Labels", (s, c, p) => ValueLabels(s, c, replace: false), silent: true);
        Session.Register("MISSING VALUES", "Missing Values", MissingValues, silent: true);
        Session.Register("VARIABLE LEVEL", "Variable Level", VariableLevel, silent: true);
        Session.Register("VARIABLE ROLE", "Variable Role", VariableRoleCmd, silent: true);
        Session.Register("FORMATS", "Formats", Formats, silent: true);
        Session.Register("STRING", "String", (s, c, p) => Declare(s, c, isString: true), silent: true);
        Session.Register("NUMERIC", "Numeric", (s, c, p) => Declare(s, c, isString: false), silent: true);
        Session.Register("DELETE", "Delete Variables", DeleteVariables, silent: true);
        Session.Register("RENAME", "Rename Variables", RenameVariables, silent: true);
        Session.Register("AUTORECODE", "Autorecode", AutoRecode);
        Session.Register("EXECUTE", "Execute", (_, _, _) => { }, silent: true);
        Session.Register("DATASET NAME", "Dataset Name", (s, c, _) => { if (c.Main.Tokens.Count > 0) s.Dataset.Name = c.Main.Tokens[0].Text; }, silent: true);
        Session.Register("DATASET ACTIVATE", "Dataset Activate", (_, _, _) => { }, silent: true);
        Session.Register("NEW FILE", "New File", (s, _, _) => s.ReplaceDataset(new Dataset()), silent: true);
        Session.Register("DISPLAY DICTIONARY", "File Information", DisplayDictionary);
        Session.Register("DISPLAY", "File Information", DisplayDictionary);
    }

    // ---- helpers --------------------------------------------------------------------------------

    internal static List<Token> StripParens(List<Token> t) =>
        t.Count >= 2 && t[0].IsPunct("(") && t[^1].IsPunct(")") ? t.Skip(1).Take(t.Count - 2).ToList() : t;

    /// <summary>Splits raw tokens on top-level "/" separators.</summary>
    internal static List<List<Token>> SlashGroups(List<Token> raw)
    {
        var groups = new List<List<Token>> { new() };
        int depth = 0;
        foreach (var t in raw)
        {
            if (t.IsPunct("(")) depth++;
            if (t.IsPunct(")")) depth--;
            if (depth == 0 && t.IsPunct("/")) { groups.Add([]); continue; }
            groups[^1].Add(t);
        }
        return groups.Where(g => g.Count > 0).ToList();
    }

    internal static Variable GetOrCreateNumeric(Dataset ds, string name)
    {
        var v = ds.Find(name);
        if (v != null) return v;
        if (!Variable.IsValidName(name, out var err)) throw new SyntaxException(err);
        return ds.AddVariable(name);
    }

    private static void AssignAll(Session s, Variable target, Func<int, XValue> value, Func<int, bool>? condition = null)
    {
        var ds = s.Dataset;
        if (target.IsString)
        {
            var old = ds.GetString(target);
            var data = new string[ds.CaseCount];
            for (int r = 0; r < ds.CaseCount; r++)
            {
                if (condition != null && !condition(r)) { data[r] = old[r]; continue; }
                var x = value(r);
                if (!x.IsString) throw new SyntaxException($"A numeric value cannot be assigned to the string variable {target.Name}.");
                string sv = x.S!;
                data[r] = sv.Length > target.Width ? sv[..target.Width] : sv;
            }
            ds.ReplaceColumn(target, new StringColumn(data));
        }
        else
        {
            var old = ds.GetNumeric(target);
            var data = new double[ds.CaseCount];
            for (int r = 0; r < ds.CaseCount; r++)
            {
                if (condition != null && !condition(r)) { data[r] = old[r]; continue; }
                var x = value(r);
                if (x.IsString) throw new SyntaxException($"A string value cannot be assigned to the numeric variable {target.Name}.");
                data[r] = x.N;
            }
            ds.ReplaceColumn(target, new NumericColumn(data));
        }
    }

    // ---- COMPUTE / IF / COUNT -------------------------------------------------------------------

    private static (string Target, List<Token> Expr) SplitAssignment(List<Token> raw, string cmd)
    {
        int eq = raw.FindIndex(t => t.IsPunct("="));
        if (eq != 1 || raw[0].Kind != TokenKind.Identifier) throw new SyntaxException($"{cmd}: expected \"target = expression\".");
        return (raw[0].Text, raw.Skip(2).ToList());
    }

    private static void Compute(Session s, Command c, OutputProcedure p)
    {
        var (target, expr) = SplitAssignment(c.Raw, "COMPUTE");
        s.Editor.Transform("Compute " + target, () =>
        {
            var f = ExpressionCompiler.Compile(s.Dataset, expr, s.Vectors);
            AssignAll(s, GetOrCreateNumeric(s.Dataset, target), f);
        });
    }

    private static void If(Session s, Command c, OutputProcedure p)
    {
        var raw = c.Raw;
        if (raw.Count == 0 || !raw[0].IsPunct("(")) throw new SyntaxException("IF: the condition must be in parentheses.");
        int depth = 0, close = -1;
        for (int i = 0; i < raw.Count; i++)
        {
            if (raw[i].IsPunct("(")) depth++;
            if (raw[i].IsPunct(")") && --depth == 0) { close = i; break; }
        }
        if (close < 0) throw new SyntaxException("IF: unbalanced parentheses.");
        var cond = raw.Skip(1).Take(close - 1).ToList();
        var (target, expr) = SplitAssignment(raw.Skip(close + 1).ToList(), "IF");
        s.Editor.Transform("If " + target, () =>
        {
            var fc = ExpressionCompiler.Compile(s.Dataset, cond, s.Vectors);
            var fv = ExpressionCompiler.Compile(s.Dataset, expr, s.Vectors);
            AssignAll(s, GetOrCreateNumeric(s.Dataset, target), fv, r => fc(r).N == 1);
        });
    }

    private static void Count(Session s, Command c, OutputProcedure p)
    {
        // COUNT target = varlist (values) [varlist (values)] [/target = ...]
        s.Editor.Transform("Count", () =>
        {
            foreach (var g in SlashGroups(c.Raw))
            {
                var (target, spec) = SplitAssignment(g, "COUNT");
                var ds = s.Dataset;
                var tv = GetOrCreateNumeric(ds, target);
                var parts = new List<(List<Variable> Vars, List<RecodeRange> Values)>();
                int pos = 0;
                while (pos < spec.Count)
                {
                    var vars = VarList.Resolve(ds, spec, ref pos, stopAtKeyword: false);
                    if (pos >= spec.Count || !spec[pos].IsPunct("(")) throw new SyntaxException("COUNT: expected a value list in parentheses.");
                    int close = spec.FindIndex(pos, t => t.IsPunct(")"));
                    var values = ParseOldValues(spec.Skip(pos + 1).Take(close - pos - 1).ToList());
                    parts.Add((vars, values));
                    pos = close + 1;
                }
                AssignAll(s, tv, r =>
                {
                    int n = 0;
                    foreach (var (vars, values) in parts)
                        foreach (var v in vars)
                            if (values.Any(rr => rr.Matches(s, v, r))) n++;
                    return XValue.Num(n);
                });
            }
        });
    }

    // ---- RECODE ---------------------------------------------------------------------------------

    private sealed record RecodeRange(double Lo, double Hi, string? Str, bool Missing, bool SysMis, bool Else)
    {
        public bool Matches(Session s, Variable v, int row)
        {
            if (Else) return true;
            if (v.IsString)
            {
                string val = s.Dataset.GetString(v)[row].TrimEnd();
                if (Missing) return v.Missing.IsUserMissing(val);
                return Str != null && Str.TrimEnd() == val;
            }
            double d = s.Dataset.GetNumeric(v)[row];
            if (SysMis) return double.IsNaN(d);
            if (Missing) return double.IsNaN(d) || v.Missing.IsUserMissing(d);
            if (double.IsNaN(d) || Str != null) return false;
            return d >= Lo && d <= Hi;
        }
    }

    private static List<RecodeRange> ParseOldValues(List<Token> t)
    {
        var list = new List<RecodeRange>();
        int i = 0;
        while (i < t.Count)
        {
            if (t[i].IsPunct(",")) { i++; continue; }
            if (t[i].Is("ELSE")) { list.Add(new(0, 0, null, false, false, true)); i++; continue; }
            if (t[i].Is("MISSING")) { list.Add(new(0, 0, null, true, false, false)); i++; continue; }
            if (t[i].Is("SYSMIS")) { list.Add(new(0, 0, null, false, true, false)); i++; continue; }
            if (t[i].Kind == TokenKind.String) { list.Add(new(0, 0, t[i].Text, false, false, false)); i++; continue; }

            double lo = ReadBound(t, ref i, low: true);
            double hi = lo;
            if (i < t.Count && t[i].Is("THRU")) { i++; hi = ReadBound(t, ref i, low: false); }
            list.Add(new(lo, hi, null, false, false, false));
        }
        return list;
    }

    private static double ReadBound(List<Token> t, ref int i, bool low)
    {
        if (t[i].Is("LOWEST") || t[i].Is("LO")) { i++; return double.NegativeInfinity; }
        if (t[i].Is("HIGHEST") || t[i].Is("HI")) { i++; return double.PositiveInfinity; }
        double sign = 1;
        if (t[i].IsPunct("-")) { sign = -1; i++; }
        if (t[i].Kind != TokenKind.Number) throw new SyntaxException($"RECODE: unexpected '{t[i]}' in value specification.");
        return sign * t[i++].Number;
    }

    private sealed record RecodeNew(double Num, string? Str, bool Copy);

    private static void Recode(Session s, Command c, OutputProcedure p)
    {
        s.Editor.Transform("Recode", () =>
        {
            var ds = s.Dataset;
            foreach (var g in SlashGroups(c.Raw))
            {
                int pos = 0;
                var sources = VarList.Resolve(ds, g, ref pos, stopAtKeyword: true);
                if (sources.Count == 0) throw new SyntaxException("RECODE: expected a variable list.");
                var rules = new List<(List<RecodeRange> Old, RecodeNew New)>();
                while (pos < g.Count && g[pos].IsPunct("("))
                {
                    int close = g.FindIndex(pos, t => t.IsPunct(")"));
                    var inner = g.Skip(pos + 1).Take(close - pos - 1).ToList();
                    int eq = inner.FindIndex(t => t.IsPunct("="));
                    if (eq < 0) throw new SyntaxException("RECODE: each value specification needs '='.");
                    var oldv = ParseOldValues(inner.Take(eq).ToList());
                    var nt = inner.Skip(eq + 1).ToList();
                    RecodeNew nv = nt switch
                    {
                        [{ Kind: TokenKind.String } st] => new(double.NaN, st.Text, false),
                        [var k] when k.Is("SYSMIS") => new(double.NaN, null, false),
                        [var k] when k.Is("COPY") => new(double.NaN, null, true),
                        [{ Kind: TokenKind.Number } n] => new(n.Number, null, false),
                        [var m, { Kind: TokenKind.Number } n] when m.IsPunct("-") => new(-n.Number, null, false),
                        _ => throw new SyntaxException("RECODE: invalid new value."),
                    };
                    rules.Add((oldv, nv));
                    pos = close + 1;
                }

                List<Variable> targets = sources;
                var existed = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
                bool into = pos < g.Count && g[pos].Is("INTO");
                if (into)
                {
                    pos++;
                    var names = g.Skip(pos).Where(t => t.Kind == TokenKind.Identifier).Select(t => t.Text).ToList();
                    if (names.Count != sources.Count) throw new SyntaxException("RECODE: INTO must name as many variables as are recoded.");
                    bool newIsString = rules.Any(r => r.New.Str != null);
                    foreach (var n in names) if (ds.Find(n) != null) existed.Add(n);
                    targets = names.Select(n => ds.Find(n) ?? (newIsString ? CreateString(ds, n, rules.Max(r => r.New.Str?.Length ?? 1)) : ds.AddVariable(n))).ToList();
                }

                for (int k = 0; k < sources.Count; k++)
                {
                    var src = sources[k];
                    var dst = targets[k];
                    bool keepExisting = existed.Contains(dst.Name);
                    AssignAll(s, dst, r =>
                    {
                        foreach (var (oldv, nv) in rules)
                        {
                            if (!oldv.Any(o => o.Matches(s, src, r))) continue;
                            if (nv.Copy) return src.IsString ? XValue.Str(ds.GetString(src)[r]) : XValue.Num(ds.GetNumeric(src)[r]);
                            return nv.Str != null ? XValue.Str(nv.Str) : XValue.Num(nv.Num);
                        }
                        // Unmatched: unchanged in place; system-missing/blank for INTO targets.
                        if (!into) return src.IsString ? XValue.Str(ds.GetString(src)[r]) : XValue.Num(ds.GetNumeric(src)[r]);
                        if (dst.IsString) return XValue.Str(ds.GetString(dst)[r]);
                        return keepExisting ? XValue.Num(ds.GetNumeric(dst)[r]) : XValue.Missing;
                    });
                }
            }
        });
    }

    private static Variable CreateString(Dataset ds, string name, int width)
    {
        var v = new Variable(name, VariableType.String) { Width = System.Math.Max(1, width) };
        return ds.InsertVariable(ds.VariableCount, v);
    }

    private static void AutoRecode(Session s, Command c, OutputProcedure p)
    {
        var src = VarList.Resolve(s.Dataset, c.VariablesSpec());
        var into = c.Sub("INTO")?.Tokens.Select(t => t.Text).ToList() ?? throw new SyntaxException("AUTORECODE: /INTO is required.");
        if (into.Count != src.Count) throw new SyntaxException("AUTORECODE: /INTO must name one new variable per source variable.");
        bool desc = c.HasSub("DESCENDING");
        s.Editor.Transform("Automatic Recode", () =>
        {
            var ds = s.Dataset;
            for (int k = 0; k < src.Count; k++)
            {
                var v = ds.Find(src[k].Name)!;
                if (ds.Find(into[k]) != null) throw new SyntaxException($"AUTORECODE: variable {into[k]} already exists.");
                var keys = Enumerable.Range(0, ds.CaseCount).Where(r => !s.IsMissing(v, r))
                    .Select(r => v.IsString ? (object)ds.GetString(v)[r] : ds.GetNumeric(v)[r]).Distinct().ToList();
                keys = (desc ? keys.OrderByDescending(x => x) : keys.OrderBy(x => x)).ToList();
                var map = keys.Select((key, i) => (key, i + 1)).ToDictionary(x => x.key, x => (double)x.Item2);
                var nv = ds.AddVariable(into[k]);
                nv.Decimals = 0;
                nv.Measure = MeasureLevel.Nominal;
                nv.Label = v.Label;
                foreach (var (key, code) in map)
                    nv.ValueLabels.Set(code, key is string str ? Session.Label(v, str) : Session.FormatValue(v, (double)key));
                AssignAll(s, nv, r =>
                {
                    if (s.IsMissing(v, r)) return XValue.Missing;
                    object key = v.IsString ? ds.GetString(v)[r] : ds.GetNumeric(v)[r];
                    return XValue.Num(map[key]);
                });
                var t = p.Add(new PivotTable(v.Name) { RowLabelLevels = 1 }).Headers("Old Value", "New Value", "Value Label");
                t.ColumnHeaders.Clear();
                t.Headers("New Value", "Value Label");
                t.CornerLabels.Add("Old Value");
                foreach (var (key, code) in map)
                    t.AddRow(key is string str ? str : Session.Fmt((double)key), Cell.Count(code), nv.ValueLabels.Get(code) ?? "");
            }
        });
    }

    // ---- case selection -------------------------------------------------------------------------

    private static void SelectIf(Session s, Command c, OutputProcedure p)
    {
        var expr = StripParens(c.Raw);
        s.Editor.Transform("Select If", () =>
        {
            var f = ExpressionCompiler.Compile(s.Dataset, expr, s.Vectors);
            var keep = Enumerable.Range(0, s.Dataset.CaseCount).Where(r => f(r).N == 1).ToList();
            s.Dataset.ReorderCases(keep);
        });
    }

    private static void Filter(Session s, Command c, OutputProcedure p)
    {
        if (c.Main.Tokens.Count > 0 && c.Main.Tokens[0].Is("OFF")) { s.FilterVariable = null; return; }
        var t = c.Main.Tokens;
        if (t.Count < 2 || !t[0].Is("BY")) throw new SyntaxException("FILTER: expected BY variable or OFF.");
        var v = s.Dataset.Find(t[1].Text) ?? throw new SyntaxException($"Variable {t[1].Text} does not exist.");
        if (v.IsString) throw new SyntaxException("FILTER: the filter variable must be numeric.");
        s.FilterVariable = v;
    }

    private static void Weight(Session s, Command c, OutputProcedure p)
    {
        var t = c.Main.Tokens;
        if (t.Count > 0 && t[0].Is("OFF")) { s.WeightVariable = null; return; }
        if (t.Count < 2 || !t[0].Is("BY")) throw new SyntaxException("WEIGHT: expected BY variable or OFF.");
        var v = s.Dataset.Find(t[1].Text) ?? throw new SyntaxException($"Variable {t[1].Text} does not exist.");
        if (v.IsString) throw new SyntaxException("WEIGHT: the weight variable must be numeric.");
        s.WeightVariable = v;
    }

    private static void SplitFile(Session s, Command c, OutputProcedure p)
    {
        var t = c.Main.Tokens;
        if (t.Count > 0 && t[0].Is("OFF")) { s.SetSplit(SplitMode.None, []); return; }
        var mode = SplitMode.Layered;
        int pos = 0;
        if (pos < t.Count && t[pos].Is("SEPARATE")) { mode = SplitMode.Separate; pos++; }
        else if (pos < t.Count && t[pos].Is("LAYERED")) pos++;
        if (pos >= t.Count || !t[pos].Is("BY")) throw new SyntaxException("SPLIT FILE: expected BY variable list or OFF.");
        pos++;
        var vars = VarList.Resolve(s.Dataset, t, ref pos, stopAtKeyword: false);
        if (vars.Count == 0 || vars.Count > 8) throw new SyntaxException("SPLIT FILE: specify 1 to 8 variables.");
        s.SetSplit(mode, vars);
    }

    private static void SortCases(Session s, Command c, OutputProcedure p)
    {
        var t = c.Main.Tokens;
        int pos = t.Count > 0 && t[0].Is("BY") ? 1 : 0;
        var keys = new List<(Variable V, bool Desc)>();
        while (pos < t.Count)
        {
            var vars = VarList.Resolve(s.Dataset, t, ref pos, stopAtKeyword: false);
            bool desc = false;
            if (pos + 2 < t.Count + 1 && pos < t.Count && t[pos].IsPunct("("))
            {
                desc = t[pos + 1].Is("D");
                pos += 3;
            }
            keys.AddRange(vars.Select(v => (v, desc)));
            if (vars.Count == 0 && pos < t.Count) throw new SyntaxException($"SORT CASES: unexpected '{t[pos]}'.");
        }
        if (keys.Count == 0) throw new SyntaxException("SORT CASES: no sort variables given.");
        s.Editor.Transform("Sort Cases", () =>
        {
            var ds = s.Dataset;
            var resolved = keys.Select(k => (V: ds.Find(k.V.Name)!, k.Desc)).ToList();
            var order = Enumerable.Range(0, ds.CaseCount).ToList();
            // Stable sort; system-missing sorts first (lowest), as in SPSS.
            order = order.OrderBy(i => 0).ToList();
            IOrderedEnumerable<int>? sorted = null;
            foreach (var (v, desc) in resolved)
            {
                Func<int, IComparable> key = v.IsString
                    ? r => ds.GetString(v)[r]
                    : r => double.IsNaN(ds.GetNumeric(v)[r]) ? double.NegativeInfinity : ds.GetNumeric(v)[r];
                if (sorted == null) sorted = desc ? order.OrderByDescending(key) : order.OrderBy(key);
                else sorted = desc ? sorted.ThenByDescending(key) : sorted.ThenBy(key);
            }
            ds.ReorderCases(sorted!.ToList());
        });
    }

    // ---- dictionary -----------------------------------------------------------------------------

    private static void VariableLabels(Session s, Command c, OutputProcedure p)
    {
        var t = c.Raw.Where(x => !x.IsPunct("/")).ToList();
        var pairs = new List<(Variable V, string Label)>();
        int i = 0;
        while (i < t.Count)
        {
            var v = s.Dataset.Find(t[i].Text) ?? throw new SyntaxException($"Variable {t[i].Text} does not exist.");
            if (i + 1 >= t.Count || t[i + 1].Kind != TokenKind.String) throw new SyntaxException($"VARIABLE LABELS: expected a quoted label after {v.Name}.");
            pairs.Add((v, t[i + 1].Text));
            i += 2;
        }
        s.Editor.Transform("Variable Labels", () =>
        {
            foreach (var (v, l) in pairs) s.Dataset.Find(v.Name)!.Label = l;
            s.Dataset.NotifyReset();
        });
    }

    private static void ValueLabels(Session s, Command c, bool replace)
    {
        var groups = SlashGroups(c.Raw);
        s.Editor.Transform("Value Labels", () =>
        {
            foreach (var g in groups)
            {
                int pos = 0;
                var vars = VarList.Resolve(s.Dataset, g, ref pos, stopAtKeyword: true);
                if (vars.Count == 0) throw new SyntaxException("VALUE LABELS: expected a variable list.");
                if (replace) foreach (var v in vars) v.ValueLabels.Clear();
                while (pos < g.Count)
                {
                    double sign = 1;
                    if (g[pos].IsPunct("-")) { sign = -1; pos++; }
                    var val = g[pos];
                    if (pos + 1 >= g.Count || g[pos + 1].Kind != TokenKind.String) throw new SyntaxException("VALUE LABELS: expected value 'label' pairs.");
                    string label = g[pos + 1].Text;
                    foreach (var v in vars)
                    {
                        if (v.IsString)
                        {
                            if (val.Kind != TokenKind.String) throw new SyntaxException($"VALUE LABELS: {v.Name} is a string variable; values must be quoted.");
                            v.ValueLabels.Set(val.Text, label);
                        }
                        else
                        {
                            if (val.Kind != TokenKind.Number) throw new SyntaxException($"VALUE LABELS: {v.Name} is numeric; values must be numbers.");
                            v.ValueLabels.Set(sign * val.Number, label);
                        }
                    }
                    pos += 2;
                }
            }
            s.Dataset.NotifyReset();
        });
    }

    private static void MissingValues(Session s, Command c, OutputProcedure p)
    {
        var groups = SlashGroups(c.Raw);
        s.Editor.Transform("Missing Values", () =>
        {
            foreach (var g in groups)
            {
                int pos = 0;
                var vars = VarList.Resolve(s.Dataset, g, ref pos, stopAtKeyword: true);
                if (pos >= g.Count || !g[pos].IsPunct("(")) throw new SyntaxException("MISSING VALUES: expected a value list in parentheses.");
                var inner = StripParens(g.Skip(pos).ToList()).Where(t => !t.IsPunct(",")).ToList();
                foreach (var v in vars)
                {
                    if (inner.Count == 0) { v.Missing = MissingSpec.None; continue; }
                    if (v.IsString) { v.Missing = MissingSpec.Discrete(inner.Select(t => t.Text).ToArray()); continue; }
                    var ranges = ParseOldValues(inner);
                    var range = ranges.FirstOrDefault(r => r.Lo != r.Hi);
                    var discrete = ranges.Where(r => r.Lo == r.Hi).Select(r => r.Lo).ToArray();
                    v.Missing = range != null
                        ? MissingSpec.Range(double.IsNegativeInfinity(range.Lo) ? double.MinValue : range.Lo,
                            double.IsPositiveInfinity(range.Hi) ? double.MaxValue : range.Hi,
                            discrete.Length > 0 ? discrete[0] : null)
                        : MissingSpec.Discrete(discrete);
                }
            }
            s.Dataset.NotifyReset();
        });
    }

    private static void VariableLevel(Session s, Command c, OutputProcedure p)
    {
        var groups = SlashGroups(c.Raw);
        s.Editor.Transform("Variable Level", () =>
        {
            foreach (var g in groups)
            {
                int pos = 0;
                var vars = VarList.Resolve(s.Dataset, g, ref pos, stopAtKeyword: true);
                var level = StripParens(g.Skip(pos).ToList()).FirstOrDefault();
                var m = level.Text?.ToUpperInvariant() switch
                {
                    "SCALE" => MeasureLevel.Scale,
                    "ORDINAL" => MeasureLevel.Ordinal,
                    "NOMINAL" => MeasureLevel.Nominal,
                    _ => throw new SyntaxException("VARIABLE LEVEL: expected (SCALE), (ORDINAL) or (NOMINAL)."),
                };
                foreach (var v in vars)
                {
                    if (v.IsString && m == MeasureLevel.Scale) throw new SyntaxException($"VARIABLE LEVEL: string variable {v.Name} cannot be SCALE.");
                    v.Measure = m;
                }
            }
            s.Dataset.NotifyReset();
        });
    }

    private static void VariableRoleCmd(Session s, Command c, OutputProcedure p)
    {
        s.Editor.Transform("Variable Role", () =>
        {
            foreach (var sub in c.Subcommands)
            {
                var role = sub.Name switch
                {
                    "INPUT" => VariableRole.Input, "TARGET" => VariableRole.Target, "BOTH" => VariableRole.Both,
                    "NONE" => VariableRole.None, "PARTITION" => VariableRole.Partition, "SPLIT" => VariableRole.Split,
                    _ => throw new SyntaxException($"VARIABLE ROLE: unknown role {sub.Name}."),
                };
                foreach (var v in VarList.Resolve(s.Dataset, sub.Tokens)) v.Role = role;
            }
            s.Dataset.NotifyReset();
        });
    }

    internal static (VariableType Type, int Width, int Decimals) ParseFormat(string f)
    {
        f = f.ToUpperInvariant();
        int i = 0;
        while (i < f.Length && char.IsLetter(f[i])) i++;
        string kind = f[..i];
        var nums = f[i..].Split('.');
        int w = nums.Length > 0 && int.TryParse(nums[0], out var ww) ? ww : 8;
        int d = nums.Length > 1 && int.TryParse(nums[1], out var dd) ? dd : 0;
        var type = kind switch
        {
            "F" => VariableType.Numeric, "COMMA" => VariableType.Comma, "DOT" => VariableType.Dot, "DOLLAR" => VariableType.Dollar,
            "E" => VariableType.ScientificNotation, "N" => VariableType.RestrictedNumeric, "A" => VariableType.String,
            "DATE" or "ADATE" or "EDATE" or "SDATE" or "DATETIME" => VariableType.Date,
            _ => throw new SyntaxException($"Unknown format {f}."),
        };
        return (type, w, d);
    }

    internal static void Formats(Session s, Command c, OutputProcedure p)
    {
        var groups = SlashGroups(c.Raw);
        s.Editor.Transform("Formats", () =>
        {
            foreach (var g in groups)
            {
                int pos = 0;
                var vars = VarList.Resolve(s.Dataset, g, ref pos, stopAtKeyword: true);
                var spec = string.Concat(StripParens(g.Skip(pos).ToList()).Select(t => t.Text));
                var (type, w, d) = ParseFormat(spec);
                foreach (var v in vars)
                {
                    if (v.IsString || type == VariableType.String) throw new SyntaxException("FORMATS cannot change a variable between string and numeric.");
                    if (v.Type != type) s.Dataset.ChangeType(v, type);
                    v.Width = w;
                    v.Decimals = d;
                }
            }
            s.Dataset.NotifyReset();
        });
    }

    private static void Declare(Session s, Command c, bool isString)
    {
        var groups = SlashGroups(c.Raw);
        s.Editor.Transform(isString ? "String" : "Numeric", () =>
        {
            foreach (var g in groups)
            {
                var names = g.TakeWhile(t => !t.IsPunct("(")).Where(t => t.Kind == TokenKind.Identifier).Select(t => t.Text).ToList();
                var spec = string.Concat(StripParens(g.SkipWhile(t => !t.IsPunct("(")).ToList()).Select(t => t.Text));
                var (type, w, d) = spec.Length > 0 ? ParseFormat(spec) : (isString ? VariableType.String : VariableType.Numeric, 8, 2);
                if (type.IsString() != isString) throw new SyntaxException(isString ? "STRING requires an A format." : "NUMERIC requires a numeric format.");
                foreach (var n in names)
                {
                    if (s.Dataset.Find(n) != null) throw new SyntaxException($"Variable {n} already exists.");
                    var v = s.Dataset.InsertVariable(s.Dataset.VariableCount, new Variable(n, type));
                    v.Width = w;
                    v.Decimals = isString ? 0 : d;
                }
            }
        });
    }

    private static void DeleteVariables(Session s, Command c, OutputProcedure p)
    {
        var t = c.Main.Tokens;
        if (t.Count == 0 || !t[0].Is("VARIABLES")) throw new SyntaxException("Expected DELETE VARIABLES.");
        var vars = VarList.Resolve(s.Dataset, t.Skip(1).ToList());
        s.Editor.Transform("Delete Variables", () =>
        {
            foreach (var v in vars) s.Dataset.RemoveVariable(s.Dataset.IndexOf(v.Name));
        });
    }

    private static void RenameVariables(Session s, Command c, OutputProcedure p)
    {
        var t = c.Main.Tokens;
        if (t.Count == 0 || !t[0].Is("VARIABLES")) throw new SyntaxException("Expected RENAME VARIABLES.");
        var pairs = new List<(string Old, string New)>();
        var ids = t.Skip(1).Where(x => x.Kind == TokenKind.Identifier).Select(x => x.Text).ToList();
        int eqCount = t.Count(x => x.IsPunct("="));
        if (eqCount == 0 || ids.Count % 2 != 0) throw new SyntaxException("RENAME VARIABLES: expected (old = new) pairs.");
        if (eqCount == 1)
        {
            int half = ids.Count / 2;
            for (int i = 0; i < half; i++) pairs.Add((ids[i], ids[half + i]));
        }
        else for (int i = 0; i < ids.Count; i += 2) pairs.Add((ids[i], ids[i + 1]));
        s.Editor.Transform("Rename Variables", () =>
        {
            foreach (var (o, n) in pairs)
            {
                var v = s.Dataset.Find(o) ?? throw new SyntaxException($"Variable {o} does not exist.");
                s.Dataset.RenameVariable(v, n);
            }
        });
    }

    // ---- DISPLAY DICTIONARY ---------------------------------------------------------------------

    internal static string PrintFormat(Variable v) => v.Type switch
    {
        VariableType.String => $"A{v.Width}",
        VariableType.Comma => $"COMMA{v.Width}.{v.Decimals}",
        VariableType.Dot => $"DOT{v.Width}.{v.Decimals}",
        VariableType.Dollar => $"DOLLAR{v.Width}.{v.Decimals}",
        VariableType.ScientificNotation => $"E{v.Width}.{v.Decimals}",
        VariableType.Date => "DATE11",
        VariableType.RestrictedNumeric => $"N{v.Width}",
        _ => $"F{v.Width}.{v.Decimals}",
    };

    internal static void DisplayDictionary(Session s, Command c, OutputProcedure p)
    {
        var ds = s.Dataset;
        // DISPLAY DICTIONARY /VARIABLES=list limits the tables to those variables.
        var shown = c.Sub("VARIABLES") is { Tokens.Count: > 0 } vs ? VarList.Resolve(ds, vs.Tokens) : ds.Variables.ToList();
        var info = p.Add(new PivotTable("Variable Information"));
        info.CornerLabels.Add("Variable");
        info.Headers("Position", "Label", "Measurement Level", "Role", "Column Width", "Alignment", "Print Format", "Write Format", "Missing Values");
        foreach (var v in shown)
        {
            int i = ds.Variables.ToList().IndexOf(v);
            info.AddRow(v.Name, Cell.Count(i + 1), v.Label.Length > 0 ? v.Label : "<none>", v.Measure.ToString(), v.Role.ToString(),
                Cell.Count(v.Columns), v.Align.ToString(), PrintFormat(v), PrintFormat(v), v.Missing.IsEmpty ? "" : v.Missing.ToString());
        }
        info.Footnotes.Add("Variables in the working file");

        var labelled = shown.Where(v => v.ValueLabels.Count > 0).ToList();
        if (labelled.Count == 0) return;
        var vals = p.Add(new PivotTable("Variable Values") { RowLabelLevels = 2 });
        vals.CornerLabels.AddRange(["Value", ""]);
        vals.Headers("Label");
        foreach (var v in labelled)
        {
            bool first = true;
            IEnumerable<(string Value, string Label)> items = v.IsString
                ? v.ValueLabels.Strings.Select(kv => (kv.Key, kv.Value))
                : v.ValueLabels.Numeric.Select(kv => (Dataset.FormatNumber(kv.Key, v), kv.Value));
            foreach (var (value, label) in items)
            {
                var row = vals.AddRow([first ? v.Name : "", value], Cell.Of(label));
                row.GroupStart = first;
                first = false;
            }
        }
    }
}
