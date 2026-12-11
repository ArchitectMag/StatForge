using System.Globalization;
using System.IO.Compression;
using System.Security;
using System.Text;
using StatForge.Core.Data;
using StatForge.Core.Output;
using StatForge.Stats.Syntax;

namespace StatForge.Stats.Commands;

/// <summary>
/// Datasets and files: DATASET NAME / ACTIVATE / COPY / DECLARE / CLOSE / DISPLAY, SAVE TRANSLATE (CSV, tab, Excel, SAV), XSAVE,
/// PRINT / PRINT EJECT / PRINT SPACE / WRITE, SYSFILE INFO, APPLY DICTIONARY, COMPARE DATASETS, UPDATE and ERASE.
/// </summary>
public static class FileUtilities
{
    public static void RegisterAll()
    {
        Session.Register("DATASET NAME", "Dataset Name", DatasetName, silent: true);
        Session.Register("DATASET ACTIVATE", "Dataset Activate", DatasetActivate, silent: true);
        Session.Register("DATASET COPY", "Dataset Copy", DatasetCopy, silent: true);
        Session.Register("DATASET DECLARE", "Dataset Declare", (s, c, _) => { var n = NameArg(c, "DATASET DECLARE"); s.NamedDatasets[n] = new Dataset { Name = n }; }, silent: true);
        Session.Register("DATASET CLOSE", "Dataset Close", DatasetClose, silent: true);
        Session.Register("DATASET DISPLAY", "Datasets", DatasetDisplay);
        Session.Register("SAVE TRANSLATE", "Save Translate", SaveTranslate, silent: true);
        Session.Register("XSAVE", "Save", XSave, silent: true);
        Session.Register("PRINT", "Print", (s, c, p) => Print(s, c, p, "PRINT"));
        Session.Register("PRINT EJECT", "Print", (s, c, p) => Print(s, c, p, "PRINT EJECT"));
        Session.Register("PRINT SPACE", "Print Space", PrintSpace);
        Session.Register("WRITE", "Write", (s, c, p) => Print(s, c, p, "WRITE"), silent: true);
        Session.Register("SYSFILE INFO", "File Information", SysfileInfo);
        Session.Register("APPLY DICTIONARY", "Apply Dictionary", ApplyDictionary, silent: true);
        Session.Register("COMPARE DATASETS", "Compare Datasets", CompareDatasets);
        Session.Register("UPDATE", "Update", Update, silent: true);
        Session.Register("ERASE", "Erase", Erase, silent: true);
    }

    // ================================================================ helpers

    private static string NameArg(Command c, string proc)
    {
        var t = c.Main.Tokens.FirstOrDefault();
        if (t.Kind != TokenKind.Identifier) throw new SyntaxException($"{proc}: a dataset name is required.");
        return t.Text;
    }

    /// <summary>A deep copy of a dataset (dictionary and data).</summary>
    public static Dataset Copy(Dataset ds, string? name = null)
    {
        var d = new Dataset { Name = name ?? ds.Name };
        d.RestoreSnapshot(ds.TakeSnapshot()); // snapshots are deep copies
        return d;
    }

    /// <summary>A dataset named in syntax: * (active), a quoted file, or a dataset name.</summary>
    private static Dataset Resolve(Session s, Token t, string proc)
    {
        if (t.IsPunct("*")) return s.Dataset;
        if (t.Kind == TokenKind.String) return s.LoadFile(t.Text);
        if (t.Kind == TokenKind.Identifier)
        {
            if (t.Text.Equals(s.Dataset.Name, StringComparison.OrdinalIgnoreCase)) return s.Dataset;
            if (s.NamedDatasets.TryGetValue(t.Text, out var d)) return d;
        }
        throw new SyntaxException($"{proc}: {t.Text} is not an open dataset or a quoted file name.");
    }

    private static string? StringOpt(Command c, string sub, string? key = null)
    {
        var sc = c.Sub(sub);
        if (sc == null) return null;
        var toks = sc.Tokens;
        int i = key == null ? 0 : toks.FindIndex(t => t.Is(key)) + 1;
        if (key != null && i == 0) return null;
        for (; i < toks.Count; i++) if (toks[i].Kind == TokenKind.String) return toks[i].Text;
        return null;
    }

