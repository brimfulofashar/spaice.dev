using AIWorkspace.App.Controls;
using AIWorkspace.App.Pages;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Headless;
using Avalonia.Headless.XUnit;
using Avalonia.Input;
using Avalonia.VisualTree;
using Xunit;

namespace AIWorkspace.App.Tests;

/// <summary>Resizing and folding blades, the chat lined up with History, the Diff card, and the buttons' icons and hints.</summary>
public class LayoutTests
{
    [AvaloniaFact]
    public void Every_action_button_has_an_icon_and_a_hint()
    {
        using var app = new AppHarness(height: 1500);
        var actions = app.All<Button>().Where(b => new[] { "ghost", "primary", "seg", "send", "x" }.Any(b.Classes.Contains)).ToList();
        Assert.True(actions.Count > 15, $"only {actions.Count} buttons found");
        Assert.All(actions, b =>
        {
            Assert.True(b.GetVisualDescendants().OfType<PathIcon>().Any(), $"{Describe(b)} has no icon");
            Assert.False(string.IsNullOrWhiteSpace(ToolTip.GetTip(b) as string), $"{Describe(b)} has no hint");
            // A button that shows only an icon still has a name for screen readers.
            if (!b.GetVisualDescendants().OfType<TextBlock>().Any(t => !string.IsNullOrEmpty(t.Text)))
                Assert.False(string.IsNullOrEmpty(Avalonia.Automation.AutomationProperties.GetName(b)), $"{Describe(b)} has no accessible name");
        });
        Assert.All(app.All<Button>().Where(b => b.Classes.Contains("crumb") || b.Classes.Contains("check")),
            b => Assert.NotNull(ToolTip.GetTip(b)));
    }

    [AvaloniaFact]
    public void Dragging_the_handle_after_a_blade_resizes_it_and_the_width_is_saved()
    {
        using var app = new AppHarness();
        var features = Blade(app, "Features");
        var grip = Grip(app, "Features");
        var before = features.Bounds.Width;
        var start = Center(app, grip);

        app.Window.MouseDown(start, MouseButton.Left);
        for (var dx = 10; dx <= 80; dx += 10)
        {
            app.Window.MouseMove(start + new Point(dx, 0));
            app.Pump(2);
        }
        Assert.Equal(before + 80, Blade(app, "Features").Bounds.Width);
        Assert.False(app.Store.U.Widths.ContainsKey("Features"), "the width is saved when the drag ends, not on every move");
        app.Window.MouseUp(start + new Point(80, 0), MouseButton.Left);
        app.Pump();
        Assert.Equal(before + 80, app.Store.U.Widths["Features"]);

        // From the keyboard, Left narrows by 16 px and is saved at once; the blade never goes below its minimum.
        Grip(app, "Features").Focus();
        app.PressKey(Key.Left, PhysicalKey.ArrowLeft);
        Assert.Equal(before + 64, app.Store.U.Widths["Features"]);
        for (var i = 0; i < 40; i++) app.PressKey(Key.Left, PhysicalKey.ArrowLeft);
        Assert.Equal(240, Blade(app, "Features").Bounds.Width);
        Assert.Contains("\"widths\":{\"Features\":240", File.ReadAllText(app.DataFile));
    }

    [AvaloniaFact]
    public void Projects_folds_to_a_strip_and_opens_again()
    {
        using var app = new AppHarness();
        app.Click(Tip(app, "Collapse Projects to a strip"));

        Assert.Contains("Projects", app.Store.U.Collapsed);
        var strip = Assert.Single(app.All<Border>(), b => b.Classes.Contains("shut"));
        Assert.Equal(34, strip.Bounds.Width);
        Assert.DoesNotContain(app.All<Button>(), b => b.Classes.Contains("row") && app.Store.D.Projects.Any(p => b.GetVisualDescendants().OfType<TextBlock>().Any(t => t.Text == p.Name)));
        app.Screenshot("12-projects-shut");

        app.Click(Tip(app, "Expand Projects"));
        Assert.DoesNotContain("Projects", app.Store.U.Collapsed);
        Assert.Equal(210, Blade(app, "Projects").Bounds.Width);
    }

