using spaice.dev.App.Model;
using spaice.dev.App.Agents;
using spaice.dev.App.Base;
using spaice.dev.Projects;
using Avalonia.Controls;
using Avalonia.Headless.XUnit;
using Avalonia.VisualTree;
using Xunit;

namespace spaice.dev.App.Tests;

/// <summary>Describing a project at any time, and the features the agent maps it to: with their files and the links between them.</summary>
public sealed class MapTests
{
    const string Plan = """
        {"features":[
          {"path":"Shop","purpose":"Sells the bread.","files":["src/"],"uses":[]},
          {"path":"Shop/Till","purpose":"Takes the money.","files":["src/Till.cs"],"uses":[]},
          {"path":"Site","purpose":"What visitors see.","files":["./index.html","css/**","js/app.js"],"uses":["Shop"]},
          {"path":"Orders","purpose":"Takes orders by phone.","files":[],"uses":["Shop/Till","Nowhere"]}]}
        """;

    static void Code(AppHarness app)
    {
        app.Write("src/Bread.cs", "namespace Shop;\n\npublic class Bread\n{\n    public decimal Price { get; set; }\n}\n");
        app.Write("src/Till.cs", "namespace Shop;\n\npublic class Till\n{\n    public decimal Sum(Bread bread) => bread.Price;\n}\n\npublic class Coin\n{\n}\n");
        app.Write("README.md", "# A bakery\n");
    }

    /// <summary>Opens the folder and maps it, up to the review.</summary>
    static ProjectForm Review(AppHarness app, string plan = Plan)
    {
        app.Agent.Plan = plan;
        app.Store.ProjectForms.BeginProjectForm("open");
        app.Store.ProjectForms.PickedFolder(app.Folder);
        app.Store.ProjectForms.SaveProjectForm();
        app.Store.ProjectForms.ChooseWay(Ways.NewFeatures);
        app.Store.ProjectForms.PForm!.Description = "A bakery's shop and site.";
        app.Wait(app.Store.Mapping.PlanFeatures());
        Assert.True(app.Store.ProjectForms.PForm is { Step: "review" }, app.Store.Notices.Problem?.Text);
        app.Pump();
        return app.Store.ProjectForms.PForm!;
    }

    static string Id(AppHarness app, string feature) => Tree.NodeId(app.Project.Id, feature);

    static string Said(AppHarness app, string command)
    {
        var from = app.Store.CommandLog.Shell.Count;
        app.Wait(app.Store.PromptLine.Submit(command)!);
        app.Pump();
        return string.Join("\n", app.Store.CommandLog.Shell.Skip(from).Select(l => l.Text));
    }

    [AvaloniaFact]
    public void One_run_maps_a_project_to_features_with_their_files_and_the_links_between_them()
    {
        using var app = new AppHarness(seed: false);
        Code(app);
        var f = Review(app);

        // The agent was given the files and what they declare, and was asked once.
        var prompt = Assert.Single(app.Agent.Requests).Prompt;
        Assert.Contains("src/: Bread.cs, Till.cs (Coin)", prompt);
        Assert.Contains("Prefer a sub-feature over a new top-level one", prompt);
        Assert.Equal(["src/"], f.Plan.Single(x => x.Path == "Shop").Files);
        Assert.Equal(["Shop/Till"], f.Plan.Single(x => x.Path == "Orders").Uses);   // one that isn't there is left out
        Assert.NotEmpty(app.Texts("2 files"));
        Assert.NotEmpty(app.Texts("uses Shop/Till"));
        Assert.Contains(app.All<TextBlock>(), t => t.Text?.StartsWith("5 files of 6 belong to a feature") == true);
        app.Screenshot("map-review");

        app.Click(app.ButtonWithText("Create with 4 features"));

        app.WaitIdle();
        app.Wait(app.Store.FeatureMap.LinksRead);
        app.Pump();
        var p = app.Project;
        // As the agent gave them, not by name.
        Assert.Equal(["Shop", "Site", "Orders"], app.Store.Tree.Kids(app.RootNode).Select(n => n.Feature));
        Assert.Equal("Shop/Till", app.Store.FeatureMap.OwnersOf(p.Id)["src/Till.cs"]);   // the closest one that names it
        Assert.Equal("Shop", app.Store.FeatureMap.OwnersOf(p.Id)["src/Bread.cs"]);
        Assert.Equal("Site", app.Store.FeatureMap.OwnersOf(p.Id)["css/site.css"]);
        Assert.False(app.Store.FeatureMap.OwnersOf(p.Id).ContainsKey("README.md"));
        Assert.Equal(["Shop/Till"], p.Links["Orders"]);
        // A label only: the features have no work, and all start with the same code.
        var s = app.Store.Solutions.Sol(p.Id)!;
        Assert.All(s.WorkFeatures(), x => Assert.Empty(x.Changes));
    }