    public static List<Variable> KeepDrop(Session s, Command c, Dataset ds)
    {
        var vars = ds.Variables.ToList();
        foreach (var sub in c.Subcommands)
        {
            if (sub.Name.Equals("KEEP", StringComparison.OrdinalIgnoreCase))
            {
                var keep = VarList.Resolve(ds, sub.Tokens.Where(t => !t.IsPunct("=")).ToList());
                if (sub.Tokens.Any(t => t.Is("ALL"))) keep = keep.Concat(vars.Where(v => !keep.Contains(v))).ToList();
                vars = keep.Where(vars.Contains).ToList();
            }
            else if (sub.Name.Equals("DROP", StringComparison.OrdinalIgnoreCase))
            {
                var drop = VarList.Resolve(ds, sub.Tokens.Where(t => !t.IsPunct("=")).ToList());
                vars = vars.Where(v => !drop.Contains(v)).ToList();
            }
        }
        return vars;
    }

    /// <summary>A dataset holding only the given variables of <paramref name="ds"/> (all cases).</summary>
    public static Dataset Subset(Dataset ds, List<Variable> vars)
    {
        var d = Copy(ds);
        var keep = vars.Select(v => v.Name).ToHashSet(StringComparer.OrdinalIgnoreCase);
        for (int i = d.VariableCount - 1; i >= 0; i--) if (!keep.Contains(d.Variables[i].Name)) d.RemoveVariable(i);
        // Keep the requested order.
        var order = vars.Select(v => d.IndexOf(v.Name)).ToList();
        if (!order.SequenceEqual(Enumerable.Range(0, order.Count)))
        {
            var snap = d.TakeSnapshot();
            d.RestoreSnapshot(snap with { Variables = order.Select(i => snap.Variables[i]).ToList(), Columns = order.Select(i => snap.Columns[i]).ToList() });
        }
        return d;
    }

    // ================================================================ DATASET

    private static void DatasetName(Session s, Command c, OutputProcedure p)
    {
        string name = NameArg(c, "DATASET NAME");
        if (s.NamedDatasets.Remove(name, out _) && !name.Equals(s.Dataset.Name, StringComparison.OrdinalIgnoreCase))
            p.Warn($"DATASET NAME: the dataset previously named {name} was closed.");
        s.Dataset.Name = name;
    }

    private static void DatasetActivate(Session s, Command c, OutputProcedure p)
    {
        string name = NameArg(c, "DATASET ACTIVATE");
        if (name.Equals(s.Dataset.Name, StringComparison.OrdinalIgnoreCase)) return;
        if (!s.NamedDatasets.Remove(name, out var target)) throw new SyntaxException($"DATASET ACTIVATE: there is no dataset named {name}.");
        var current = s.Dataset;
        if (!string.IsNullOrEmpty(current.Name)) s.NamedDatasets[current.Name] = current;
        target.Name = name;
        s.ReplaceDataset(target);
    }

    private static void DatasetCopy(Session s, Command c, OutputProcedure p)
    {
        string name = NameArg(c, "DATASET COPY");
        if (name.Equals(s.Dataset.Name, StringComparison.OrdinalIgnoreCase)) throw new SyntaxException("DATASET COPY: the copy needs a name other than the active dataset's.");
        s.NamedDatasets[name] = Copy(s.Dataset, name);
    }

    private static void DatasetClose(Session s, Command c, OutputProcedure p)
    {
        var t = c.Main.Tokens.FirstOrDefault();
        if (t.Is("ALL")) { s.NamedDatasets.Clear(); return; }
        if (t.IsPunct("*") || t.Text.Equals(s.Dataset.Name, StringComparison.OrdinalIgnoreCase)) { s.Dataset.Name = ""; return; }
        if (!s.NamedDatasets.Remove(NameArg(c, "DATASET CLOSE"))) p.Warn($"DATASET CLOSE: there is no dataset named {t.Text}.");
    }

    private static void DatasetDisplay(Session s, Command c, OutputProcedure p)
    {
        var t = p.Add(new PivotTable("Datasets") { RowLabelLevels = 1 });
        t.Headers("Status", "Variables", "Cases");
        t.CornerLabels.Add("Dataset");
        t.AddRow(string.IsNullOrEmpty(s.Dataset.Name) ? "(unnamed)" : s.Dataset.Name, Cell.Of("Active"), Cell.Count(s.Dataset.VariableCount), Cell.Count(s.Dataset.CaseCount));
        foreach (var (n, d) in s.NamedDatasets.OrderBy(x => x.Key)) t.AddRow(n, Cell.Of(""), Cell.Count(d.VariableCount), Cell.Count(d.CaseCount));
    }

    // ================================================================ SAVE TRANSLATE / XSAVE

