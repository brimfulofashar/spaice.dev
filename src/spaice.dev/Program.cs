using Avalonia;
using spaice.dev.App;

namespace spaice.dev;

/// <summary>Starts the window. This project only brings the core and the components together in one program.</summary>
public static class Program
{
    [STAThread]
    public static void Main(string[] args) => BuildAvaloniaApp().StartWithClassicDesktopLifetime(args);

    public static AppBuilder BuildAvaloniaApp()
        => AppBuilder.Configure<App.App>()
            .UsePlatformDetect()
            .WithInterFont()
            .WithSigns()
            .LogToTrace();
}