    [AvaloniaFact]
    public void Links_between_features_come_from_the_code_that_belongs_to_them()
    {
        using var app = new AppHarness(seed: false);
        Code(app);
        Review(app, """
            {"features":[{"path":"Bread","purpose":"","files":["src/Bread.cs"],"uses":["Till"]},
                         {"path":"Till","purpose":"","files":["src/Till.cs"],"uses":[]}]}
            """);
        app.Wait(app.Store.ProjectForms.CreateProject(withPlan: true));
        app.Wait(app.Store.FeatureMap.LinksRead);
        // The till's code uses the bread's; that the bread's uses the till's, as the agent said, isn't so.
        Assert.Equal(["Bread"], app.Project.Links["Till"]);
        Assert.False(app.Project.Links.ContainsKey("Bread"));
        // They aren't what a release takes along: that is for work that needs other work.
        app.Store.Picks.ToggleCheck(Id(app, "Till"));
        Assert.Empty(app.Store.Picks.Selection(app.Project.Id).Uses);
    }

    [AvaloniaFact]
    public void A_flat_proposal_is_grouped_before_it_is_shown_and_keeps_its_files()
    {
        using var app = new AppHarness(seed: false);
        Code(app);
        var names = Enumerable.Range(1, 10).Select(i => "Part" + i).ToList();
        string Json(IEnumerable<(string Path, string[] Files)> all)
            => System.Text.Json.JsonSerializer.Serialize(new { features = all.Select(x => new { path = x.Path, purpose = "For " + x.Path, files = x.Files, uses = Array.Empty<string>() }) });
        app.Agent.Plans.Enqueue(Json(names.Select(n => (n, n == "Part3" ? new[] { "src/Till.cs" } : []))));
        app.Agent.Plans.Enqueue(Json(names.Select(n => ("Parts/" + n, Array.Empty<string>())).Prepend(("Parts", []))));
        var f = Review(app);
        Assert.Equal(2, app.Agent.Requests.Count);
        Assert.Contains("has 10 at the top level", app.Agent.Requests[1].Prompt);
        Assert.Equal("Parts", Assert.Single(f.Plan, x => x.Depth == 0).Path);
        Assert.Equal(["src/Till.cs"], f.Plan.Single(x => x.Path == "Parts/Part3").Files);
    }

