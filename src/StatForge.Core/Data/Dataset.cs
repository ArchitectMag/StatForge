using System.Globalization;

namespace StatForge.Core.Data;

public enum DatasetChangeKind
{
    CellChanged,
    CasesInserted,
    CaseRemoved,
    VariableInserted,
    VariableRemoved,
    VariableChanged,
    Reset,
}

public sealed record DatasetChange(DatasetChangeKind Kind, int Row = -1, int Column = -1);

/// <summary>
/// An active dataset: a variable dictionary plus column-oriented case data.
/// All columns always have exactly <see cref="CaseCount"/> values.
/// </summary>
public sealed class Dataset
{
    private readonly List<Variable> _variables = [];
    private readonly List<Column> _columns = [];

    public string Name { get; set; } = "DataSet1";
    public string? FilePath { get; set; }
    public bool IsDirty { get; set; }

    /// <summary>FILE LABEL text.</summary>
    public string FileLabel { get; set; } = "";
    /// <summary>Documents attached with DOCUMENT / ADD DOCUMENT (one entry per text block, dated).</summary>
    public List<string> Documents { get; } = [];
    /// <summary>Custom file attributes (DATAFILE ATTRIBUTE).</summary>
    public Dictionary<string, string> Attributes { get; } = new(StringComparer.OrdinalIgnoreCase);

    public IReadOnlyList<Variable> Variables => _variables;
    public int VariableCount => _variables.Count;
    public int CaseCount { get; private set; }

    public event EventHandler<DatasetChange>? Changed;

    // ---- lookup ---------------------------------------------------------------------------------

    public int IndexOf(string name) =>
        _variables.FindIndex(v => string.Equals(v.Name, name, StringComparison.OrdinalIgnoreCase));

    public Variable? Find(string name) => IndexOf(name) is var i and >= 0 ? _variables[i] : null;

    public Variable this[string name] => Find(name) ?? throw new KeyNotFoundException($"Variable '{name}' not found.");

    public Column GetColumn(int variableIndex) => _columns[variableIndex];
    public Column GetColumn(Variable v) => _columns[IndexOfVariable(v)];

    public NumericColumn GetNumeric(Variable v) =>
        GetColumn(v) as NumericColumn ?? throw new InvalidOperationException($"Variable '{v.Name}' is not numeric.");

    public StringColumn GetString(Variable v) =>
        GetColumn(v) as StringColumn ?? throw new InvalidOperationException($"Variable '{v.Name}' is not a string variable.");

    private int IndexOfVariable(Variable v)
    {
        int i = _variables.IndexOf(v);
        if (i < 0) throw new ArgumentException($"Variable '{v.Name}' does not belong to this dataset.");
        return i;
    }

    // ---- values ---------------------------------------------------------------------------------

    public object? GetValue(int row, int col) => _columns[col].GetBoxed(row);

    /// <summary>Sets a value. Writing past the last case extends the file with system-missing cases, as in SPSS.</summary>
    public void SetValue(int row, int col, object? value)
    {
        if (row >= CaseCount) InsertCases(CaseCount, row - CaseCount + 1);
        _columns[col].SetBoxed(row, value);
        MarkChanged(new DatasetChange(DatasetChangeKind.CellChanged, row, col));
    }

    public bool IsSysMis(int row, int col) => _columns[col] is NumericColumn n && double.IsNaN(n[row]);

    /// <summary>True if the value is system-missing or (optionally) user-missing.</summary>
    public bool IsMissing(int row, int col, bool includeUserMissing = true)
    {
        var v = _variables[col];
        return _columns[col] switch
        {
            NumericColumn n => double.IsNaN(n[row]) || (includeUserMissing && v.Missing.IsUserMissing(n[row])),
            StringColumn s => includeUserMissing && v.Missing.IsUserMissing(s[row]),
            _ => false,
        };
    }

    /// <summary>Text as shown in Data View: formatted with width/decimals, "." for system-missing, optionally value labels.</summary>
    public string FormatValue(int row, int col, bool showValueLabels = false)
    {
        var v = _variables[col];
        switch (_columns[col])
        {
            case NumericColumn n:
                double d = n[row];
                if (double.IsNaN(d)) return ".";
                if (showValueLabels && v.ValueLabels.Get(d) is { } nl) return nl;
                return FormatNumber(d, v);
            case StringColumn s:
                if (showValueLabels && v.ValueLabels.Get(s[row]) is { } sl) return sl;
                return s[row];
            default:
                return "";
        }
    }

