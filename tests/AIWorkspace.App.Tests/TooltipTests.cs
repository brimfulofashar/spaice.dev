using Avalonia.Controls;
using Avalonia.Headless.XUnit;
using Avalonia.LogicalTree;
using Avalonia.Media;
using Xunit;

namespace AIWorkspace.App.Tests;

public class TooltipTests
{
    [AvaloniaFact]
    public void Tooltips_read_the_same_on_tick_boxes_primary_buttons_and_plain_buttons()
    {
        using var app = new AppHarness();
        string Look(Control c)
        {
            ToolTip.SetIsOpen(c, true);
            app.Pump();
            var tip = (string)ToolTip.GetTip(c)!;
            // Avalonia keeps the ToolTip it made for the control in a private attached property.
            var property = (Avalonia.AvaloniaProperty)typeof(ToolTip).GetField("ToolTipProperty",
                System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Public | System.Reflection.BindingFlags.Static)!.GetValue(null)!;
            var toolTip = (ToolTip)c.GetValue(property)!;
            var text = Avalonia.VisualTree.VisualExtensions.GetVisualDescendants(toolTip).OfType<TextBlock>().First(t => t.Text == tip);
            Assert.Contains(c, toolTip.GetLogicalAncestors());   // through its popup: why the control's styles reach it
            var look = $"{(text.Foreground as ISolidColorBrush)?.Color} {text.FontSize} {text.FontWeight} {text.FontStyle}";
            ToolTip.SetIsOpen(c, false);
            app.Pump();
            return look;
        }

        var plain = Look(app.ButtonWithText("Sub-feature"));
        var tick = app.All<Button>().First(b => b.Classes.Contains("tick"));
        Assert.Equal(plain, Look(tick));
        Assert.Equal(plain, Look(app.All<Button>().First(b => b.Classes.Contains("check") && !b.Classes.Contains("tick"))));   // a task's done box
        app.Store.Navigation.SelectNode(app.BannerNode);   // deleting a feature asks first; that dialog's primary button has a tooltip
        app.Pump();
        app.Click(app.ButtonWithText("Delete"));
        Assert.Equal(plain, Look(app.All<Button>().First(b => b.Classes.Contains("primary") && ToolTip.GetTip(b) is string)));
        Assert.DoesNotContain("#ffffffff", plain);
    }
}