    [AvaloniaFact]
    public void A_folder_started_before_but_without_features_is_described_like_a_new_one()
    {
        using var app = new AppHarness(seed: false);
        Code(app);
        Solution.Init(app.Folder);
        app.Write("about.html", "<p>About us</p>\n");
        AppHarness.Git(app.Folder, "add", "about.html");
        AppHarness.Git(app.Folder, "-c", "user.name=Me", "-c", "user.email=me@example.invalid", "commit", "--quiet", "-m", "Add an about page");
        var f = Review(app);
        Assert.NotNull(f.Opened);
        app.Store.ProjectForms.Back();
        Assert.Equal("describe", app.Store.ProjectForms.PForm!.Step);
        app.Store.ProjectForms.Back();
        Assert.Equal("way", app.Store.ProjectForms.PForm!.Step);
        app.Store.ProjectForms.Back();
        Assert.Equal("details", app.Store.ProjectForms.PForm!.Step);
        f = Review(app);
        Assert.Contains("about.html", app.Agent.Requests[^1].Prompt);   // main as it is now, which they are to start from
        app.Wait(app.Store.ProjectForms.CreateProject(withPlan: true));
        Assert.Contains("about.html", AppHarness.Git(app.Folder, "ls-tree", "-r", "--name-only", "Shop"));
        Assert.Equal("r1", app.Store.Solutions.Sol(app.Project.Id)!.StartName);
    }

    [AvaloniaFact]
    public void A_project_can_be_planned_again_from_main_and_only_what_is_missing_is_made()
    {
        using var app = new AppHarness();
        app.Store.Navigation.SelectNode(app.RootNode);
        app.Pump();
        app.Click(app.ButtonWithText("Plan features…"));
        var f = app.Store.ProjectForms.PForm!;
        Assert.Equal(("plan", "describe"), (f.Mode, f.Step));
        f.Description = "A bakery's site.";
        app.Agent.Plan = """
            {"features":[{"path":"banner","purpose":"Special offers.","files":["css/"],"uses":[]},{"path":"banner/Colours","purpose":"Its colours.","files":[],"uses":[]},
                         {"path":"Hours","purpose":"When it is open.","files":["index.html"],"uses":[]}]}
            """;
        app.Pump();
        app.Click(app.ButtonWithText("Suggest features"));
        app.WaitForAgent();
        Assert.True(f.Step == "review", app.Store.Notices.Problem?.Text ?? app.Store.Mapping.PlanningNow);
        Assert.Contains("- Banner: no purpose given", app.Agent.Requests[^1].Prompt);
        // The folder holds the feature, so the agent reads the original code in a copy.
        var copy = app.Agent.Requests[^1].Read!;
        Assert.True(File.Exists(Path.Combine(copy, "index.html")));
        Assert.False(File.Exists(Path.Combine(copy, "css/banner.css")));

        // A name that differs only in case is the feature there is.
        Assert.Equal([("Banner", true), ("Banner/Colours", false), ("Hours", false)], f.Plan.Select(x => (x.Path, x.Exists)));
        Assert.NotEmpty(app.Texts("there already"));
        app.Store.Mapping.KeepPlanned("Banner", false);
        Assert.Equal([true, false, true], f.Plan.Select(x => x.Keep));   // what is there can't go this way, what is new under it can
        app.Store.Mapping.KeepPlanned("Banner/Colours", true);
        app.Pump();
        app.Click(app.ButtonWithText("Add 2 features"));
        app.WaitIdle();
        app.Wait(app.Store.FeatureMap.LinksRead);
        Assert.Null(app.Store.ProjectForms.PForm);
        Assert.Equal(["Banner", "Banner/Colours", "Hours"], app.Store.Solutions.Sol(app.Project.Id)!.WorkFeatures().Select(x => x.Name).Order(StringComparer.Ordinal));
        Assert.Equal(("Special offers.", "A bakery's site."), (app.Project.Purposes["Banner"], app.Project.Purposes["main"]));
        Assert.Equal(2, app.Store.Data.D.Tasks.Count);   // nothing was started
        Assert.Equal("Hours", app.Store.FeatureMap.OwnersOf(app.Project.Id)["index.html"]);
    }

