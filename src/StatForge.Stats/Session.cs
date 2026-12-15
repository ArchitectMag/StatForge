using System.Globalization;
using StatForge.Core.Data;
using StatForge.Core.Output;
using StatForge.Stats.Syntax;

namespace StatForge.Stats;

/// <summary>A group of case indices to analyze (one per split-file group).</summary>
public sealed record CaseGroup(string Label, IReadOnlyList<int> Rows, IReadOnlyList<(Variable Var, double Value)> SplitValues);

public enum SplitMode { None, Layered, Separate }

/// <summary>
/// The processor: runs command syntax against the active dataset and appends results to the output document.
/// Holds the "data state" that SPSS keeps between commands: filter, weight, split file.
/// </summary>
public sealed class Session(DataEditor editor, OutputDocument output)
{
    public DataEditor Editor { get; private set; } = editor;
    public Dataset Dataset => Editor.Dataset;
    public OutputDocument Output { get; } = output;

    // Stored by name: undo/redo of transformations recreates Variable objects.
    private string? _filter, _weight;
    private readonly List<string> _split = [];

    public Variable? FilterVariable { get => _filter == null ? null : Dataset.Find(_filter); set => _filter = value?.Name; }
    public Variable? WeightVariable { get => _weight == null ? null : Dataset.Find(_weight); set => _weight = value?.Name; }
    public IReadOnlyList<Variable> SplitVariables => _split.Select(n => Dataset.Find(n)).OfType<Variable>().ToList();

    public void SetSplit(SplitMode mode, IEnumerable<Variable> vars)
    {
        Split = mode;
        _split.Clear();
        if (mode != SplitMode.None) _split.AddRange(vars.Select(v => v.Name));
    }
    public SplitMode Split { get; set; }

    /// <summary>Raised when a command replaced the active dataset (GET FILE).</summary>
    public event EventHandler<Dataset>? DatasetReplaced;

    /// <summary>Reads a data file named in syntax (ADD FILES, MATCH FILES). Set by the application, which owns the file formats.</summary>
    public static Func<string, Dataset>? FileLoader { get; set; }

    /// <summary>Writes a data file named in syntax (AGGREGATE /OUTFILE='file').</summary>
    public static Action<Dataset, string>? FileSaver { get; set; }

    /// <summary>Base folder for relative file names in syntax (folder of the active file when known).</summary>
    public string ResolvePath(string path)
    {
        // FILE HANDLE names stand for a file, or for a folder when followed by a separator.
        if (FileHandles.TryGetValue(path, out var whole)) path = whole;
        else if (path.IndexOfAny(['/', '\\']) is int sep and > 0 && FileHandles.TryGetValue(path[..sep], out var folder)) path = Path.Combine(folder, path[(sep + 1)..]);
        return ResolveRaw(path);
    }

    private string ResolveRaw(string path) =>
        Path.IsPathRooted(path) ? path
        : WorkingDirectory is { } wd ? Path.Combine(wd, path)
        : Dataset.FilePath is { } cur ? Path.Combine(Path.GetDirectoryName(cur)!, path) : path;

    /// <summary>FILE HANDLE definitions: handle → file or folder.</summary>
    public Dictionary<string, string> FileHandles { get; } = new(StringComparer.OrdinalIgnoreCase);

    /// <summary>Open Viewer documents other than the active one (<see cref="Output"/>), by name.</summary>
    public Dictionary<string, OutputDocument> NamedOutputs { get; } = new(StringComparer.OrdinalIgnoreCase);

    /// <summary>Runs another registered command's handler (aliases such as INSERT HIDDEN).</summary>
    public static void RunRegistered(string name, Session s, Command c, OutputProcedure p) => Procedures[name](s, c, p);

    /// <summary>Folder set with CD; relative file names in syntax resolve against it.</summary>
    public string? WorkingDirectory { get; set; }

    /// <summary>SET values by keyword (upper case), as typed. SHOW prints them; PRESERVE / RESTORE save and restore them.</summary>
    public Dictionary<string, string> Settings { get; } = new(StringComparer.OrdinalIgnoreCase);
    internal Stack<Dictionary<string, string>> PreservedSettings { get; } = new();

    /// <summary>SET MXLOOPS: the most iterations of a LOOP without an index clause.</summary>
    public int MaxLoops => Settings.TryGetValue("MXLOOPS", out var v) && int.TryParse(v, out int n) && n > 0 ? n : 40;

