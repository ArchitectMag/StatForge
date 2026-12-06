using StatForge.Core.Data;
using StatForge.Core.Output;

namespace StatForge.App.Shell;

/// <summary>Application-wide state: the active dataset, its editor (undo), the output document and settings.</summary>
public sealed class AppState
{
    public static AppState Current { get; } = new();

    private AppState()
    {
        Editor = new DataEditor(new Dataset());
    }

    public DataEditor Editor { get; private set; }
    public Dataset Dataset => Editor.Dataset;
    public OutputDocument Output { get; } = new();

    public bool ShowValueLabels { get; set; }

    public event EventHandler? DatasetReplaced;

    public void ReplaceDataset(Dataset ds)
    {
        Editor = new DataEditor(ds);
        DatasetReplaced?.Invoke(this, EventArgs.Empty);
    }
}
