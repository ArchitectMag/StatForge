using System.IO;
using StatForge.Core.Data;
using StatForge.Core.Output;
using StatForge.IO;
using StatForge.IO.Foreign;
using StatForge.IO.Sav;
using StatForge.Stats;
using StatForge.Stats.Commands;
using StatForge.Stats.Syntax;

namespace StatForge.App.Syntax;

/// <summary>
/// Data from other programs: GET STATA, GET SAS, GET TRANSLATE, IMPORT (portable), plus EXPORT and SAVE CODEPAGE, and
/// Stata / portable writers for SAVE TRANSLATE. The readers live in StatForge.IO, so the commands are registered here.
/// </summary>
public static class ForeignFileCommands
{
    private static bool _done;

    public static void RegisterAll()
    {
        if (_done) return;
        _done = true;
        Session.Register("GET STATA", "Get Stata", (s, c, p) => Replace(s, c, p, StataFile.Read(InFile(s, c, "FILE"))), silent: true);
        Session.Register("GET SAS", "Get SAS", GetSas, silent: true);
        Session.Register("GET TRANSLATE", "Get Translate", GetTranslate, silent: true);
        Session.Register("IMPORT", "Import", (s, c, p) => Replace(s, c, p, PortableFile.Read(InFile(s, c, "FILE"))), silent: true);
        Session.Register("EXPORT", "Export", Export, silent: true);
        Session.Register("SAVE CODEPAGE", "Save", SaveCodepage, silent: true);
        FileUtilities.ExternalWriters["STATA"] = StataFile.Write;
        FileUtilities.ExternalWriters["PORTABLE"] = PortableFile.Write;
    }

    /// <summary>KEY='file' (or the first quoted string), resolved against CD and FILE HANDLE; the file must exist.</summary>
    private static string InFile(Session s, Command c, string key)
    {
        string? path = null;
        var main = c.Main.Tokens;
        if (KeyValues.Get(main, key) is { Count: > 0 } v) path = v[0].Text;
        else if (c.Sub(key) is { } sub) path = sub.Tokens.FirstOrDefault(t => t.Kind == TokenKind.String).Text ?? sub.Tokens.FirstOrDefault(t => t.Kind == TokenKind.Identifier).Text;
        path ??= c.Raw.FirstOrDefault(t => t.Kind == TokenKind.String).Text;
        if (path == null) throw new SyntaxException($"{c.Name}: {key}='file' is required.");
        path = s.ResolvePath(path);
        if (!File.Exists(path)) throw new SyntaxException($"{c.Name}: the file {path} does not exist.");
        return path;
    }

    private static string OutFile(Session s, Command c, string key)
    {
        string? path = null;
        if (KeyValues.Get(c.Main.Tokens, key) is { Count: > 0 } v) path = v[0].Text;
        else if (c.Sub(key) is { } sub) path = sub.Tokens.FirstOrDefault(t => t.Kind == TokenKind.String).Text ?? sub.Tokens.FirstOrDefault(t => t.Kind == TokenKind.Identifier).Text;
        path ??= c.Raw.FirstOrDefault(t => t.Kind == TokenKind.String).Text;
        if (path == null) throw new SyntaxException($"{c.Name}: {key}='file' is required.");
        path = s.ResolvePath(path);
        string? dir = Path.GetDirectoryName(Path.GetFullPath(path));
        if (dir != null && !Directory.Exists(dir)) throw new SyntaxException($"{c.Name}: the folder {dir} does not exist.");
        return path;
    }

    /// <summary>Applies /KEEP, /DROP and /RENAME to a dataset read from a file, then makes it the active dataset.</summary>
    private static void Replace(Session s, Command c, OutputProcedure p, Dataset ds)
    {
        ds = Shape(s, c, p, ds);
        ds.FilePath = null;
        s.ReplaceDataset(ds);
    }

    private static Dataset Shape(Session s, Command c, OutputProcedure p, Dataset ds)
    {
        if (c.HasSub("KEEP") || c.HasSub("DROP")) ds = FileUtilities.Subset(ds, FileUtilities.KeepDrop(s, c, ds));
        foreach (var sub in c.Subcommands.Where(x => x.Name == "RENAME")) Rename(ds, sub, c.Name);
        if (c.HasSub("MAP")) Map(ds, p);
        return ds;
    }

    /// <summary>/RENAME=(old=new) or (a b c = x y z), several groups allowed.</summary>
    private static void Rename(Dataset ds, Subcommand sub, string cmd)
    {
        var t = sub.Tokens;
        int i = 0;
        while (i < t.Count)
        {
            bool paren = t[i].IsPunct("(");
            if (paren) i++;
            var olds = new List<string>();
            while (i < t.Count && !t[i].IsPunct("=")) { if (t[i].Kind == TokenKind.Identifier) olds.Add(t[i].Text); i++; }
            i++;
            var news = new List<string>();
            while (i < t.Count && !t[i].IsPunct(")") && (paren || news.Count < olds.Count)) { if (t[i].Kind == TokenKind.Identifier) news.Add(t[i].Text); i++; }
            if (paren) i++;
            if (olds.Count != news.Count) throw new SyntaxException($"{cmd}: /RENAME needs as many new names as old names.");
            for (int k = 0; k < olds.Count; k++)
            {
                var v = ds.Find(olds[k]) ?? throw new SyntaxException($"{cmd}: /RENAME: there is no variable named {olds[k]}.");
                if (!Variable.IsValidName(news[k], out var err)) throw new SyntaxException($"{cmd}: /RENAME: {err}");
                ds.RenameVariable(v, news[k]);
            }
        }
    }

