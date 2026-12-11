namespace StatForge.Core.Output;

/// <summary>Base of everything shown in the Output Viewer.</summary>
public abstract class OutputItem(string title)
{
    public string Title { get; set; } = title;
    public virtual string OutlineLabel => Title;
    public bool Visible { get; set; } = true;
}

/// <summary>Bold procedure title at the top of a procedure block.</summary>
public sealed class OutputTitle(string title) : OutputItem(title);

/// <summary>Log text: the syntax that produced the output, warnings, notes.</summary>
public sealed class OutputText(string title, string text, OutputTextKind kind = OutputTextKind.Log) : OutputItem(title)
{
    public string Text { get; set; } = text;
    public OutputTextKind Kind { get; } = kind;
}

public enum OutputTextKind { Log, Warning, Note, Error }

/// <summary>A chart item; the UI renders <see cref="Spec"/>.</summary>
public sealed class ChartItem(string title, ChartSpec spec) : OutputItem(title)
{
    public ChartSpec Spec { get; } = spec;
}

/// <summary>
/// One procedure run (e.g. FREQUENCIES), shown as one branch in the outline:
/// Log, Title, Warnings, tables and charts.
/// </summary>
public sealed class OutputProcedure(string name, string syntax)
{
    public string Name { get; } = name;
    public string Syntax { get; } = syntax;
    public DateTime Timestamp { get; } = DateTime.Now;
    public List<OutputItem> Items { get; } = [];

    public T Add<T>(T item) where T : OutputItem { Items.Add(item); return item; }
    public void Warn(string text) => Items.Add(new OutputText("Warnings", text, OutputTextKind.Warning));
    public void Error(string text) => Items.Add(new OutputText("Error", text, OutputTextKind.Error));
}

/// <summary>The contents of an Output Viewer window.</summary>
public sealed class OutputDocument
{
    public string Name { get; set; } = "Output1";
    public List<OutputProcedure> Procedures { get; } = [];

    public event EventHandler<OutputProcedure>? ProcedureAdded;

    public void Add(OutputProcedure p)
    {
        Procedures.Add(p);
        ProcedureAdded?.Invoke(this, p);
    }

    public void Clear() => Procedures.Clear();

    /// <summary>Raised when the whole document changed (OUTPUT NEW / ACTIVATE / CLOSE / NAME): viewers redraw it.</summary>
    public event EventHandler? Reset;

    /// <summary>Replaces the name and contents (switching the active Viewer document).</summary>
    public void Load(string name, IEnumerable<OutputProcedure> procedures)
    {
        var list = procedures.ToList();
        Name = name;
        Procedures.Clear();
        Procedures.AddRange(list);
        Reset?.Invoke(this, EventArgs.Empty);
    }

    public void Rename(string name)
    {
        Name = name;
        Reset?.Invoke(this, EventArgs.Empty);
    }
}
