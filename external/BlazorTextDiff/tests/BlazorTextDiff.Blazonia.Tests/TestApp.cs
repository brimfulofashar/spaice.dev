using Avalonia;
using Avalonia.Headless;
using Avalonia.Markup.Xaml.Styling;
using Avalonia.Themes.Fluent;

[assembly: AvaloniaTestApplication(typeof(BlazorTextDiff.Blazonia.Tests.TestApp))]

namespace BlazorTextDiff.Blazonia.Tests;

public class TestApp : Application
{
    public override void Initialize()
    {
        Styles.Add(new FluentTheme());
        Styles.Add(new StyleInclude(new Uri("avares://BlazorTextDiff.Blazonia.Tests"))
        {
            Source = new Uri("avares://BlazorTextDiff.Blazonia/Themes/TextDiffTheme.axaml"),
        });
    }

    public static AppBuilder BuildAvaloniaApp()
        => AppBuilder.Configure<TestApp>().UseHeadless(new AvaloniaHeadlessPlatformOptions());
}