    [AvaloniaFact]
    public void Chat_is_a_white_box_as_tall_as_History_and_level_with_it()
    {
        using var app = new AppHarness();
        var chat = Assert.Single(app.All<Border>(), b => b.Classes.Contains("chat"));
        var history = app.All<Border>().Single(b => b.Classes.Contains("subhead")).GetVisualParent<DockPanel>()!;

        Assert.Equal(Top(app, history), Top(app, chat), 0.5);
        Assert.Equal(history.Bounds.Height - 10, chat.Bounds.Height, 0.5);   // the chat box keeps a 10 px margin below it
        Assert.Equal(Avalonia.Media.Colors.White, ((Avalonia.Media.ISolidColorBrush)chat.Background!).Color);

        // The Send button is as tall as the message box.
        var send = app.ButtonWithText("Send");
        var box = app.All<TextBox>().Single(t => t.Classes.Contains("chat-in"));
        Assert.Equal(box.Bounds.Height, send.Bounds.Height, 0.5);
    }

    [AvaloniaFact]
    public void Diff_card_folds_and_has_its_counts_in_the_heading_and_its_controls_on_one_row()
    {
        using var app = new AppHarness(height: 1500);
        var card = app.All<Expander>().Single(e => e.Classes.Contains("diff"));
        var heading = card.GetVisualDescendants().OfType<TextBlock>().ToList();
        var (before, after) = app.Store.TaskTexts(app.Banner, "index.html");
        var (added, removed) = Services.WorkspaceStore.LineStat(before, after);
        Assert.Equal((2, 0), (added, removed));
        Assert.Contains(heading, t => t.Classes.Contains("plus") && t.Text == $"+{added}");
        Assert.Contains(heading, t => t.Classes.Contains("minus") && t.Text == $"−{removed}");

        var bar = card.GetVisualDescendants().OfType<DockPanel>().Single(d => d.Classes.Contains("diff-bar"));
        var parts = new Control[]
        {
            bar.GetVisualDescendants().OfType<TextBlock>().Single(t => t.Text == "index.html"),
            bar.GetVisualDescendants().OfType<ComboBox>().Single(),
            app.Named("Changes"), app.Named("Whole file"), app.Named("Side by side"), app.Named("Inline"),
        };
        var middles = parts.Select(p => Top(app, p) + p.Bounds.Height / 2).ToList();
        Assert.True(middles.Max() - middles.Min() < 4, $"not on one row: {string.Join(", ", middles)}");
        app.Screenshot("13-diff-bar");

        card.IsExpanded = false;
        app.Pump();
        Assert.True(app.Store.U.ContextShut["diff"]);
        Assert.DoesNotContain(app.All<Border>(), b => b.Classes.Contains("diff-container") && b.IsEffectivelyVisible);
        app.Screenshot("14-diff-folded");
    }

    private static string Describe(Button b) => b.GetType().Name + " " + string.Join(".", b.Classes) + " " + string.Join(" ", b.GetVisualDescendants().OfType<TextBlock>().Select(t => t.Text));

    private static Button Tip(AppHarness app, string tip) => app.All<Button>().Single(b => ToolTip.GetTip(b) as string == tip);

    private static Border Blade(AppHarness app, string title)
        => app.All<Border>().Single(b => b.Classes.Contains("blade") && !b.Classes.Contains("shut")
            && b.GetVisualDescendants().OfType<TextBlock>().FirstOrDefault(t => t.Classes.Contains("title"))?.Text == title);

    private static BladeGrip Grip(AppHarness app, string title)
        => app.All<BladeGrip>().Single(g => ToolTip.GetTip(g) as string == $"Drag to resize {title}");

    private static Point Center(AppHarness app, Visual v) => v.TranslatePoint(new Point(v.Bounds.Width / 2, v.Bounds.Height / 2), app.Window)!.Value;

    private static double Top(AppHarness app, Visual v) => v.TranslatePoint(default, app.Window)!.Value.Y;
}