    public static string FormatNumber(double d, Variable v)
    {
        var ci = CultureInfo.InvariantCulture;
        return v.Type switch
        {
            VariableType.Comma => d.ToString("N" + v.Decimals, ci),
            VariableType.Dot => d.ToString("N" + v.Decimals, new CultureInfo("de-DE")),
            VariableType.ScientificNotation => d.ToString("0." + new string('0', Math.Max(1, v.Decimals)) + "E+00", ci),
            VariableType.Dollar => "$" + d.ToString("N" + v.Decimals, ci),
            VariableType.Date => SpssDate.Format(d),
            _ => d.ToString("F" + v.Decimals, ci),
        };
    }

    // ---- cases ----------------------------------------------------------------------------------

    public void InsertCases(int index, int count = 1)
    {
        if (index < 0 || index > CaseCount) throw new ArgumentOutOfRangeException(nameof(index));
        if (count <= 0) return;
        foreach (var c in _columns) c.InsertBlank(index, count);
        CaseCount += count;
        MarkChanged(new DatasetChange(DatasetChangeKind.CasesInserted, index));
    }

    /// <summary>Removes a case and returns its values (for undo).</summary>
    public object?[] RemoveCase(int index)
    {
        var values = new object?[_columns.Count];
        for (int c = 0; c < _columns.Count; c++)
        {
            values[c] = _columns[c].GetBoxed(index);
            _columns[c].RemoveAt(index);
        }
        CaseCount--;
        MarkChanged(new DatasetChange(DatasetChangeKind.CaseRemoved, index));
        return values;
    }

    public void InsertCase(int index, object?[] values)
    {
        InsertCases(index, 1);
        for (int c = 0; c < _columns.Count && c < values.Length; c++) _columns[c].SetBoxed(index, values[c]);
    }

    public void AddCase(params object?[] values) => InsertCase(CaseCount, values);

    // ---- variables ------------------------------------------------------------------------------

    public Variable AddVariable(string name, VariableType type = VariableType.Numeric) =>
        InsertVariable(_variables.Count, new Variable(name, type));

    public Variable InsertVariable(int index, Variable variable, Column? data = null)
    {
        if (Find(variable.Name) != null) throw new ArgumentException($"A variable named '{variable.Name}' already exists.");
        data ??= variable.IsString ? new StringColumn(CaseCount) : new NumericColumn(CaseCount);
        if (data.Count != CaseCount) throw new ArgumentException("Column length must equal the number of cases.");
        if (data is StringColumn != variable.IsString) throw new ArgumentException("Column storage does not match variable type.");
        _variables.Insert(index, variable);
        _columns.Insert(index, data);
        MarkChanged(new DatasetChange(DatasetChangeKind.VariableInserted, Column: index));
        return variable;
    }

    public (Variable Variable, Column Data) RemoveVariable(int index)
    {
        var v = _variables[index];
        var c = _columns[index];
        _variables.RemoveAt(index);
        _columns.RemoveAt(index);
        MarkChanged(new DatasetChange(DatasetChangeKind.VariableRemoved, Column: index));
        return (v, c);
    }

    public void MoveVariable(int from, int to)
    {
        if (from == to) return;
        var (v, c) = (_variables[from], _columns[from]);
        _variables.RemoveAt(from); _columns.RemoveAt(from);
        _variables.Insert(to, v); _columns.Insert(to, c);
        MarkChanged(new DatasetChange(DatasetChangeKind.Reset));
    }

    public void RenameVariable(Variable v, string newName)
    {
        if (!Variable.IsValidName(newName, out var error)) throw new ArgumentException(error);
        var existing = Find(newName);
        if (existing != null && existing != v) throw new ArgumentException($"A variable named '{newName}' already exists.");
        v.Name = newName;
        MarkChanged(new DatasetChange(DatasetChangeKind.VariableChanged, Column: IndexOfVariable(v)));
    }

