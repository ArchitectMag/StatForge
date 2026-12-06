using System.Windows.Input;

namespace StatForge.App.Shell;

public enum ShortcutScope { Global, DataEditor, VariableView, Dialog, Viewer, Syntax }

public sealed record Shortcut(ShortcutScope Scope, Key Key, ModifierKeys Modifiers, string CommandId, string Source)
{
    public string GestureText
    {
        get
        {
            var parts = new List<string>();
            if (Modifiers.HasFlag(ModifierKeys.Control)) parts.Add("Ctrl");
            if (Modifiers.HasFlag(ModifierKeys.Alt)) parts.Add("Alt");
            if (Modifiers.HasFlag(ModifierKeys.Shift)) parts.Add("Shift");
            parts.Add(Key switch
            {
                Key.OemPeriod => ".",
                Key.OemPlus or Key.Add => "+",
                Key.OemMinus or Key.Subtract => "-",
                _ => Key.ToString(),
            });
            return string.Join("+", parts);
        }
    }
}

/// <summary>
/// Keyboard shortcuts, identical to IBM SPSS Statistics (Windows). Every entry cites the IBM documentation
/// page it was verified against. Do not add shortcuts that IBM does not document (e.g. there is no
/// documented keystroke for Go to Case or Value Labels).
/// </summary>
public static class ShortcutMap
{
    private const string DataEd = "IBM SPSS 30 docs: Data Editor Keyboard Shortcuts (access_keybd_dataed_accel)";
    private const string Viewer = "IBM SPSS 30 docs: Output Viewer Keyboard Shortcuts (access_keybd_viewer_accel)";
    private const string Misc = "IBM SPSS 30 docs: Miscellaneous Keyboard Shortcuts (access_keybd_misc)";
    private const string Syntax = "IBM SPSS Core System User's Guide: Syntax Editor";

    public static readonly IReadOnlyList<Shortcut> All =
    [
        // File commands (Data Editor and Viewer).
        new(ShortcutScope.Global, Key.N, ModifierKeys.Control, Cmd.FileNewData, DataEd),
        new(ShortcutScope.Global, Key.O, ModifierKeys.Control, Cmd.FileOpenData, DataEd),
        new(ShortcutScope.Global, Key.S, ModifierKeys.Control, Cmd.FileSave, DataEd),
        new(ShortcutScope.Global, Key.P, ModifierKeys.Control, Cmd.FilePrint, DataEd),
        new(ShortcutScope.Global, Key.OemPeriod, ModifierKeys.Control, Cmd.FileStopProcessor, DataEd),

        // Editing.
        new(ShortcutScope.Global, Key.Z, ModifierKeys.Control, Cmd.EditUndo, DataEd),
        new(ShortcutScope.Global, Key.Y, ModifierKeys.Control, Cmd.EditRedo, DataEd),
        new(ShortcutScope.Global, Key.X, ModifierKeys.Control, Cmd.EditCut, DataEd),
        new(ShortcutScope.Global, Key.C, ModifierKeys.Control, Cmd.EditCopy, DataEd),
        new(ShortcutScope.Global, Key.V, ModifierKeys.Control, Cmd.EditPaste, DataEd),
        new(ShortcutScope.DataEditor, Key.F, ModifierKeys.Control, Cmd.EditFind, DataEd),
        new(ShortcutScope.DataEditor, Key.OemPlus, ModifierKeys.Control, Cmd.ViewFontLarger, DataEd),
        new(ShortcutScope.DataEditor, Key.OemMinus, ModifierKeys.Control, Cmd.ViewFontSmaller, DataEd),
        new(ShortcutScope.DataEditor, Key.T, ModifierKeys.Control, Cmd.ViewToggleDataVariable, DataEd),

        // Miscellaneous.
        new(ShortcutScope.Global, Key.R, ModifierKeys.Control, Cmd.RunSelection, Misc),
        new(ShortcutScope.DataEditor, Key.G, ModifierKeys.Control, Cmd.TransformRunPending, Misc),

        // Viewer.
        new(ShortcutScope.Viewer, Key.A, ModifierKeys.Control, Cmd.EditSelectAll, Viewer),

        // Syntax Editor.
        new(ShortcutScope.Syntax, Key.J, ModifierKeys.Control, Cmd.SyntaxJoinLines, Syntax),
        new(ShortcutScope.Syntax, Key.U, ModifierKeys.Control, Cmd.SyntaxDuplicateLine, Syntax),
        new(ShortcutScope.Syntax, Key.D, ModifierKeys.Control, Cmd.SyntaxDeleteLine, Syntax),
        new(ShortcutScope.Syntax, Key.M, ModifierKeys.Control, Cmd.SyntaxRemoveEmptyLines, Syntax),
        new(ShortcutScope.Syntax, Key.L, ModifierKeys.Control, Cmd.SyntaxTrimLeading, Syntax),
        new(ShortcutScope.Syntax, Key.T, ModifierKeys.Control, Cmd.SyntaxTrimTrailing, Syntax),
        new(ShortcutScope.Syntax, Key.B, ModifierKeys.Control, Cmd.SyntaxTrimBoth, Syntax),
        new(ShortcutScope.Syntax, Key.Up, ModifierKeys.Alt, Cmd.SyntaxMoveLineUp, Syntax),
        new(ShortcutScope.Syntax, Key.Down, ModifierKeys.Alt, Cmd.SyntaxMoveLineDown, Syntax),
    ];

    public static string? GestureFor(string commandId, ShortcutScope scope)
    {
        var s = All.FirstOrDefault(x => x.CommandId == commandId && (x.Scope == scope || x.Scope == ShortcutScope.Global))
                ?? All.FirstOrDefault(x => x.CommandId == commandId);
        return s?.GestureText;
    }

    public static IEnumerable<Shortcut> For(ShortcutScope scope) =>
        All.Where(s => s.Scope == scope || s.Scope == ShortcutScope.Global);
}