    [AvaloniaFact]
    public void Questions_on_main_are_answered_and_change_nothing()
    {
        using var app = new AppHarness();
        app.Project.Purposes["Banner"] = "Special offers.";
        var before = app.Read("index.html");
        app.Store.Navigation.SelectNode(app.RootNode);
        app.Store.Navigation.ClearTask();
        app.Pump();
        app.Agent.Work = _ => "It has a banner.";
        app.Wait(app.Store.PromptLine.Submit("Which features does it have?")!);
        app.WaitForAgent();
        var asked = app.Agent.Questions.Single();
        Assert.True(asked is { Mode: AgentMode.ReadOnly, Keep: true });
        Assert.Contains("- /Banner: Special offers.", asked.System);
        Assert.False(File.Exists(Path.Combine(asked.Read!, "css/banner.css")));   // the released code, not the feature the folder holds
        var t = app.Store.TaskBook.Task(app.Store.Data.U.Task)!;
        Assert.True(app.Store.TaskBook.IsQuestion(t));
        Assert.Equal("It has a banner.", t.Reply);
        Assert.Equal(("Banner", before), (app.Store.Solutions.Sol(app.Project.Id)!.Head, app.Read("index.html")));

        // Asking on goes on with the conversation, and so does planning features from it.
        app.Wait(app.Store.PromptLine.Submit("And which should it have?")!);
        app.WaitForAgent();
        Assert.Equal(t.Session, app.Agent.Questions[^1].Session);
        Assert.Equal(3, app.Store.Data.D.Tasks.Count);
        app.Screenshot("question-on-main");
        Assert.Equal(3, app.All<Button>().Count(b => b.GetVisualDescendants().OfType<TextBlock>().Any(x => x.Text == "Plan features…")));   // on main, and under the reply in both chats
        app.Store.ProjectForms.BeginProjectForm("plan");
        app.Store.ProjectForms.PForm!.Description = "A bakery.";
        app.Wait(app.Store.Mapping.PlanFeatures());
        Assert.Equal((t.Session, true), (app.Agent.Requests[^1].Session, app.Agent.Requests[^1].Fork));
        app.Store.ProjectForms.CancelProjectForm();

        // It takes no sub-tasks, and done is only a tick.
        Said(app, "/task sub Colours");
        Assert.Contains("no sub-tasks", app.Store.Notices.Problem?.Text);
        app.Done(t.Id);
        Assert.True(t is { Done: true, Recordings.Count: 0 });
    }

    [AvaloniaFact]
    public void A_picked_feature_shows_its_files_without_a_task_and_a_file_can_be_given_to_another()
    {
        using var app = new AppHarness(seed: false);
        Code(app);
        Review(app);
        app.Wait(app.Store.ProjectForms.CreateProject(withPlan: true));
        app.Wait(app.Store.FeatureMap.LinksRead);
        app.Store.Navigation.SelectNode(Id(app, "Shop"));
        app.Pump();
        Assert.Equal([("src/Bread.cs", "Shop"), ("src/Till.cs", "Shop/Till")], app.Store.FeatureMap.FilesUnder(app.Store.Tree.Node(app.Store.Data.U.Node)!).Select(x => (x.Path, x.Feature)));
        Assert.NotEmpty(app.Texts("in Shop/Till"));
        app.Click(app.ButtonWithText("src/Bread.cs"));
        Assert.Equal("src/Bread.cs", app.Store.Data.U.File);
        Assert.NotEmpty(app.Texts("Belongs to"));
        app.Screenshot("feature-files");

        var box = app.All<ComboBox>().Single(b => Avalonia.Automation.AutomationProperties.GetName(b) == "Belongs to");
        box.SelectedIndex = box.Items.Cast<object>().ToList().FindIndex(o => o.ToString() == "/Site");
        app.Pump();
        app.Wait(app.Store.FeatureMap.LinksRead);
        Assert.Equal("Site", app.Store.FeatureMap.OwnersOf(app.Project.Id)["src/Bread.cs"]);
        Assert.Contains(app.Store.CommandLog.Shell, l => l.Text == "/assign src/Bread.cs /Site");
        Assert.Equal(["Site"], app.Project.Links["Shop/Till"]);   // the links follow

        // With commands: a folder, and to none. Those of no feature are main's.
        Assert.Contains("belongs to /Orders now", Said(app, "/assign src/ Orders"));
        Assert.Equal("Orders", app.Store.FeatureMap.OwnersOf(app.Project.Id)["src/Till.cs"]);
        Assert.Contains("belongs to no feature now", Said(app, "/assign css/site.css none"));
        Assert.Contains("There is no", Said(app, "/assign nothing.txt Orders"));
        app.Store.Navigation.SelectNode(app.RootNode);
        app.Pump();
        Assert.Contains("css/site.css", Said(app, "/log"));
        Assert.Contains("README.md", Said(app, "/assign"));

        // Files a feature's own work made show too, and its tasks are told what is its own.
        app.Store.Navigation.SelectNode(Id(app, "Orders"));
        app.Prompt("Take orders", () => app.Write("src/Order.cs", "namespace Shop;\n\npublic class Order;\n"));
        Assert.Contains("original code that belongs to this feature", app.Agent.Prompts[^1].System);
        Assert.Contains("- src/", app.Agent.Prompts[^1].System);
        app.Done(app.Store.Data.U.Task!);
        app.Store.Navigation.ClearTask();
        Assert.Contains(app.Store.FeatureMap.FilesUnder(app.Store.Tree.Node(app.Store.Data.U.Node)!), x => x is { Path: "src/Order.cs", Act: "A" });
    }