    /// <summary>
    /// Changes variable type, converting data like SPSS: numeric→string formats values,
    /// string→numeric parses (unparseable become system-missing). Returns the old column for undo.
    /// </summary>
    public Column ChangeType(Variable v, VariableType newType)
    {
        int i = IndexOfVariable(v);
        var old = _columns[i];
        if (v.IsString != newType.IsString())
        {
            if (newType.IsString())
            {
                var n = (NumericColumn)old;
                _columns[i] = new StringColumn(n.Values.Select(d => double.IsNaN(d) ? "" : FormatNumber(d, v)));
                v.Width = Math.Max(v.Width, 8);
                v.Decimals = 0;
                v.ValueLabels = new ValueLabelSet();
                v.Missing = MissingSpec.None;
                v.Align = Alignment.Left;
            }
            else
            {
                var s = (StringColumn)old;
                _columns[i] = new NumericColumn(s.Values.Select(ParseNumber));
                v.Decimals = 2;
                v.ValueLabels = new ValueLabelSet();
                v.Missing = MissingSpec.None;
                v.Align = Alignment.Right;
            }
        }
        v.Type = newType;
        MarkChanged(new DatasetChange(DatasetChangeKind.VariableChanged, Column: i));
        return old;
    }

    /// <summary>Restores a column replaced by <see cref="ChangeType"/>.</summary>
    public void RestoreColumn(Variable v, VariableType type, Column column)
    {
        int i = IndexOfVariable(v);
        v.Type = type;
        _columns[i] = column;
        MarkChanged(new DatasetChange(DatasetChangeKind.VariableChanged, Column: i));
    }

    public static double ParseNumber(string s) =>
        double.TryParse(s.Trim(), NumberStyles.Float | NumberStyles.AllowThousands, CultureInfo.InvariantCulture, out var d)
            ? d
            : NumericColumn.SysMis;

    /// <summary>Next free default name: VAR00001, VAR00002, ...</summary>
    public string NextDefaultName()
    {
        for (int n = 1; ; n++)
        {
            string name = $"VAR{n:00000}";
            if (Find(name) == null) return name;
        }
    }

    /// <summary>Deep copy of dictionary and data, used to undo whole-file transformations.</summary>
    public sealed record Snapshot(List<Variable> Variables, List<Column> Columns, int CaseCount);

    public Snapshot TakeSnapshot() =>
        new(_variables.Select(v => v.CloneMetadata()).ToList(), _columns.Select(c => c.CloneColumn()).ToList(), CaseCount);

    public void RestoreSnapshot(Snapshot s)
    {
        _variables.Clear();
        _columns.Clear();
        _variables.AddRange(s.Variables.Select(v => v.CloneMetadata()));
        _columns.AddRange(s.Columns.Select(c => c.CloneColumn()));
        CaseCount = s.CaseCount;
        MarkChanged(new DatasetChange(DatasetChangeKind.Reset));
    }

    /// <summary>Replaces the rows with a permutation (SORT CASES) or a subset (SELECT IF).</summary>
    public void ReorderCases(IReadOnlyList<int> order)
    {
        for (int c = 0; c < _columns.Count; c++)
        {
            _columns[c] = _columns[c] switch
            {
                NumericColumn n => new NumericColumn(order.Select(i => n[i])),
                StringColumn s => new StringColumn(order.Select(i => s[i])),
                _ => _columns[c],
            };
        }
        CaseCount = order.Count;
        MarkChanged(new DatasetChange(DatasetChangeKind.Reset));
    }

    /// <summary>Replaces a variable's whole column (COMPUTE, RECODE).</summary>
    public void ReplaceColumn(Variable v, Column data)
    {
        int i = IndexOfVariable(v);
        if (data.Count != CaseCount) throw new ArgumentException("Column length must equal the number of cases.");
        if (data is StringColumn != v.IsString) throw new ArgumentException("Column storage does not match variable type.");
        _columns[i] = data;
        MarkChanged(new DatasetChange(DatasetChangeKind.VariableChanged, Column: i));
    }

    public void NotifyReset() => MarkChanged(new DatasetChange(DatasetChangeKind.Reset));

    public void NotifyVariableChanged(Variable v) =>
        MarkChanged(new DatasetChange(DatasetChangeKind.VariableChanged, Column: IndexOfVariable(v)));

    private void MarkChanged(DatasetChange change)
    {
        IsDirty = true;
        Changed?.Invoke(this, change);
    }
}
