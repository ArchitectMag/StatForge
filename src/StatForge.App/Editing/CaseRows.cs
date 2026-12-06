using System.Collections;
using System.Collections.Specialized;
using System.ComponentModel;
using System.Globalization;
using StatForge.Core.Data;
using StatForge.App.Shell;

namespace StatForge.App.Editing;

/// <summary>
/// One Data View row. The DataGrid binds columns to the indexer ("[col]").
/// Rows past the last case are empty; typing in them creates cases (and variables) as in SPSS.
/// </summary>
public sealed class CaseRow(CaseRowList owner, int index) : INotifyPropertyChanged
{
    public int Index { get; } = index;

    public string this[int col]
    {
        get
        {
            var ds = owner.Editor.Dataset;
            if (Index >= ds.CaseCount || col >= ds.VariableCount) return "";
            return ds.FormatValue(Index, col, AppState.Current.ShowValueLabels);
        }
        set
        {
            var editor = owner.Editor;
            var ds = editor.Dataset;
            object? parsed;
            if (col < ds.VariableCount)
            {
                parsed = ParseInput(ds.Variables[col], value ?? "");
                if (parsed is ParseError) return;
            }
            else
            {
                // New columns are numeric; blank or non-numeric input creates nothing, as in SPSS.
                double d = ParseNumeric(value ?? "");
                if (double.IsNaN(d)) return;
                parsed = d;
            }
            editor.SetCellCreatingVariables(Index, col, parsed);
        }
    }

    public event PropertyChangedEventHandler? PropertyChanged;
    public void Refresh() => PropertyChanged?.Invoke(this, new PropertyChangedEventArgs("Item[]"));

    private sealed class ParseError;

    /// <summary>Converts typed text to a stored value. Value labels are accepted as input when shown.</summary>
    public static object? ParseInput(Variable v, string text)
    {
        text = text.Trim();
        if (v.IsString) return text;
        if (text.Length == 0 || text == ".") return double.NaN;
        if (v.Type == VariableType.Date)
        {
            if (DateTime.TryParse(text, CultureInfo.CurrentCulture, DateTimeStyles.None, out var dt) ||
                DateTime.TryParse(text, CultureInfo.InvariantCulture, DateTimeStyles.None, out dt))
                return SpssDate.ToSeconds(dt);
            return new ParseError();
        }
        double d = ParseNumeric(text);
        if (!double.IsNaN(d)) return d;
        foreach (var kv in v.ValueLabels.Numeric)
            if (string.Equals(kv.Value, text, StringComparison.CurrentCultureIgnoreCase)) return kv.Key;
        return new ParseError();
    }

    public static double ParseNumeric(string text)
    {
        text = text.Trim().TrimStart('$');
        if (double.TryParse(text, NumberStyles.Float | NumberStyles.AllowThousands, CultureInfo.InvariantCulture, out var d)) return d;
        if (double.TryParse(text, NumberStyles.Float, CultureInfo.CurrentCulture, out d)) return d;
        return double.NaN;
    }
}

/// <summary>
/// Virtualized row source for the Data View: materializes <see cref="CaseRow"/> objects on demand
/// and always offers a block of empty rows below the data.
/// </summary>
public sealed class CaseRowList : IList, INotifyCollectionChanged
{
    public const int EmptyRowsBelow = 100;
    public const int MinRows = 200;

    private readonly Dictionary<int, CaseRow> _cache = [];
    private int _count;

    public CaseRowList(Core.Data.DataEditor editor)
    {
        Editor = editor;
        _count = Desired();
    }

    public Core.Data.DataEditor Editor { get; }

    public event NotifyCollectionChangedEventHandler? CollectionChanged;

    private int Desired() => Math.Max(Editor.Dataset.CaseCount + EmptyRowsBelow, MinRows);

    public void RefreshRow(int row)
    {
        if (_cache.TryGetValue(row, out var r)) r.Refresh();
    }

    public void RefreshAll()
    {
        foreach (var r in _cache.Values) r.Refresh();
    }

    /// <summary>Re-evaluates the row count; resets the view when cases were inserted or removed.</summary>
    public void Reset()
    {
        _cache.Clear();
        _count = Desired();
        CollectionChanged?.Invoke(this, new NotifyCollectionChangedEventArgs(NotifyCollectionChangedAction.Reset));
    }

    /// <summary>Grows the empty area when the user types near the bottom, without resetting the view.</summary>
    public void EnsureCapacity()
    {
        int desired = Desired();
        while (_count < desired)
        {
            var row = Get(_count);
            _count++;
            CollectionChanged?.Invoke(this, new NotifyCollectionChangedEventArgs(NotifyCollectionChangedAction.Add, row, _count - 1));
        }
    }

    private CaseRow Get(int index)
    {
        if (!_cache.TryGetValue(index, out var row)) _cache[index] = row = new CaseRow(this, index);
        return row;
    }

    public object? this[int index] { get => Get(index); set => throw new NotSupportedException(); }
    public int Count => _count;
    public bool IsReadOnly => true;
    public bool IsFixedSize => false;
    public bool IsSynchronized => false;
    public object SyncRoot => this;
    public int Add(object? value) => throw new NotSupportedException();
    public void Clear() => throw new NotSupportedException();
    public bool Contains(object? value) => value is CaseRow r && r.Index < _count;
    public int IndexOf(object? value) => value is CaseRow r && r.Index < _count ? r.Index : -1;
    public void Insert(int index, object? value) => throw new NotSupportedException();
    public void Remove(object? value) => throw new NotSupportedException();
    public void RemoveAt(int index) => throw new NotSupportedException();
    public void CopyTo(Array array, int index)
    {
        for (int i = 0; i < _count; i++) array.SetValue(Get(i), index + i);
    }
    public IEnumerator GetEnumerator()
    {
        for (int i = 0; i < _count; i++) yield return Get(i);
    }
}
