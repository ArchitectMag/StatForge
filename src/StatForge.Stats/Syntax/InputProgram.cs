using System.Globalization;
using StatForge.Core.Data;
using StatForge.Core.Output;
using StatForge.Stats.Commands;

namespace StatForge.Stats.Syntax;

/// <summary>
/// INPUT PROGRAM … END INPUT PROGRAM (with DATA LIST, END CASE, END FILE, LEAVE, REREAD, REPEATING DATA) and
/// FILE TYPE … END FILE TYPE (MIXED, GROUPED, NESTED with RECORD TYPE). These build the active dataset case by case.
/// </summary>
internal static partial class BlockInterpreter
{
    /// <summary>The records of one data file (or of the inline data); DATA LIST commands reading the same file share it.</summary>
    internal sealed class Cursor(IReadOnlyList<string> lines)
    {
        public IReadOnlyList<string> Lines { get; } = lines;
        public int Next;
        public int Current = -1;
        public bool Reread;
        public int RereadOffset;
        public readonly Queue<string?> Pending = new();

        public string? Read(out int offset)
        {
            offset = 0;
            if (Reread && Current >= 0) { Reread = false; offset = RereadOffset; RereadOffset = 0; return Lines[Current]; }
            Reread = false;
            if (Next >= Lines.Count) return null;
            Current = Next++;
            return Lines[Current];
        }

        public string? CurrentLine => Current >= 0 ? Lines[Current] : null;
    }

    private sealed class InputContext
    {
        public required Func<string?, Cursor> CursorFor;
        public Cursor? Last;
        public Action Emit = () => { };
        public bool EndedByData;
        public int Ends;
    }

    private sealed class InputParse
    {
        public readonly List<string> Leave = [];
        public readonly List<(string Name, VariableType Type, int Width, int Decimals)> Declared = [];
        public bool HasRead, HasEndFile, HasCases;
    }

    [ThreadStatic] private static InputParse? _input;

    private static Action<int, string?> FieldWriter(Dataset ds, DataListSpec.Field fd)
    {
        var v = ds.Find(fd.Name)!;
        if (v.IsString)
        {
            var col = ds.GetString(v);
            return (row, text) =>
            {
                string sv = (text ?? "").TrimEnd();
                col[row] = sv.Length > v.Width ? sv[..v.Width] : sv;
            };
        }
        var n = ds.GetNumeric(v);
        return (row, text) => n[row] = SessionCommands.ToNumber(text, fd, out _);
    }

    private sealed class DataRead(DataListSpec spec, string? endVar) : Stmt
    {
        private InputContext _ctx = null!;
        private Cursor _cur = null!;
        private Action<int, string?>[] _set = [];
        private NumericColumn? _end;

        public override void Compile(Program p)
        {
            _ctx = p.Input!;
            _cur = _ctx.CursorFor(spec.File);
            _set = spec.Fields.Select(f => FieldWriter(p.Ds, f)).ToArray();
            _end = endVar == null ? null : p.Ds.GetNumeric(p.Ds.Find(endVar)!);
        }

        public override Flow Exec(int row)
        {
            _ctx.Last = _cur;
            switch (spec.Format)
            {
                case DataListSpec.Mode.Fixed:
                {
                    var recs = new string[spec.Records];
                    int first = 0;
                    for (int r = 0; r < spec.Records; r++)
                    {
                        var line = _cur.Read(out int off);
                        if (line == null) { if (r == 0) return AtEnd(row); line = ""; }
                        if (r == 0) first = off;
                        recs[r] = line;
                    }
                    for (int f = 0; f < spec.Fields.Count; f++)
                    {
                        var fd = spec.Fields[f];
                        _set[f](row, SessionCommands.FieldText(recs[fd.Record - 1], fd, fd.Record == 1 ? first : 0));
                    }
                    break;
                }
                case DataListSpec.Mode.List:
                {
                    string? line;
                    int off;
                    do line = _cur.Read(out off); while (line != null && line.Trim().Length == 0);
                    if (line == null) return AtEnd(row);
                    var values = SessionCommands.SplitFree(off > 0 && off < line.Length ? line[off..] : off >= line.Length && off > 0 ? "" : line);
                    for (int f = 0; f < _set.Length; f++) _set[f](row, f < values.Count ? values[f] : null);
                    break;
                }
                default:
                {
                    int n = _set.Length;
                    while (_cur.Pending.Count < n)
                    {
                        var line = _cur.Read(out int off);
                        if (line == null) break;
                        foreach (var v in SessionCommands.SplitFree(off > 0 && off < line.Length ? line[off..] : off > 0 ? "" : line)) _cur.Pending.Enqueue(v);
                    }
                    if (_cur.Pending.Count == 0) return AtEnd(row);
                    for (int f = 0; f < n; f++) _set[f](row, _cur.Pending.Count > 0 ? _cur.Pending.Dequeue() : null);
                    break;
                }
            }
            if (_end != null) _end[row] = 0;
            return Flow.Next;
        }

