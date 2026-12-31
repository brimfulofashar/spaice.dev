using Avalonia;
using Avalonia.Controls.ApplicationLifetimes;
using Avalonia.Markup.Xaml;

namespace spaice.dev.App;

public class App : Application
{
    private static Spaice? _open;

    /// <summary>
    /// Where the workspace is saved: the file named by SPAICE_DEV_DATA, else next to the user's other app data.
    /// Set it before first use to save elsewhere.
    /// </summary>
    public static string DataFile { get; set; } = Environment.GetEnvironmentVariable("SPAICE_DEV_DATA") is { Length: > 0 } file
        ? file
        : Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "spaice.dev", "workspace.json");

    /// <summary>The one workspace of the app.</summary>
    public static Spaice Open
    {
        get => _open ??= new Spaice(DataFile);
        set => _open = value;
    }

    public override void Initialize() => AvaloniaXamlLoader.Load(this);

    public override void OnFrameworkInitializationCompleted()
    {
        if (ApplicationLifetime is IClassicDesktopStyleApplicationLifetime desktop)
            desktop.MainWindow = new MainWindow();
        base.OnFrameworkInitializationCompleted();
    }
}
