using Avalonia;
using Avalonia.Headless;

[assembly: AvaloniaTestApplication(typeof(AIWorkspace.App.Tests.TestApp))]

namespace AIWorkspace.App.Tests;

/// <summary>The real app, with its theme and styles, drawn by Skia so screenshots show what a user would see.</summary>
public static class TestApp
{
    public static AppBuilder BuildAvaloniaApp()
        => AppBuilder.Configure<App>()
            .UseSkia()
            .WithSigns()
            .UseHeadless(new AvaloniaHeadlessPlatformOptions { UseHeadlessDrawing = false });
}