        private Flow AtEnd(int row)
        {
            // END=var: the first time the data run out the variable is set to 1 and the program goes on (usually to END FILE).
            if (_end != null && _ctx.Ends++ == 0) { _end[row] = 1; return Flow.Next; }
            _ctx.EndedByData = true;
            return Flow.Stop;
        }
    }

    private sealed class EndCase : Stmt
    {
        private InputContext _ctx = null!;
        public override void Compile(Program p) => _ctx = p.Input!;
        public override Flow Exec(int row) { _ctx.Emit(); return Flow.Next; }
    }

    private sealed class EndFile : Stmt
    {
        public override void Compile(Program p) { }
        public override Flow Exec(int row) => Flow.Stop;
    }

    private sealed class Reread(string? file, List<Token>? column) : Stmt
    {
        private InputContext _ctx = null!;
        private Func<int, XValue>? _col;

        public override void Compile(Program p)
        {
            _ctx = p.Input!;
            _col = column == null ? null : p.Expr(column);
        }

        public override Flow Exec(int row)
        {
            var cur = file != null ? _ctx.CursorFor(file) : _ctx.Last ?? _ctx.CursorFor(null);
            if (cur.Current < 0) return Flow.Next; // nothing read yet: the next DATA LIST reads the first record anyway
            cur.Reread = true;
            var c = _col?.Invoke(row);
            cur.RereadOffset = c is { IsMissing: false, IsString: false } ? System.Math.Max(0, (int)c.Value.N - 1) : 0;
            return Flow.Next;
        }
    }

    private sealed class RepeatingData(DataListSpec spec, int startBeg, int? startEnd, List<Token> occurs, List<Token>? length, int? contBeg, int? contEnd) : Stmt
    {
        private InputContext _ctx = null!;
        private Action<int, string?>[] _set = [];
        private Func<int, XValue> _occurs = null!;
        private Func<int, XValue>? _length;

        public override void Compile(Program p)
        {
            _ctx = p.Input!;
            _set = spec.Fields.Select(f => FieldWriter(p.Ds, f)).ToArray();
            _occurs = p.Expr(occurs);
            _length = length == null ? null : p.Expr(length);
        }

        public override Flow Exec(int row)
        {
            var cur = _ctx.Last ?? throw new SyntaxException("REPEATING DATA must follow a DATA LIST in the input program.");
            string line = cur.CurrentLine ?? "";
            var oc = _occurs(row);
            int n = oc.IsMissing || oc.IsString ? 0 : (int)oc.N;
            int len = _length?.Invoke(row) is { IsMissing: false, IsString: false } lv ? (int)lv.N : spec.Fields.Max(f => f.End);
            if (len <= 0) throw new SyntaxException("REPEATING DATA: LENGTH must be positive.");
            int pos = startBeg;
            bool Fits(int at, int? end, string l) => end is { } e ? at + len - 1 <= e : at <= l.Length;
            int? lim = startEnd;
            for (int k = 0; k < n; k++)
            {
                if (!Fits(pos, lim, line))
                {
                    if (contBeg == null) break;
                    var next = cur.Read(out _);
                    if (next == null) break;
                    line = next;
                    pos = contBeg.Value;
                    lim = contEnd;
                    if (!Fits(pos, lim, line)) break;
                }
                for (int f = 0; f < _set.Length; f++) _set[f](row, SessionCommands.FieldText(line, spec.Fields[f], pos - 1));
                _ctx.Emit();
                pos += len;
            }
            return Flow.Next;
        }
    }

