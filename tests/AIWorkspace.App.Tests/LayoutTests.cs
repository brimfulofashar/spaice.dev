using AIWorkspace.App.Changes;
using AIWorkspace.App.Controls;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Headless.XUnit;
using Avalonia.Input;
using Avalonia.VisualTree;
using Xunit;

namespace AIWorkspace.App.Tests;

/// <summary>Resizing and folding blades, the chat lined up with History, the Diff card, and the buttons' text and hints.</summary>
public class LayoutTests
{
    [AvaloniaFact]
    public void Every_action_button_is_text_with_a_hint_and_the_blade_frame_keeps_its_icons()
    {
        using var app = new AppHarness(height: 1500);
        var actions = app.All<Button>().Where(b => new[] { "ghost", "primary", "seg", "send", "x" }.Any(b.Classes.Contains)).ToList();
        Assert.True(actions.Count > 15, $"only {actions.Count} buttons found");
        Assert.All(actions, b =>
        {
            // The blade frame's fold and close buttons are drawn; every other button is text: [Rename], (•) List, [×].
            if (b.Classes.Contains("x"))
                Assert.True(b.GetVisualDescendants().OfType<PathIcon>().Any(), $"{Describe(b)} has no icon");
            else
            {
                Assert.DoesNotContain(b.GetVisualDescendants(), v => v is PathIcon);
                var texts = b.GetVisualDescendants().OfType<TextBlock>().Select(t => t.Text).ToList();
                Assert.True(texts.Contains("[") && texts.Contains("]") || texts.Contains("( )") || texts.Contains("(•)"), $"{Describe(b)} isn't drawn as text");
                Assert.Contains(texts, t => t is { Length: > 0 } && t is not ("[" or "]" or "( )" or "(•)"));
            }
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
        app.ScrollBladesToStart();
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
        Assert.False(app.Store.Data.U.Widths.ContainsKey("Features"), "the width is saved when the drag ends, not on every move");
        app.Window.MouseUp(start + new Point(80, 0), MouseButton.Left);
        app.Pump();
        Assert.Equal(before + 80, app.Store.Data.U.Widths["Features"]);

        // From the keyboard, Left narrows by 16 px and is saved at once; the blade never goes below its minimum.
        Grip(app, "Features").Focus();
        app.PressKey(Key.Left, PhysicalKey.ArrowLeft);
        Assert.Equal(before + 64, app.Store.Data.U.Widths["Features"]);
        for (var i = 0; i < 40; i++) app.PressKey(Key.Left, PhysicalKey.ArrowLeft);
        Assert.Equal(240, Blade(app, "Features").Bounds.Width);
        Assert.Contains("\"widths\":{\"Features\":240", File.ReadAllText(app.DataFile));
    }

    [AvaloniaFact]
    public void Projects_folds_to_a_strip_and_opens_again()
    {
        using var app = new AppHarness();
        app.Click(Tip(app, "Collapse Projects to a strip"));

        Assert.Contains("Projects", app.Store.Data.U.Collapsed);
        var strip = Assert.Single(app.All<Border>(), b => b.Classes.Contains("shut"));
        Assert.Equal(34, strip.Bounds.Width);
        Assert.DoesNotContain(app.All<Button>(), b => b.Classes.Contains("row") && app.Store.Data.D.Projects.Any(p => b.GetVisualDescendants().OfType<TextBlock>().Any(t => t.Text == p.Name)));
        app.Screenshot("12-projects-shut");

        app.Click(Tip(app, "Expand Projects"));
        Assert.DoesNotContain("Projects", app.Store.Data.U.Collapsed);
        Assert.Equal(210, Blade(app, "Projects").Bounds.Width);
    }

    [AvaloniaFact]
    public void Chat_is_a_full_height_blade_pinned_at_the_far_left()
    {
        using var app = new AppHarness();
        var chatBlade = Blade(app, "Chat");
        var tasks = Blade(app, "Tasks");
        var chat = Assert.Single(chatBlade.GetVisualDescendants().OfType<Border>(), b => b.Classes.Contains("chat"));
        double X(Visual v) => v.TranslatePoint(default, app.Window)!.Value.X;

        // At the left edge, outside the scrolling row: it stays put however far the blades scroll.
        Assert.Equal(6, X(chatBlade), 0.5);
        Assert.Null(chatBlade.FindAncestorOfType<ScrollViewer>());
        app.ScrollBladesToStart();
        Assert.True(X(Blade(app, "Projects")) > X(chatBlade) + chatBlade.Bounds.Width);
        Assert.Equal(6, X(chatBlade), 0.5);

        // As tall as the blades beside it; the chat fills its blade below the head.
        Assert.Equal(tasks.Bounds.Height, chatBlade.Bounds.Height, 0.5);
        Assert.Equal(Top(app, chatBlade) + chatBlade.Bounds.Height, Top(app, chat) + chat.Bounds.Height, 1.5);
        Assert.True(chat.Bounds.Height > chatBlade.Bounds.Height * 0.75, $"{chat.Bounds.Height} of {chatBlade.Bounds.Height}");

        // It folds to a strip like Projects, and the command says so.
        app.Store.PromptLine.Submit("/fold chat");
        app.Pump();
        Assert.Contains("Chat", app.Store.Data.U.Collapsed);
        Assert.Null(app.Prompt());
        app.Store.PromptLine.Submit("/unfold chat");
        app.Pump();
        Assert.NotNull(app.Prompt());

        // Alt+1 goes to its prompt, opening it first if it is folded.
        app.Store.PromptLine.Submit("/fold chat");
        app.Pump();
        app.PressKey(Key.D1, PhysicalKey.Digit1, RawInputModifiers.Alt);
        app.Pump();
        Assert.DoesNotContain("Chat", app.Store.Data.U.Collapsed);
        Assert.True(app.Prompt()!.IsFocused);

        // The message box is a prompt line: no edge, a › before the text, and [Send ⏎] level with its first line.
        var send = app.ButtonWithText("Send");
        var box = app.Prompt()!;
        Assert.Equal(new Avalonia.Thickness(0), box.BorderThickness);
        Assert.Contains(box.GetVisualDescendants().OfType<TextBlock>(), t => t.Text == "›");
        Assert.Equal(Top(app, box), Top(app, send), 0.5);
    }

    [AvaloniaFact]
    public void Diff_card_folds_and_has_its_counts_in_the_heading_and_its_switches_on_a_row_of_their_own()
    {
        using var app = new AppHarness(height: 1500);
        var card = app.All<Expander>().Single(e => e.Classes.Contains("diff"));
        var heading = card.GetVisualDescendants().OfType<TextBlock>().ToList();
        var (before, after) = app.Store.TaskChanges.TaskTexts(app.Banner, "index.html");
        var (added, removed) = TaskChanges.LineStat(before, after);
        Assert.Equal((2, 0), (added, removed));
        Assert.Contains(heading, t => t.Classes.Contains("plus") && t.Text == $"+{added}");
        Assert.Contains(heading, t => t.Classes.Contains("minus") && t.Text == $"−{removed}");

        var bar = card.GetVisualDescendants().OfType<DockPanel>().Single(d => d.Classes.Contains("diff-bar"));
        // The file and the version it is compared with on one row; the two pairs of switches on the next, below it.
        static List<double> Middles(AppHarness app, IEnumerable<Control> parts) => parts.Select(p => Top(app, p) + p.Bounds.Height / 2).ToList();
        var file = Middles(app, [bar.GetVisualDescendants().OfType<TextBlock>().Single(t => t.Text == "index.html"), bar.GetVisualDescendants().OfType<ComboBox>().Single()]);
        var switches = Middles(app, [app.Named("Changes"), app.Named("Whole file"), app.Named("Side by side"), app.Named("Inline")]);
        Assert.True(file.Max() - file.Min() < 4, $"file row not on one row: {string.Join(", ", file)}");
        Assert.True(switches.Max() - switches.Min() < 4, $"switches not on one row: {string.Join(", ", switches)}");
        Assert.True(switches.Min() > file.Max() + 10, $"switches {switches.Min()} not below the file row {file.Max()}");
        app.Screenshot("13-diff-bar");

        card.IsExpanded = false;
        app.Pump();
        Assert.True(app.Store.Data.U.ContextShut["diff"]);
        Assert.DoesNotContain(app.All<Border>(), b => b.Classes.Contains("diff-container") && b.IsEffectivelyVisible);
        app.Screenshot("14-diff-folded");
    }

    [AvaloniaFact]
    public void Each_pair_of_switches_is_a_radio_pair_so_one_of_them_is_always_on()
    {
        using var app = new AppHarness(height: 1500);
        RadioButton Pick(string text) => app.All<RadioButton>().Single(r => r.GetVisualDescendants().OfType<TextBlock>().Any(t => t.Text == text));
        foreach (var (on, off) in new[] { ("List", "Tree"), ("Side by side", "Inline"), ("Changes", "Whole file") })
        {
            Assert.True(Pick(on).IsChecked, on);
            Assert.False(Pick(off).IsChecked, off);
            app.MouseClick(Pick(on));   // clicking the one that's on leaves it on
            Assert.True(Pick(on).IsChecked, $"{on} went off when clicked");
            Assert.False(Pick(off).IsChecked, off);
            app.MouseClick(Pick(off));   // the other takes over
            Assert.False(Pick(on).IsChecked, on);
            Assert.True(Pick(off).IsChecked, off);
            app.MouseClick(Pick(off));
            Assert.True(Pick(off).IsChecked, $"{off} went off when clicked");
            app.MouseClick(Pick(on));   // back as it was
            Assert.True(Pick(on).IsChecked, on);
        }
    }

    private static string Describe(Button b) => b.GetType().Name + " " + string.Join(".", b.Classes) + " " + string.Join(" ", b.GetVisualDescendants().OfType<TextBlock>().Select(t => t.Text));

    private static Button Tip(AppHarness app, string tip) => app.All<Button>().Single(b => ToolTip.GetTip(b) as string == tip);

    [AvaloniaFact]
    public void Changes_fills_the_rest_of_the_row_whatever_the_window_and_the_other_blades_do()
    {
        using var app = new AppHarness(1400, 1000);
        var row = app.All<ScrollViewer>().Single(v => v.Content is BladeRow);
        double Gap()
        {
            app.Pump(10);
            var changes = Blade(app, "Changes");
            return app.Window.ClientSize.Width - changes.TranslatePoint(new Point(changes.Bounds.Width, 0), app.Window)!.Value.X;
        }

        // Too narrow for every blade: Changes keeps its minimum and the row scrolls to it.
        Gap();
        Assert.Equal(760, Blade(app, "Changes").Bounds.Width);
        Assert.True(row.Extent.Width > row.Viewport.Width);

        // Room to spare: Changes reaches the right edge, less the 6 px margin, however the room came about.
        app.Window.Width = 2200;
        Assert.Equal(6, Gap(), 0.5);
        app.Store.PromptLine.Submit("/fold chat");
        Assert.Equal(6, Gap(), 0.5);
        app.Store.PromptLine.Submit("/fold projects");
        Assert.Equal(6, Gap(), 0.5);
        app.Store.Blades.SetBladeWidth("Tasks", 420);
        Assert.Equal(6, Gap(), 0.5);
        Assert.Equal(row.Viewport.Width, row.Extent.Width, 0.5);   // nothing to scroll
    }

    [AvaloniaFact]
    public void Features_tasks_and_changes_fold_to_strips_and_the_last_open_blade_fills_the_row()
    {
        using var app = new AppHarness(1900);
        double Right(string blade)
        {
            var b = Blade(app, blade);
            return b.TranslatePoint(new Point(b.Bounds.Width, 0), app.Window)!.Value.X;
        }

        app.Click(Tip(app, "Collapse Features to a strip"));
        Assert.Equal(6, app.Window.ClientSize.Width - Right("Changes"), 0.5);

        // Without Changes, Tasks takes its place: no gap before the strip, and nothing to scroll.
        app.Click(Tip(app, "Collapse Changes to a strip"));
        Assert.Equal(["Features", "Changes"], app.Store.Data.U.Collapsed);
        Assert.Equal(2, app.All<Border>().Count(b => b.Classes.Contains("shut") && b.Classes.Contains("blade")));
        Assert.Equal(6 + 34 + 6, app.Window.ClientSize.Width - Right("Tasks"), 0.5);
        app.Screenshot("32-changes-shut");

        app.Click(Tip(app, "Collapse Tasks to a strip"));
        Assert.Equal(6 + 3 * 40, app.Window.ClientSize.Width - Right("Projects"), 0.5);
        app.Click(Tip(app, "Expand Tasks"));
        app.Click(Tip(app, "Expand Changes"));
        Assert.Equal(370, Blade(app, "Tasks").Bounds.Width);   // its own width again

        // Going to a folded blade opens it: Alt+3 is Features.
        app.PressKey(Key.D3, PhysicalKey.Digit3, RawInputModifiers.Alt);
        Assert.Empty(app.Store.Data.U.Collapsed);
    }

    [AvaloniaFact]
    public void The_chat_under_the_tasks_works_like_the_other_and_folds_down_to_its_heading()
    {
        using var app = new AppHarness();
        var box = app.Prompt("Tasks")!;
        var tasks = Blade(app, "Tasks");
        var tree = tasks.GetVisualDescendants().OfType<TreeView>().Single();
        Assert.True(Top(app, box) > Top(app, tree) + tree.Bounds.Height, "the chat is under the tasks");
        app.Screenshot("33-tasks-chat");

        // Each prompt keeps its own text, also while its chat is folded.
        box.Text = "/ls";
        app.Pump();
        Assert.True(string.IsNullOrEmpty(app.Prompt()!.Text));
        var height = tree.Bounds.Height;
        app.Click(Tip(app, "Fold the chat down, to give the tasks the height"));
        Assert.Null(app.Prompt("Tasks"));
        Assert.NotNull(app.Prompt());
        Assert.True(tree.Bounds.Height > height + 200, $"{height} then {tree.Bounds.Height}");
        var heading = app.All<Border>().Single(b => b.Classes.Contains("chat-head"));
        Assert.Equal(Top(app, tasks) + tasks.Bounds.Height, Top(app, heading) + heading.Bounds.Height, 1.5);   // at the blade's foot
        app.Screenshot("34-tasks-chat-shut");

        app.Click(Tip(app, "Show the chat under the tasks"));
        Assert.Equal("/ls", app.Prompt("Tasks")!.Text);
        app.Prompt("Tasks")!.Focus();
        app.PressKey(Key.Enter, PhysicalKey.Enter);
        Assert.Contains(app.Store.CommandLog.Shell, l => l is { Who: "cmd", Text: "/ls" });

        // In the smallest window its prompt is still whole.
        app.Window.Height = 480;
        app.Pump(10);
        box = app.Prompt("Tasks")!;
        Assert.True(Top(app, box) + box.Bounds.Height <= app.Window.ClientSize.Height - 6, $"{Top(app, box) + box.Bounds.Height}");
        app.Screenshot("36-tasks-chat-small");
        Assert.True(string.IsNullOrEmpty(app.Prompt("Tasks")!.Text));
    }

    [AvaloniaFact]
    public void Chat_goes_across_the_window_and_back_to_the_blades_that_were_open()
    {
        using var app = new AppHarness();
        app.Store.PromptLine.Submit("/fold projects");
        app.Prompt()!.Text = "half typed";
        app.Pump();

        app.Click(Tip(app, "Expand the chat across the window, folding the other blades to strips"));
        Assert.True(app.Store.Blades.ChatFull);
        var chat = Blade(app, "Chat");
        // The four strips, 40 px each with their gaps, are all that's beside it.
        Assert.Equal(app.Window.ClientSize.Width - 6 - 6 - 4 * 40, chat.Bounds.Width, 0.5);
        Assert.Equal(4, app.All<Border>().Count(b => b.Classes.Contains("shut") && b.Classes.Contains("blade")));
        Assert.Equal("half typed", app.Prompt()!.Text);
        app.Screenshot("35-chat-full");

        // Back beside them: Projects was folded before, so it stays folded, and the chat has its own width again.
        app.Click(Tip(app, "Put the chat back beside the other blades"));
        Assert.Equal(["Projects"], app.Store.Data.U.Collapsed);
        Assert.Equal(420, Blade(app, "Chat").Bounds.Width);

        // Folding it from full width opens them too, rather than leaving the window empty.
        app.Store.Blades.SetChatFull(true);
        app.Pump();
        app.Click(Tip(app, "Collapse Chat to a strip"));
        Assert.Equal(["Chat", "Projects"], app.Store.Data.U.Collapsed.Order());

        // Opening one blade from its strip ends full width with just that one open.
        app.Store.Blades.SetChatFull(true);
        app.Pump();
        app.Click(Tip(app, "Expand Tasks"));
        Assert.False(app.Store.Blades.ChatFull);
        Assert.Equal(["Changes", "Features", "Projects"], app.Store.Data.U.Collapsed.Order());
        Assert.Equal(420, Blade(app, "Chat").Bounds.Width);
    }

    private static Border Blade(AppHarness app, string title)
        => app.All<Border>().Single(b => b.Classes.Contains("blade") && !b.Classes.Contains("shut")
            && b.GetVisualDescendants().OfType<TextBlock>().FirstOrDefault(t => t.Classes.Contains("title"))?.Text == title);

    private static BladeGrip Grip(AppHarness app, string title)
        => app.All<BladeGrip>().Single(g => ToolTip.GetTip(g) as string == $"Drag to resize {title}");

    private static Point Center(AppHarness app, Visual v) => v.TranslatePoint(new Point(v.Bounds.Width / 2, v.Bounds.Height / 2), app.Window)!.Value;

    private static double Top(AppHarness app, Visual v) => v.TranslatePoint(default, app.Window)!.Value.Y;
}