    /// <summary>Open datasets other than the active one, by name (DATASET COPY / DECLARE / ACTIVATE).</summary>
    public Dictionary<string, Dataset> NamedDatasets { get; } = new(StringComparer.OrdinalIgnoreCase);

    /// <summary>Multiple response sets defined with MRSETS, by name ($name).</summary>
    public Dictionary<string, Commands.MrSet> MultipleResponseSets { get; } = new(StringComparer.OrdinalIgnoreCase);

    /// <summary>A DATA LIST waiting for its BEGIN DATA block.</summary>
    internal Commands.DataListSpec? PendingDataList { get; set; }

    /// <summary>BOOTSTRAP settings waiting for the next procedure that reads the data.</summary>
    internal Commands.BootstrapSpec? PendingBootstrap { get; set; }

    /// <summary>Nesting depth of INSERT / INCLUDE files (guards against a file inserting itself).</summary>
    internal int IncludeDepth { get; set; }

    public Dataset LoadFile(string path) =>
        (FileLoader ?? throw new SyntaxException("Reading data files from syntax is not available here."))(ResolvePath(path));

    /// <summary>VECTOR definitions: name → element variable names. Kept until the next procedure, as in SPSS.</summary>
    public Dictionary<string, List<string>> Vectors { get; } = new(StringComparer.OrdinalIgnoreCase);

    // TEMPORARY: undo depth and data state to return to after the next procedure.
    private (int Depth, string? Filter, string? Weight, SplitMode Split, List<string> SplitVars)? _temporary;

    public void BeginTemporary()
    {
        _temporary ??= (Editor.Undo.Depth, _filter, _weight, Split, _split.ToList());
    }

    private static readonly Dictionary<string, Action<Session, Command, OutputProcedure>> Procedures = new(StringComparer.OrdinalIgnoreCase);
    private static readonly Dictionary<string, string> Titles = new(StringComparer.OrdinalIgnoreCase);

    /// <summary>Commands that only change data/dictionary print just the log, as in SPSS.</summary>
    private static readonly HashSet<string> Silent = new(StringComparer.OrdinalIgnoreCase);

    public static void Register(string name, string title, Action<Session, Command, OutputProcedure> run, bool silent = false)
    {
        Procedures[name] = run;
        Titles[name] = title;
        if (silent) Silent.Add(name);
    }

    public static bool IsKnown(string name) => Procedures.ContainsKey(name);
    public static IEnumerable<string> KnownCommands => Procedures.Keys;

    static Session()
    {
        Commands.Transforms.RegisterAll();
        Commands.DescriptiveProcedures.RegisterAll();
        Commands.MeansProcedures.RegisterAll();
        Commands.CorrelationProcedures.RegisterAll();
        Commands.RegressionProcedures.RegisterAll();
        Commands.NonparametricProcedures.RegisterAll();
        Commands.GraphProcedures.RegisterAll();
        Commands.GlmProcedures.RegisterAll();
        Commands.FactorProcedures.RegisterAll();
        Commands.DataManagement.RegisterAll();
        Commands.ReportProcedures.RegisterAll();
        Commands.SessionCommands.RegisterAll();
        Commands.ClassifyProcedures.RegisterAll();
        Commands.CurveProcedures.RegisterAll();
        Commands.AdvancedRegression.RegisterAll();
        Commands.SurvivalProcedures.RegisterAll();
        Commands.ProximityAgreement.RegisterAll();
        Commands.PowerProcedures.RegisterAll();
        Commands.TimeSeriesProcedures.RegisterAll();
        Commands.ProbitProcedure.RegisterAll();
        Commands.CodebookProcedure.RegisterAll(); Commands.QuantileRegression.RegisterAll(); Commands.RatioStatistics.RegisterAll(); Commands.SeasonProcedure.RegisterAll(); Commands.GenlinProcedure.RegisterAll(); Commands.TimeSeriesUtilities.RegisterAll(); Commands.ProportionsProcedure.RegisterAll(); Commands.AnovaProcedure.RegisterAll(); Commands.MvaProcedure.RegisterAll(); Commands.LoglinearProcedures.RegisterAll(); Commands.CorrespondenceOlap.RegisterAll(); Commands.NptestsProcedure.RegisterAll(); Commands.VarcompProcedure.RegisterAll(); Commands.NlrProcedure.RegisterAll(); Commands.MixedProcedure.RegisterAll(); Commands.FileUtilities.RegisterAll(); Commands.CtablesProcedure.RegisterAll(); Commands.ForecastSupport.RegisterAll(); Commands.ExsmoothProcedure.RegisterAll(); Commands.ArimaProcedure.RegisterAll(); Commands.TwoStepCluster.RegisterAll(); Commands.TreeProcedure.RegisterAll(); Commands.CreateCommand.RegisterAll(); Commands.RocAnalysis.RegisterAll(); Commands.BayesProcedures.RegisterAll(); Commands.KnnProcedure.RegisterAll(); Commands.LinearProcedure.RegisterAll(); Commands.MultipleImputation.RegisterAll(); Commands.NaiveBayesProcedure.RegisterAll(); Commands.OptimalScaling.RegisterAll(); Commands.OutputCommands.RegisterAll(); Commands.ProgramCommands.RegisterAll(); Commands.NeuralNetworks.RegisterAll(); Commands.GenlinMixed.RegisterAll(); Commands.ComplexSamples.CsCommands.RegisterAll(); Commands.LoglinearCommand.RegisterAll(); Commands.MultipleCorrespondence.RegisterAll(); Commands.Bootstrap.RegisterAll();
    }

