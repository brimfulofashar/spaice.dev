using Avalonia;
using Avalonia.Media;

namespace AIWorkspace.App;

public static class Program
{
    [STAThread]
    public static void Main(string[] args) => BuildAvaloniaApp().StartWithClassicDesktopLifetime(args);

    public static AppBuilder BuildAvaloniaApp()
        => AppBuilder.Configure<App>()
            .UsePlatformDetect()
            .WithInterFont()
            .WithSigns()
            .LogToTrace();

    /// <summary>Adds the app's own tick (✔), drawn to go with the monospace font, which has none like it (Assets/signs.js makes it).</summary>
    public static AppBuilder WithSigns(this AppBuilder builder)
        => builder.With(new FontManagerOptions
        {
            FontFallbacks = [new FontFallback { FontFamily = new FontFamily("avares://AIWorkspace/Assets#Spaice Signs"), UnicodeRange = UnicodeRange.Parse("U+2714") }],
        });
}