    private static void SaveTranslate(Session s, Command c, OutputProcedure p)
    {
        const string Proc = "SAVE TRANSLATE";
        string path = StringOpt(c, "OUTFILE") ?? c.Main.Tokens.Where(t => t.Kind == TokenKind.String).Select(t => t.Text).FirstOrDefault()
            ?? throw new SyntaxException($"{Proc}: OUTFILE='file' is required.");
        path = s.ResolvePath(path);
        string type = c.Sub("TYPE")?.Tokens.Where(t => t.Kind == TokenKind.Identifier).Select(t => t.Text.ToUpperInvariant()).FirstOrDefault()
            ?? Path.GetExtension(path).ToLowerInvariant() switch { ".csv" => "CSV", ".txt" or ".dat" or ".tab" => "TAB", ".xlsx" => "XLSX", ".xls" => "XLS", ".sav" => "SAV", ".dta" => "STATA", ".por" => "PORTABLE", _ => "CSV" };
        bool replace = c.HasSub("REPLACE");
        if (File.Exists(path) && !replace) throw new SyntaxException($"{Proc}: {path} already exists. Add /REPLACE to overwrite it.");
        var vars = KeepDrop(s, c, s.Dataset);
        bool labels = c.Sub("CELLS")?.Has("LABELS") == true;
        bool fieldNames = c.HasSub("FIELDNAMES");
        if (c.Sub("UNSELECTED")?.Has("DELETE") == true && s.FilterVariable != null) p.Warn($"{Proc}: /UNSELECTED=DELETE is not supported yet; every case is written.");
        if (c.HasSub("MISSING") && c.Sub("MISSING")!.Has("RECODE")) p.Warn($"{Proc}: /MISSING=RECODE is not supported yet; user-missing values are written as values.");
        var ds = s.Dataset;
        string Cell(Variable v, int r)
        {
            if (v.IsString) { string x = ds.GetString(v)[r]; return labels ? v.ValueLabels.Get(x) ?? x : x.TrimEnd(); }
            double d = ds.GetNumeric(v)[r];
            if (double.IsNaN(d)) return "";
            if (labels && v.ValueLabels.Get(d) is { } l) return l;
            return Dataset.FormatNumber(d, v).Trim();
        }
        switch (type)
        {
            case "CSV":
            case "TAB":
            {
                var to = c.Sub("TEXTOPTIONS");
                string delim = type == "TAB" ? "\t" : ",";
                string qual = "\"";
                if (to != null)
                {
                    int di = to.Tokens.FindIndex(t => t.Is("DELIMITER"));
                    if (di >= 0) { var dt = to.Tokens.Skip(di + 1).FirstOrDefault(t => t.Kind == TokenKind.String); if (dt.Text is { Length: > 0 } dd) delim = dd == "\\t" ? "\t" : dd; }
                    int qi = to.Tokens.FindIndex(t => t.Is("QUALIFIER"));
                    if (qi >= 0) { var qt = to.Tokens.Skip(qi + 1).FirstOrDefault(t => t.Kind == TokenKind.String); if (qt.Text != null) qual = qt.Text; }
                }
                bool commaDecimal = to?.Tokens.Any(t => t.Is("COMMA")) == true;
                string Quote(string x) => qual.Length > 0 && (x.Contains(delim) || x.Contains(qual) || x.Contains('\n')) ? qual + x.Replace(qual, qual + qual) + qual : x;
                var sb = new StringBuilder();
                if (fieldNames) sb.AppendLine(string.Join(delim, vars.Select(v => Quote(v.Name))));
                for (int r = 0; r < ds.CaseCount; r++)
                    sb.AppendLine(string.Join(delim, vars.Select(v =>
                    {
                        string x = Cell(v, r);
                        if (commaDecimal && v.IsNumeric) x = x.Replace('.', ',');
                        return Quote(x);
                    })));
                File.WriteAllText(path, sb.ToString(), new UTF8Encoding(false));
                break;
            }
            case "XLSX":
            case "XLS":
                if (type == "XLS" && Path.GetExtension(path).Equals(".xls", StringComparison.OrdinalIgnoreCase))
                    throw new SyntaxException($"{Proc}: the old Excel 97-2003 (.xls) format is not supported; use /TYPE=XLSX and an .xlsx file.");
                WriteXlsx(path, fieldNames ? vars.Select(v => v.Name).ToList() : null, ds.CaseCount, vars.Select(v => (Func<int, object?>)(r =>
                {
                    if (v.IsString || labels) return Cell(v, r);
                    double d = ds.GetNumeric(v)[r];
                    return double.IsNaN(d) ? null : d;
                })).ToList());
                break;
            case "SAV":
                (Session.FileSaver ?? throw new SyntaxException("Writing data files from syntax is not available here."))(Subset(ds, vars), path);
                break;
            default:
                if (ExternalWriters.TryGetValue(type, out var writer)) { writer(Subset(ds, vars), path); break; }
                throw new SyntaxException($"{Proc}: /TYPE={type} is not supported yet; use CSV, TAB, XLSX, SAV{string.Concat(ExternalWriters.Keys.Select(k => ", " + k))}.");
        }
    }

