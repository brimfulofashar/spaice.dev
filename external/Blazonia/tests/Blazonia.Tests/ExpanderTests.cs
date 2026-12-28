using Avalonia.Controls;
using Avalonia.Headless.XUnit;
using Avalonia.Threading;
using Blazonia.Controls;
using Xunit;

namespace Blazonia.Tests;

public class ExpanderTests
{
    [AvaloniaFact]
    public async Task IsExpandedChanged_reports_collapsing_as_well_as_expanding()
    {
        var host = new BlazoniaControl<ExpanderHost>();
        var window = new Window { Content = host };
        window.Show();
        await PumpUntil(() => host.Content is Expander);
        var expander = (Expander)host.Content!;

        expander.IsExpanded = false;
        await PumpUntil(() => !ExpanderHost.Current.Open);

        expander.IsExpanded = true;
        await PumpUntil(() => ExpanderHost.Current.Open);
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
