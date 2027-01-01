using System.Reflection;
using System.Text.RegularExpressions;
using spaice.dev.App.Frame;
using spaice.dev.Features;
using spaice.dev.Tasks;
using Avalonia.Controls;
using Avalonia.Headless.XUnit;
using Avalonia.VisualTree;
using Microsoft.AspNetCore.Components.Rendering;
using Xunit;

namespace spaice.dev.App.Tests;

/// <summary>
/// The components of the window, each a project of its own: that any of them can fail without the others
/// minding (that one can be missing is in <see cref="MissingComponentTests"/>), and that they reach each other by messages only.
/// </summary>
public class ComponentTests
{
    private static Layout With(string component, Type? instead = null) => MissingComponentTests.With(component, instead);

    /// <summary>A project that layout.json doesn't name would be built and never seen; a name without a project would never show.</summary>
    [Fact]
    public void Every_component_there_is_shows_somewhere()
        => Assert.Equal(MissingComponentTests.There, new Layout().Features.Keys.Order(StringComparer.Ordinal));

    /// <summary>A component that says itself where it shows comes among the others there, and its own layout.json stays inside it: beside the program it would be the user's.</summary>
    [Fact]
    public void A_component_can_say_itself_where_it_shows()
    {
        Assert.Empty(Directory.GetFiles(AppContext.BaseDirectory, "layout.json"));
        var shown = new Layout().Of("cards");
        Assert.Equal(shown.OrderBy(n => n.At), shown);
        // Each that has something to show says where.
        var layout = new Layout();
        Assert.All(layout.Components, c => Assert.Contains("layout.json", c.Value.Assembly.GetManifestResourceNames()));
        Assert.Null(layout.Problem);
    }

    /// <summary>A component that fails while it is drawn, or, when asked to, in what it does on a message.</summary>
    public sealed class Faulty : SpaiceComponent
    {
        public static bool InDrawing { get; set; }

        protected override void OnInitialized() => On(FeatureMessages.AddSubfeature, _ => throw new InvalidOperationException("no room"));

        protected override void BuildRenderTree(RenderTreeBuilder builder)
        {
            if (InDrawing) throw new InvalidOperationException("nothing to draw");
            builder.OpenComponent<Blazonia.Components.TextBlock>(0);
            builder.AddAttribute(1, "Text", "All is well.");
            builder.CloseComponent();
        }
    }

    [AvaloniaFact]
    public void A_component_that_fails_is_shown_as_stopped_and_can_be_tried_again()
    {
        Faulty.InDrawing = true;
        using var app = new AppHarness(layout: With("Features.Tree", typeof(Faulty)));
        app.Pump();
        Assert.Single(app.Texts("Features.Tree stopped working: nothing to draw"));
        app.Screenshot("93-stopped");
        // Its neighbours are there.
        Assert.NotNull(app.ButtonWithText("Sub-feature"));
        Assert.NotEmpty(app.Texts("Period"));
        Assert.NotEmpty(app.Texts("Tasks"));

        Faulty.InDrawing = false;
        app.Click(app.ButtonWithText("Try again"));
        Assert.Single(app.Texts("All is well."));

        // An error in what it does for another is its own, too, and not that of the menu, which only asked.
        app.Click(app.ButtonWithText("Sub-feature"));
        Assert.Single(app.Texts("Features.Tree stopped working: no room"));
        Assert.NotNull(app.ButtonWithText("Sub-feature"));
    }

    /// <summary>The dialog fails over the window, not in a blade. What it was open for can still be finished, or dropped, with commands.</summary>
    [AvaloniaFact]
    public void A_dialog_that_fails_says_so_over_the_window_and_the_commands_go_on()
    {
        Faulty.InDrawing = true;
        using var app = new AppHarness(layout: With("Projects.Dialog", typeof(Faulty)));
        app.Pump();
        Assert.Single(app.Texts("Projects.Dialog stopped working: nothing to draw"));
        app.Screenshot("93-dialog-stopped");

        app.Store.PromptLine.Submit("/project new");
        app.Pump();
        Assert.Equal("new", app.Store.ProjectForms.PForm!.Mode);
        app.Store.PromptLine.Submit("/project cancel");
        Assert.Null(app.Store.ProjectForms.PForm);
        app.Store.PromptLine.Submit("/project rename Shop");
        Assert.Equal("Shop", app.Project.Name);
        app.Pump();
        Assert.NotEmpty(app.Texts("Shop"));
    }

