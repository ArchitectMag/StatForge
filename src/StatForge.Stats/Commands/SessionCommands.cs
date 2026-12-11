using System.Globalization;
using System.Text;
using StatForge.Core.Data;
using StatForge.Core.Output;
using StatForge.Stats.Syntax;
using static StatForge.Stats.Commands.Transforms;

namespace StatForge.Stats.Commands;

/// <summary>A multiple response set (MRSETS): dichotomies counted at <see cref="CountedValue"/>, or categories.</summary>
public sealed record MrSet(string Name, string Label, bool IsDichotomy, IReadOnlyList<string> Variables, string? CountedValue);

/// <summary>A parsed DATA LIST: the variables to create and how each record is read.</summary>
public sealed record DataListSpec(DataListSpec.Mode Format, IReadOnlyList<DataListSpec.Field> Fields, string? File, int Records)
{
    public enum Mode { Fixed, Free, List }

    /// <summary>A variable: its type and, for FIXED, record number and columns (1-based, inclusive).</summary>
    public sealed record Field(string Name, VariableType Type, int Width, int Decimals, int Record = 1, int Start = 0, int End = 0, bool ImpliedDecimals = false);
}

/// <summary>
/// Session and dictionary commands: SET / SHOW / PRESERVE / RESTORE, CD, INSERT / INCLUDE, ECHO, DATA LIST with
/// BEGIN DATA, FILE LABEL, DOCUMENT, attributes, VARIABLE ALIGNMENT / WIDTH, PRINT / WRITE FORMATS, MRSETS,
/// RMV and SHIFT VALUES.
/// </summary>
public static class SessionCommands
{
    public static void RegisterAll()
    {
        Session.Register("SET", "Set", Set, silent: true);
        Session.Register("SHOW", "Show", Show);
        Session.Register("PRESERVE", "Preserve", (s, _, _) => s.PreservedSettings.Push(new Dictionary<string, string>(s.Settings, StringComparer.OrdinalIgnoreCase)), silent: true);
        Session.Register("RESTORE", "Restore", Restore, silent: true);
        Session.Register("CD", "Cd", Cd, silent: true);
        Session.Register("INSERT", "Insert", Insert, silent: true);
        Session.Register("INCLUDE", "Include", Insert, silent: true);
        Session.Register("ECHO", "Echo", Echo, silent: true);
        Session.Register("FINISH", "Finish", (_, _, _) => { }, silent: true);
        Session.Register("CLEAR TRANSFORMATIONS", "Clear Transformations", (_, _, p) =>
            p.Add(new OutputText("Note", "StatForge runs transformations immediately, so there are no pending transformations to clear. Use Undo to reverse them.", OutputTextKind.Note)), silent: true);
        Session.Register("DATA LIST", "Data List", DataList, silent: true);
        Session.Register("FILE LABEL", "File Label", (s, c, _) => Undoable(s, "File Label", () => s.Dataset.FileLabel = RestText(c)), silent: true);
        Session.Register("DOCUMENT", "Document", (s, c, _) => Undoable(s, "Document", () => s.Dataset.Documents.Add(Dated(RestText(c)))), silent: true);
        Session.Register("ADD DOCUMENT", "Add Document", AddDocument, silent: true);
        Session.Register("DROP DOCUMENTS", "Drop Documents", (s, _, _) => Undoable(s, "Drop Documents", s.Dataset.Documents.Clear), silent: true);
        Session.Register("DATAFILE ATTRIBUTE", "Datafile Attribute", DatafileAttribute, silent: true);
        Session.Register("VARIABLE ATTRIBUTE", "Variable Attribute", VariableAttribute, silent: true);
        Session.Register("VARIABLE ALIGNMENT", "Variable Alignment", VariableAlignment, silent: true);
        Session.Register("VARIABLE WIDTH", "Variable Width", VariableWidth, silent: true);
        Session.Register("PRINT FORMATS", "Print Formats", Formats, silent: true);
        Session.Register("WRITE FORMATS", "Write Formats", Formats, silent: true);
        Session.Register("DISPLAY", "File Information", Display);
        Session.Register("MRSETS", "Multiple Response Sets", Mrsets);
        Session.Register("RMV", "Replace Missing Values", Rmv);
        Session.Register("SHIFT VALUES", "Shift Values", ShiftValues, silent: true);
    }

    private static void Undoable(Session s, string name, Action change) => s.Editor.Transform(name, () =>
    {
        change();
        s.Dataset.NotifyReset();
    });

    /// <summary>Text of a command whose specification is free text, quoted or not: FILE LABEL, DOCUMENT, ECHO.</summary>
    private static string RestText(Command c)
    {
        if (c.Raw.Count == 1 && c.Raw[0].Kind == TokenKind.String) return c.Raw[0].Text;
        // Unquoted: everything after the command words, as typed.
        int words = c.Name.Split(' ').Length;
        var parts = c.Text.Split((char[]?)null, words + 1, StringSplitOptions.RemoveEmptyEntries);
        return parts.Length > words ? parts[words].Trim() : "";
    }

    private static string Dated(string text) => $"{text} (Entered {DateTime.Now:dd-MMM-yyyy})";

    // ---- SET / SHOW / PRESERVE / RESTORE --------------------------------------------------------

    /// <summary>SET values as keyword → value. Accepts "SET A=x B=y" and "SET /A=x /B=y".</summary>
    private static List<(string Key, string Value)> SetPairs(List<Token> raw)
    {
        var pairs = new List<(string, string)>();
        var t = raw.Where(x => !x.IsPunct("/")).ToList();
        for (int i = 0; i < t.Count; i++)
        {
            if (t[i].Kind != TokenKind.Identifier) continue;
            string key = t[i].Text.ToUpperInvariant();
            int j = i + 1;
            if (j < t.Count && t[j].IsPunct("=")) j++;
            var value = new List<string>();
            int depth = 0;
            while (j < t.Count && (depth > 0 || !(t[j].Kind == TokenKind.Identifier && j + 1 < t.Count && t[j + 1].IsPunct("="))))
            {
                if (t[j].IsPunct("(")) depth++;
                if (t[j].IsPunct(")")) depth--;
                value.Add(t[j].Text);
                j++;
            }
            pairs.Add((key, string.Join(" ", value)));
            i = j - 1;
        }
        return pairs;
    }

