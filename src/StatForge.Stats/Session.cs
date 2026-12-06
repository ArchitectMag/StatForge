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
    }

    public void ReplaceDataset(Dataset ds)
    {
        Editor = new DataEditor(ds);
        FilterVariable = WeightVariable = null;
        SetSplit(SplitMode.None, []);
        DatasetReplaced?.Invoke(this, ds);
    }

    /// <summary>Points the session at a dataset opened by the UI (no event). Filter, weight and split are reset, as in SPSS.</summary>
    public void AttachEditor(DataEditor editor)
    {
        Editor = editor;
        FilterVariable = WeightVariable = null;
        SetSplit(SplitMode.None, []);
    }

    /// <summary>Runs every command in <paramref name="syntax"/>. Errors are reported in the output and do not stop later commands.</summary>
    public void Run(string syntax)
    {
        foreach (var text in CommandSplitter.Split(syntax))
            RunCommand(text);
    }

    public OutputProcedure RunCommand(string text)
    {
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
            run(this, cmd, proc);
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