    [AvaloniaTheory]
    [InlineData("New", "project.menu.project.new", "new")]
    [InlineData("Open", "project.menu.project.open", "open")]
    [InlineData("Clone", "project.menu.project.clone", "clone")]
    [InlineData("Settings", "project.menu.settings.edit", "settings")]
    public void The_menu_of_the_projects_asks_and_the_dialog_shows(string button, string message, string mode)
    {
        using var app = new AppHarness();
        app.Pump();
        var asked = new List<string>();
        app.Store.App.Get<Messages>().On(message, _ => asked.Add(message));
        app.Click(app.ButtonWithText(button));
        Assert.Equal([message], asked);
        Assert.Equal(mode, app.Store.ProjectForms.PForm!.Mode);
        Assert.Contains(app.All<Border>(), b => b.Classes.Contains("scrim"));
    }

    /// <summary>A card shows at the end of both chats: what was said there stays, and so does the prompt.</summary>
    [AvaloniaFact]
    public void A_card_that_fails_leaves_the_chat_as_it_is()
    {
        Faulty.InDrawing = true;
        // Any card: none of them has to be here.
        var card = new Layout().Of("cards")[^1].Component;
        using var app = new AppHarness(layout: With(card, typeof(Faulty)));
        app.Pump();
        Assert.Equal(2, app.Texts(card + " stopped working: nothing to draw").Count());
        Assert.NotNull(app.Prompt());
        Assert.NotNull(app.Prompt("Tasks"));
        Assert.Contains(app.All<Border>(), b => b.Classes.Contains("msg"));
    }

    /// <summary>The chat shows in two places, each with its own prompt: the keyboard goes to the Chat blade's.</summary>
    [AvaloniaFact]
    public void The_two_chats_are_told_apart()
    {
        using var app = new AppHarness();
        app.Store.Navigation.SelectNode(app.BannerNode);
        app.Pump();
        app.Prompt()!.Text = "for the feature";
        app.Prompt("Tasks")!.Text = "for a task";
        app.Pump();
        Assert.Equal(("for the feature", "for a task"), (app.Store.App.Get<Chat.Drafts>().DraftOf("Chat"), app.Store.App.Get<Chat.Drafts>().DraftOf("Tasks")));
        app.Store.Blades.ShowBlade(Blade.Chat);
        app.Pump();
        Assert.True(app.Prompt()!.IsFocused);
        Assert.False(app.Prompt("Tasks")!.IsFocused);
    }

    /// <summary>The prompt and the messages are components of their own, and the prompt takes its room from the messages.</summary>
    [AvaloniaFact]
    public void The_newest_message_stays_in_view_when_the_prompt_grows()
    {
        using var app = new AppHarness();
        var t = app.Banner;
        for (var i = 0; i < 40; i++) t.Messages.Add(new() { Who = "you", Text = "Line " + i, Time = t.Time });
        app.Store.Data.Refresh();
        app.Pump();
        var said = app.All<ScrollViewer>().First(v => v.GetVisualDescendants().OfType<Border>().Any(b => b.Classes.Contains("msg")) && v.GetVisualAncestors().OfType<Border>().Any(b => b.Classes.Contains("chat")));
        bool AtEnd() => said.Extent.Height > said.Viewport.Height && said.Offset.Y + said.Viewport.Height >= said.Extent.Height - 1;
        Assert.True(AtEnd());
        var height = said.Viewport.Height;
        app.Prompt()!.Text = "/";
        app.Pump();
        Assert.True(said.Viewport.Height < height);
        Assert.True(AtEnd());

        // Who has gone back to read stays there.
        app.Prompt()!.Text = "";
        said.Offset = new(0, 20);
        app.Pump();
        app.Prompt()!.Text = "/";
        app.Pump();
        Assert.Equal(20, said.Offset.Y, 0.5);
    }

    [AvaloniaTheory]
    [InlineData("Sub-task", TaskMessages.AddSubtask)]
    [InlineData("Rename", TaskMessages.Rename)]
    public void The_menu_of_the_tasks_asks_and_the_tree_lets_it_be_named(string button, string message)
    {
        using var app = new AppHarness();
        app.Pump();
        var asked = new List<string>();
        app.Store.App.Get<Messages>().On(message, _ => asked.Add(message));
        app.Click(app.All<Button>().Last(b => b.Classes.Contains("ghost") && b.GetVisualDescendants().OfType<TextBlock>().Any(t => t.Text == button)));
        Assert.Equal([message], asked);
        Assert.Single(app.All<TextBox>(), b => b.Classes.Contains("inline"));
    }