    private static void Set(Session s, Command c, OutputProcedure p)
    {
        foreach (var (key, value) in SetPairs(c.Raw))
        {
            switch (key)
            {
                case "SEED":
                    if (value.Equals("RANDOM", StringComparison.OrdinalIgnoreCase)) Rand.Reseed();
                    else if (double.TryParse(value, NumberStyles.Float, CultureInfo.InvariantCulture, out double seed)) Rand.Seed((int)(long)seed);
                    else throw new SyntaxException($"SET SEED: expected a number or RANDOM, found {value}.");
                    break;
                case "MXLOOPS":
                    if (!int.TryParse(value, out int n) || n < 1) throw new SyntaxException("SET MXLOOPS: expected a positive integer.");
                    break;
            }
            s.Settings[key] = value;
        }
    }

    private static readonly (string Key, string Default)[] ShownDefaults =
    [
        ("BLANKS", "SYSMIS"), ("DECIMAL", "DOT"), ("FORMAT", "F8.2"), ("MXLOOPS", "40"), ("MXWARNS", "10"),
        ("OLANG", "ENGLISH"), ("PRINTBACK", "ON"), ("SEED", "RANDOM"), ("TNUMBERS", "LABELS"), ("TVARS", "LABELS"), ("UNICODE", "ON"),
    ];

    private static void Show(Session s, Command c, OutputProcedure p)
    {
        var asked = c.Raw.Where(t => t.Kind == TokenKind.Identifier).Select(t => t.Text.ToUpperInvariant()).ToList();
        var all = ShownDefaults.ToDictionary(d => d.Key, d => d.Default);
        foreach (var kv in s.Settings) all[kv.Key.ToUpperInvariant()] = kv.Value;
        all["DIRECTORY"] = s.WorkingDirectory ?? Environment.CurrentDirectory;
        all["N"] = s.Dataset.CaseCount.ToString(CultureInfo.InvariantCulture);
        all["WEIGHT"] = s.WeightVariable?.Name ?? "File is not weighted";
        all["FILTER"] = s.FilterVariable?.Name ?? "File is not filtered";
        all["SPLIT"] = s.Split == SplitMode.None ? "File is not split" : string.Join(" ", s.SplitVariables.Select(v => v.Name));
        var keys = asked.Count == 0 || asked.Contains("ALL") ? all.Keys.OrderBy(k => k, StringComparer.Ordinal).ToList() : asked;
        var t = p.Add(new PivotTable("System Settings"));
        t.CornerLabels.Add("Setting");
        t.Headers("Value");
        foreach (var k in keys) t.AddRow(k, all.TryGetValue(k, out var v) ? v : "(not set)");
    }

    private static void Restore(Session s, Command c, OutputProcedure p)
    {
        if (s.PreservedSettings.Count == 0) { p.Warn("RESTORE: there is no PRESERVE to restore."); return; }
        var saved = s.PreservedSettings.Pop();
        s.Settings.Clear();
        foreach (var kv in saved) s.Settings[kv.Key] = kv.Value;
        if (saved.TryGetValue("SEED", out var seed) && double.TryParse(seed, NumberStyles.Float, CultureInfo.InvariantCulture, out double sd)) Rand.Seed((int)(long)sd);
    }

    // ---- CD / INSERT / ECHO ---------------------------------------------------------------------

    private static string FileArg(Command c, string cmd)
    {
        var tok = c.Raw.FirstOrDefault(t => t.Kind == TokenKind.String);
        if (tok.Text == null) throw new SyntaxException($"{cmd}: expected a quoted file name.");
        return tok.Text;
    }

    private static void Cd(Session s, Command c, OutputProcedure p)
    {
        string dir = s.ResolvePath(FileArg(c, "CD"));
        if (!Directory.Exists(dir)) throw new SyntaxException($"CD: the folder {dir} does not exist.");
        s.WorkingDirectory = Path.GetFullPath(dir);
    }

    private static void Insert(Session s, Command c, OutputProcedure p)
    {
        string path = s.ResolvePath(FileArg(c, c.Name));
        if (!File.Exists(path)) throw new SyntaxException($"{c.Name}: the file {path} does not exist.");
        if (s.IncludeDepth >= 50) throw new SyntaxException($"{c.Name}: files are nested more than 50 levels deep (a file may be inserting itself).");
        // ERROR=CONTINUE is the only mode: later commands always run after an error, as everywhere in StatForge.
        var main = SetPairs(c.Raw);
        if (main.Any(m => m.Key == "ERROR" && m.Value.Equals("STOP", StringComparison.OrdinalIgnoreCase)))
            p.Warn($"{c.Name}: ERROR=STOP is not supported yet; commands after an error still run.");
        string text = File.ReadAllText(path);
        s.IncludeDepth++;
        try { s.RunCommands(CommandSplitter.Split(text)); }
        finally { s.IncludeDepth--; }
    }

    private static void Echo(Session s, Command c, OutputProcedure p) => p.Add(new OutputText("Echo", RestText(c), OutputTextKind.Log));

    // ---- DATA LIST / BEGIN DATA -----------------------------------------------------------------

    private static void DataList(Session s, Command c, OutputProcedure p)
    {
        var spec = ParseDataList(c);
        if (spec.File != null)
        {
            string path = s.ResolvePath(spec.File);
            if (!File.Exists(path)) throw new SyntaxException($"DATA LIST: the file {path} does not exist.");
            Load(s, spec, File.ReadAllLines(path), p);
        }
        else s.PendingDataList = spec;
    }

