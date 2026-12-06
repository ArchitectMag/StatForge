using System.Collections.ObjectModel;
using System.ComponentModel;
using System.Globalization;
using System.Windows;
using StatForge.Core.Data;
using StatForge.App.Shell;

namespace StatForge.App.Editing;

/// <summary>
/// One Variable View row. Rows past the last variable are empty; editing one creates variables
/// up to that row with default properties, as in SPSS.
/// </summary>
public sealed class VariableRow(Core.Data.DataEditor editor, int index) : INotifyPropertyChanged
{
    public int Index { get; } = index;
    public int Number => Index + 1;

    private Dataset Ds => editor.Dataset;
    public Variable? Var => Index < Ds.VariableCount ? Ds.Variables[Index] : null;
    public bool Exists => Var != null;

    private Variable Ensure()
    {
        if (Var is { } v) return v;
        int before = Ds.VariableCount;
        for (int i = before; i <= Index; i++) editor.InsertVariable(i);
        return Ds.Variables[Index];
    }

    private static int? ToInt(string? s) => int.TryParse(s, NumberStyles.Integer, CultureInfo.InvariantCulture, out var i) ? i : null;

    private static void Fail(string message) =>
        MessageBox.Show(message, "StatForge", MessageBoxButton.OK, MessageBoxImage.Warning);

    public string Name
    {
        get => Var?.Name ?? "";
        set
        {
            if (string.IsNullOrWhiteSpace(value)) return;
            value = value.Trim();
            if (Var == null)
            {
                if (!Variable.IsValidName(value, out var err)) { Fail(err); return; }
                if (Ds.Find(value) != null) { Fail(Loc.T($"Variable name {value} already exists.", $"{value} değişken adı zaten var.")); return; }
            }
            try { editor.Rename(Ensure(), value); }
            catch (ArgumentException ex) { Fail(ex.Message); }
            Raise();
        }
    }

    public string TypeText => Var is { } v ? Names.Of(v.Type) : "";

    public string Width
    {
        get => Var?.Width.ToString(CultureInfo.InvariantCulture) ?? "";
        set
        {
            if (ToInt(value) is not { } w || w < 1) return;
            var v = Ensure();
            w = v.IsString ? Math.Min(w, 32767) : Math.Min(w, 40);
            editor.SetProperty(v, "Width", x => x.Width, (x, val) => { x.Width = val; if (!x.IsString && x.Decimals >= val) x.Decimals = Math.Max(0, val - 1); }, w);
            Raise();
        }
    }

    public string Decimals
    {
        get => Var?.Decimals.ToString(CultureInfo.InvariantCulture) ?? "";
        set
        {
            if (ToInt(value) is not { } d || d < 0) return;
            var v = Ensure();
            if (v.IsString) return;
            d = Math.Min(d, 16);
            editor.SetProperty(v, "Decimals", x => x.Decimals, (x, val) => x.Decimals = val, d);
            Raise();
        }
    }

    public string Label
    {
        get => Var?.Label ?? "";
        set
        {
            if (Var == null && string.IsNullOrEmpty(value)) return;
            editor.SetProperty(Ensure(), "Label", x => x.Label, (x, val) => x.Label = val, value ?? "");
            Raise();
        }
    }

    public string ValuesText => Var is { } v ? (v.ValueLabels.Count == 0 ? Names.NoneText : v.ValueLabels.ToString()) : "";
    public string MissingText => Var is { } v ? (v.Missing.IsEmpty ? Names.NoneText : v.Missing.ToString()) : "";

    public string Columns
    {
        get => Var?.Columns.ToString(CultureInfo.InvariantCulture) ?? "";
        set
        {
            if (ToInt(value) is not { } c || c < 1) return;
            editor.SetProperty(Ensure(), "Columns", x => x.Columns, (x, val) => x.Columns = val, Math.Min(c, 255));
            Raise();
        }
    }

    public string Align
    {
        get => Var is { } v ? Names.Of(v.Align) : "";
        set
        {
            if (string.IsNullOrEmpty(value)) return;
            editor.SetProperty(Ensure(), "Align", x => x.Align, (x, val) => x.Align = val, Names.Parse<Alignment>(value, Names.Of));
            Raise();
        }
    }

    public string Measure
    {
        get => Var is { } v ? Names.Of(v.Measure) : "";
        set
        {
            if (string.IsNullOrEmpty(value)) return;
            var m = Names.Parse<MeasureLevel>(value, Names.Of);
            var v = Ensure();
            if (v.IsString && m == MeasureLevel.Scale) { Fail(Loc.T("String variables cannot have a Scale measurement level.", "Dize değişkenlerin ölçüm düzeyi Ölçek olamaz.")); return; }
            editor.SetProperty(v, "Measure", x => x.Measure, (x, val) => x.Measure = val, m);
            Raise();
        }
    }

    public string Role
    {
        get => Var is { } v ? Names.Of(v.Role) : "";
        set
        {
            if (string.IsNullOrEmpty(value)) return;
            editor.SetProperty(Ensure(), "Role", x => x.Role, (x, val) => x.Role = val, Names.Parse<VariableRole>(value, Names.Of));
            Raise();
        }
    }

    /// <summary>Creates the variable if needed (for the Type/Values/Missing dialogs).</summary>
    public Variable EnsureVariable() => Ensure();

    public event PropertyChangedEventHandler? PropertyChanged;
    public void Raise() => PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(null));
}

public sealed class VariableRowList : ObservableCollection<VariableRow>
{
    public const int EmptyRowsBelow = 50;
    private readonly Core.Data.DataEditor _editor;

    public VariableRowList(Core.Data.DataEditor editor)
    {
        _editor = editor;
        Sync();
    }

    /// <summary>Keeps one row per variable plus empty rows; refreshes all row texts.</summary>
    public void Sync()
    {
        int desired = Math.Max(_editor.Dataset.VariableCount + EmptyRowsBelow, 100);
        while (Count < desired) Add(new VariableRow(_editor, Count));
        while (Count > desired) RemoveAt(Count - 1);
        foreach (var r in this) r.Raise();
    }
}