    public void ReplaceDataset(Dataset ds)
    {
        Editor = new DataEditor(ds);
        FilterVariable = WeightVariable = null;
        SetSplit(SplitMode.None, []);
        _temporary = null;
        Vectors.Clear();
        MultipleResponseSets.Clear();
        DatasetReplaced?.Invoke(this, ds);
    }

    /// <summary>Points the session at a dataset opened by the UI (no event). Filter, weight and split are reset, as in SPSS.</summary>
    public void AttachEditor(DataEditor editor)
    {
        Editor = editor;
        FilterVariable = WeightVariable = null;
        SetSplit(SplitMode.None, []);
        _temporary = null;
        Vectors.Clear();
        MultipleResponseSets.Clear();
    }

    /// <summary>Runs every command in <paramref name="syntax"/>. Errors are reported in the output and do not stop later commands.</summary>
    public void Run(string syntax) => RunCommands(CommandSplitter.Split(syntax));

    /// <summary>Runs split commands; DO IF / LOOP / DO REPEAT structures are collected and run as one unit.</summary>
    internal void RunCommands(IReadOnlyList<string> input)
    {
        var commands = input.ToList();
        int expansions = 0;
        for (int i = 0; i < commands.Count; i++)
        {
            string head = BlockInterpreter.Head(commands[i]);
            if (head == "DEFINE") { i = DefineMacro(commands, i); continue; }
            if (Macros.Count > 0 && !commands[i].StartsWith("BEGIN DATA", StringComparison.Ordinal) && Macros.TryExpand(commands[i], out var expanded))
            {
                if (++expansions > 100_000) { Fail("Macro", commands[i], "Macro expansion does not end (a macro may call itself)."); return; }
                if (Settings.TryGetValue("MPRINT", out var mp) && mp.ToUpperInvariant() is "ON" or "YES")
                {
                    var log = new OutputProcedure("Macro", commands[i] + ".");
                    log.Add(new OutputText("Macro Expansion", expanded.Trim(), OutputTextKind.Log));
                    Output.Add(log);
                }
                commands.RemoveAt(i);
                commands.InsertRange(i, CommandSplitter.Split(expanded.TrimEnd().EndsWith('.') ? expanded : expanded.TrimEnd() + "."));
                i--;
                continue;
            }
            if (head is "INPUT" or "FILE" && Command.Parse(commands[i]).Name is "INPUT PROGRAM" or "FILE TYPE" && Command.Parse(commands[i]).Name is var blockName)
            {
                i = RunInputBlock(commands, i, blockName == "INPUT PROGRAM" ? "END INPUT PROGRAM" : "END FILE TYPE");
                continue;
            }
            if (BlockInterpreter.IsStart(head))
            {
                int end = BlockInterpreter.FindEnd(commands, i);
                if (end < 0)
                {
                    Fail(head, commands[i], $"{head} has no matching {BlockInterpreter.EndOf(head)}.");
                    return;
                }
                RunBlock(commands.Skip(i).Take(end - i + 1).ToList());
                i = end;
            }
            else if (head == "MODEL" && Command.Parse(commands[i]).Name == "MODEL PROGRAM")
                i = CollectModelProgram(commands, i);
            else if (BlockInterpreter.IsEnd(head) || head is "ELSE" or "ELSE IF" or "BREAK")
                Fail(head, commands[i], $"{head} is not inside a matching DO IF / LOOP / DO REPEAT structure.");
            else if (head is "COMPUTE" or "IF" && Vectors.Count > 0 && BlockInterpreter.HasVectorTarget(commands[i], Vectors))
                RunBlock([commands[i]]);
            else
                RunCommand(commands[i]);
        }
    }