    /// <summary>Input-program statements; false when the command is not one of them.</summary>
    private static bool ParseInputStatement(Session s, Command cmd, List<Stmt> list)
    {
        var info = _input!;
        switch (cmd.Name)
        {
            case "DATA LIST":
            {
                var spec = SessionCommands.ParseDataList(cmd);
                string? end = null;
                var raw = cmd.Raw;
                for (int k = 0; k + 2 < raw.Count && !raw[k].IsPunct("/"); k++)
                    if (raw[k].Is("END") && raw[k + 1].IsPunct("=")) end = raw[k + 2].Text;
                foreach (var f in spec.Fields) info.Declared.Add((f.Name, f.Type, f.Width, f.Type == VariableType.String ? 0 : f.Decimals));
                if (end != null) info.Declared.Add((end, VariableType.Numeric, 1, 0));
                list.Add(new DataRead(spec, end));
                info.HasRead = true;
                return true;
            }
            case "END CASE":
                list.Add(new EndCase());
                info.HasCases = true;
                return true;
            case "END FILE":
                list.Add(new EndFile());
                info.HasEndFile = true;
                return true;
            case "LEAVE":
            {
                var names = new List<string>();
                var t = cmd.Raw;
                for (int k = 0; k < t.Count; k++)
                {
                    if (t[k].Is("TO") && names.Count > 0 && k + 1 < t.Count) { names.AddRange(SessionCommands.Expand(names[^1], t[k + 1].Text).Skip(1)); k++; }
                    else if (t[k].Kind == TokenKind.Identifier) names.Add(t[k].Text);
                }
                info.Leave.AddRange(names);
                return true;
            }
            case "REREAD":
            {
                string? file = null;
                List<Token>? column = null;
                var t = cmd.Raw;
                for (int k = 0; k < t.Count; k++)
                {
                    if (t[k].Is("FILE") && k + 2 < t.Count && t[k + 1].IsPunct("=")) { file = t[k + 2].Text; k += 2; }
                    else if (t[k].Is("COLUMN") && k + 1 < t.Count && t[k + 1].IsPunct("="))
                    {
                        column = t.Skip(k + 2).TakeWhile(x => !x.IsPunct("/") && !x.Is("FILE")).ToList();
                        k += 1 + column.Count;
                    }
                }
                list.Add(new Reread(file, column));
                return true;
            }
            case "REPEATING DATA":
                list.Add(ParseRepeating(cmd, info));
                info.HasCases = true;
                return true;
            case "STRING":
            case "NUMERIC":
            {
                bool isString = cmd.Name == "STRING";
                var groups = new List<List<Token>> { new() };
                foreach (var tok in cmd.Raw) { if (tok.IsPunct("/")) groups.Add([]); else groups[^1].Add(tok); }
                foreach (var g in groups.Where(g => g.Count > 0))
                {
                    var names = g.TakeWhile(x => !x.IsPunct("(")).Where(x => x.Kind == TokenKind.Identifier).Select(x => x.Text).ToList();
                    string spec = string.Concat(g.SkipWhile(x => !x.IsPunct("(")).Where(x => !x.IsPunct("(") && !x.IsPunct(")")).Select(x => x.Text));
                    var (type, w, d) = spec.Length > 0 ? Transforms.ParseFormat(spec) : (isString ? VariableType.String : VariableType.Numeric, 8, 2);
                    if (type.IsString() != isString) throw new SyntaxException(isString ? "STRING requires an A format." : "NUMERIC requires a numeric format.");
                    foreach (var n in names) info.Declared.Add((n, type, w, isString ? 0 : d));
                }
                return true;
            }
            default:
                return false;
        }
    }

    private static (int Beg, int? End) ColumnRange(List<Token> v, string what)
    {
        if (v.Count == 0 || v[0].Kind != TokenKind.Number) throw new SyntaxException($"REPEATING DATA: {what} needs a column number.");
        int beg = (int)v[0].Number;
        if (v.Count >= 3 && v[1].IsPunct("-")) return (beg, (int)v[2].Number);
        if (v.Count >= 2 && v[1].Kind == TokenKind.Number && v[1].Number < 0) return (beg, -(int)v[1].Number);
        return (beg, null);
    }

