namespace StatForge.App.Shell;

public enum UiLanguage { Turkish, English }

/// <summary>Minimal two-language string table. Menu texts live in <see cref="MenuModel"/>.</summary>
public static class Loc
{
    public static UiLanguage Language { get; set; } = UiLanguage.Turkish;

    public static event EventHandler? LanguageChanged;

    public static void Set(UiLanguage lang)
    {
        Language = lang;
        LanguageChanged?.Invoke(null, EventArgs.Empty);
    }

    /// <summary>Pick the text for the current language.</summary>
    public static string T(string en, string tr) => Language == UiLanguage.Turkish ? tr : en;

    // Common strings used across windows.
    public static string DataView => T("Data View", "Veri Görünümü");
    public static string VariableView => T("Variable View", "Değişken Görünümü");
    public static string ProcessorReady => T("StatForge Processor is ready", "StatForge İşlemcisi hazır");
    public static string Ok => T("OK", "Tamam");
    public static string Paste => T("_Paste", "_Yapıştır");
    public static string Reset => T("_Reset", "_Sıfırla");
    public static string Cancel => T("Cancel", "İptal");
    public static string Help => T("Help", "Yardım");
    public static string Continue => T("Continue", "Devam");
}
