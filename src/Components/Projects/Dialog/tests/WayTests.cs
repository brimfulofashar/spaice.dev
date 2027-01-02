using spaice.dev.App.Agents;
using spaice.dev.App.Base;
using spaice.dev.App.Model;
using spaice.dev.Projects;
using Avalonia.Controls;
using Avalonia.Headless.XUnit;
using Xunit;

namespace spaice.dev.App.Tests;

/// <summary>What the user chooses for a project that is there already: to carry on as it is, to have features for new work, or to have it built the way spaice is.</summary>
public class WayTests
{
    private static void Open(AppHarness app, WayOfWork way)
    {
        app.Store.ProjectForms.BeginProjectForm("open");
        app.Store.ProjectForms.PickedFolder(app.Folder);
        app.Store.ProjectForms.SaveProjectForm();
        app.Wait(app.Store.ProjectForms.ChooseWay(way));
        app.Pump();
    }

    private static string Say(AppHarness app, string command)
    {
        var from = app.Store.CommandLog.Shell.Count;
        app.Wait(app.Store.PromptLine.Submit(command)!);
        app.Pump();
        return string.Join("\n", app.Store.CommandLog.Shell.Skip(from).Select(l => l.Text));
    }

    private static string Git(AppHarness app, params string[] args) => AppHarness.Git(app.Folder, ["-c", "user.name=Me", "-c", "user.email=me@example.invalid", .. args]).Trim();

    [AvaloniaFact]
    public void Carrying_on_as_it_is_records_tasks_on_the_projects_own_branch_and_makes_no_features()
    {
        using var app = new AppHarness(seed: false);
        Open(app, Ways.AsItIs);
        Assert.Null(app.Store.ProjectForms.PForm);   // nothing more to ask: there are no features to describe it for
        Assert.Equal("as-is", app.Project.Way);
        Assert.Equal(app.RootNode, app.Store.Data.U.Node);
        Assert.NotEmpty(app.Texts("Task"));
        Assert.Empty(app.Texts("Question"));
        app.Screenshot("as-it-is");

        app.Prompt("Add opening hours", () => app.Write("hours.html", "<p>8 to 6</p>\n"));
        var t = app.Store.Data.D.Tasks.Single();
        Assert.False(app.Store.TaskBook.IsQuestion(t));
        // One request, to do it: nothing was planned first.
        var request = Assert.Single(app.Agent.Requests);
        Assert.Equal((AgentMode.Edit, Ways.AsItIs.Rules), (request.Mode, request.Rules));
        Assert.Contains("on its branch main", request.System);
        Assert.DoesNotContain("feature", request.System!.Split('\n')[0]);
        app.Done(t.Id);
        Assert.Single(t.Recordings);
        Assert.Equal(["main"], app.Store.Solutions.Sol(app.Project.Id)!.Features().Select(f => f.Name));
        Assert.Contains("hours.html", Git(app, "ls-tree", "-r", "--name-only", "main"));
        Assert.Equal("Add opening hours", Git(app, "log", "-1", "--format=%s", "main"));

        // The next one starts with it, and works beside others as in any project.
        app.Store.Navigation.SelectNode(app.RootNode);
        app.Prompt("Say so on the page", () => app.Write("hours.html", app.Read("hours.html") + "<p>Closed on Sundays</p>\n"));
        app.Done(app.Store.Data.U.Task!);
        Assert.Contains("Closed on Sundays", Git(app, "show", "main:hours.html"));
        Assert.Contains("8 to 6", Git(app, "show", "main:hours.html"));
        Assert.Null(app.Store.FeatureMap.AheadOf(app.Project.Id));

        app.NewFeature("Hours");
        Assert.Equal(Ways.NoFeatures, app.Store.Notices.Problem?.Text);
        Assert.False(app.Store.Solutions.Sol(app.Project.Id)!.HasFeature("Hours"));
        Say(app, "/project plan");
        Assert.Equal(Ways.NoFeatures, app.Store.Notices.Problem?.Text);
        Assert.Contains(Ways.NoFeatures, Say(app, "/project start main"));
        app.Store.Navigation.SelectNode(app.RootNode);
        Assert.Contains("A hours.html", Say(app, "/log"));
    }

    [AvaloniaFact]
    public void Carrying_on_as_it_is_goes_on_with_the_branch_the_folder_is_on()
    {
        using var app = new AppHarness(seed: false);
        Git(app, "init", "--quiet", "--initial-branch=main");
        Git(app, "add", ".");
        Git(app, "commit", "--quiet", "-m", "A shop");
        Git(app, "switch", "--quiet", "-c", "develop");
        app.Write("about.html", "<p>About us</p>\n");
        Git(app, "add", ".");
        Git(app, "commit", "--quiet", "-m", "Add an about page");
        Open(app, Ways.AsItIs);

        Assert.Equal(Tree.NodeId(app.Project.Id, "develop"), app.Store.Data.U.Node);
        app.Prompt("Add opening hours", () => app.Write("hours.html", "<p>8 to 6</p>\n"));
        Assert.Contains("on its branch develop", app.Agent.Requests[^1].System);
        app.Done(app.Store.Data.U.Task!);
        Assert.Contains("hours.html", Git(app, "ls-tree", "-r", "--name-only", "develop"));
        Assert.DoesNotContain("hours.html", Git(app, "ls-tree", "-r", "--name-only", "main"));
    }

