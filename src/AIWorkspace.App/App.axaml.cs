using AIWorkspace.App.Services;
using Avalonia;
using Avalonia.Controls.ApplicationLifetimes;
using Avalonia.Markup.Xaml;

namespace AIWorkspace.App;

public class App : Application
{
    private static WorkspaceStore? _store;

    /// <summary>
    /// Where the workspace is saved: the file named by AIWORKSPACE_DATA, else next to the user's other app data.
    /// Set it before first use to save elsewhere.
    /// </summary>
    public static string DataFile { get; set; } = Environment.GetEnvironmentVariable("AIWORKSPACE_DATA") is { Length: > 0 } file
        ? file
        : Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "AIWorkspace", "workspace.json");

    /// <summary>The one workspace of the app.</summary>
    public static WorkspaceStore Store
    {
        get => _store ??= new WorkspaceStore(DataFile);
        set => _store = value;
    }

    public override void Initialize() => AvaloniaXamlLoader.Load(this);

    public override void OnFrameworkInitializationCompleted()
    {
        if (ApplicationLifetime is IClassicDesktopStyleApplicationLifetime desktop)
            desktop.MainWindow = new MainWindow();
        base.OnFrameworkInitializationCompleted();
    }
}
