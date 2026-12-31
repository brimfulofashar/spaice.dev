using AIWorkspace.App.Frame;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Presenters;
using Avalonia.Headless;
using Avalonia.Headless.XUnit;
using Avalonia.Media;
using Avalonia.Styling;
using Avalonia.VisualTree;
using SkiaSharp;
using Xunit;

namespace AIWorkspace.App.Tests;

/// <summary>The window's light and dark colours: chosen with a button or a command, soft, and still easy to read.</summary>
public class ThemeTests
{
    static void Run(AppHarness app, string command)
    {
        app.Wait(app.Store.PromptLine.Submit(command)!);
        app.Pump();
    }

    [AvaloniaFact]
    public void The_colours_follow_the_system_until_light_or_dark_is_chosen_and_the_choice_is_kept()
    {
        using var app = new AppHarness();
        Assert.Null(app.Store.Data.U.Theme);
        Assert.Equal(ThemeVariant.Default, app.Window.RequestedThemeVariant);
        Assert.False(app.Store.Blades.ShowsDark);   // the tests' system is light
        Run(app, "/theme");
        Assert.StartsWith("The colours follow your system's, light now.", app.Store.CommandLog.Shell[^1].Text);

        // The button in the top bar goes to the other one, and shows its command, as every click does.
        app.Click(app.Named("Switch to dark"));
        Assert.Equal(("dark", ThemeVariant.Dark, true), (app.Store.Data.U.Theme, app.Window.ActualThemeVariant, app.Store.Blades.ShowsDark));
        Assert.Equal("/theme dark", app.Store.CommandLog.Shell[^1].Text);
        app.Click(app.Named("Switch to light"));
        Assert.Equal(("light", ThemeVariant.Light), (app.Store.Data.U.Theme, app.Window.ActualThemeVariant));

        Run(app, "/theme dark");
        Run(app, "/theme");
        Assert.Equal("The colours are dark. /theme system follows your system's.", app.Store.CommandLog.Shell[^1].Text);
        Run(app, "/theme pink");
        Assert.Equal(("err", "/theme light, dark or system"), (app.Store.CommandLog.Shell[^1].Who, app.Store.CommandLog.Shell[^1].Text));
        Assert.Equal(["light", "dark", "system"], app.Store.Completion.Suggest("/theme ").Select(s => s.Label));

        // A change told from the background, as an agent's work is, leaves the colours alone and breaks nothing.
        app.Wait(Task.Run(() => app.Store.Blades.ShowsDark = false));
        app.Pump();
        Assert.Equal((ThemeVariant.Dark, true), (app.Window.ActualThemeVariant, app.Store.Blades.ShowsDark));

        // The next time, the window opens in them.
        var open = App.Open;
        App.Open = new Spaice(app.DataFile, app.Agent);
        var next = new MainWindow();
        Assert.Equal((ThemeVariant.Dark, true), (next.ActualThemeVariant, App.Open.Get<Blades>().ShowsDark));
        App.Open = open;

        Run(app, "/theme system");
        Assert.Equal((null, ThemeVariant.Light), (app.Store.Data.U.Theme, app.Window.ActualThemeVariant));
    }

    static double Contrast(Color a, Color b)
    {
        static double Part(byte v) => v / 255.0 is var x && x <= 0.03928 ? x / 12.92 : Math.Pow((x + 0.055) / 1.055, 2.4);
        static double Light(Color c) => 0.2126 * Part(c.R) + 0.7152 * Part(c.G) + 0.0722 * Part(c.B);
        var (x, y) = (Light(a), Light(b));
        return (Math.Max(x, y) + 0.05) / (Math.Min(x, y) + 0.05);
    }

    [AvaloniaTheory]
    [InlineData("light")]
    [InlineData("dark")]
    public void Every_ink_is_easy_to_read_on_what_it_is_written_on(string theme)
    {
        using var app = new AppHarness();
        Run(app, "/theme " + theme);
        string[] surfaces = ["WsBlade", "WsBox", "WsSoft", "WsSel"];
        (string Ink, string[] On)[] pairs =
        [
            ("WsInk", [.. surfaces, "WsBg", "WsAdd", "WsDel"]), ("WsMuted", surfaces), ("WsSelB", surfaces),
            ("WsAddInk", [.. surfaces, "WsAdd"]), ("WsDelInk", [.. surfaces, "WsDel"]), ("WsMod", [.. surfaces, "WsModBg"]), ("WsAcc", surfaces),
            ("TextDiffForeground", ["TextDiffBackground", "TextDiffAdditionBackground", "TextDiffAdditionHighlight", "TextDiffDeletionBackground",
                "TextDiffDeletionHighlight", "TextDiffModificationBackground", "TextDiffModificationHighlight"]),
            ("TextDiffMutedForeground", ["TextDiffSecondaryBackground", "TextDiffAdditionBackground", "TextDiffDeletionBackground"]),
            ("MarkdownCodeBlockForeground", ["MarkdownCodeBlockBackground", "MarkdownMarkedBackground"]), ("MarkdownCodeHeaderForeground", ["MarkdownCodeHeaderBackground"]),
            ("MarkdownCodeInlineForeground", ["WsBox"]), ("MarkdownLinkForeground", ["WsBox"]), ("MarkdownKbdForeground", ["MarkdownKbdBackground"]),
        ];
        var poor = pairs.SelectMany(p => p.On.Select(on => (p.Ink, On: on, Is: Contrast(app.Theme(p.Ink), app.Theme(on))))).Where(x => x.Is < 4.5).Select(x => $"{x.Ink} on {x.On}: {x.Is:0.0}");
        Assert.Empty(poor);
        // The mark that shows where a dragged row would go stands out from the row, 3:1 as for any mark.
        Assert.True(app.Window.TryFindResource("WsDropUnder", app.Window.ActualThemeVariant, out var mark));
        Assert.All(surfaces, s => Assert.True(Contrast(((BoxShadows)mark!)[0].Color, app.Theme(s)) >= 3, s));
    }

