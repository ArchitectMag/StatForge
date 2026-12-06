namespace StatForge.Core.Data;

/// <summary>Column-oriented storage for one variable's case values.</summary>
public abstract class Column
{
    public abstract int Count { get; }
    internal abstract void InsertBlank(int index, int count = 1);
    internal abstract void RemoveAt(int index);
    internal abstract object? GetBoxed(int index);
    internal abstract void SetBoxed(int index, object? value);
    internal abstract Column CloneColumn();
}

/// <summary>Numeric values; <see cref="double.NaN"/> represents system-missing.</summary>
public sealed class NumericColumn : Column
{
    public const double SysMis = double.NaN;
    private readonly List<double> _values;

    public NumericColumn(int count = 0) => _values = Enumerable.Repeat(SysMis, count).ToList();
    public NumericColumn(IEnumerable<double> values) => _values = values.ToList();

    public override int Count => _values.Count;
    public double this[int index] { get => _values[index]; set => _values[index] = value; }
    public IReadOnlyList<double> Values => _values;

    internal override void InsertBlank(int index, int count = 1) => _values.InsertRange(index, Enumerable.Repeat(SysMis, count));
    internal override void RemoveAt(int index) => _values.RemoveAt(index);
    internal override object? GetBoxed(int index) => _values[index];
    internal override void SetBoxed(int index, object? value) => _values[index] = value switch
    {
        null => SysMis,
        double d => d,
        IConvertible c => c.ToDouble(System.Globalization.CultureInfo.InvariantCulture),
        _ => throw new ArgumentException($"Cannot store {value.GetType().Name} in a numeric column."),
    };
    internal override Column CloneColumn() => new NumericColumn(_values);
}

/// <summary>String values; empty string is blank.</summary>
public sealed class StringColumn : Column
{
    private readonly List<string> _values;

    public StringColumn(int count = 0) => _values = Enumerable.Repeat("", count).ToList();
    public StringColumn(IEnumerable<string> values) => _values = values.ToList();

    public override int Count => _values.Count;
    public string this[int index] { get => _values[index]; set => _values[index] = value ?? ""; }
    public IReadOnlyList<string> Values => _values;

    internal override void InsertBlank(int index, int count = 1) => _values.InsertRange(index, Enumerable.Repeat("", count));
    internal override void RemoveAt(int index) => _values.RemoveAt(index);
    internal override object? GetBoxed(int index) => _values[index];
    internal override void SetBoxed(int index, object? value) => _values[index] = value?.ToString() ?? "";
    internal override Column CloneColumn() => new StringColumn(_values);
}
