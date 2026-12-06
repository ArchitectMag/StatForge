namespace StatForge.Core.Data;

/// <summary>
/// All user edits from the Data Editor go through here, so every change is undoable.
/// </summary>
public sealed class DataEditor(Dataset dataset)
{
    public Dataset Dataset { get; } = dataset;
    public UndoManager Undo { get; } = new();

    public void SetCell(int row, int col, object? value)
    {
        int oldCount = Dataset.CaseCount;
        object? old = row < oldCount ? Dataset.GetValue(row, col) : null;
        Undo.Execute(new DelegateAction("Edit cell",
            () => Dataset.SetValue(row, col, value),
            () =>
            {
                if (row < oldCount) Dataset.SetValue(row, col, old);
                while (Dataset.CaseCount > oldCount) Dataset.RemoveCase(Dataset.CaseCount - 1);
            }));
    }

    /// <summary>Sets a cell in a column that does not exist yet: creates default variables up to <paramref name="col"/>, as SPSS does.</summary>
    public void SetCellCreatingVariables(int row, int col, object? value)
    {
        if (col < Dataset.VariableCount) { SetCell(row, col, value); return; }
        int oldVars = Dataset.VariableCount;
        int oldCases = Dataset.CaseCount;
        Undo.Execute(new DelegateAction("Edit cell",
            () =>
            {
                while (Dataset.VariableCount <= col) Dataset.AddVariable(Dataset.NextDefaultName());
                Dataset.SetValue(row, col, value);
            },
            () =>
            {
                while (Dataset.VariableCount > oldVars) Dataset.RemoveVariable(Dataset.VariableCount - 1);
                while (Dataset.CaseCount > oldCases) Dataset.RemoveCase(Dataset.CaseCount - 1);
            }));
    }

    /// <summary>
    /// Writes many cells as one undoable step (Paste). Cases and default numeric variables are created as needed,
    /// as when typing past the end of the data.
    /// </summary>
    public void SetCells(string description, IReadOnlyList<(int Row, int Col, object? Value)> cells)
    {
        if (cells.Count == 0) return;
        int oldVars = Dataset.VariableCount, oldCases = Dataset.CaseCount;
        var old = cells.Select(c => c.Row < oldCases && c.Col < oldVars ? Dataset.GetValue(c.Row, c.Col) : null).ToArray();
        int maxCol = cells.Max(c => c.Col);
        Undo.Execute(new DelegateAction(description,
            () =>
            {
                while (Dataset.VariableCount <= maxCol) Dataset.AddVariable(Dataset.NextDefaultName());
                foreach (var (r, c, v) in cells) Dataset.SetValue(r, c, v);
            },
            () =>
            {
                for (int i = cells.Count - 1; i >= 0; i--)
                    if (cells[i].Row < oldCases && cells[i].Col < oldVars) Dataset.SetValue(cells[i].Row, cells[i].Col, old[i]);
                while (Dataset.VariableCount > oldVars) Dataset.RemoveVariable(Dataset.VariableCount - 1);
                while (Dataset.CaseCount > oldCases) Dataset.RemoveCase(Dataset.CaseCount - 1);
            }));
    }

    public void InsertCase(int index) =>
        Undo.Execute(new DelegateAction("Insert case", () => Dataset.InsertCases(index), () => Dataset.RemoveCase(index)));

    public void DeleteCases(IReadOnlyList<int> rows)
    {
        var sorted = rows.Distinct().OrderByDescending(r => r).ToList();
        var removed = new List<(int Row, object?[] Values)>();
        Undo.Execute(new DelegateAction("Clear cases",
            () =>
            {
                removed.Clear();
                foreach (int r in sorted) removed.Add((r, Dataset.RemoveCase(r)));
            },
            () =>
            {
                for (int i = removed.Count - 1; i >= 0; i--) Dataset.InsertCase(removed[i].Row, removed[i].Values);
            }));
    }

    public void InsertVariable(int index, VariableType type = VariableType.Numeric)
    {
        Variable? created = null;
        Undo.Execute(new DelegateAction("Insert variable",
            () =>
            {
                created ??= new Variable(Dataset.NextDefaultName(), type);
                Dataset.InsertVariable(index, created);
            },
            () => Dataset.RemoveVariable(index)));
    }

