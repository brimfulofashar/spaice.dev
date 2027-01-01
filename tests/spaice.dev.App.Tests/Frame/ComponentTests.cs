using System.Reflection;
using System.Text.RegularExpressions;
using spaice.dev.App.Features;
using spaice.dev.App.Frame;
using spaice.dev.App.Projects;
using spaice.dev.Features;
using spaice.dev.Projects;
using Avalonia.Controls;
using Avalonia.Headless.XUnit;
using Microsoft.AspNetCore.Components.Rendering;
using Xunit;

namespace spaice.dev.App.Tests;

/// <summary>
/// The components of the window, each a project of its own: that any of them can be missing or fail without the others
/// minding, and that they reach each other by messages only.
/// </summary>
public class ComponentTests
{
    /// <summary>The components there are, with a stand-in for one of them, or without it.</summary>
    private static Layout With(string component, Type? instead = null)
    {
        var usual = new Layout();
        return new Layout(null, name => name == component ? instead : usual.Find(name));
    }

    private static readonly Type[] There =
    [
        typeof(FeaturesBlade), typeof(FeaturesMenu), typeof(FeaturesTree), typeof(FeaturesFooter), typeof(FeaturesRole),
        typeof(ProjectsBlade), typeof(ProjectsMenu), typeof(ProjectsList), typeof(ProjectsDialog),
    ];

    /// <summary>The dialogs, and a message for each component that acts on any.</summary>
    private static readonly string[] Dialogs = ["Features.Role", "Projects.Dialog"];
    private static readonly Dictionary<string, string> Asked = new()
    {
        ["Features.Tree"] = FeatureMessages.AddSubfeature,
        ["Features.Role"] = FeatureMessages.EditRole,
        ["Projects.List"] = ProjectMessages.Remove,
        ["Projects.Dialog"] = ProjectMessages.EditSettings,
    };

    [Fact]
    public void Every_component_there_is_shows_somewhere()
        => Assert.Equal(There.Select(t => t.FullName).Order(), new Layout().Components.Values.Select(t => t.FullName).Order());

    [AvaloniaTheory]
    [InlineData("Features.Blade")]
    [InlineData("Features.Menu")]
    [InlineData("Features.Tree")]
    [InlineData("Features.Footer")]
    [InlineData("Features.Role")]
    [InlineData("Projects.Blade")]
    [InlineData("Projects.Menu")]
    [InlineData("Projects.List")]
    [InlineData("Projects.Dialog")]
    public void Without_a_component_the_rest_of_the_window_works(string component)
    {
        using var app = new AppHarness(layout: With(component));
        app.Click(app.All<Button>().First(b => b.IsEffectivelyVisible && Avalonia.Automation.AutomationProperties.GetName(b)?.StartsWith("Switch to") == true));
        // A dialog is only missed when it is asked for.
        Assert.Equal(Dialogs.Contains(component) ? 0 : 1, app.Texts(component + " isn't here.").Count());
        app.Screenshot("93-without-" + component);

        // The other blades and the commands go on, also about features.
        app.Store.Navigation.SelectNode(app.BannerNode);
        app.Pump();
        Assert.NotEmpty(app.Texts("Add a banner to the home page"));
        app.NewFeature("Checkout", app.RootNode);
        app.Prompt("Make checkout blue", () => app.Write("css/checkout.css", ".checkout { background: navy; }\n"));
        app.Done(app.Store.Data.U.Task!);
        app.Pump();
        Assert.Equal("Checkout", app.Store.TaskBook.Task(app.Store.Data.U.Task)!.Feature);

        // What the missing one would have done says so.
        if (!Asked.TryGetValue(component, out var message)) return;
        app.Store.App.Get<Messages>().Send(message);
        Assert.Contains("isn't here", app.Store.Notices.Problem!.Text);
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

    [AvaloniaTheory]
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