    private static Stmt ParseRepeating(Command cmd, InputParse info)
    {
        List<Token>? Sub(string name)
        {
            if (cmd.Sub(name) is { } sub) return sub.Tokens.Where(x => !x.IsPunct("=")).ToList();
            var main = cmd.Main.Tokens;
            int k = main.FindIndex(x => x.Is(name));
            return k < 0 ? null : main.Skip(k + 1).SkipWhile(x => x.IsPunct("=")).TakeWhile(x => !(x.Kind == TokenKind.Identifier && x.Text.ToUpperInvariant() is "STARTS" or "OCCURS" or "LENGTH" or "CONTINUED" or "DATA" or "ID" or "FILE" or "ENCODING")).ToList();
        }
        var starts = Sub("STARTS") ?? throw new SyntaxException("REPEATING DATA: STARTS is required.");
        var occurs = Sub("OCCURS") ?? throw new SyntaxException("REPEATING DATA: OCCURS is required.");
        var data = cmd.Sub("DATA") ?? throw new SyntaxException("REPEATING DATA: /DATA is required.");
        var (sb, se) = ColumnRange(starts, "STARTS");
        var length = Sub("LENGTH");
        (int? cb, int? ce) = (null, null);
        if (cmd.Sub("CONTINUED") is { } cont)
        {
            var ct = cont.Tokens.Where(x => !x.IsPunct("=")).ToList();
            if (ct.Count == 0) cb = sb;
            else { var r = ColumnRange(ct, "CONTINUED"); (cb, ce) = (r.Beg, r.End); }
        }
        // The DATA specification is a FIXED DATA LIST variable list with columns relative to each repeating group.
        string specText = "DATA LIST FIXED / " + string.Join(" ", data.Tokens.Where(x => !(x.IsPunct("=") && data.Tokens.IndexOf(x) == 0)).Select(x => x.Kind == TokenKind.String ? "'" + x.Text + "'" : x.Text));
        var spec = SessionCommands.ParseDataList(Command.Parse(specText));
        foreach (var f in spec.Fields) info.Declared.Add((f.Name, f.Type, f.Width, f.Type == VariableType.String ? 0 : f.Decimals));
        return new RepeatingData(spec, sb, se, occurs, length is { Count: > 0 } ? length : null, cb, ce);
    }

    private static IEnumerable<Stmt> AllStatements(IEnumerable<Stmt> stmts)
    {
        foreach (var st in stmts)
        {
            yield return st;
            var inner = st switch { DoIf d => d.Branches.SelectMany(b => b.Body), Loop l => l.Body, _ => [] };
            foreach (var x in AllStatements(inner)) yield return x;
        }
    }

