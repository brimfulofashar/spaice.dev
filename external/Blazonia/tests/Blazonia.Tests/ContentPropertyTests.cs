using Avalonia.Controls;
using Avalonia.Headless.XUnit;
using Avalonia.Threading;
using Blazonia.Controls;
using Xunit;

namespace Blazonia.Tests;

public class ContentPropertyTests
{
    [AvaloniaFact]
    public async Task Replacing_the_element_in_a_content_property_shows_the_new_one()
    {
        var host = new BlazoniaControl<SwitchingContent>();
        var window = new Window { Content = host };
        window.Show();
        await PumpUntil(() => host.Content is ScrollViewer { Content: StackPanel });

        // This removal used to throw from the text-span bookkeeping: the removed child was an element, not text.
        await SwitchingContent.Current.FlipAsync();
        await PumpUntil(() => ((ScrollViewer)host.Content!).Content is Grid);

        await SwitchingContent.Current.FlipAsync();
        await PumpUntil(() => ((ScrollViewer)host.Content!).Content is StackPanel);
        window.Close();
    }

    private static async Task PumpUntil(Func<bool> done)
    {
        for (var i = 0; i < 200 && !done(); i++)
        {
            Dispatcher.UIThread.RunJobs();
            await Task.Delay(5);
        }
        Assert.True(done());
    }
}