    internal static DataListSpec ParseDataList(Command c)
    {
        var t = c.Raw;
        int i = 0;
        string? file = null;
        var mode = DataListSpec.Mode.Fixed;
        int records = 1;
        // Options before the first slash: FILE='x' FIXED|FREE|LIST [(delimiters)] RECORDS=n ENCODING=... TABLE/NOTABLE SKIP=n
        while (i < t.Count && !t[i].IsPunct("/"))
        {
            var k = t[i];
            if (k.Is("FILE") && i + 2 < t.Count && t[i + 1].IsPunct("=")) { file = t[i + 2].Text; i += 3; continue; }
            if (k.Is("FIXED")) { mode = DataListSpec.Mode.Fixed; i++; continue; }
            if (k.Is("FREE") || k.Is("LIST"))
            {
                mode = k.Is("FREE") ? DataListSpec.Mode.Free : DataListSpec.Mode.List;
                i++;
                if (i < t.Count && t[i].IsPunct("(")) { while (i < t.Count && !t[i].IsPunct(")")) i++; i++; }
                continue;
            }
            if (k.Is("RECORDS") && i + 2 < t.Count && t[i + 1].IsPunct("=")) { records = (int)t[i + 2].Number; i += 3; continue; }
            if (i + 2 < t.Count && t[i + 1].IsPunct("=")) { i += 3; continue; } // ENCODING=, SKIP=, END= ...
            if (k.Kind == TokenKind.Identifier && (k.Is("TABLE") || k.Is("NOTABLE"))) { i++; continue; }
            break; // FREE/LIST may omit the slash: the variables start here.
        }
        var fields = new List<DataListSpec.Field>();
        int record = 0;
        while (i < t.Count)
        {
            if (t[i].IsPunct("/"))
            {
                i++;
                // "/2" selects record 2 explicitly; otherwise the next record.
                if (i < t.Count && t[i].Kind == TokenKind.Number && mode == DataListSpec.Mode.Fixed && !(i + 1 < t.Count && t[i + 1].IsPunct("-"))) { record = (int)t[i].Number; i++; }
                else record++;
                continue;
            }
            if (record == 0) record = 1;
            // A group of names, optionally "a1 TO a5".
            var names = new List<string>();
            while (i < t.Count && t[i].Kind == TokenKind.Identifier)
            {
                if (t[i].Is("TO") && names.Count > 0 && i + 1 < t.Count)
                {
                    names.AddRange(Expand(names[^1], t[i + 1].Text).Skip(1));
                    i += 2;
                    continue;
                }
                names.Add(t[i].Text);
                i++;
            }
            if (names.Count == 0) throw new SyntaxException($"DATA LIST: unexpected '{t[i].Text}' in the variable list.");
            if (mode == DataListSpec.Mode.Fixed)
            {
                if (i >= t.Count || t[i].Kind != TokenKind.Number) throw new SyntaxException($"DATA LIST: column locations are required for {names[0]} in FIXED format.");
                int start = (int)t[i].Number, end = start;
                i++;
                if (i + 1 < t.Count && t[i].IsPunct("-")) { end = (int)t[i + 1].Number; i += 2; }
                // Negative numbers lex as "-n": "1 -3" is also a range.
                else if (i < t.Count && t[i].Kind == TokenKind.Number && t[i].Number < 0) { end = -(int)t[i].Number; i++; }
                var (type, width, dec, implied) = (VariableType.Numeric, 8, 0, false);
                if (i < t.Count && t[i].IsPunct("("))
                {
                    var inner = new List<Token>();
                    for (i++; i < t.Count && !t[i].IsPunct(")"); i++) inner.Add(t[i]);
                    i++;
                    if (inner.Count == 1 && inner[0].Kind == TokenKind.Number) { dec = (int)inner[0].Number; implied = true; }
                    else if (inner.Count == 1 && inner[0].Is("A")) type = VariableType.String;
                    else if (inner.Count > 0)
                    {
                        var f = ParseFormat(string.Concat(inner.Select(x => x.Text)));
                        type = f.Type;
                        dec = f.Decimals;
                    }
                }
                int total = end - start + 1;
                if (total < names.Count || total % names.Count != 0)
                    throw new SyntaxException($"DATA LIST: columns {start}-{end} cannot be divided equally among {names.Count} variables.");
                int each = total / names.Count;
                for (int k = 0; k < names.Count; k++)
                    fields.Add(new DataListSpec.Field(names[k], type, type == VariableType.String ? each : System.Math.Max(each, 8), dec, record,
                        start + k * each, start + (k + 1) * each - 1, implied));
            }
            else
            {
                var (type, width, dec) = (VariableType.Numeric, 8, 2);
                if (i < t.Count && t[i].IsPunct("("))
                {
                    var inner = new List<Token>();
                    for (i++; i < t.Count && !t[i].IsPunct(")"); i++) inner.Add(t[i]);
                    i++;
                    var f = ParseFormat(string.Concat(inner.Select(x => x.Text)));
                    (type, width, dec) = (f.Type, f.Width, f.Decimals);
                }
                foreach (var n in names) fields.Add(new DataListSpec.Field(n, type, width, type == VariableType.String ? 0 : dec));
            }
        }
        if (fields.Count == 0) throw new SyntaxException("DATA LIST: no variables are defined.");
        var dup = fields.GroupBy(f => f.Name, StringComparer.OrdinalIgnoreCase).FirstOrDefault(g => g.Count() > 1);
        if (dup != null) throw new SyntaxException($"DATA LIST: variable {dup.Key} is defined more than once.");
        return new DataListSpec(mode, fields, file, System.Math.Max(records, fields.Max(f => f.Record)));
    }

