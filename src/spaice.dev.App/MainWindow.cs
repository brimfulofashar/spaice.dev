using spaice.dev.App.Agents;
using spaice.dev.App.Base;
using spaice.dev.App.Frame;
using Avalonia.Controls;
using Avalonia.Styling;
using Avalonia.Threading;
using Blazonia.Controls;
using Microsoft.Extensions.DependencyInjection;

namespace spaice.dev.App;

public sealed class MainWindow : Window
{
    public MainWindow()
    {
        Title = "spaice.dev";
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
    private readonly Leaving _leaving = App.Open.Get<Leaving>();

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
    /// Stops agents and checks, which would go on by themselves, and waits for those and for a recording under way. When
    /// the computer is shut down, only the recording is waited for.
    /// </summary>
    protected override async void OnClosing(WindowClosingEventArgs e)
    {
        base.OnClosing(e);
        if (e.Cancel) return;
        _leaving.Stop();
        if (!_leaving.HasToWait || e.CloseReason == WindowCloseReason.OSShutdown && _leaving.IsSaved) return;
        e.Cancel = true;
        await _leaving.Wait();
        Close();
    }
}

/// <summary>Hosts the Razor page, with the parts of the open workspace as services it can inject.</summary>
public sealed class WorkspaceHost : BlazoniaControl<MainPage>
{
    public override void ConfigureServices(IServiceCollection services) => App.Open.AddTo(services);
}
