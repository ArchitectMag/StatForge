using System.IO;
using System.Windows;
using System.Windows.Threading;
using StatForge.App.Syntax;

namespace StatForge.App;

public partial class App : Application
{
    protected override void OnStartup(StartupEventArgs e)
    {
        Shell.Theme.Initialize();   // dark by default, before the first window is created
        base.OnStartup(e);
        DispatcherUnhandledException += OnUnhandled;
        // Opening a .sav/.csv/.xlsx (or a .sps syntax file) from Explorer passes its path here.
        if (e.Args.Length > 0 && File.Exists(e.Args[0]))
        {
            Dispatcher.BeginInvoke(() =>
            {
                if (MainWindow is not MainWindow main) return;
                try
                {
                    if (Path.GetExtension(e.Args[0]).Equals(".sps", StringComparison.OrdinalIgnoreCase))
                        SyntaxWindow.OpenPath(e.Args[0]);
                    else
                        main.LoadFile(e.Args[0]);
                }
                catch (Exception ex) { MessageBox.Show(main, ex.Message, "StatForge", MessageBoxButton.OK, MessageBoxImage.Error); }
            }, DispatcherPriority.Loaded);
        }
    }

    /// <summary>An unexpected error is reported instead of closing the program (unsaved data stays in the editor).</summary>
    private void OnUnhandled(object sender, DispatcherUnhandledExceptionEventArgs e)
    {
        MessageBox.Show(MainWindow, e.Exception.Message, "StatForge", MessageBoxButton.OK, MessageBoxImage.Error);
        e.Handled = true;
    }
}
