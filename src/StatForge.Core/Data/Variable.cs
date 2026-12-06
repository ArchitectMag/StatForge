using System.Text;

namespace StatForge.Core.Data;

/// <summary>
/// Variable dictionary entry. Properties mirror the SPSS Variable View columns, in order:
/// Name, Type, Width, Decimals, Label, Values, Missing, Columns, Align, Measure, Role.
/// </summary>
public sealed class Variable
{
    public const int MaxNameBytes = 64;

    private static readonly HashSet<string> Reserved = new(StringComparer.OrdinalIgnoreCase)
    {
        "ALL", "AND", "BY", "EQ", "GE", "GT", "LE", "LT", "NE", "NOT", "OR", "TO", "WITH",
    };

    public Variable(string name, VariableType type = VariableType.Numeric)
    {
        if (!IsValidName(name, out var error)) throw new ArgumentException(error, nameof(name));
        Name = name;
        Type = type;
        if (type.IsString())
        {
            Width = 8;
            Decimals = 0;
            Align = Alignment.Left;
            Measure = MeasureLevel.Nominal;
        }
    }

    public string Name { get; internal set; }
    public VariableType Type { get; internal set; }
    public int Width { get; set; } = 8;
    public int Decimals { get; set; } = 2;
    public string Label { get; set; } = "";
    public ValueLabelSet ValueLabels { get; internal set; } = new();
    public MissingSpec Missing { get; set; } = MissingSpec.None;
    public int Columns { get; set; } = 8;
    public Alignment Align { get; set; } = Alignment.Right;
    public MeasureLevel Measure { get; set; } = MeasureLevel.Unknown;
    public VariableRole Role { get; set; } = VariableRole.Input;

    /// <summary>Custom attributes (VARIABLE ATTRIBUTE): name → value.</summary>
    public Dictionary<string, string> Attributes { get; internal set; } = new(StringComparer.OrdinalIgnoreCase);

    public bool IsString => Type.IsString();
    public bool IsNumeric => Type.IsNumeric();

    /// <summary>Label if present, otherwise the name (SPSS default for output display).</summary>
    public string DisplayName => string.IsNullOrEmpty(Label) ? Name : Label;

    public Variable CloneMetadata(string? newName = null)
    {
        var v = new Variable(newName ?? Name, Type)
        {
            Width = Width,
            Decimals = Decimals,
            Label = Label,
            ValueLabels = ValueLabels.Clone(),
            Missing = Missing,
            Columns = Columns,
            Align = Align,
            Measure = Measure,
            Role = Role,
            Attributes = new Dictionary<string, string>(Attributes, StringComparer.OrdinalIgnoreCase),
        };
        return v;
    }

    /// <summary>
    /// Turns arbitrary text (e.g. a CSV header) into a valid variable name that is not in <paramref name="taken"/>.
    /// </summary>
    public static string MakeValidName(string? text, ISet<string> taken)
    {
        var sb = new StringBuilder();
        foreach (char c in (text ?? "").Trim())
        {
            if (char.IsLetterOrDigit(c) || c is '_' or '.' or '@' or '#' or '$') sb.Append(c);
            else if (char.IsWhiteSpace(c) || c is '-' or '/') sb.Append('_');
        }
        string name = sb.ToString().TrimEnd('.');
        if (name.Length == 0 || !(char.IsLetter(name[0]) || name[0] == '@')) name = "V" + name;
        while (Encoding.UTF8.GetByteCount(name) > MaxNameBytes) name = name[..^1];
        if (Reserved.Contains(name)) name += "_";
        string candidate = name;
        for (int i = 1; taken.Contains(candidate) || !IsValidName(candidate, out _); i++)
        {
            string suffix = "_" + i;
            string b = name;
            while (Encoding.UTF8.GetByteCount(b + suffix) > MaxNameBytes) b = b[..^1];
            candidate = b + suffix;
        }
        taken.Add(candidate);
        return candidate;
    }

    /// <summary>Validates a variable name using SPSS naming rules.</summary>
    public static bool IsValidName(string name, out string error)
    {
        error = "";
        if (string.IsNullOrWhiteSpace(name)) { error = "Variable name cannot be empty."; return false; }
        if (Encoding.UTF8.GetByteCount(name) > MaxNameBytes) { error = $"Variable name cannot exceed {MaxNameBytes} bytes."; return false; }
        if (Reserved.Contains(name)) { error = $"\"{name}\" is a reserved word."; return false; }

        char first = name[0];
        if (!(char.IsLetter(first) || first is '@' or '#' or '$'))
        {
            error = "Variable name must begin with a letter or @, #, $.";
            return false;
        }
        foreach (char c in name)
        {
            if (!(char.IsLetterOrDigit(c) || c is '.' or '_' or '$' or '#' or '@'))
            {
                error = $"Variable name contains an invalid character: '{c}'.";
                return false;
            }
        }
        if (name.EndsWith('.')) { error = "Variable name cannot end with a period."; return false; }
        return true;
    }
}
