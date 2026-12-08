using StatForge.App.Shell;
using StatForge.Core.Data;

namespace StatForge.App.Dialogs;

/// <summary>Declarative description of an SPSS-style dialog. Labels are (English, Turkish) pairs.</summary>
public abstract record Ctl;

/// <summary>A target variable box with its arrow button.</summary>
public sealed record VarBox(string Id, string En, string Tr, bool Multi = true, bool NumericOnly = false, int Min = 0) : Ctl;

public sealed record Check(string Id, string En, string Tr, bool Default = false) : Ctl;

public sealed record Opt(string Value, string En, string Tr);

public sealed record Radio(string Id, string En, string Tr, Opt[] Options, string Default) : Ctl;

/// <summary>A text field. <paramref name="AcceptsVars"/>: double-clicking a variable inserts its name (Compute, Select If);
/// <paramref name="Formula"/>: the calculator keypad and function list are shown under it.</summary>
public sealed record Field(string Id, string En, string Tr, string Default = "", bool Required = false, bool MultiLine = false, bool AcceptsVars = false, double Width = 200, bool Formula = false) : Ctl;

/// <summary>A titled group of controls (GroupBox). <paramref name="Horizontal"/> lays the items in a row.</summary>
public sealed record Group(string En, string Tr, Ctl[] Items, bool Horizontal = false) : Ctl;

/// <summary>A button on the right edge that opens a sub-dialog (Statistics..., Options...).</summary>
public sealed record Sub(string En, string Tr, Ctl[] Items) : Ctl;

/// <summary>A short note line.</summary>
public sealed record Note(string En, string Tr) : Ctl;

public sealed record DialogDef(string Command, string En, string Tr, Ctl[] Items, Func<Values, string> Syntax)
{
    /// <summary>Optional extra check; returns an error message when the dialog cannot run.</summary>
    public Func<Values, string?>? Validate { get; init; }
    public double Width { get; init; } = 640;
    public string Title => Loc.T(En, Tr);
}

/// <summary>The current values of a dialog, remembered between openings (SPSS dialog memory).</summary>
public sealed class Values(Dataset dataset)
{
    public Dataset Dataset { get; set; } = dataset;
    public Dictionary<string, List<string>> VarLists { get; } = [];
    public Dictionary<string, string> Fields { get; } = [];

    public List<string> Vars(string id) => VarLists.TryGetValue(id, out var l) ? l : (VarLists[id] = []);
    public string VarText(string id) => string.Join(" ", Vars(id));
    public string? Var(string id) => Vars(id).FirstOrDefault();
    public bool B(string id) => Fields.TryGetValue(id, out var v) && v == "1";
    public string S(string id) => Fields.TryGetValue(id, out var v) ? v : "";
    public void Set(string id, string value) => Fields[id] = value;
    public void Set(string id, bool value) => Fields[id] = value ? "1" : "0";

    /// <summary>A value as a syntax literal for the variable (quoted for string variables).</summary>
    public string Lit(string? varName, string value)
    {
        var v = varName == null ? null : Dataset.Find(varName);
        if (v is { IsString: true }) return "'" + value.Replace("'", "''") + "'";
        return value.Trim();
    }

    public Values Clone()
    {
        var c = new Values(Dataset);
        foreach (var (k, l) in VarLists) c.VarLists[k] = [.. l];
        foreach (var (k, v) in Fields) c.Fields[k] = v;
        return c;
    }

    public void CopyFrom(Values other)
    {
        VarLists.Clear();
        Fields.Clear();
        foreach (var (k, l) in other.VarLists) VarLists[k] = [.. l];
        foreach (var (k, v) in other.Fields) Fields[k] = v;
    }

    /// <summary>Drops variables that no longer exist (the dataset changed since the dialog was last used).</summary>
    public void Prune()
    {
        foreach (var l in VarLists.Values) l.RemoveAll(n => Dataset.Find(n) == null);
    }
}

/// <summary>Helpers for writing syntax the way SPSS pastes it.</summary>
public static class Syn
{
    public static string Join(params string?[] lines) =>
        string.Join("\n", lines.Where(l => !string.IsNullOrEmpty(l))) is var s && s.EndsWith('.') ? s : s + ".";

    public static string Sub(string text) => "  /" + text;

    public static string? If(bool cond, string text) => cond ? text : null;

    public static string Words(Values v, params (string Id, string Keyword)[] map) =>
        string.Join(" ", map.Where(m => v.B(m.Id)).Select(m => m.Keyword));

    /// <summary>"95" or ".95" or "0.95" → ".95" as SPSS writes CI(.95).</summary>
    public static string Fraction(string pct)
    {
        if (!double.TryParse(pct.Replace(',', '.'), System.Globalization.NumberStyles.Float, System.Globalization.CultureInfo.InvariantCulture, out double d)) d = 95;
        if (d > 1) d /= 100;
        return d.ToString("0.####", System.Globalization.CultureInfo.InvariantCulture).TrimStart('0') is var s && s.Length > 0 ? s : ".95";
    }

    public static string Percent(string pct)
    {
        if (!double.TryParse(pct.Replace(',', '.'), System.Globalization.NumberStyles.Float, System.Globalization.CultureInfo.InvariantCulture, out double d)) d = 95;
        if (d <= 1) d *= 100;
        return d.ToString("0.##", System.Globalization.CultureInfo.InvariantCulture);
    }

    public static string Num(string text, string fallback) =>
        double.TryParse(text.Replace(',', '.'), System.Globalization.NumberStyles.Float, System.Globalization.CultureInfo.InvariantCulture, out double d)
            ? d.ToString("0.########", System.Globalization.CultureInfo.InvariantCulture) : fallback;

    public static string Quote(string s) => "'" + s.Replace("'", "''") + "'";
}
