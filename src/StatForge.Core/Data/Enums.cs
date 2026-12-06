namespace StatForge.Core.Data;

/// <summary>SPSS "Variable Type" dialog options, in the same order.</summary>
public enum VariableType
{
    Numeric,
    Comma,
    Dot,
    ScientificNotation,
    Date,
    Dollar,
    CustomCurrency,
    String,
    RestrictedNumeric,
}

/// <summary>SPSS "Measure" column.</summary>
public enum MeasureLevel
{
    Unknown,
    Nominal,
    Ordinal,
    Scale,
}

/// <summary>SPSS "Align" column.</summary>
public enum Alignment
{
    Left,
    Right,
    Center,
}

/// <summary>SPSS "Role" column.</summary>
public enum VariableRole
{
    Input,
    Target,
    Both,
    None,
    Partition,
    Split,
}

public static class VariableTypeExtensions
{
    public static bool IsString(this VariableType t) => t == VariableType.String;
    public static bool IsNumeric(this VariableType t) => t != VariableType.String;
}