    [AvaloniaFact]
    public void Every_request_is_told_the_choice_also_after_it_changes()
    {
        using var app = new AppHarness();
        Assert.Equal(Ways.NewFeatures, Ways.Of(app.Project));
        Assert.All(app.Agent.Requests, r => Assert.Equal(Ways.NewFeatures.Rules, r.Rules));
        Assert.Contains(app.Agent.Requests, r => r.Schema is not null);   // describing files, too

        Assert.Contains("(•) new:", Say(app, "/project way"));
        Say(app, "/project way sideways");   // lists them
        Assert.Equal("new", app.Project.Way);
        Say(app, "/project way spaice");
        Assert.Contains("Rebuild it the way spaice is built", Say(app, "/project"));

        var from = app.Agent.Requests.Count;
        app.Store.Navigation.SelectNode(app.BannerNode);
        app.Prompt("Make it blue", () => app.Write("css/banner.css", ".banner { background: blue; }\n"));
        app.Prompt("Darker", () => app.Write("css/banner.css", ".banner { background: navy; }\n"));   // a session that goes on
        app.Done(app.Store.Data.U.Task!);
        app.Store.Navigation.SelectNode(app.RootNode);
        app.Wait(app.Store.Prompts.Send("What is this project?"));
        app.Store.ProjectForms.BeginProjectForm("plan");
        app.Store.ProjectForms.PForm!.Description = "A bakery.";
        app.Wait(app.Store.Mapping.PlanFeatures());
        app.Store.ProjectForms.CancelProjectForm();
        Assert.True(app.Agent.Requests.Count >= from + 5);
        Assert.All(app.Agent.Requests.Skip(from), r => Assert.Equal(Ways.LikeSpaice.Rules, r.Rules));
        foreach (var principle in new[] { "KISS", "DRY", "SOLID", "YAGNI", "Loose coupling", "One feature, one folder" }) Assert.Contains(principle, Ways.LikeSpaice.Rules);

        // It is kept with the project.
        app.Store.Data.Save();
        Assert.Contains("\"way\": \"spaice\"", File.ReadAllText(app.DataFile).Replace("\":\"", "\": \""));
    }

    [AvaloniaFact]
    public void The_settings_change_it_and_work_done_on_main_stays_work()
    {
        using var app = new AppHarness(seed: false);
        Open(app, Ways.AsItIs);
        app.Prompt("Add opening hours", () => app.Write("hours.html", "<p>8 to 6</p>\n"));
        var t = app.Store.Data.D.Tasks.Single();
        app.Done(t.Id);

        app.Store.ProjectForms.BeginProjectForm("settings");
        app.Pump();
        var box = app.All<ComboBox>().Single(b => Avalonia.Automation.AutomationProperties.GetName(b) == "How it is worked on");
        Assert.Equal(0, box.SelectedIndex);
        box.SelectedIndex = 1;
        app.Pump();
        Assert.NotEmpty(app.Texts(Ways.NewFeatures.About));
        app.Screenshot("way-settings");
        app.Store.ProjectDialogCommands.EchoProjectForm();
        app.Store.ProjectForms.SaveProjectForm();
        Assert.Equal("new", app.Project.Way);
        Assert.Contains(app.Store.CommandLog.Shell, l => l.Text == "/project way new");

        // main takes questions from now on, and features can start from what was done on it.
        Assert.False(app.Store.TaskBook.IsQuestion(t));
        Assert.True(app.Store.TaskBook.TakesQuestions(app.Store.Tree.Node(app.RootNode)!));
        Assert.True(app.Store.FeatureMap.AheadOf(app.Project.Id) is { CanMove: true, Commits: 1 });
        app.Wait(app.Store.FeatureEdits.StartFromMain(app.Project.Id));
        app.NewFeature("Hours");
        Assert.Contains("hours.html", Git(app, "ls-tree", "-r", "--name-only", "Hours"));
    }

    [AvaloniaFact]
    public void Opening_by_command_lists_the_choices_and_goes_on_with_the_one_that_is_named()
    {
        using var app = new AppHarness(seed: false);
        var said = Say(app, "/project open " + app.Folder);
        Assert.All(Ways.All, x => Assert.Contains($"{x.Id}: {x.Name}.", said));
        Assert.Contains("/project way <as-is | new | spaice>", Say(app, "/project"));
        Assert.Contains("Describe it: /project describe", Say(app, "/project way spaice"));
        Say(app, "/project back");
        Assert.Equal("way", app.Store.ProjectForms.PForm?.Step);
        Say(app, "/project way as-is");
        Assert.Equal("as-is", app.Project.Way);
    }

    [Fact]
    public void A_project_from_before_there_was_a_choice_goes_on_as_it_did()
        => Assert.Equal(Ways.NewFeatures, Ways.Of(new Project { Id = "p", Name = "p", Folder = "p" }));
}