    /// <summary>Further SAVE TRANSLATE /TYPE writers supplied by the application (STATA, PORTABLE), by type keyword.</summary>
    public static Dictionary<string, Action<Dataset, string>> ExternalWriters { get; } = new(StringComparer.OrdinalIgnoreCase);

    /// <summary>A minimal Office Open XML workbook with one sheet: header row (optional) and numeric / text cells.</summary>
    public static void WriteXlsx(string path, List<string>? header, int rows, List<Func<int, object?>> columns)
    {
        static string ColName(int c) { string s = ""; for (c++; c > 0; c = (c - 1) / 26) s = (char)('A' + (c - 1) % 26) + s; return s; }
        var sheet = new StringBuilder("<?xml version=\"1.0\" encoding=\"UTF-8\" standalone=\"yes\"?><worksheet xmlns=\"http://schemas.openxmlformats.org/spreadsheetml/2006/main\"><sheetData>");
        int rowNo = 1;
        void Row(IEnumerable<object?> cells)
        {
            sheet.Append($"<row r=\"{rowNo}\">");
            int ci = 0;
            foreach (var v in cells)
            {
                string refName = ColName(ci++) + rowNo;
                if (v is double d) sheet.Append($"<c r=\"{refName}\"><v>{d.ToString("R", CultureInfo.InvariantCulture)}</v></c>");
                else if (v is string str && str.Length > 0) sheet.Append($"<c r=\"{refName}\" t=\"inlineStr\"><is><t xml:space=\"preserve\">{SecurityElement.Escape(str)}</t></is></c>");
            }
            sheet.Append("</row>");
            rowNo++;
        }
        if (header != null) Row(header);
        for (int r = 0; r < rows; r++) Row(columns.Select(f => f(r)));
        sheet.Append("</sheetData></worksheet>");
        if (File.Exists(path)) File.Delete(path);
        using var zip = ZipFile.Open(path, ZipArchiveMode.Create);
        void Entry(string name, string text) { using var w = new StreamWriter(zip.CreateEntry(name).Open(), new UTF8Encoding(false)); w.Write(text); }
        Entry("[Content_Types].xml", "<?xml version=\"1.0\" encoding=\"UTF-8\" standalone=\"yes\"?><Types xmlns=\"http://schemas.openxmlformats.org/package/2006/content-types\"><Default Extension=\"rels\" ContentType=\"application/vnd.openxmlformats-package.relationships+xml\"/><Default Extension=\"xml\" ContentType=\"application/xml\"/><Override PartName=\"/xl/workbook.xml\" ContentType=\"application/vnd.openxmlformats-officedocument.spreadsheetml.sheet.main+xml\"/><Override PartName=\"/xl/worksheets/sheet1.xml\" ContentType=\"application/vnd.openxmlformats-officedocument.spreadsheetml.worksheet+xml\"/></Types>");
        Entry("_rels/.rels", "<?xml version=\"1.0\" encoding=\"UTF-8\" standalone=\"yes\"?><Relationships xmlns=\"http://schemas.openxmlformats.org/package/2006/relationships\"><Relationship Id=\"rId1\" Type=\"http://schemas.openxmlformats.org/officeDocument/2006/relationships/officeDocument\" Target=\"xl/workbook.xml\"/></Relationships>");
        Entry("xl/workbook.xml", "<?xml version=\"1.0\" encoding=\"UTF-8\" standalone=\"yes\"?><workbook xmlns=\"http://schemas.openxmlformats.org/spreadsheetml/2006/main\" xmlns:r=\"http://schemas.openxmlformats.org/officeDocument/2006/relationships\"><sheets><sheet name=\"Sheet1\" sheetId=\"1\" r:id=\"rId1\"/></sheets></workbook>");
        Entry("xl/_rels/workbook.xml.rels", "<?xml version=\"1.0\" encoding=\"UTF-8\" standalone=\"yes\"?><Relationships xmlns=\"http://schemas.openxmlformats.org/package/2006/relationships\"><Relationship Id=\"rId1\" Type=\"http://schemas.openxmlformats.org/officeDocument/2006/relationships/worksheet\" Target=\"worksheets/sheet1.xml\"/></Relationships>");
        Entry("xl/worksheets/sheet1.xml", sheet.ToString());
    }