    [AvaloniaFact]
    public void What_is_known_of_a_feature_follows_a_rename_and_goes_with_a_delete()
    {
        using var app = new AppHarness(seed: false);
        Code(app);
        Review(app);
        app.Wait(app.Store.ProjectForms.CreateProject(withPlan: true));
        app.Wait(app.Store.FeatureMap.LinksRead);
        app.Store.Navigation.SelectNode(Id(app, "Shop"));
        Said(app, "/feature rename Store");
        Assert.Equal("Store/Till", app.Store.FeatureMap.OwnersOf(app.Project.Id)["src/Till.cs"]);
        Assert.Equal(["Store/Till"], app.Project.Links["Orders"]);
        Assert.Equal("Takes the money.", app.Project.Purposes["Store/Till"]);
        Assert.Equal(["Store", "Site", "Orders"], app.Store.Tree.Kids(app.RootNode).Select(n => n.Feature));
        app.Store.Navigation.SelectNode(Id(app, "Site"));
        Said(app, "/feature delete");
        Said(app, "/yes");
        Assert.False(app.Project.Files.ContainsKey("Site"));
        Assert.False(app.Store.FeatureMap.OwnersOf(app.Project.Id).ContainsKey("index.html"));
    }

    [AvaloniaFact]
    public void Main_newer_than_the_start_shows_a_button_that_moves_the_features()
    {
        using var app = new AppHarness(seed: false);
        app.OpenProject();
        app.NewFeature("Hours");
        var s = app.Store.Solutions.Sol(app.Project.Id)!;
        s.Switch("main");
        app.Write("about.html", "<p>About us</p>\n");
        AppHarness.Git(app.Folder, "add", "about.html");
        AppHarness.Git(app.Folder, "-c", "user.name=Me", "-c", "user.email=me@example.invalid", "commit", "--quiet", "-m", "Add an about page");
        s.Touch();
        app.Store.Data.Commit();
        app.Pump();
        Assert.Contains("1 commit newer than r0", Said(app, "/project start"));
        app.Click(app.ButtonWithText("Start from main"));
        app.WaitIdle();
        Assert.True(app.Store.Notices.Problem is { Good: true }, app.Store.Notices.Problem?.Text);
        Assert.Contains("about.html", AppHarness.Git(app.Folder, "ls-tree", "-r", "--name-only", "Hours"));
        app.Pump();
        Assert.Empty(app.Texts("Start from main"));
        Assert.Contains("nothing newer", Said(app, "/project start"));
    }
}