    /// <summary>Names generated by "x1 TO x5": same prefix, consecutive numeric suffixes.</summary>
    internal static List<string> Expand(string from, string to)
    {
        static (string Prefix, string Digits) Parts(string n)
        {
            int k = n.Length;
            while (k > 0 && char.IsDigit(n[k - 1])) k--;
            return (n[..k], n[k..]);
        }
        var (p1, d1) = Parts(from);
        var (p2, d2) = Parts(to);
        if (d1.Length == 0 || d2.Length == 0 || !p1.Equals(p2, StringComparison.OrdinalIgnoreCase))
            throw new SyntaxException($"In \"{from} TO {to}\", both names must have the same root followed by a number.");
        int a = int.Parse(d1, CultureInfo.InvariantCulture), b = int.Parse(d2, CultureInfo.InvariantCulture);
        if (b < a) throw new SyntaxException($"In \"{from} TO {to}\", the second number must not be smaller than the first.");
        string fmt = d1.Length > 1 && d1[0] == '0' ? new string('0', d1.Length) : "0";
        return Enumerable.Range(a, b - a + 1).Select(n => p1 + n.ToString(fmt, CultureInfo.InvariantCulture)).ToList();
    }

    /// <summary>The inline data of BEGIN DATA ... END DATA (the command text after its first line).</summary>
    internal static void BeginData(Session s, string text, OutputProcedure p)
    {
        var spec = s.PendingDataList ?? throw new SyntaxException("BEGIN DATA must follow a DATA LIST command without a FILE.");
        s.PendingDataList = null;
        int nl = text.IndexOf('\n');
        var lines = nl < 0 ? [] : text[(nl + 1)..].Split('\n').Select(l => l.TrimEnd('\r')).ToArray();
        Load(s, spec, lines, p);
    }

    private static void Load(Session s, DataListSpec spec, IReadOnlyList<string> lines, OutputProcedure p)
    {
        var rows = new List<string?[]>();
        int warnings = 0;
        void Warn(string m) { if (warnings++ < 10) p.Warn(m); }
        if (spec.Format == DataListSpec.Mode.Fixed)
        {
            for (int li = 0; li + spec.Records - 1 < lines.Count || li < lines.Count; li += spec.Records)
            {
                var row = new string?[spec.Fields.Count];
                for (int f = 0; f < spec.Fields.Count; f++)
                {
                    var fd = spec.Fields[f];
                    int ln = li + fd.Record - 1;
                    string line = ln < lines.Count ? lines[ln] : "";
                    row[f] = fd.Start - 1 < line.Length ? line.Substring(fd.Start - 1, System.Math.Min(fd.End, line.Length) - fd.Start + 1) : "";
                }
                rows.Add(row);
            }
        }
        else
        {
            var all = new List<string?>();
            foreach (var line in lines)
            {
                var values = SplitFree(line);
                if (spec.Format == DataListSpec.Mode.List)
                {
                    if (values.Count == 0) continue;
                    if (values.Count != spec.Fields.Count)
                        Warn($"DATA LIST LIST: a record has {values.Count} values but {spec.Fields.Count} variables are defined. Missing values are set to system-missing; extra values are ignored.");
                    var row = new string?[spec.Fields.Count];
                    for (int f = 0; f < row.Length; f++) row[f] = f < values.Count ? values[f] : null;
                    rows.Add(row);
                }
                else all.AddRange(values);
            }
            if (spec.Format == DataListSpec.Mode.Free)
            {
                int nf = spec.Fields.Count;
                if (all.Count % nf != 0) Warn($"DATA LIST FREE: the data end in the middle of a case ({all.Count % nf} of {nf} values). That case is completed with missing values.");
                for (int k = 0; k < all.Count; k += nf)
                    rows.Add(Enumerable.Range(0, nf).Select(f => k + f < all.Count ? all[k + f] : null).ToArray());
            }
        }

        var ds = new Dataset();
        ds.InsertCases(0, rows.Count);
        for (int f = 0; f < spec.Fields.Count; f++)
        {
            var fd = spec.Fields[f];
            var v = new Variable(fd.Name, fd.Type) { Width = fd.Width, Decimals = fd.Type == VariableType.String ? 0 : fd.Decimals };
            if (fd.Type == VariableType.String)
            {
                var data = rows.Select(r => (r[f] ?? "") is var sv && sv.Length > fd.Width ? sv[..fd.Width] : r[f] ?? "").ToArray();
                ds.InsertVariable(f, v, new StringColumn(data));
            }
            else
            {
                var data = new double[rows.Count];
                for (int r = 0; r < rows.Count; r++)
                {
                    data[r] = ToNumber(rows[r][f], fd, out bool bad);
                    if (bad) Warn($"DATA LIST: \"{rows[r][f]!.Trim()}\" is not a valid number for {fd.Name} (case {r + 1}). It is set to system-missing.");
                }
                ds.InsertVariable(f, v, new NumericColumn(data));
            }
        }
        s.ReplaceDataset(ds);
    }

    /// <summary>A numeric field value: blank or "." is system-missing; FIXED (n) applies implied decimals.</summary>
    internal static double ToNumber(string? text, DataListSpec.Field fd, out bool bad)
    {
        bad = false;
        string raw = (text ?? "").Trim();
        if (raw.Length == 0 || raw == ".") return double.NaN;
        if (!double.TryParse(raw.Replace(',', '.'), NumberStyles.Float, CultureInfo.InvariantCulture, out double d)) { bad = true; return double.NaN; }
        // FIXED (n): implied decimals unless the field already has a decimal point.
        if (fd.ImpliedDecimals && fd.Decimals > 0 && !raw.Contains('.')) d /= System.Math.Pow(10, fd.Decimals);
        return d;
    }

