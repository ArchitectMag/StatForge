using System.IO;
using System.Windows;
using StatForge.App.Output;
using StatForge.App.Shell;
using StatForge.Core.Data;
using StatForge.Core.Output;
using StatForge.IO;
using StatForge.IO.Sav;
using StatForge.Stats;
using StatForge.Stats.Syntax;

namespace StatForge.App.Syntax;

/// <summary>
/// The single processor of the application: every dialog OK, every syntax run and every menu action that
/// SPSS logs as syntax goes through here, so dialogs and syntax always produce the same result.
/// </summary>
public static class SyntaxRunner
{
    private static AppState State => AppState.Current;
    private static Session? _session;
    private static bool _replacing;

    /// <summary>Raised after commands ran (status bar: Filter / Weight / Split indicators).</summary>
    public static event EventHandler? Ran;

    public static Session Session
    {
        get
        {
            if (_session != null) return _session;
            RegisterFileCommands();
            _session = new Session(State.Editor, State.Output);
            State.DatasetReplaced += (_, _) => { if (!_replacing) _session.AttachEditor(State.Editor); };
            _session.DatasetReplaced += (_, ds) =>
            {
                _replacing = true;
                try { State.ReplaceDataset(ds); _session.AttachEditor(State.Editor); }
                finally { _replacing = false; }
            };
            return _session;
        }
    }

    /// <summary>Runs syntax and brings the Output Viewer to the front, as SPSS does after a procedure.</summary>
    public static void Run(string syntax, Window? owner = null)
    {
        int before = State.Output.Procedures.Count;
        Mouse(true);
        try { Session.Run(syntax); }
        finally { Mouse(false); }
        Ran?.Invoke(null, EventArgs.Empty);
        // Pure data transformations only log; SPSS still shows the Viewer with the log.
        if (State.Output.Procedures.Count > before) OutputWindow.Show();
    }

    /// <summary>Ctrl+G: Run Pending Transforms. Transformations run immediately here, so this executes EXECUTE.</summary>
    public static void RunPendingTransforms(Window owner) => Run("EXECUTE.", owner);

    /// <summary>Writes syntax to the log without running it (actions done through the UI, e.g. File &gt; Open).</summary>
    public static void LogOnly(string syntax)
    {
        var p = new OutputProcedure("Log", syntax);
        State.Output.Add(p);
    }

    private static void Mouse(bool busy) =>
        System.Windows.Input.Mouse.OverrideCursor = busy ? System.Windows.Input.Cursors.Wait : null;

    private static bool _registered;

    private static void RegisterFileCommands()
    {
        if (_registered) return;
        _registered = true;
        // ADD FILES / MATCH FILES read, AGGREGATE /OUTFILE writes data files through these hooks.
        Session.FileLoader = path => Path.GetExtension(path).ToLowerInvariant() switch
        {
            ".csv" or ".txt" or ".dat" => CsvImporter.Import(path),
            ".xlsx" or ".xls" => ExcelImporter.Import(path),
            _ => SavReader.Read(path),
        };
        Session.FileSaver = (ds, path) => SavWriter.Write(ds, path, compress: true);
        StatForge.Stats.Commands.OutputCommands.HtmlRenderer = HtmlExporter.Export;
        ForeignFileCommands.RegisterAll();
        Session.Register("GET FILE", "Get File", (s, c, p) =>
        {
            string path = PathArg(s, c);
            var ds = SavReader.Read(path);
            s.ReplaceDataset(ds);
        }, silent: true);
        Session.Register("SAVE OUTFILE", "Save", (s, c, p) =>
        {
            string path = PathArg(s, c);
            SavWriter.Write(s.Dataset, path, compress: c.Raw.Any(t => t.Is("COMPRESSED") || t.Is("ZCOMPRESSED")) || !c.Raw.Any(t => t.Is("UNCOMPRESSED")));
            s.Dataset.FilePath = path;
            s.Dataset.IsDirty = false;
        }, silent: true);
        Session.Register("GET DATA", "Get Data", (s, c, p) =>
        {
            string path = s.ResolvePath(c.Raw.Where(t => t.Kind == TokenKind.String).Select(t => t.Text).FirstOrDefault() ?? throw new SyntaxException("GET DATA: /FILE is required."));
            string ext = Path.GetExtension(path).ToLowerInvariant();
            var ds = ext is ".xlsx" or ".xls" ? ExcelImporter.Import(path) : CsvImporter.Import(path);
            ds.FilePath = null;
            s.ReplaceDataset(ds);
        }, silent: true);
    }

    /// <summary>The quoted file name, or a FILE HANDLE name (FILE=handle), resolved against CD and the active file's folder.</summary>
    private static string PathArg(Session s, Command c)
    {
        string? path = c.Raw.Where(t => t.Kind == TokenKind.String).Select(t => t.Text).FirstOrDefault();
        if (path == null)
            for (int i = 0; i + 2 < c.Raw.Count; i++)
                if ((c.Raw[i].Is("FILE") || c.Raw[i].Is("OUTFILE")) && c.Raw[i + 1].IsPunct("=") && s.FileHandles.ContainsKey(c.Raw[i + 2].Text)) { path = c.Raw[i + 2].Text; break; }
        if (path == null && c.Main.Tokens.FirstOrDefault() is { Kind: TokenKind.Identifier } h && s.FileHandles.ContainsKey(h.Text)) path = h.Text;
        return s.ResolvePath(path ?? throw new SyntaxException($"{c.Name}: a quoted file name is required."));
    }
}