    public void DeleteVariables(IReadOnlyList<int> cols)
    {
        var sorted = cols.Distinct().OrderByDescending(c => c).ToList();
        var removed = new List<(int Index, Variable V, Column C)>();
        Undo.Execute(new DelegateAction("Clear variables",
            () =>
            {
                removed.Clear();
                foreach (int c in sorted)
                {
                    var (v, data) = Dataset.RemoveVariable(c);
                    removed.Add((c, v, data));
                }
            },
            () =>
            {
                for (int i = removed.Count - 1; i >= 0; i--) Dataset.InsertVariable(removed[i].Index, removed[i].V, removed[i].C);
            }));
    }

    public void Rename(Variable v, string newName)
    {
        if (v.Name == newName) return;
        string old = v.Name;
        // Validate up front so a failing rename never enters the undo stack.
        if (!Variable.IsValidName(newName, out var error)) throw new ArgumentException(error);
        var clash = Dataset.Find(newName);
        if (clash != null && clash != v) throw new ArgumentException($"A variable named '{newName}' already exists.");
        Undo.Execute(new DelegateAction("Rename variable",
            () => Dataset.RenameVariable(v, newName),
            () => Dataset.RenameVariable(v, old)));
    }

    public void ChangeType(Variable v, VariableType newType, int? width = null, int? decimals = null)
    {
        var oldType = v.Type;
        var snapshot = v.CloneMetadata();
        Column? oldColumn = null;
        Undo.Execute(new DelegateAction("Change variable type",
            () =>
            {
                oldColumn = Dataset.ChangeType(v, newType);
                if (width.HasValue) v.Width = width.Value;
                if (decimals.HasValue) v.Decimals = decimals.Value;
                Dataset.NotifyVariableChanged(v);
            },
            () =>
            {
                Dataset.RestoreColumn(v, oldType, oldColumn!);
                CopyMetadata(snapshot, v);
                Dataset.NotifyVariableChanged(v);
            }));
    }

    /// <summary>Generic undoable change of one Variable View property (Label, Width, Measure, ...).</summary>
    public void SetProperty<T>(Variable v, string description, Func<Variable, T> get, Action<Variable, T> set, T value)
    {
        T old = get(v);
        if (EqualityComparer<T>.Default.Equals(old, value)) return;
        Undo.Execute(new DelegateAction(description,
            () => { set(v, value); Dataset.NotifyVariableChanged(v); },
            () => { set(v, old); Dataset.NotifyVariableChanged(v); }));
    }

    public void SetValueLabels(Variable v, ValueLabelSet labels)
    {
        var old = v.ValueLabels;
        var copy = labels.Clone();
        Undo.Execute(new DelegateAction("Value labels",
            () => { v.ValueLabels = copy; Dataset.NotifyVariableChanged(v); },
            () => { v.ValueLabels = old; Dataset.NotifyVariableChanged(v); }));
    }

    /// <summary>
    /// Runs a whole-file transformation as one undoable step. Undo restores a snapshot taken before;
    /// redo restores the state produced the first time (so random functions give the same values).
    /// </summary>
    public void Transform(string description, Action mutate)
    {
        Dataset.Snapshot? before = null, after = null;
        Undo.Execute(new DelegateAction(description,
            () =>
            {
                if (after != null) { Dataset.RestoreSnapshot(after); return; }
                before = Dataset.TakeSnapshot();
                try { mutate(); }
                catch { Dataset.RestoreSnapshot(before); throw; }
                after = Dataset.TakeSnapshot();
            },
            () => Dataset.RestoreSnapshot(before!)));
    }

    private static void CopyMetadata(Variable from, Variable to)
    {
        to.Width = from.Width;
        to.Decimals = from.Decimals;
        to.Label = from.Label;
        to.ValueLabels = from.ValueLabels.Clone();
        to.Missing = from.Missing;
        to.Columns = from.Columns;
        to.Align = from.Align;
        to.Measure = from.Measure;
        to.Role = from.Role;
    }
}
