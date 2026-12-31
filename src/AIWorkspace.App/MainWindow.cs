using AIWorkspace.App.Pages;
using AIWorkspace.App.Services;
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
        ActualThemeVariantChanged += (_, _) => _store.ShowsDark = ActualThemeVariant == ThemeVariant.Dark;
        _store.Changed += ShowTheme;
        ShowTheme();
        Content = new WorkspaceHost();
    }

    private readonly WorkspaceStore _store = App.Store;

    /// <summary>The colours the user chose, else the system's. Set before anything is drawn, so the window doesn't flash.</summary>
    private void ShowTheme()
    {
        // Work in the background tells of its changes from there.
        if (!Dispatcher.UIThread.CheckAccess()) { Dispatcher.UIThread.Post(ShowTheme); return; }
        RequestedThemeVariant = _store.U.Theme switch { "light" => ThemeVariant.Light, "dark" => ThemeVariant.Dark, _ => ThemeVariant.Default };
        _store.ShowsDark = ActualThemeVariant == ThemeVariant.Dark;
    }

    protected override void OnClosed(EventArgs e)
    {
        _store.Changed -= ShowTheme;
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
        App.Store.StopChecks();
        if (App.Store.Activity.Saving is { IsCompleted: true }) return;
        e.Cancel = true;
        await App.Store.Activity.Saving;
        Close();
    }
}

/// <summary>Hosts the Razor page, with the workspace store as a service it can inject.</summary>
public sealed class WorkspaceHost : BlazoniaControl<MainPage>
{
    public override void ConfigureServices(IServiceCollection services) => services.AddSingleton(App.Store);
}