    private static void XSave(Session s, Command c, OutputProcedure p)
    {
        string path = StringOpt(c, "OUTFILE") ?? c.Main.Tokens.Where(t => t.Kind == TokenKind.String).Select(t => t.Text).FirstOrDefault()
            ?? throw new SyntaxException("XSAVE: OUTFILE='file' is required.");
        (Session.FileSaver ?? throw new SyntaxException("Writing data files from syntax is not available here."))(Subset(s.Dataset, KeepDrop(s, c, s.Dataset)), s.ResolvePath(path));
    }

    // ================================================================ PRINT / WRITE

    private static void Print(Session s, Command c, OutputProcedure p, string proc)
    {
        var ds = s.Dataset;
        var toks = c.Raw;
        // OUTFILE='f' RECORDS=n TABLE/NOTABLE before the first slash; then the variable list with optional formats and literals.
        string? outFile = null;
        int i = 0;
        while (i < toks.Count && !toks[i].IsPunct("/"))
        {
            if (toks[i].Is("OUTFILE") && i + 2 < toks.Count && toks[i + 2].Kind == TokenKind.String) { outFile = toks[i + 2].Text; i += 3; continue; }
            if (toks[i].Is("ENCODING") && i + 2 < toks.Count) { i += 3; continue; }
            if (toks[i].Is("RECORDS") || toks[i].Is("NOTABLE") || toks[i].Is("TABLE")) { i += toks[i].Is("RECORDS") ? 3 : 1; continue; }
            break;
        }
        var items = new List<Func<int, string>>();
        while (i < toks.Count)
        {
            var t = toks[i];
            if (t.IsPunct("/") || t.IsPunct(",")) { i++; continue; }
            if (t.Kind == TokenKind.String) { string lit = t.Text; items.Add(_ => lit); i++; continue; }
            if (t.IsPunct("("))
            {
                // A format such as (F8.2) or (A10): skipped; values use the variable's own format.
                int depth = 0;
                for (; i < toks.Count; i++) { if (toks[i].IsPunct("(")) depth++; else if (toks[i].IsPunct(")") && --depth == 0) { i++; break; } }
                continue;
            }
            if (t.Is("*")) { i++; continue; }
            if (t.Kind == TokenKind.Number) { i++; continue; }
            int pos = i;
            var vars = VarList.Resolve(ds, toks, ref pos);
            if (vars.Count == 0) throw new SyntaxException($"{proc}: unexpected \"{t.Text}\".");
            foreach (var v in vars) items.Add(r => v.IsString ? ds.GetString(v)[r].TrimEnd() : double.IsNaN(ds.GetNumeric(v)[r]) ? "." : Dataset.FormatNumber(ds.GetNumeric(v)[r], v).Trim());
            i = pos;
        }
        var lines = new List<string>();
        for (int r = 0; r < ds.CaseCount; r++)
        {
            if (!s.IsSelected(r)) continue;
            lines.Add(string.Join(" ", items.Select(f => f(r))));
        }
        if (outFile != null) File.WriteAllLines(s.ResolvePath(outFile), lines, new UTF8Encoding(false));
        else p.Add(new OutputText(proc == "WRITE" ? "Write" : "Print", string.Join("\n", lines), OutputTextKind.Note));
    }

    private static void PrintSpace(Session s, Command c, OutputProcedure p)
    {
        int n = (int)(c.Main.Tokens.Where(t => t.Kind == TokenKind.Number).Select(t => t.Number).DefaultIfEmpty(1).First());
        string? outFile = c.Main.Tokens.Where(t => t.Kind == TokenKind.String).Select(t => t.Text).FirstOrDefault();
        var blank = Enumerable.Repeat("", s.Dataset.CaseCount * n);
        if (outFile != null) File.AppendAllLines(s.ResolvePath(outFile), blank);
    }

    // ================================================================ SYSFILE INFO / APPLY DICTIONARY / COMPARE DATASETS

    private static void SysfileInfo(Session s, Command c, OutputProcedure p)
    {
        string path = c.Raw.Where(t => t.Kind == TokenKind.String).Select(t => t.Text).FirstOrDefault() ?? throw new SyntaxException("SYSFILE INFO: a quoted file name is required.");
        var ds = s.LoadFile(path);
        var tmp = new Session(new DataEditor(ds), s.Output);
        p.Add(new OutputText("File Information", $"File: {s.ResolvePath(path)}\nVariables: {ds.VariableCount}\nCases: {ds.CaseCount}", OutputTextKind.Note));
        Transforms.DisplayDictionary(tmp, Command.Parse("DISPLAY DICTIONARY"), p);
    }