    /// <summary>Runs an input program (the commands between INPUT PROGRAM and END INPUT PROGRAM) and makes its cases the active dataset.</summary>
    public static void RunInputProgram(Session s, List<string> body, IReadOnlyList<string>? inline, OutputProcedure p)
    {
        List<Stmt> program;
        InputParse info = new();
        _input = info;
        try
        {
            int i = 0;
            program = ParseList(s, body, ref i);
            if (i < body.Count) throw new SyntaxException($"Unexpected {Head(body[i])} in the input program.");
        }
        finally { _input = null; }
        if (!info.HasRead && !info.HasCases && !info.HasEndFile && !program.Any())
            throw new SyntaxException("INPUT PROGRAM: the input program is empty.");

        var work = new Dataset();
        work.InsertCases(0, 1);
        void Add(string name, VariableType type, int width, int dec)
        {
            if (work.Find(name) != null) return;
            if (!Variable.IsValidName(name, out var err)) throw new SyntaxException(err);
            var v = new Variable(name, type) { Width = width, Decimals = dec };
            work.InsertVariable(work.VariableCount, v, type == VariableType.String ? new StringColumn(1) : new NumericColumn(1));
        }
        foreach (var d in info.Declared) Add(d.Name, d.Type, d.Width, d.Decimals);
        foreach (var n in Targets(program)) Add(n, VariableType.Numeric, 8, 2);

        Cursor? inlineCursor = null;
        var files = new Dictionary<string, Cursor>(StringComparer.OrdinalIgnoreCase);
        Cursor CursorFor(string? file)
        {
            if (file == null)
                return inlineCursor ??= new Cursor(inline ?? throw new SyntaxException("INPUT PROGRAM: a DATA LIST without FILE needs BEGIN DATA … END DATA right after END INPUT PROGRAM."));
            string path = s.ResolvePath(file);
            if (!files.TryGetValue(path, out var c))
            {
                if (!File.Exists(path)) throw new SyntaxException($"INPUT PROGRAM: the file {path} does not exist.");
                files[path] = c = new Cursor(File.ReadAllLines(path));
            }
            return c;
        }

        var outVars = work.Variables.Where(v => !v.Name.StartsWith('#')).ToList();
        var numOut = outVars.Select(v => v.IsString ? null : new List<double>()).ToList();
        var strOut = outVars.Select(v => v.IsString ? new List<string>() : null).ToList();
        var srcNum = outVars.Select(v => v.IsString ? null : work.GetNumeric(v)).ToList();
        var srcStr = outVars.Select(v => v.IsString ? work.GetString(v) : null).ToList();
        int cases = 0;
        var ctx = new InputContext { CursorFor = CursorFor };
        ctx.Emit = () =>
        {
            if (++cases > 20_000_000) throw new SyntaxException("INPUT PROGRAM: more than 20 million cases were created; check the END FILE / END CASE logic.");
            for (int k = 0; k < outVars.Count; k++)
            {
                if (srcNum[k] is { } n) numOut[k]!.Add(n[0]);
                else strOut[k]!.Add(srcStr[k]![0]);
            }
        };
        var prog = new Program(s, work, ctx);
        foreach (var st in program) st.Compile(prog);

        // Scratch and LEAVE variables keep their values between cases (starting at 0 / blank); the others are reset.
        var keep = new HashSet<string>(info.Leave, StringComparer.OrdinalIgnoreCase);
        var reset = work.Variables.Where(v => !v.Name.StartsWith('#') && !keep.Contains(v.Name)).ToList();
        foreach (var v in work.Variables)
        {
            if (v.IsString) work.GetString(v)[0] = "";
            else work.GetNumeric(v)[0] = v.Name.StartsWith('#') || keep.Contains(v.Name) ? 0 : double.NaN;
        }
        bool repeats = info.HasRead || info.HasEndFile;
        for (long pass = 0; ; pass++)
        {
            foreach (var v in reset)
            {
                if (v.IsString) work.GetString(v)[0] = "";
                else work.GetNumeric(v)[0] = double.NaN;
            }
            // The case being built when the data end or END FILE runs is not written.
            if (RunAll(program, 0) == Flow.Stop) break;
            if (!info.HasCases) ctx.Emit();
            if (!repeats) break;
            if (pass > 20_000_000) throw new SyntaxException("INPUT PROGRAM: the program does not end. Add END FILE, or read data with DATA LIST.");
        }

        var ds = new Dataset();
        if (cases > 0) ds.InsertCases(0, cases);
        for (int k = 0; k < outVars.Count; k++)
        {
            var v = outVars[k].CloneMetadata();
            ds.InsertVariable(ds.VariableCount, v, v.IsString ? new StringColumn(strOut[k]!) : new NumericColumn(numOut[k]!));
        }
        s.ReplaceDataset(ds);
    }

    // ---- FILE TYPE ------------------------------------------------------------------------------

    private sealed record KeySpec(string? Name, int Beg, int End, bool IsString);

    private static KeySpec? ParseKey(List<Token> t, string key)
    {
        int k = t.FindIndex(x => x.Is(key));
        if (k < 0 || k + 1 >= t.Count || !t[k + 1].IsPunct("=")) return null;
        int i = k + 2;
        string? name = null;
        if (i < t.Count && t[i].Kind == TokenKind.Identifier) name = t[i++].Text;
        if (i >= t.Count || t[i].Kind != TokenKind.Number) throw new SyntaxException($"FILE TYPE: {key}= needs a column location.");
        int beg = (int)t[i++].Number, end = beg;
        if (i + 1 < t.Count && t[i].IsPunct("-")) { end = (int)t[i + 1].Number; i += 2; }
        else if (i < t.Count && t[i].Kind == TokenKind.Number && t[i].Number < 0) { end = -(int)t[i].Number; i++; }
        bool str = i + 2 < t.Count && t[i].IsPunct("(") && t[i + 1].Text.StartsWith("A", StringComparison.OrdinalIgnoreCase);
        return new KeySpec(name, beg, end, str);
    }

