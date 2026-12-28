using AIWorkspace.App.Pages;
using AIWorkspace.App.Services;
using Avalonia.Controls;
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
        Content = new WorkspaceHost();
    }
}

/// <summary>Hosts the Razor page, with the workspace store as a service it can inject.</summary>
public sealed class WorkspaceHost : BlazoniaControl<MainPage>
{
    public override void ConfigureServices(IServiceCollection services) => services.AddSingleton(App.Store);
}