    /// <summary>The columns of a FIXED field in a record (blank when the record is shorter); <paramref name="offset"/> shifts the columns right.</summary>
    internal static string FieldText(string line, DataListSpec.Field fd, int offset = 0)
    {
        int start = fd.Start - 1 + offset, end = fd.End + offset;
        return start < line.Length ? line.Substring(start, System.Math.Min(end, line.Length) - start) : "";
    }

    /// <summary>Values of a FREE / LIST record: separated by blanks or commas; quoted strings keep their blanks.</summary>
    internal static List<string?> SplitFree(string line)
    {
        var values = new List<string?>();
        int i = 0;
        bool lastComma = false;
        while (i < line.Length)
        {
            char ch = line[i];
            if (char.IsWhiteSpace(ch)) { i++; continue; }
            if (ch == ',')
            {
                if (lastComma) values.Add(null); // ",," is a missing value
                lastComma = true;
                i++;
                continue;
            }
            lastComma = false;
            if (ch is '\'' or '"')
            {
                var sb = new StringBuilder();
                for (i++; i < line.Length; i++)
                {
                    if (line[i] == ch) { if (i + 1 < line.Length && line[i + 1] == ch) { sb.Append(ch); i++; continue; } i++; break; }
                    sb.Append(line[i]);
                }
                values.Add(sb.ToString());
                continue;
            }
            int start = i;
            while (i < line.Length && !char.IsWhiteSpace(line[i]) && line[i] != ',') i++;
            values.Add(line[start..i]);
        }
        return values;
    }

    // ---- documents and attributes ---------------------------------------------------------------

    private static void AddDocument(Session s, Command c, OutputProcedure p)
    {
        var lines = c.Raw.Where(t => t.Kind == TokenKind.String).Select(t => t.Text).ToList();
        if (lines.Count == 0) throw new SyntaxException("ADD DOCUMENT: expected one or more quoted lines of text.");
        Undoable(s, "Add Document", () => s.Dataset.Documents.Add(Dated(string.Join("\n", lines))));
    }

    /// <summary>"ATTRIBUTE=name('value') name2('value')" and "DELETE=name name2" in attribute commands.</summary>
    private static void ApplyAttributes(Dictionary<string, string> target, Subcommand sub)
    {
        var t = sub.Tokens;
        if (sub.Name == "DELETE")
        {
            foreach (var n in t.Where(x => x.Kind == TokenKind.Identifier)) target.Remove(n.Text.TrimEnd('[', ']'));
            return;
        }
        for (int i = 0; i < t.Count; i++)
        {
            if (t[i].Kind != TokenKind.Identifier) continue;
            string name = t[i].Text;
            if (i + 1 < t.Count && t[i + 1].IsPunct("(") && i + 2 < t.Count)
            {
                target[name] = t[i + 2].Kind == TokenKind.Number ? Session.Fmt(t[i + 2].Number) : t[i + 2].Text;
                while (i < t.Count && !t[i].IsPunct(")")) i++;
            }
            else throw new SyntaxException($"ATTRIBUTE: expected {name}('value').");
        }
    }

    private static void DatafileAttribute(Session s, Command c, OutputProcedure p)
    {
        var subs = c.Subcommands.ToList();
        if (c.Main.Tokens.Count > 0) subs.Insert(0, MainAsSub(c));
        Undoable(s, "Datafile Attribute", () =>
        {
            foreach (var sub in subs.Where(x => x.Name is "ATTRIBUTE" or "DELETE")) ApplyAttributes(s.Dataset.Attributes, sub);
        });
    }

    /// <summary>The main specification "ATTRIBUTE=..." written before the first slash, as a subcommand.</summary>
    private static Subcommand MainAsSub(Command c)
    {
        var t = c.Main.Tokens;
        if (t.Count >= 2 && t[0].Kind == TokenKind.Identifier && t[1].IsPunct("=")) return new Subcommand(t[0].Text.ToUpperInvariant(), t.Skip(2).ToList());
        return new Subcommand("", t);
    }

    private static void VariableAttribute(Session s, Command c, OutputProcedure p)
    {
        // VARIABLE ATTRIBUTE VARIABLES=list ATTRIBUTE=... [DELETE=...] [/VARIABLES=list ...]
        var groups = new List<(List<Variable> Vars, List<Subcommand> Ops)>();
        var subs = new List<Subcommand>();
        if (c.Main.Tokens.Count > 0) subs.AddRange(SplitKeywords(c.Main.Tokens));
        foreach (var sc in c.Subcommands) subs.AddRange(SplitKeywords([new Token(TokenKind.Identifier, sc.Name), new Token(TokenKind.Punct, "="), .. sc.Tokens]));
        foreach (var sub in subs)
        {
            if (sub.Name == "VARIABLES") groups.Add((VarList.Resolve(s.Dataset, sub.Tokens), []));
            else if (sub.Name is "ATTRIBUTE" or "DELETE")
            {
                if (groups.Count == 0) throw new SyntaxException("VARIABLE ATTRIBUTE: VARIABLES= must come before ATTRIBUTE= or DELETE=.");
                groups[^1].Ops.Add(sub);
            }
        }
        Undoable(s, "Variable Attribute", () =>
        {
            foreach (var (vars, ops) in groups)
                foreach (var v in vars)
                    foreach (var op in ops) ApplyAttributes(v.Attributes, op);
        });
    }

    /// <summary>Splits "KEY=a b KEY2=c" into subcommands at each "identifier =".</summary>
    private static List<Subcommand> SplitKeywords(List<Token> t)
    {
        var list = new List<Subcommand>();
        for (int i = 0; i < t.Count; i++)
        {
            if (t[i].Kind == TokenKind.Identifier && i + 1 < t.Count && t[i + 1].IsPunct("="))
            {
                list.Add(new Subcommand(t[i].Text.ToUpperInvariant(), []));
                i++;
                continue;
            }
            if (list.Count == 0) throw new SyntaxException($"Unexpected '{t[i].Text}'.");
            list[^1].Tokens.Add(t[i]);
        }
        return list;
    }