    private sealed class RecordGroup
    {
        public bool Other, Skip;
        public readonly List<double> Numbers = [];
        public readonly List<(double Lo, double Hi)> Ranges = [];
        public readonly List<string> Strings = [];
        public readonly List<DataListSpec.Field> Fields = [];
    }

    /// <summary>Runs FILE TYPE … END FILE TYPE: <paramref name="header"/> is the FILE TYPE command, <paramref name="body"/> the commands inside.</summary>
    public static void RunFileType(Session s, string header, List<string> body, IReadOnlyList<string>? inline, OutputProcedure p)
    {
        var hc = Command.Parse(header);
        var t = hc.Raw;
        string mode = t.FirstOrDefault(x => x.Is("MIXED") || x.Is("GROUPED") || x.Is("NESTED")).Text?.ToUpperInvariant()
            ?? throw new SyntaxException("FILE TYPE: specify MIXED, GROUPED or NESTED.");
        string? file = null;
        for (int k = 0; k + 2 < t.Count; k++) if (t[k].Is("FILE") && t[k + 1].IsPunct("=")) file = t[k + 2].Text;
        var rec = ParseKey(t, "RECORD") ?? throw new SyntaxException("FILE TYPE: RECORD= is required.");
        var caseKey = ParseKey(t, "CASE");
        if (mode == "GROUPED" && caseKey == null) throw new SyntaxException("FILE TYPE GROUPED: CASE= is required.");
        bool wildWarn = t.Any(x => x.Is("WARN"));

        var groups = new List<RecordGroup>();
        foreach (var text in body)
        {
            var c = Command.Parse(text);
            switch (c.Name)
            {
                case "RECORD TYPE":
                {
                    var g = new RecordGroup();
                    var rt = c.Raw;
                    for (int k = 0; k < rt.Count; k++)
                    {
                        var x = rt[k];
                        if (x.Is("OTHER")) g.Other = true;
                        else if (x.Is("SKIP")) g.Skip = true;
                        else if (x.Kind == TokenKind.String) g.Strings.Add(x.Text.Trim());
                        else if (x.Kind == TokenKind.Number)
                        {
                            if (k + 2 < rt.Count && rt[k + 1].Is("THRU") && rt[k + 2].Kind == TokenKind.Number) { g.Ranges.Add((x.Number, rt[k + 2].Number)); k += 2; }
                            else g.Numbers.Add(x.Number);
                        }
                    }
                    groups.Add(g);
                    break;
                }
                case "DATA LIST":
                {
                    if (groups.Count == 0) throw new SyntaxException("FILE TYPE: each DATA LIST must follow a RECORD TYPE command.");
                    var spec = SessionCommands.ParseDataList(c);
                    if (spec.Format != DataListSpec.Mode.Fixed) throw new SyntaxException("FILE TYPE: DATA LIST must use FIXED format here.");
                    groups[^1].Fields.AddRange(spec.Fields);
                    break;
                }
                default:
                    throw new SyntaxException($"FILE TYPE: {c.Name} is not supported between FILE TYPE and END FILE TYPE (use RECORD TYPE and DATA LIST).");
            }
        }
        if (groups.Count == 0) throw new SyntaxException("FILE TYPE: no RECORD TYPE commands.");

        // Output variables: the record and case identifiers (unless scratch), then every DATA LIST field once.
        var fields = new List<DataListSpec.Field>();
        var index = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);
        void AddField(DataListSpec.Field f)
        {
            if (index.ContainsKey(f.Name))
            {
                if (mode != "MIXED") throw new SyntaxException($"FILE TYPE {mode}: variable {f.Name} is defined on more than one record type.");
                return;
            }
            index[f.Name] = fields.Count;
            fields.Add(f);
        }
        DataListSpec.Field KeyField(KeySpec k) => new(k.Name!, k.IsString ? VariableType.String : VariableType.Numeric, k.IsString ? k.End - k.Beg + 1 : 8, 0, 1, k.Beg, k.End);
        if (rec.Name != null && !rec.Name.StartsWith('#')) AddField(KeyField(rec));
        if (caseKey?.Name != null && !caseKey.Name.StartsWith('#')) AddField(KeyField(caseKey));
        foreach (var g in groups) foreach (var f in g.Fields) AddField(f);