    /// <summary>The rows of a tree are drawn by the tree view, when it wants them, and not with the component.</summary>
    [AvaloniaFact]
    public void An_error_in_a_row_of_the_tree_stays_in_the_tree()
    {
        using var app = new AppHarness();
        var purposes = app.Project.Purposes;
        app.Project.Purposes = null!;   // only the rows ask for them
        app.NewFeature("Checkout", app.RootNode);
        app.Pump();
        Assert.Contains(app.All<TextBlock>(), t => t.Text?.StartsWith("Features.Tree stopped working") == true);
        Assert.NotNull(app.ButtonWithText("Sub-feature"));

        app.Project.Purposes = purposes;
        app.Click(app.ButtonWithText("Try again"));
        Assert.NotNull(app.Named("Tick Checkout"));
    }

    [AvaloniaFact]
    public void The_menu_asks_and_the_tree_adds_the_sub_feature_under_the_one_picked_there()
    {
        using var app = new AppHarness();
        app.Store.Navigation.SelectNode(app.BannerNode);
        app.Pump();
        var asked = new List<string>();
        app.Store.App.Get<Messages>().On("feature.menu.subfeature.add", _ => asked.Add("add"));
        app.Click(app.ButtonWithText("Sub-feature"));
        Assert.Equal(["add"], asked);
        var box = app.All<TextBox>().Single(b => b.Classes.Contains("inline"));
        box.Text = "Close";
        app.PressKey(Avalonia.Input.Key.Enter, Avalonia.Input.PhysicalKey.Enter);
        Assert.Contains(app.Store.Tree.Kids(app.BannerNode), k => k.Feature == "Banner/Close");
    }

    /// <summary>blade.component.thing.action, and a component acts on each: one that none does would be asked in vain.</summary>
    [AvaloniaFact]
    public void Every_message_is_named_by_the_scheme_and_acted_on()
    {
        using var app = new AppHarness();
        var all = typeof(Messages).Assembly.GetTypes().Where(t => t.Name.EndsWith("Messages", StringComparison.Ordinal))
            .SelectMany(t => t.GetFields(BindingFlags.Public | BindingFlags.Static)).Where(f => f.IsLiteral).Select(f => (string)f.GetRawConstantValue()!).ToList();
        Assert.NotEmpty(all);
        Assert.Equal(all.Count, all.Distinct().Count());
        Assert.All(all, m => Assert.Matches(new Regex(@"^[a-z]+\.[a-z]+\.[a-z]+\.[a-z]+$"), m));
        Assert.All(all, m => Assert.True(app.Store.App.Get<Messages>().IsHeard(m), m));
    }

    [AvaloniaFact]
    public void A_layout_of_the_users_own_can_leave_a_blade_out()
    {
        using var app = new AppHarness(layout: new Layout("""{ "features": [] }"""));
        Assert.Null(app.Store.Blades.Find(Blade.Features));
        Assert.DoesNotContain(app.All<TextBlock>(), t => t.Text?.Contains("isn't here") == true);
        // The one left of it fills the window, when those right of it are folded.
        app.Store.Blades.SetCollapsed("Changes", true);
        app.Store.Blades.SetCollapsed("Tasks", true);
        app.Pump();
        Assert.Equal(Blade.Projects, app.Store.Blades.FillingBlade);
        app.Screenshot("93-no-features");
    }

    /// <summary>Everything can be left out but the window itself, which can then still be closed.</summary>
    [AvaloniaFact]
    public void A_layout_with_nothing_in_it_leaves_an_empty_window()
    {
        using var app = new AppHarness(layout: new Layout("""{ "chat": [], "projects": [], "features": [], "tasks": [], "changes": [], "cards": [], "drawer": [], "dialogs": [] }"""));
        Assert.DoesNotContain(app.All<Border>(), b => b.Classes.Contains("blade"));
        Assert.DoesNotContain(app.All<TextBlock>(), t => t.Text?.Contains("isn't here") == true || t.Text?.Contains("stopped working") == true);
        Assert.NotEmpty(app.Texts("spaice.dev"));
        Assert.Null(app.Store.Blades.FillingBlade);
        Assert.False(app.Store.Blades.ChatFull);
    }

    [AvaloniaTheory]
    [InlineData("""{ "features": [{ "component": "Features.Blade", "with": { "a": null } }] }""")]
    [InlineData("{ features")]
    [InlineData("""{ "features": null }""")]
    [InlineData("""{ "features": [null] }""")]
    [InlineData("""{ "features": [{ "places": {} }] }""")]
    public void A_layout_that_cannot_be_read_changes_nothing_and_says_so(string own)
    {
        using var app = new AppHarness(seed: false, layout: new Layout(own));
        Assert.Contains("layout.json", app.Store.Notices.Problem!.Text);
        Assert.NotNull(app.Store.Blades.Find(Blade.Features));
    }
}