    private static void VariableAlignment(Session s, Command c, OutputProcedure p)
    {
        var groups = SlashGroups(c.Raw);
        Undoable(s, "Variable Alignment", () =>
        {
            foreach (var g in groups)
            {
                int pos = 0;
                var vars = VarList.Resolve(s.Dataset, g, ref pos, stopAtKeyword: true);
                var a = StripParens(g.Skip(pos).ToList()).FirstOrDefault().Text?.ToUpperInvariant() switch
                {
                    "LEFT" => Alignment.Left,
                    "RIGHT" => Alignment.Right,
                    "CENTER" => Alignment.Center,
                    _ => throw new SyntaxException("VARIABLE ALIGNMENT: expected (LEFT), (RIGHT) or (CENTER)."),
                };
                foreach (var v in vars) v.Align = a;
            }
        });
    }

    private static void VariableWidth(Session s, Command c, OutputProcedure p)
    {
        var groups = SlashGroups(c.Raw);
        Undoable(s, "Variable Width", () =>
        {
            foreach (var g in groups)
            {
                int pos = 0;
                var vars = VarList.Resolve(s.Dataset, g, ref pos, stopAtKeyword: true);
                var w = StripParens(g.Skip(pos).ToList()).FirstOrDefault();
                if (w.Kind != TokenKind.Number || w.Number < 1) throw new SyntaxException("VARIABLE WIDTH: expected a column width in parentheses, e.g. (10).");
                foreach (var v in vars) v.Columns = (int)w.Number;
            }
        });
    }

    // ---- DISPLAY --------------------------------------------------------------------------------

    private static void Display(Session s, Command c, OutputProcedure p)
    {
        var first = c.Main.Tokens.FirstOrDefault();
        var ds = s.Dataset;
        if (first.Is("DOCUMENTS"))
        {
            var t = p.Add(new PivotTable("Document"));
            t.Headers("Text");
            if (ds.Documents.Count == 0) t.AddRow("", "The working file has no documents.");
            for (int i = 0; i < ds.Documents.Count; i++) t.AddRow((i + 1).ToString(CultureInfo.InvariantCulture), ds.Documents[i]);
            if (ds.FileLabel.Length > 0) t.Footnotes.Add($"File label: {ds.FileLabel}");
            return;
        }
        if (first.Is("ATTRIBUTES"))
        {
            var fa = p.Add(new PivotTable("Datafile Attributes"));
            fa.CornerLabels.Add("Attribute");
            fa.Headers("Value");
            if (ds.Attributes.Count == 0) fa.AddRow("", "<none>");
            foreach (var kv in ds.Attributes) fa.AddRow(kv.Key, kv.Value);
            var va = p.Add(new PivotTable("Variable Attributes") { RowLabelLevels = 2 });
            va.CornerLabels.AddRange(["Variable", "Attribute"]);
            va.Headers("Value");
            foreach (var v in ds.Variables.Where(v => v.Attributes.Count > 0))
            {
                bool firstRow = true;
                foreach (var kv in v.Attributes)
                {
                    va.AddRow([firstRow ? v.Name : "", kv.Key], Cell.Of(kv.Value)).GroupStart = firstRow;
                    firstRow = false;
                }
            }
            return;
        }
        Transforms.DisplayDictionary(s, c, p);
    }

    // ---- MRSETS ---------------------------------------------------------------------------------

    private static void Mrsets(Session s, Command c, OutputProcedure p)
    {
        foreach (var sub in c.Subcommands)
        {
            var kv = SplitKeywords(sub.Tokens).ToDictionary(x => x.Name, x => x.Tokens);
            string? Name() => kv.TryGetValue("NAME", out var n) && n.Count > 0 ? n.First(x => x.Kind == TokenKind.Identifier).Text : null;
            switch (sub.Name)
            {
                case "MDGROUP" or "MCGROUP":
                {
                    string name = Name() ?? throw new SyntaxException($"MRSETS /{sub.Name}: NAME is required.");
                    if (!name.StartsWith('$')) throw new SyntaxException($"MRSETS: the set name {name} must begin with $.");
                    var vars = kv.TryGetValue("VARIABLES", out var vt) ? VarList.Resolve(s.Dataset, vt) : [];
                    if (vars.Count < 2) throw new SyntaxException($"MRSETS: set {name} needs at least two variables.");
                    if (vars.Select(v => v.IsString).Distinct().Count() > 1) throw new SyntaxException($"MRSETS: the variables of {name} must be all numeric or all string.");
                    string label = kv.TryGetValue("LABEL", out var lt) && lt.Count > 0 ? lt[0].Text : "";
                    string? counted = null;
                    if (sub.Name == "MDGROUP")
                    {
                        if (!kv.TryGetValue("VALUE", out var val) || val.Count == 0) throw new SyntaxException($"MRSETS /MDGROUP {name}: VALUE is required.");
                        counted = val[0].Kind == TokenKind.Number ? Session.Fmt(val[0].Number) : val[0].Text;
                    }
                    s.MultipleResponseSets[name] = new MrSet(name, label, sub.Name == "MDGROUP", vars.Select(v => v.Name).ToList(), counted);
                    break;
                }
                case "DELETE":
                {
                    var names = kv.TryGetValue("NAME", out var n) ? n.Where(x => x.Kind == TokenKind.Identifier).Select(x => x.Text).ToList() : [];
                    if (names.Any(x => x.Equals("ALL", StringComparison.OrdinalIgnoreCase))) s.MultipleResponseSets.Clear();
                    else foreach (var x in names) s.MultipleResponseSets.Remove(x);
                    break;
                }
                case "DISPLAY":
                {
                    var names = kv.TryGetValue("NAME", out var n) ? n.Where(x => x.Kind == TokenKind.Identifier).Select(x => x.Text).ToList() : ["ALL"];
                    var sets = names.Any(x => x.Equals("ALL", StringComparison.OrdinalIgnoreCase)) ? s.MultipleResponseSets.Values.ToList()
                        : names.Select(x => s.MultipleResponseSets.TryGetValue(x, out var m) ? m : throw new SyntaxException($"MRSETS: set {x} is not defined.")).ToList();
                    var t = p.Add(new PivotTable("Multiple Response Sets"));
                    t.CornerLabels.Add("Name");
                    t.Headers("Label", "Coded As", "Counted Value", "Data Type", "Elementary Variables");
                    foreach (var m in sets.OrderBy(m => m.Name, StringComparer.OrdinalIgnoreCase))
                    {
                        bool str = s.Dataset.Find(m.Variables[0])?.IsString == true;
                        t.AddRow(m.Name, m.Label, m.IsDichotomy ? "Dichotomies" : "Categories", m.CountedValue ?? "", str ? "String" : "Numeric", string.Join("\n", m.Variables));
                    }
                    if (sets.Count == 0) t.AddRow("", "No multiple response sets are defined.", "", "", "", "");
                    break;
                }
                default:
                    p.Warn($"MRSETS /{sub.Name} is not supported yet.");
                    break;
            }
        }
        if (c.Subcommands.All(x => x.Name != "DISPLAY")) p.Items.RemoveAll(i => i is OutputTitle);
    }