    [AvaloniaTheory]
    [InlineData("light")]
    [InlineData("dark")]
    public void Nothing_in_the_window_is_pure_white_or_black(string theme)
    {
        using var app = new AppHarness();
        Run(app, "/theme " + theme);
        Soft(app, theme, "changes");
        Run(app, "/files tree");
        Run(app, "/diffview inline");
        Run(app, "/diffview whole");
        app.Store.Picks.ToggleCheck(app.BannerNode);
        Soft(app, theme, "tree");
        app.Prompt()!.Focus();
        app.Prompt()!.Text = "/pro";
        Soft(app, theme, "suggestions");
        app.Prompt()!.Text = "";
        Run(app, "/task delete");
        Soft(app, theme, "question");
        Run(app, "/no");
        Run(app, "/project settings");
        Soft(app, theme, "dialog");
        var agent = app.All<ComboBox>().First(c => c.IsEffectivelyVisible && c.ItemCount == 3);
        agent.IsDropDownOpen = true;
        Soft(app, theme, "drop-down");
        agent.IsDropDownOpen = false;
        app.Click(app.Named("Popular commands"));
        Soft(app, theme, "menu");
        app.Click(app.Named("Popular commands"));
        Run(app, "/project cancel");
        var button = app.Named(theme == "dark" ? "Switch to light" : "Switch to dark");
        ToolTip.SetIsOpen(button, true);
        Soft(app, theme, "hint");
        ToolTip.SetIsOpen(button, false);
    }

    [AvaloniaTheory]
    [InlineData("light")]
    [InlineData("dark")]
    public void What_is_picked_looks_the_same_in_every_list(string theme)
    {
        using var app = new AppHarness();
        Run(app, "/theme " + theme);
        IEnumerable<(string List, IBrush? Fill, IBrush? Edge, Thickness Width)> Picked()
        {
            foreach (var b in app.All<Button>().Where(b => b.Classes.Contains("on") && b.Classes.Contains("row")))
                yield return b.GetVisualDescendants().OfType<ContentPresenter>().Select(p => ("row", p.Background, p.BorderBrush, p.BorderThickness)).First();
            foreach (var b in app.All<Button>().Where(b => b.Classes.Contains("on") && b.Classes.Contains("ver")))
                yield return b.GetVisualDescendants().OfType<Border>().Where(p => p.Name == "PART_Frame").Select(p => ("version", p.Background, p.BorderBrush, p.BorderThickness)).First();
            foreach (var i in app.All<TreeViewItem>().Where(i => i.IsSelected))
                yield return i.GetVisualDescendants().OfType<Border>().Where(p => p.Name == "PART_LayoutRoot").Select(p => ("tree", p.Background, p.BorderBrush, p.BorderThickness)).First();
        }
        void Same(params string[] lists)
        {
            app.Pump();
            var picked = Picked().ToList();
            Assert.Equal(lists, picked.Select(p => p.List).Order());
            Assert.All(picked, p =>
            {
                Assert.Equal(app.Theme("WsSel"), ((ISolidColorBrush)p.Fill!).Color);
                Assert.True(p.Width == default || p.Edge is null or ISolidColorBrush { Color.A: 0 }, p.List + " has a border");
            });
        }
        Same("row", "row", "tree", "tree", "version");   // the project and the file; the feature and the task; the version
        Run(app, "/files tree");
        Same("row", "tree", "tree", "tree", "version");  // the file is in a tree now
    }

    /// <summary>No spot as light as #fafafa or as dark as #101010 is drawn anywhere, whichever library drew it.</summary>
    static void Soft(AppHarness app, string theme, string what)
    {
        app.Screenshot($"70-{theme}-{what}");
        using var ms = new MemoryStream();
        using (var frame = app.Window.CaptureRenderedFrame()) frame!.Save(ms);
        using var drawn = SKBitmap.Decode(ms.ToArray());
        var harsh = drawn.Pixels.Select((c, i) => (c, i)).Where(x => Math.Min(x.c.Red, Math.Min(x.c.Green, x.c.Blue)) >= 0xfa || Math.Max(x.c.Red, Math.Max(x.c.Green, x.c.Blue)) <= 0x10)
            .Select(x => $"{x.c} at {x.i % drawn.Width},{x.i / drawn.Width}").ToList();
        Assert.True(harsh.Count == 0, $"{what}: {harsh.Count} spots, such as {string.Join("; ", harsh.Take(5))}");
    }
}
