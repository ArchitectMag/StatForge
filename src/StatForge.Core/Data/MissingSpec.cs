namespace StatForge.Core.Data;

/// <summary>
/// User-missing value definition, following SPSS rules:
/// either up to three discrete values, or a range plus at most one discrete value.
/// String variables only support discrete values.
/// </summary>
public sealed record MissingSpec
{
    public static readonly MissingSpec None = new();

    public IReadOnlyList<double> DiscreteNumbers { get; init; } = [];
    public IReadOnlyList<string> DiscreteStrings { get; init; } = [];
    public double? RangeLow { get; init; }
    public double? RangeHigh { get; init; }

    public bool HasRange => RangeLow.HasValue && RangeHigh.HasValue;
    public bool IsEmpty => DiscreteNumbers.Count == 0 && DiscreteStrings.Count == 0 && !HasRange;

    public static MissingSpec Discrete(params double[] values)
    {
        if (values.Length > 3) throw new ArgumentException("SPSS allows at most three discrete missing values.");
        return new MissingSpec { DiscreteNumbers = values };
    }

    public static MissingSpec Discrete(params string[] values)
    {
        if (values.Length > 3) throw new ArgumentException("SPSS allows at most three discrete missing values.");
        return new MissingSpec { DiscreteStrings = values };
    }

    public static MissingSpec Range(double low, double high, double? discrete = null)
    {
        if (low > high) throw new ArgumentException("Range low must not exceed range high.");
        return new MissingSpec
        {
            RangeLow = low,
            RangeHigh = high,
            DiscreteNumbers = discrete.HasValue ? [discrete.Value] : [],
        };
    }

    public bool IsUserMissing(double value)
    {
        if (double.IsNaN(value)) return false;
        if (HasRange && value >= RangeLow!.Value && value <= RangeHigh!.Value) return true;
        foreach (var d in DiscreteNumbers)
            if (d == value) return true;
        return false;
    }

    public bool IsUserMissing(string value)
    {
        foreach (var d in DiscreteStrings)
            if (string.Equals(d.TrimEnd(), value.TrimEnd(), StringComparison.Ordinal)) return true;
        return false;
    }

    public override string ToString()
    {
        if (IsEmpty) return "None";
        var parts = new List<string>();
        if (HasRange) parts.Add($"{Fmt(RangeLow!.Value)} - {Fmt(RangeHigh!.Value)}");
        parts.AddRange(DiscreteNumbers.Select(Fmt));
        parts.AddRange(DiscreteStrings);
        return string.Join(", ", parts);
    }

    private static string Fmt(double v) => v.ToString("0.###", System.Globalization.CultureInfo.InvariantCulture);
}