    private static void ApplyDictionary(Session s, Command c, OutputProcedure p)
    {
        const string Proc = "APPLY DICTIONARY";
        // APPLY DICTIONARY FROM file|dataset (FROM is part of the main specification).
        var ft = (c.Main.Tokens.Count > 0 ? c.Main.Tokens : c.Sub("FROM")?.Tokens ?? []).Where(t => !t.IsPunct("=") && !t.Is("FROM")).ToList();
        if (ft.Count == 0) throw new SyntaxException($"{Proc}: /FROM needs a file or dataset.");
        var src = Resolve(s, ft[0], Proc);
        if (ReferenceEquals(src, s.Dataset)) return;
        var ds = s.Dataset;
        // /VARINFO keywords (default: all of them); /SOURCE VARIABLES=... /TARGET VARIABLES=... apply one source to several targets.
        var vi = c.Sub("VARINFO");
        bool all = vi == null || vi.Has("ALL") || vi.Tokens.Count == 0;
        bool Want(string k) => all || vi!.Has(k);
        var pairs = new List<(Variable From, Variable To)>();
        if (c.Sub("SOURCE") is { } so && c.Sub("TARGET") is { } ta)
        {
            var sv = VarList.Resolve(src, so.Tokens.Where(t => !t.Is("VARIABLES") && !t.IsPunct("=")).ToList());
            if (sv.Count != 1) throw new SyntaxException($"{Proc}: /SOURCE names one variable.");
            foreach (var tv in VarList.Resolve(ds, ta.Tokens.Where(t => !t.Is("VARIABLES") && !t.IsPunct("=")).ToList())) pairs.Add((sv[0], tv));
        }
        else
            foreach (var v in ds.Variables)
                if (src.Find(v.Name) is { } f) pairs.Add((f, v));
        int applied = 0;
        s.Editor.Transform("Apply Dictionary", () =>
        {
            foreach (var (f, t) in pairs)
            {
                if (f.IsString != t.IsString) continue;
                if (Want("VARLABEL") && f.Label != "") t.Label = f.Label;
                if (Want("VALLABELS"))
                {
                    bool replaceLabels = vi?.Tokens.Any(x => x.Is("REPLACE")) != false;
                    if (replaceLabels) t.ValueLabels.Clear();
                    foreach (var (k, l) in f.ValueLabels.Numeric) t.ValueLabels.Set(k, l);
                    foreach (var (k, l) in f.ValueLabels.Strings) t.ValueLabels.Set(k, l);
                }
                if (Want("MISSING")) t.Missing = f.Missing;
                if (Want("LEVEL")) t.Measure = f.Measure;
                if (Want("ROLE")) t.Role = f.Role;
                if (Want("FORMATS") && t.IsNumeric) { t.Width = f.Width; t.Decimals = f.Decimals; }
                if (Want("ALIGNMENT")) t.Align = f.Align;
                if (Want("WIDTH")) t.Columns = f.Columns;
                if (Want("ATTRIBUTES")) foreach (var (k, a) in f.Attributes) t.Attributes[k] = a;
                applied++;
            }
        });
        if (applied == 0) p.Warn($"{Proc}: no variable of the active dataset matches one in the source.");
    }