    /// <summary>Macros defined with DEFINE … !ENDDEFINE.</summary>
    public MacroProcessor Macros { get; } = new();

    /// <summary>Collects DEFINE … !ENDDEFINE (the splitter cut the body at its periods) and defines the macro; returns the last index.</summary>
    private int DefineMacro(List<string> commands, int start)
    {
        int end = start;
        while (end < commands.Count && !System.Text.RegularExpressions.Regex.IsMatch(commands[end], @"!ENDDEFINE\s*$", System.Text.RegularExpressions.RegexOptions.IgnoreCase)) end++;
        if (end >= commands.Count) { Fail("DEFINE", commands[start], "DEFINE has no matching !ENDDEFINE."); return commands.Count; }
        string text = string.Join(".\n", commands.Skip(start).Take(end - start + 1));
        var p = new OutputProcedure("Define", text + ".");
        try { Macros.Define(text); }
        catch (SyntaxException ex) { p.Error(ex.Message + "\nExecution of this command stops."); }
        Output.Add(p);
        return end;
    }

    /// <summary>INPUT PROGRAM … END INPUT PROGRAM or FILE TYPE … END FILE TYPE, with the BEGIN DATA block after it; returns the last index used.</summary>
    private int RunInputBlock(List<string> commands, int start, string endName)
    {
        int end = -1;
        for (int j = start + 1; j < commands.Count; j++)
            if (BlockInterpreter.Head(commands[j]) == "END" && Command.Parse(commands[j]).Name == endName) { end = j; break; }
        if (end < 0) { Fail(endName[4..], commands[start], $"{endName[4..]} has no matching {endName}."); return commands.Count; }
        List<string>? inline = null;
        int last = end;
        if (end + 1 < commands.Count && (commands[end + 1] == "BEGIN DATA" || commands[end + 1].StartsWith("BEGIN DATA\n", StringComparison.Ordinal)))
        {
            string text = commands[end + 1];
            int nl = text.IndexOf('\n');
            inline = nl < 0 ? [] : text[(nl + 1)..].Split('\n').Select(l => l.TrimEnd('\r')).ToList();
            last = end + 1;
        }
        var body = commands.Skip(start + 1).Take(end - start - 1).ToList();
        bool input = endName == "END INPUT PROGRAM";
        var proc = new OutputProcedure(input ? "Input Program" : "File Type", string.Join(".\n", commands.Skip(start).Take(end - start + 1)) + ".");
        var culture = CultureInfo.CurrentCulture;
        CultureInfo.CurrentCulture = CultureInfo.InvariantCulture;
        try
        {
            if (input) BlockInterpreter.RunInputProgram(this, body, inline, proc);
            else BlockInterpreter.RunFileType(this, commands[start], body, inline, proc);
        }
        catch (Exception ex) when (ex is SyntaxException or ArgumentException or InvalidOperationException or KeyNotFoundException or IOException)
        {
            proc.Error(ex.Message + "\nExecution of this command stops.");
        }
        finally { CultureInfo.CurrentCulture = culture; }
        Output.Add(proc);
        return last;
    }

    /// <summary>The MODEL PROGRAM block for the next NLR / CNLR command.</summary>
    public Commands.ModelProgram? ModelProgram { get; set; }

    /// <summary>Collects MODEL PROGRAM, its statements and optional DERIVATIVES / CONSTRAINED FUNCTIONS blocks up to NLR or CNLR; returns the index before that command.</summary>
    private int CollectModelProgram(IReadOnlyList<string> commands, int start)
    {
        List<(string, double)> pars;
        try { pars = Commands.NlrProcedure.ParseParameters(Command.Parse(commands[start])); }
        catch (SyntaxException ex) { Fail("MODEL PROGRAM", commands[start], ex.Message); return start; }
        var statements = new List<string>();
        bool derivatives = false, constraints = false, inModel = true;
        int i = start + 1;
        for (; i < commands.Count; i++)
        {
            var cmd = Command.Parse(commands[i]);
            if (cmd.Name is "NLR" or "CNLR") break;
            if (cmd.Name == "DERIVATIVES") { derivatives = true; inModel = false; continue; }
            if (cmd.Name == "CONSTRAINED FUNCTIONS") { constraints = true; inModel = false; continue; }
            if (cmd.Name is not ("COMPUTE" or "IF")) break;
            if (inModel) statements.Add(commands[i]);
        }
        if (i >= commands.Count || Command.Parse(commands[i]).Name is not ("NLR" or "CNLR"))
        {
            Fail("MODEL PROGRAM", commands[start], "MODEL PROGRAM must be followed by COMPUTE statements and an NLR or CNLR command.");
            return i - 1;
        }
        ModelProgram = new Commands.ModelProgram(pars.Select(p => (p.Item1, p.Item2)).ToList(), statements, derivatives, constraints);
        return i - 1;
    }

