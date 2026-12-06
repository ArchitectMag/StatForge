using StatForge.Core.Data;

namespace StatForge.App.Shell;

/// <summary>Localized display names for enum values shown in Variable View and dialogs.</summary>
public static class Names
{
    public static string Of(VariableType t) => t switch
    {
        VariableType.Numeric => Loc.T("Numeric", "Sayısal"),
        VariableType.Comma => Loc.T("Comma", "Virgül"),
        VariableType.Dot => Loc.T("Dot", "Nokta"),
        VariableType.ScientificNotation => Loc.T("Scientific Notation", "Bilimsel Gösterim"),
        VariableType.Date => Loc.T("Date", "Tarih"),
        VariableType.Dollar => Loc.T("Dollar", "Dolar"),
        VariableType.CustomCurrency => Loc.T("Custom currency", "Özel para birimi"),
        VariableType.String => Loc.T("String", "Dize"),
        VariableType.RestrictedNumeric => Loc.T("Restricted Numeric (integer with leading zeros)", "Kısıtlı Sayısal (baştaki sıfırlarla tamsayı)"),
        _ => t.ToString(),
    };

    public static string Of(MeasureLevel m) => m switch
    {
        MeasureLevel.Scale => Loc.T("Scale", "Ölçek"),
        MeasureLevel.Ordinal => Loc.T("Ordinal", "Sıralı"),
        MeasureLevel.Nominal => Loc.T("Nominal", "Nominal"),
        _ => Loc.T("Unknown", "Bilinmeyen"),
    };

    public static string Of(Alignment a) => a switch
    {
        Alignment.Left => Loc.T("Left", "Sol"),
        Alignment.Center => Loc.T("Center", "Orta"),
        _ => Loc.T("Right", "Sağ"),
    };

    public static string Of(VariableRole r) => r switch
    {
        VariableRole.Input => Loc.T("Input", "Girdi"),
        VariableRole.Target => Loc.T("Target", "Hedef"),
        VariableRole.Both => Loc.T("Both", "Her İkisi"),
        VariableRole.None => Loc.T("None", "Hiçbiri"),
        VariableRole.Partition => Loc.T("Partition", "Bölüm"),
        VariableRole.Split => Loc.T("Split", "Böl"),
        _ => r.ToString(),
    };

    public static string NoneText => Loc.T("None", "Yok");

    public static IReadOnlyList<string> Measures => [Of(MeasureLevel.Scale), Of(MeasureLevel.Ordinal), Of(MeasureLevel.Nominal)];
    public static IReadOnlyList<string> Aligns => [Of(Alignment.Left), Of(Alignment.Right), Of(Alignment.Center)];
    public static IReadOnlyList<string> Roles => Enum.GetValues<VariableRole>().Select(Of).ToList();

    public static T Parse<T>(string text, Func<T, string> name) where T : struct, Enum =>
        Enum.GetValues<T>().FirstOrDefault(v => name(v) == text);
}