        IReadOnlyList<string> lines = file == null
            ? inline ?? throw new SyntaxException("FILE TYPE: without FILE= the data must follow END FILE TYPE in BEGIN DATA … END DATA.")
            : File.Exists(s.ResolvePath(file)) ? File.ReadAllLines(s.ResolvePath(file)) : throw new SyntaxException($"FILE TYPE: the file {s.ResolvePath(file)} does not exist.");

        var current = new object?[fields.Count];
        var rows = new List<object?[]>();
        void Clear(IEnumerable<int> which) { foreach (int k in which) current[k] = null; }
        void Set(DataListSpec.Field f, string line) => current[index[f.Name]] = f.Type == VariableType.String
            ? SessionCommands.FieldText(line, f).TrimEnd()
            : SessionCommands.ToNumber(SessionCommands.FieldText(line, f), f, out _);
        RecordGroup? Match(string key)
        {
            string k = key.Trim();
            bool isNum = double.TryParse(k, NumberStyles.Float, CultureInfo.InvariantCulture, out double d);
            foreach (var g in groups)
            {
                if (g.Other) continue;
                if (rec.IsString ? g.Strings.Contains(k) : isNum && (g.Numbers.Contains(d) || g.Ranges.Any(r => d >= r.Lo && d <= r.Hi))) return g;
            }
            return groups.FirstOrDefault(g => g.Other);
        }
        string? lastCase = null;
        bool open = false;
        int wild = 0;
        var levelOf = groups.Select((g, i) => (g, i)).ToDictionary(x => x.g, x => x.i);
        var lastLevel = groups.Where(g => !g.Skip && !g.Other).Select(g => levelOf[g]).DefaultIfEmpty(groups.Count - 1).Max();
        foreach (var line in lines)
        {
            if (line.Trim().Length == 0) continue;
            string key = SessionCommands.FieldText(line, new DataListSpec.Field("_", VariableType.String, 0, 0, 1, rec.Beg, rec.End));
            var g = Match(key);
            if (g == null) { wild++; continue; }
            if (g.Skip) continue;
            switch (mode)
            {
                case "MIXED":
                    Array.Clear(current);
                    foreach (var f in g.Fields) Set(f, line);
                    if (rec.Name != null && index.ContainsKey(rec.Name)) Set(KeyField(rec), line);
                    rows.Add((object?[])current.Clone());
                    break;
                case "GROUPED":
                {
                    string id = SessionCommands.FieldText(line, KeyField(caseKey! with { Name = "_" })).Trim();
                    if (open && id != lastCase) { rows.Add((object?[])current.Clone()); Array.Clear(current); }
                    if (!open || id != lastCase) { Array.Clear(current); if (caseKey!.Name != null && index.ContainsKey(caseKey.Name)) Set(KeyField(caseKey), line); }
                    open = true;
                    lastCase = id;
                    foreach (var f in g.Fields) Set(f, line);
                    break;
                }
                default: // NESTED
                {
                    int level = levelOf[g];
                    // A higher-level record clears the values of the levels below it.
                    Clear(groups.Where(x => levelOf[x] > level).SelectMany(x => x.Fields).Select(f => index[f.Name]).Distinct());
                    foreach (var f in g.Fields) Set(f, line);
                    if (caseKey?.Name != null && index.ContainsKey(caseKey.Name) && level == 0) Set(KeyField(caseKey), line);
                    if (rec.Name != null && index.ContainsKey(rec.Name)) Set(KeyField(rec), line);
                    if (level == lastLevel) rows.Add((object?[])current.Clone());
                    break;
                }
            }
        }
        if (mode == "GROUPED" && open) rows.Add((object?[])current.Clone());
        if (wild > 0 && wildWarn) p.Warn($"FILE TYPE: {wild} record(s) had a record type not named on any RECORD TYPE command and were skipped.");

        var ds = new Dataset();
        if (rows.Count > 0) ds.InsertCases(0, rows.Count);
        for (int k = 0; k < fields.Count; k++)
        {
            var f = fields[k];
            var v = new Variable(f.Name, f.Type) { Width = f.Width, Decimals = f.Type == VariableType.String ? 0 : f.Decimals };
            Column col = f.Type == VariableType.String
                ? new StringColumn(rows.Select(r => r[k] as string ?? ""))
                : new NumericColumn(rows.Select(r => r[k] is double d ? d : double.NaN));
            ds.InsertVariable(k, v, col);
        }
        s.ReplaceDataset(ds);
    }
}
