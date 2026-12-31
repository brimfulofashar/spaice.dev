using Avalonia.Controls;
using Avalonia.Headless.XUnit;
using Avalonia.Threading;
using Blazonia.Controls;
using Xunit;

namespace Blazonia.Tests;

public class PiecesTests
{
    [AvaloniaFact]
    public async Task A_component_of_several_elements_goes_with_all_of_them()
    {
        var host = new BlazoniaControl<PiecesHost>();
        var window = new Window { Content = host };
        window.Show();
        await PumpUntil(() => Texts(host) == "before one two three after");

        // Removing it used to leave every second of its elements behind.
        await PiecesHost.Current.ShowAsync(false);
        await PumpUntil(() => Texts(host) == "before after");

        await PiecesHost.Current.ShowAsync(true);
        await PumpUntil(() => Texts(host) == "before one two three after");
        window.Close();
    }

    private static string Texts(ContentControl host)
        => host.Content is StackPanel panel ? string.Join(" ", panel.Children.OfType<TextBlock>().Select(t => t.Text)) : "";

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