    private static void CompareDatasets(Session s, Command c, OutputProcedure p)
    {
        const string Proc = "COMPARE DATASETS";
        var cd = c.Sub("COMPDATASET") ?? throw new SyntaxException($"{Proc}: /COMPDATASET is required.");
        var ct = cd.Tokens.Where(t => !t.IsPunct("=")).ToList();
        var other = Resolve(s, ct.FirstOrDefault(), Proc);
        var ds = s.Dataset;
        var vars = c.Sub("VARIABLES") is { } vs && !vs.Has("ALL") ? VarList.Resolve(ds, vs.Tokens.Where(t => !t.IsPunct("=")).ToList()) : ds.Variables.ToList();
        var ids = c.Sub("CASEID") is { } ci ? VarList.Resolve(ds, ci.Tokens.Where(t => !t.IsPunct("=")).ToList()) : [];

        // Dictionary differences.
        var dt = p.Add(new PivotTable("Variable Properties") { RowLabelLevels = 1 });
        dt.Headers("Status");
        dt.CornerLabels.Add("Variable");
        var common = new List<(Variable A, Variable B)>();
        foreach (var v in vars)
        {
            var o = other.Find(v.Name);
            if (o == null) { dt.AddRow(v.Name, Cell.Of("Only in the active dataset")); continue; }
            var diffs = new List<string>();
            if (o.IsString != v.IsString) diffs.Add("type");
            if (o.Label != v.Label) diffs.Add("label");
            if (o.Measure != v.Measure) diffs.Add("measurement level");
            if (!o.ValueLabels.Numeric.OrderBy(x => x.Key).SequenceEqual(v.ValueLabels.Numeric.OrderBy(x => x.Key)) ||
                !o.ValueLabels.Strings.OrderBy(x => x.Key).SequenceEqual(v.ValueLabels.Strings.OrderBy(x => x.Key))) diffs.Add("value labels");
            if (!Equals(o.Missing, v.Missing)) diffs.Add("missing values");
            if (diffs.Count > 0) dt.AddRow(v.Name, Cell.Of("Different " + string.Join(", ", diffs)));
            if (o.IsString == v.IsString) common.Add((v, o));
        }
        foreach (var o in other.Variables.Where(o => ds.Find(o.Name) == null && (c.Sub("VARIABLES") == null || c.Sub("VARIABLES")!.Has("ALL"))))
            dt.AddRow(o.Name, Cell.Of("Only in the comparison dataset"));
        if (dt.Rows.Count == 0) dt.AddRow("(all)", Cell.Of("Identical dictionaries"));

        // Case matching: by CASEID values, else by position.
        var pairs = new List<(int A, int B, string Id)>();
        int unmatched = 0;
        if (ids.Count > 0)
        {
            var oids = ids.Select(v => other.Find(v.Name) ?? throw new SyntaxException($"{Proc}: case ID {v.Name} is not in the comparison dataset.")).ToList();
            string KeyA(int r) => string.Join("|", ids.Select(v => v.IsString ? ds.GetString(v)[r].TrimEnd() : ds.GetNumeric(v)[r].ToString("R", CultureInfo.InvariantCulture)));
            string KeyB(int r) => string.Join("|", oids.Select(v => v.IsString ? other.GetString(v)[r].TrimEnd() : other.GetNumeric(v)[r].ToString("R", CultureInfo.InvariantCulture)));
            var map = new Dictionary<string, int>();
            for (int r = 0; r < other.CaseCount; r++) map.TryAdd(KeyB(r), r);
            for (int r = 0; r < ds.CaseCount; r++)
            {
                string k = KeyA(r);
                if (map.Remove(k, out int b)) pairs.Add((r, b, string.Join(", ", ids.Select(v => s.StringValue(v, r)))));
                else unmatched++;
            }
            unmatched += map.Count;
        }
        else
        {
            int n = System.Math.Min(ds.CaseCount, other.CaseCount);
            for (int r = 0; r < n; r++) pairs.Add((r, r, (r + 1).ToString(CultureInfo.InvariantCulture)));
            unmatched = System.Math.Abs(ds.CaseCount - other.CaseCount);
        }
        bool Same(Variable a, Variable b, int ra, int rb) => a.IsString
            ? ds.GetString(a)[ra].TrimEnd() == other.GetString(b)[rb].TrimEnd()
            : ds.GetNumeric(a)[ra] is var x && other.GetNumeric(b)[rb] is var y && (x == y || double.IsNaN(x) && double.IsNaN(y));
        var mismatchCases = new List<(string Id, List<string> Vars)>();
        var perVar = common.ToDictionary(cm => cm.A, _ => 0);
        foreach (var (a, b, id) in pairs)
        {
            var bad = common.Where(cm => !Same(cm.A, cm.B, a, b)).Select(cm => cm.A).ToList();
            foreach (var v in bad) perVar[v]++;
            if (bad.Count > 0) mismatchCases.Add((id, bad.Select(v => v.Name).ToList()));
        }

        var st = p.Add(new PivotTable("Comparison Summary") { RowLabelLevels = 1 });
        st.Headers("Value");
        st.AddRow("Variables compared", Cell.Count(common.Count));
        st.AddRow("Cases compared", Cell.Count(pairs.Count));
        st.AddRow("Cases with mismatches", Cell.Count(mismatchCases.Count));
        st.AddRow("Unmatched cases", Cell.Count(unmatched));
        if (perVar.Values.Any(x => x > 0))
        {
            var vt = p.Add(new PivotTable("Mismatches by Variable") { RowLabelLevels = 1 });
            vt.Headers("Mismatched Cases");
            vt.CornerLabels.Add("Variable");
            foreach (var (v, cnt) in perVar.Where(x => x.Value > 0)) vt.AddRow(v.Name, Cell.Count(cnt));
        }
        if (mismatchCases.Count > 0 && c.Sub("OUTPUT")?.Tokens.Any(t => t.Is("NO")) != true)
        {
            var mt = p.Add(new PivotTable("Case Mismatches") { RowLabelLevels = 1 });
            mt.Headers("Mismatched Variables");
            mt.CornerLabels.Add(ids.Count > 0 ? string.Join(", ", ids.Select(v => v.Name)) : "Case");
            foreach (var (id, vl) in mismatchCases.Take(1000)) mt.AddRow(id, Cell.Of(string.Join(", ", vl)));
            if (mismatchCases.Count > 1000) mt.Footnotes.Add($"Only the first 1000 of {mismatchCases.Count} cases are listed.");
        }
    }