    // ---- RMV ------------------------------------------------------------------------------------

    private static void Rmv(Session s, Command c, OutputProcedure p)
    {
        var ds = s.Dataset;
        // RMV /new=FUNC(var [,span]) [/new2=...]  — also "RMV new=FUNC(var)" without a leading slash.
        var specs = SlashGroups(c.Raw);
        var results = new List<(string Name, int Replaced, int First, int Last, int Valid, string Func)>();
        var created = new List<(string Name, double[] Data, Variable Source)>();
        foreach (var g in specs)
        {
            if (g.Count < 5 || g[0].Kind != TokenKind.Identifier || !g[1].IsPunct("=") || !g[3].IsPunct("("))
                throw new SyntaxException("RMV: expected newvar=FUNCTION(variable[, span]).");
            string name = g[0].Text, func = g[2].Text.ToUpperInvariant();
            var args = g.Skip(4).TakeWhile(x => !x.IsPunct(")")).Where(x => !x.IsPunct(",")).ToList();
            var src = ds.Find(args[0].Text) ?? throw new SyntaxException($"Variable {args[0].Text} does not exist.");
            if (src.IsString) throw new SyntaxException($"RMV: {src.Name} is a string variable.");
            object span = args.Count > 1 ? (args[1].Is("ALL") ? "ALL" : (int)args[1].Number) : 2;
            var x = Enumerable.Range(0, ds.CaseCount).Select(r => s.IsMissing(src, r) ? double.NaN : ds.GetNumeric(src)[r]).ToArray();
            var y = func switch
            {
                "SMEAN" => FillWith(x, _ => x.Where(v => !double.IsNaN(v)).DefaultIfEmpty(double.NaN).Average()),
                "MEAN" or "MEDIAN" => FillWith(x, i => Nearby(x, i, span, func == "MEAN")),
                "LINT" => LinearInterpolation(x),
                "TREND" or "LINEAR" => Trend(x),
                _ => throw new SyntaxException($"RMV: function {func} is not supported. Use SMEAN, MEAN, MEDIAN, LINT or TREND."),
            };
            int replaced = Enumerable.Range(0, x.Length).Count(i => double.IsNaN(x[i]) && !double.IsNaN(y[i]));
            int first = Array.FindIndex(y, v => !double.IsNaN(v)), last = Array.FindLastIndex(y, v => !double.IsNaN(v));
            string fname = func switch { "SMEAN" => "SMEAN", "MEAN" => "MEAN", "MEDIAN" => "MEDIAN", "LINT" => "LINT", _ => "TREND" };
            string spanText = func is "MEAN" or "MEDIAN" ? $",{span}" : "";
            results.Add((name, replaced, first + 1, last + 1, y.Count(v => !double.IsNaN(v)), $"{fname}({src.Name}{spanText})"));
            created.Add((name, y, src));
        }
        s.Editor.Transform("Replace Missing Values", () =>
        {
            foreach (var (name, data, source) in created)
            {
                var existing = ds.Find(name);
                if (existing != null)
                {
                    if (existing.IsString) throw new SyntaxException($"RMV: {name} is a string variable.");
                    ds.ReplaceColumn(existing, new NumericColumn(data));
                }
                else
                {
                    var v = source.CloneMetadata(name);
                    v.Label = "";
                    v.Missing = MissingSpec.None;
                    ds.InsertVariable(ds.VariableCount, v, new NumericColumn(data));
                }
            }
        });
        var t = p.Add(new PivotTable("Result Variables"));
        t.CornerLabels.Add("Result Variable");
        t.HeaderRow(new HeaderCell("N of Replaced Missing Values"), new HeaderCell("Case Number of Non-Missing Values", 2), new HeaderCell("N of Valid Cases"), new HeaderCell("Creating Function"));
        t.Headers("", "First", "Last", "", "");
        foreach (var r in results) t.AddRow(r.Name, Cell.Count(r.Replaced), Cell.Count(r.First), Cell.Count(r.Last), Cell.Count(r.Valid), r.Func);
    }

    private static double[] FillWith(double[] x, Func<int, double> fill) =>
        x.Select((v, i) => double.IsNaN(v) ? fill(i) : v).ToArray();

