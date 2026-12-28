using Avalonia.Controls;
using Avalonia.Headless.XUnit;
using Avalonia.Threading;
using Blazonia.Controls;
using Xunit;

namespace Blazonia.Tests;

public class ToolTipTests
{
    [AvaloniaFact]
    public async Task ToolTip_Tip_and_AutomationProperties_Name_attributes_set_and_update()
    {
        var host = new BlazoniaControl<ToolTipHost>();
        var window = new Window { Content = host };
        window.Show();
        await PumpUntil(() => host.Content is Button);
        Assert.Equal("Starts it", ToolTip.GetTip((Button)host.Content!));
        Assert.Equal("Starts it", Avalonia.Automation.AutomationProperties.GetName((Button)host.Content!));

        await ToolTipHost.Current.SetAsync("Starts it again");
        await PumpUntil(() => ToolTip.GetTip((Button)host.Content!) as string == "Starts it again");
        Assert.Equal("Starts it again", Avalonia.Automation.AutomationProperties.GetName((Button)host.Content!));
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