    // ================================================================ UPDATE / ERASE

    private static void Update(Session s, Command c, OutputProcedure p)
    {
        const string Proc = "UPDATE";
        // The first FILE= is part of the main specification, the others are subcommands.
        var mainFile = c.Main.Tokens.Where(t => !t.IsPunct("=") && !t.Is("FILE")).Take(1);
        var files = mainFile.Concat(c.Subs("FILE").Select(f => f.Tokens.Where(t => !t.IsPunct("=")).FirstOrDefault())).ToList();
        if (files.Count < 2) throw new SyntaxException($"{Proc}: name the master file and at least one transaction file with /FILE.");
        var master = Copy(Resolve(s, files[0], Proc));
        var trans = files.Skip(1).Select(f => Resolve(s, f, Proc)).ToList();
        var byNames = (c.Sub("BY") ?? throw new SyntaxException($"{Proc}: /BY is required.")).Tokens.Where(t => t.Kind == TokenKind.Identifier).Select(t => t.Text).ToList();
        if (byNames.Count == 0) throw new SyntaxException($"{Proc}: /BY names the key variables.");
        foreach (var d in trans.Prepend(master))
            foreach (var b in byNames) if (d.Find(b) == null) throw new SyntaxException($"{Proc}: key variable {b} is not in every file.");
        string Key(Dataset d, int r) => string.Join("\u0001", byNames.Select(b => { var v = d.Find(b)!; return v.IsString ? d.GetString(v)[r].TrimEnd() : d.GetNumeric(v)[r].ToString("R", CultureInfo.InvariantCulture); }));
        var index = new Dictionary<string, int>();
        for (int r = 0; r < master.CaseCount; r++)
            if (!index.TryAdd(Key(master, r), r)) p.Warn($"{Proc}: the master file has duplicate keys; only the first case of each key is updated.");
        foreach (var t in trans)
        {
            foreach (var v in t.Variables.Where(v => master.Find(v.Name) == null))
                master.InsertVariable(master.VariableCount, v.CloneMetadata(), v.IsString ? new StringColumn(Enumerable.Repeat("", master.CaseCount)) : new NumericColumn(Enumerable.Repeat(double.NaN, master.CaseCount)));
            for (int r = 0; r < t.CaseCount; r++)
            {
                string k = Key(t, r);
                if (!index.TryGetValue(k, out int mr))
                {
                    mr = master.CaseCount;
                    master.InsertCases(mr, 1);
                    index[k] = mr;
                }
                foreach (var v in t.Variables)
                {
                    var mv = master.Find(v.Name)!;
                    if (mv.IsString != v.IsString) throw new SyntaxException($"{Proc}: {v.Name} is a string in one file and numeric in another.");
                    int col = master.IndexOf(mv.Name);
                    if (v.IsString) { string x = t.GetString(v)[r]; if (x.Trim() != "" || master.GetString(mv)[mr] == "") master.SetValue(mr, col, x); }
                    else { double x = t.GetNumeric(v)[r]; if (!double.IsNaN(x)) master.SetValue(mr, col, x); }
                }
            }
        }
        var vars = KeepDrop(s, c, master);
        var result = Subset(master, vars);
        s.Editor.Transform("Update", () => s.Dataset.RestoreSnapshot(result.TakeSnapshot()));
    }

    private static void Erase(Session s, Command c, OutputProcedure p)
    {
        string path = c.Raw.Where(t => t.Kind == TokenKind.String).Select(t => t.Text).FirstOrDefault() ?? throw new SyntaxException("ERASE: FILE='file' is required.");
        path = s.ResolvePath(path);
        if (!File.Exists(path)) throw new SyntaxException($"ERASE: {path} does not exist.");
        File.Delete(path);
    }
}
