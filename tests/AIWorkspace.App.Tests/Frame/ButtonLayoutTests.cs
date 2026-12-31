using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Presenters;
using Avalonia.Controls.Primitives;
using Avalonia.Headless.XUnit;
using Avalonia.Media;
using Avalonia.VisualTree;
using Xunit;

namespace AIWorkspace.App.Tests;

public class ButtonLayoutTests
{
    /// <summary>The toolbar and dialog buttons: ghost, primary and segment buttons (not tick boxes, list rows or links).</summary>
    static bool IsToolButton(Button b) => b.Classes.Contains("ghost") || b.Classes.Contains("primary") || b.Classes.Contains("seg");

    static void AllSameAndInLine(AppHarness app, string where)
    {
        app.Pump();
        var buttons = app.All<Button>().Where(b => IsToolButton(b) && b.IsEffectivelyVisible && b.Bounds.Width > 0)
            .Concat<Control>(app.All<ToggleButton>().Where(b => b.Classes.Contains("seg") && b.IsEffectivelyVisible && b.Bounds.Width > 0))
            .Select(b => (b, top: b.TranslatePoint(default, app.Window)!.Value.Y)).ToList();
        Assert.NotEmpty(buttons);
        foreach (var (b, _) in buttons)
        {
            Assert.True(b.Bounds.Height == 24, $"{where}: {Label(b)} is {b.Bounds.Height} high");
            // drawn as text: no edge, and the theme's fill never on the label itself, only the shade of the whole line
            var presenter = b.GetVisualDescendants().OfType<ContentPresenter>().First(p => p.Name == "PART_ContentPresenter");
            Assert.Equal(new Thickness(0), presenter.BorderThickness);
            Assert.True(presenter.Background is null or ISolidColorBrush { Color.A: 0 }, $"{where}: {Label(b)}'s label has a fill");
            var texts = b.GetVisualDescendants().OfType<TextBlock>().Select(t => t.Text).ToList();
            Assert.True(b is ToggleButton ? texts.Contains("( )") || texts.Contains("(•)") : texts.Contains("[") && texts.Contains("]"),
                $"{where}: {Label(b)} isn't in brackets or marked");
        }
        // buttons side by side (same panel, overlapping rows) share their top
        foreach (var row in buttons.GroupBy(x => x.b.GetVisualParent()))
            foreach (var x in row)
                foreach (var y in row.Where(y => y.b != x.b && Math.Abs(y.top - x.top) < 24))
                    Assert.True(x.top == y.top, $"{where}: {Label(x.b)} at {x.top} and {Label(y.b)} at {y.top}");
    }

    static string Label(Control b) => string.Join(" ", b.GetVisualDescendants().OfType<TextBlock>().Select(t => t.Text)) + " " + string.Join(".", b.Classes);

    [AvaloniaFact]
    public void Toolbar_and_dialog_buttons_are_one_height_and_line_up()
    {
        using var app = new AppHarness();
        AllSameAndInLine(app, "main window");

        app.Store.Navigation.SelectNode(app.BannerNode);
        app.Pump();
        app.Click(app.ButtonWithText("Delete"));   // the confirmation: Cancel beside the primary Delete
        AllSameAndInLine(app, "confirmation");
        app.Screenshot("21-confirm-buttons");
        app.Click(app.ButtonWithText("Cancel"));

        app.Click(app.ButtonWithText("Open"));   // the project dialog: the folder's … beside a text box, the commands button beside a label
        AllSameAndInLine(app, "project dialog");
        app.Screenshot("22-dialog-buttons");
    }
}