    private void RunBlock(List<string> block)
    {
        string head = BlockInterpreter.Head(block[0]);
        if (head == "DO REPEAT")
        {
            // A macro: expanded and run command by command (the expansion may itself contain structures).
            List<string> expanded;
            try { expanded = BlockInterpreter.ExpandRepeat(this, block); }
            catch (SyntaxException ex) { Fail(head, block[0], ex.Message); return; }
            RunCommands(expanded);
            return;
        }
        var text = string.Join(".\n", block);
        var proc = new OutputProcedure(head, text + ".");
        var culture = CultureInfo.CurrentCulture;
        CultureInfo.CurrentCulture = CultureInfo.InvariantCulture;
        try { BlockInterpreter.Run(this, block); }
        catch (Exception ex) when (ex is SyntaxException or ArgumentException or InvalidOperationException)
        {
            proc.Error(ex.Message + "\nExecution of this command stops.");
        }
        finally { CultureInfo.CurrentCulture = culture; }
        Output.Add(proc);
    }

    public OutputProcedure RunCommand(string text)
    {
        if (text.StartsWith("BEGIN DATA\n", StringComparison.Ordinal) || text == "BEGIN DATA")
        {
            var data = new OutputProcedure("Begin Data", "BEGIN DATA.");
            var culture0 = CultureInfo.CurrentCulture;
            CultureInfo.CurrentCulture = CultureInfo.InvariantCulture;
            try { Commands.SessionCommands.BeginData(this, text, data); }
            catch (Exception ex) when (ex is SyntaxException or ArgumentException or InvalidOperationException) { data.Error(ex.Message); }
            finally { CultureInfo.CurrentCulture = culture0; }
            Output.Add(data);
            return data;
        }
        Command cmd;
        try { cmd = Command.Parse(text); }
        catch (Exception ex) { return Fail("Error", text, ex.Message); }

        if (!Procedures.TryGetValue(cmd.Name, out var run))
            return Fail(cmd.Name, text, $"Unrecognized command name: {cmd.Name}. This command is not supported by StatForge yet.");

        // Output text is formatted like SPSS output (period decimals), independent of the Windows locale.
        var culture = CultureInfo.CurrentCulture;
        CultureInfo.CurrentCulture = CultureInfo.InvariantCulture;
        try { return RunParsed(cmd, run, text); }
        finally { CultureInfo.CurrentCulture = culture; }
    }

    private OutputProcedure RunParsed(Command cmd, Action<Session, Command, OutputProcedure> run, string text)
    {
        string title = Titles[cmd.Name];
        var proc = new OutputProcedure(title, text + ".");
        try
        {
            if (!Silent.Contains(cmd.Name)) proc.Add(new OutputTitle(title));
            if (PendingBootstrap is { } boot && !Silent.Contains(cmd.Name))
            {
                PendingBootstrap = null;
                Commands.Bootstrap.Execute(this, cmd, run, proc, boot);
            }
            else run(this, cmd, proc);
            if (!Silent.Contains(cmd.Name)) EndOfProcedure();
        }
        catch (SyntaxException ex)
        {
            proc.Items.RemoveAll(i => i is OutputTitle);
            proc.Error(ex.Message + "\nExecution of this command stops.");
        }
        catch (Exception ex) when (ex is ArgumentException or InvalidOperationException or KeyNotFoundException)
        {
            proc.Items.RemoveAll(i => i is OutputTitle);
            proc.Error(ex.Message + "\nExecution of this command stops.");
        }
        Output.Add(proc);
        return proc;
    }

    /// <summary>A procedure reads the data: temporary transformations end and vectors are forgotten, as in SPSS.</summary>
    private void EndOfProcedure()
    {
        Vectors.Clear();
        if (_temporary is not { } t) return;
        _temporary = null;
        Editor.Undo.RollbackTo(t.Depth);
        _filter = t.Filter;
        _weight = t.Weight;
        Split = t.Split;
        _split.Clear();
        _split.AddRange(t.SplitVars);
    }

