using Avalonia.Controls;
using Avalonia.Headless.XUnit;
using Xunit;

namespace spaice.dev.App.Tests;

/// <summary>The period in the Features blade.</summary>
public sealed class PeriodTests
{
    [AvaloniaFact]
    public void Without_a_project_there_is_no_period_to_pick()
    {
        using var app = new AppHarness(seed: false);
        Assert.DoesNotContain(app.All<TextBlock>(), t => t.Text is "Period" || t.Text?.Contains(" stopped working") == true);
    }

    [AvaloniaFact]
    public void A_project_has_one_also_while_features_are_ticked()
    {
        using var app = new AppHarness();
        Assert.Contains(app.All<TextBlock>(), t => t.Text == "Period" && t.IsEffectivelyVisible);
        app.Store.Data.U.Checked.Add(app.BannerNode);
        app.Store.Data.Refresh();
        app.Pump();
        Assert.Contains(app.All<TextBlock>(), t => t.Text == "1 ticked");
        Assert.Contains(app.All<TextBlock>(), t => t.Text == "Period" && t.IsEffectivelyVisible);
        app.Screenshot("95-period-and-ticked");
    }
}