    private static void Map(Dataset ds, OutputProcedure p)
    {
        var t = p.Add(new PivotTable("File Map"));
        t.CornerLabels.Add("Variable");
        t.Headers("Type", "Label");
        foreach (var v in ds.Variables) t.AddRow(v.Name, Cell.Of(v.IsString ? $"A{v.Width}" : v.Type == VariableType.Date ? "Date" : $"F{v.Width}.{v.Decimals}"), Cell.Of(v.Label));
    }

    private static void GetSas(Session s, Command c, OutputProcedure p)
    {
        string path = InFile(s, c, "DATA");
        // DATA='file' DSET(name)
        string? member = null;
        var raw = c.Raw;
        int di = raw.FindIndex(t => t.Is("DSET"));
        if (di >= 0 && di + 2 < raw.Count && raw[di + 1].IsPunct("(")) member = raw[di + 2].Text;
        var res = XportReader.Read(path, member);
        if (member == null && res.MemberCount > 1) p.Warn($"GET SAS: the file holds {res.MemberCount} datasets; the first, {res.Member}, was read. Use DSET(name) to choose another.");
        if (c.HasSub("FORMATS")) p.Warn("GET SAS: /FORMATS (a SAS format catalog) is not supported; value labels are not read.");
        Replace(s, c, p, res.Data);
    }

    private static void GetTranslate(Session s, Command c, OutputProcedure p)
    {
        string path = InFile(s, c, "FILE");
        string type = c.Sub("TYPE")?.Tokens.FirstOrDefault(t => t.Kind == TokenKind.Identifier).Text?.ToUpperInvariant()
            ?? Path.GetExtension(path).ToLowerInvariant() switch
            {
                ".xls" => "XLS", ".xlsx" or ".xlsm" => "XLSX", ".dbf" => "DBF", ".csv" => "CSV", ".txt" or ".dat" or ".tab" => "TAB",
                ".dta" => "STATA", ".xpt" => "SAS", ".por" => "PORTABLE", ".sav" => "SAV", _ => "",
            };
        bool header = c.HasSub("FIELDNAMES");
        if (c.HasSub("RANGE")) p.Warn("GET TRANSLATE: /RANGE is not supported; the whole sheet is read.");
        Dataset ds = type switch
        {
            "XLS" or "XLSX" => ExcelImporter.Import(path, firstRowIsHeader: header),
            "DBF" => DbfReader.Read(path),
            "TAB" => CsvImporter.Import(path, new CsvOptions { Delimiter = "\t", FirstRowIsHeader = header }),
            "CSV" => CsvImporter.Import(path, new CsvOptions { Delimiter = ",", FirstRowIsHeader = header }),
            "STATA" => StataFile.Read(path),
            "SAS" => XportReader.Read(path).Data,
            "PORTABLE" => PortableFile.Read(path),
            "SAV" => SavReader.Read(path),
            "WK" or "WK1" or "WKS" or "WR1" or "WRK" or "SLK" or "SYM" or "ODBC" or "ODS" => throw new SyntaxException($"GET TRANSLATE: /TYPE={type} (Lotus, SYLK, Symphony, ODBC, OpenDocument) is not supported; use XLS, XLSX, DBF, TAB or CSV."),
            "" => throw new SyntaxException("GET TRANSLATE: specify /TYPE (XLS, XLSX, DBF, TAB or CSV)."),
            _ => throw new SyntaxException($"GET TRANSLATE: /TYPE={type} is not supported; use XLS, XLSX, DBF, TAB or CSV."),
        };
        Replace(s, c, p, ds);
    }

    private static void Export(Session s, Command c, OutputProcedure p)
    {
        string path = OutFile(s, c, "OUTFILE");
        if (c.Sub("TYPE")?.Has("TAPE") == true) throw new SyntaxException("EXPORT: /TYPE=TAPE is not supported; portable files are written in the communications format.");
        var ds = FileUtilities.Subset(s.Dataset, FileUtilities.KeepDrop(s, c, s.Dataset));
        foreach (var sub in c.Subcommands.Where(x => x.Name == "RENAME")) Rename(ds, sub, c.Name);
        if (c.Sub("UNSELECTED")?.Has("DELETE") == true && s.FilterVariable is { } f)
        {
            var keep = s.Dataset.GetNumeric(f);
            for (int r = ds.CaseCount - 1; r >= 0; r--) if (!(keep[r] is var x && !double.IsNaN(x) && x != 0)) ds.RemoveCase(r);
        }
        if (c.HasSub("MAP")) Map(ds, p);
        PortableFile.Write(ds, path);
    }

    private static void SaveCodepage(Session s, Command c, OutputProcedure p)
    {
        string path = OutFile(s, c, "OUTFILE");
        var ds = FileUtilities.Subset(s.Dataset, FileUtilities.KeepDrop(s, c, s.Dataset));
        foreach (var sub in c.Subcommands.Where(x => x.Name == "RENAME")) Rename(ds, sub, c.Name);
        if (c.Sub("ENCODING") is { } enc && enc.Tokens.FirstOrDefault(t => t.Kind == TokenKind.String).Text is { } e && !e.Equals("UTF8", StringComparison.OrdinalIgnoreCase) && !e.Equals("UTF-8", StringComparison.OrdinalIgnoreCase))
            p.Warn($"SAVE CODEPAGE: the file is written in UTF-8; ENCODING='{e}' is not supported. SPSS 16 and later read UTF-8 files.");
        SavWriter.Write(ds, path, compress: !c.Raw.Any(t => t.Is("UNCOMPRESSED")));
    }
}