    private OutputProcedure Fail(string name, string text, string message)
    {
        var p = new OutputProcedure(name, text + ".");
        p.Error(message);
        Output.Add(p);
        return p;
    }

    // ---- case selection -------------------------------------------------------------------------

    /// <summary>True if the case passes the active filter (FILTER BY: excluded when 0 or missing).</summary>
    public bool IsSelected(int row)
    {
        var f = FilterVariable;
        if (f == null) return true;
        double v = Dataset.GetNumeric(f)[row];
        return !double.IsNaN(v) && v != 0 && !f.Missing.IsUserMissing(v);
    }

    /// <summary>Case weight (WEIGHT BY). Cases with missing, zero or negative weight are excluded (weight 0).</summary>
    public double Weight(int row)
    {
        var wv = WeightVariable;
        if (wv == null) return 1;
        double w = Dataset.GetNumeric(wv)[row];
        return double.IsNaN(w) || w <= 0 || wv.Missing.IsUserMissing(w) ? 0 : w;
    }

    public bool IsWeighted => WeightVariable != null;

    /// <summary>Selected cases split into SPLIT FILE groups (one group when no split is active).</summary>
    public List<CaseGroup> Groups()
    {
        var rows = Enumerable.Range(0, Dataset.CaseCount).Where(r => IsSelected(r) && Weight(r) > 0).ToList();
        var splitVars = SplitVariables;
        if (Split == SplitMode.None || splitVars.Count == 0) return [new CaseGroup("", rows, [])];

        // SPSS splits on consecutive runs of equal values (the file should be sorted by the split variables).
        var groups = new List<CaseGroup>();
        var current = new List<int>();
        string[]? key = null;
        int firstRow = -1;
        foreach (int r in rows)
        {
            var k = splitVars.Select(v => v.IsString ? Dataset.GetString(v)[r] : Fmt(Dataset.GetNumeric(v)[r])).ToArray();
            if (key == null || !k.SequenceEqual(key))
            {
                if (key != null) groups.Add(MakeGroup(firstRow, current));
                key = k;
                firstRow = r;
                current = [];
            }
            current.Add(r);
        }
        if (key != null) groups.Add(MakeGroup(firstRow, current));
        return groups;

        CaseGroup MakeGroup(int row, List<int> members)
        {
            var parts = splitVars.Select(v => $"{v.DisplayName} = {(v.IsString ? Label(v, Dataset.GetString(v)[row]) : FormatValue(v, Dataset.GetNumeric(v)[row]))}");
            return new CaseGroup(string.Join(", ", parts), members,
                splitVars.Select(v => (v, v.IsNumeric ? Dataset.GetNumeric(v)[row] : double.NaN)).ToList());
        }
    }

    // ---- value helpers --------------------------------------------------------------------------

    /// <summary>Numeric value of a case (strings hash to a stable code; use <see cref="StringValue"/> for text).</summary>
    public double Value(Variable v, int row)
    {
        if (v.IsNumeric) return Dataset.GetNumeric(v)[row];
        return Dataset.GetString(v)[row].GetHashCode();
    }

    public string StringValue(Variable v, int row) => v.IsString ? Dataset.GetString(v)[row] : FormatValue(v, Dataset.GetNumeric(v)[row]);

    /// <summary>True if the value is system- or user-missing.</summary>
    public bool IsMissing(Variable v, int row)
    {
        if (v.IsNumeric)
        {
            double d = Dataset.GetNumeric(v)[row];
            return double.IsNaN(d) || v.Missing.IsUserMissing(d);
        }
        return v.Missing.IsUserMissing(Dataset.GetString(v)[row]);
    }

    /// <summary>Value label if defined, otherwise the formatted value.</summary>
    public static string FormatValue(Variable v, double value)
    {
        if (double.IsNaN(value)) return ".";
        if (v.ValueLabels.Get(value) is { } l) return l;
        return Dataset.FormatNumber(value, v);
    }

    public static string Label(Variable v, string value) => v.ValueLabels.Get(value) ?? value;

    public static string Fmt(double d) => d.ToString("0.########", CultureInfo.InvariantCulture);
}

/// <summary>The random number generator behind SAMPLE and the RV functions; SET SEED reseeds it.</summary>
public static class Rand
{
    [ThreadStatic] private static Random? _shared;
    public static Random Shared => _shared ??= new Random();
    public static void Seed(int seed) => _shared = new Random(seed);
    public static void Reseed() => _shared = new Random();
}
