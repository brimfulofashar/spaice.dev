using AIWorkspace.App.Base;
using AIWorkspace.App.Checks;
using AIWorkspace.App.Frame;
using Avalonia.Controls;
using Avalonia.Styling;
using Avalonia.Threading;
using Blazonia.Controls;
using Microsoft.Extensions.DependencyInjection;

namespace AIWorkspace.App;

public sealed class MainWindow : Window
{
    public MainWindow()
    {
        Title = "AI Workspace";
        Width = 1600;
        Height = 920;
        MinWidth = 640;
        MinHeight = 480;
        WindowStartupLocation = WindowStartupLocation.CenterScreen;
        ActualThemeVariantChanged += (_, _) => _blades.ShowsDark = ActualThemeVariant == ThemeVariant.Dark;
        _data.Changed += ShowTheme;
        ShowTheme();
        Content = new WorkspaceHost();
    }

    private readonly AppData _data = App.Open.Get<AppData>();
    private readonly Blades _blades = App.Open.Get<Blades>();

    /// <summary>The colours the user chose, else the system's. Set before anything is drawn, so the window doesn't flash.</summary>
    private void ShowTheme()
    {
        // Work in the background tells of its changes from there.
        if (!Dispatcher.UIThread.CheckAccess()) { Dispatcher.UIThread.Post(ShowTheme); return; }
        RequestedThemeVariant = _data.U.Theme switch { "light" => ThemeVariant.Light, "dark" => ThemeVariant.Dark, _ => ThemeVariant.Default };
        _blades.ShowsDark = ActualThemeVariant == ThemeVariant.Dark;
    }

    protected override void OnClosed(EventArgs e)
    {
        _data.Changed -= ShowTheme;
        base.OnClosed(e);
    }

    /// <summary>
    /// Stops a check, which would go on by itself, and waits for a recording under way: closed in the middle of it, the
    /// task wouldn't know of its recording.
    /// </summary>
    protected override async void OnClosing(WindowClosingEventArgs e)
    {
        base.OnClosing(e);
        if (e.Cancel) return;
        App.Open.Get<FeatureChecks>().StopChecks();
        var activity = App.Open.Get<Activity>();
        if (activity.Saving is { IsCompleted: true }) return;
        e.Cancel = true;
        await activity.Saving;
        Close();
    }
}

/// <summary>Hosts the Razor page, with the parts of the open workspace as services it can inject.</summary>
public sealed class WorkspaceHost : BlazoniaControl<MainPage>
{
    public override void ConfigureServices(IServiceCollection services) => App.Open.AddTo(services);
}