    /// <summary>Mean or median of the <paramref name="span"/> valid values on each side of position i (all values for ALL).</summary>
    private static double Nearby(double[] x, int i, object span, bool mean)
    {
        var vals = new List<double>();
        if (span is "ALL") vals.AddRange(x.Where(v => !double.IsNaN(v)));
        else
        {
            int k = (int)span;
            for (int j = i - 1, n = 0; j >= 0 && n < k; j--) if (!double.IsNaN(x[j])) { vals.Add(x[j]); n++; }
            int before = vals.Count;
            for (int j = i + 1, n = 0; j < x.Length && n < k; j++) if (!double.IsNaN(x[j])) { vals.Add(x[j]); n++; }
            // SPSS needs the full span on both sides; otherwise the value stays missing.
            if (before < k || vals.Count - before < k) return double.NaN;
        }
        if (vals.Count == 0) return double.NaN;
        if (mean) return vals.Average();
        vals.Sort();
        return vals.Count % 2 == 1 ? vals[vals.Count / 2] : (vals[vals.Count / 2 - 1] + vals[vals.Count / 2]) / 2;
    }

    /// <summary>Linear interpolation between the last valid value before and the first after a gap (ends stay missing).</summary>
    private static double[] LinearInterpolation(double[] x)
    {
        var y = (double[])x.Clone();
        for (int i = 0; i < x.Length; i++)
        {
            if (!double.IsNaN(x[i])) continue;
            int a = i - 1;
            while (a >= 0 && double.IsNaN(x[a])) a--;
            int b = i + 1;
            while (b < x.Length && double.IsNaN(x[b])) b++;
            if (a >= 0 && b < x.Length) y[i] = x[a] + (x[b] - x[a]) * (i - a) / (b - a);
        }
        return y;
    }

    /// <summary>Value of the least-squares line of the series on case number (1, 2, ...) at each missing point.</summary>
    private static double[] Trend(double[] x)
    {
        double n = 0, sx = 0, sy = 0, sxx = 0, sxy = 0;
        for (int i = 0; i < x.Length; i++)
        {
            if (double.IsNaN(x[i])) continue;
            double t = i + 1;
            n++; sx += t; sy += x[i]; sxx += t * t; sxy += t * x[i];
        }
        double denom = n * sxx - sx * sx;
        if (n < 2 || denom == 0) return (double[])x.Clone();
        double b = (n * sxy - sx * sy) / denom, a = (sy - b * sx) / n;
        return FillWith(x, i => a + b * (i + 1));
    }

    // ---- SHIFT VALUES ---------------------------------------------------------------------------

    private static void ShiftValues(Session s, Command c, OutputProcedure p)
    {
        var ds = s.Dataset;
        var specs = new List<(Variable Src, string Result, int Shift)>();
        var subs = new List<Subcommand>();
        if (c.Main.Tokens.Count > 0) subs.AddRange(SplitKeywords(c.Main.Tokens));
        foreach (var sc in c.Subcommands) subs.AddRange(SplitKeywords([new Token(TokenKind.Identifier, sc.Name), new Token(TokenKind.Punct, "="), .. sc.Tokens]));
        Variable? src = null;
        string? result = null;
        int? shift = null;
        void Flush()
        {
            if (src == null) return;
            if (result == null || shift == null) throw new SyntaxException("SHIFT VALUES: each VARIABLE needs RESULT and LAG or LEAD.");
            specs.Add((src, result, shift.Value));
            src = null; result = null; shift = null;
        }
        foreach (var sub in subs)
        {
            var first = sub.Tokens.FirstOrDefault();
            switch (sub.Name)
            {
                case "VARIABLE":
                    Flush();
                    src = ds.Find(first.Text ?? "") ?? throw new SyntaxException($"Variable {first.Text} does not exist.");
                    break;
                case "RESULT": result = first.Text; break;
                case "LAG": shift = (int)first.Number; break;
                case "LEAD": shift = -(int)first.Number; break;
                case "SPLIT": break;
                default: throw new SyntaxException($"SHIFT VALUES: unknown keyword {sub.Name}.");
            }
        }
        Flush();
        if (specs.Count == 0) throw new SyntaxException("SHIFT VALUES: expected VARIABLE=var RESULT=name LAG=n (or LEAD=n).");
        bool bySplit = !subs.Any(x => x.Name == "SPLIT" && x.Tokens.FirstOrDefault().Is("NO")) && s.Split != SplitMode.None;
        // Shifting stays within split-file groups (the case order of each group), as in SPSS.
        var groups = bySplit ? s.Groups().Select(g => g.Rows.ToList()).ToList() : [Enumerable.Range(0, ds.CaseCount).ToList()];
        s.Editor.Transform("Shift Values", () =>
        {
            foreach (var (v, name, k) in specs)
            {
                if (ds.Find(name) != null) throw new SyntaxException($"SHIFT VALUES: variable {name} already exists.");
                var nv = v.CloneMetadata(name);
                nv.Label = "";
                if (v.IsString)
                {
                    var old = ds.GetString(v);
                    var data = Enumerable.Repeat("", ds.CaseCount).ToArray();
                    foreach (var rows in groups)
                        for (int i = 0; i < rows.Count; i++) if (i - k >= 0 && i - k < rows.Count) data[rows[i]] = old[rows[i - k]];
                    ds.InsertVariable(ds.VariableCount, nv, new StringColumn(data));
                }
                else
                {
                    var old = ds.GetNumeric(v);
                    var data = Enumerable.Repeat(double.NaN, ds.CaseCount).ToArray();
                    foreach (var rows in groups)
                        for (int i = 0; i < rows.Count; i++) if (i - k >= 0 && i - k < rows.Count) data[rows[i]] = old[rows[i - k]];
                    ds.InsertVariable(ds.VariableCount, nv, new NumericColumn(data));
                }
            }
        });
    }
}
