using spaice.dev.App.Base;
using spaice.dev.App.Model;
using spaice.dev.Projects;
using Avalonia.Headless.XUnit;
using Xunit;

namespace spaice.dev.App.Tests;

/// <summary>Moving the code of a project that is there already into a folder for each feature.</summary>
public class ArrangingTests
{
    private const string Reply = "Moved both.\n\n```folders\n/Till: src/Till/\n/Bread: src/Bread/, docs/bread.md\n/Nowhere: x/\n```";

    /// <summary>A project that is to be built the way spaice is, with two features and their files.</summary>
    private static AppHarness Opened(bool files = true)
    {
        var app = new AppHarness(seed: false);
        app.Write("src/Bread.cs", "namespace Shop;\n\npublic class Bread;\n");
        app.Write("src/Till.cs", "namespace Shop;\n\npublic class Till;\n");
        app.Agent.Plan = files
            ? """{"features":[{"path":"Bread","purpose":"What is sold.","files":["src/Bread.cs"]},{"path":"Till","purpose":"Sells it.","files":["src/Till.cs"]}]}"""
            : """{"features":[{"path":"Bread","purpose":"What is sold."}]}""";
        var forms = app.Store.ProjectForms;
        forms.BeginProjectForm("open");
        forms.PickedFolder(app.Folder);
        forms.SaveProjectForm();
        app.Wait(forms.ChooseWay(Ways.LikeSpaice));
        forms.PForm!.Description = "A bakery.";
        app.Wait(app.Store.Mapping.PlanFeatures());
        app.Wait(forms.CreateProject(withPlan: true));
        app.Pump();
        return app;
    }

    private static string Id(AppHarness app, string feature) => Tree.NodeId(app.Project.Id, feature);

    private static Arranged State(AppHarness app) => app.Store.Arranging.StateOf(app.Project);

    private static void Move(AppHarness app, string reply = Reply)
    {
        app.Agent.Work = _ =>
        {
            app.Write("src/Bread/Bread.cs", app.Read("src/Bread.cs"));
            app.Write("src/Till/Till.cs", app.Read("src/Till.cs"));
            app.Delete("src/Bread.cs");
            app.Delete("src/Till.cs");
            return reply;
        };
        app.Store.Navigation.SelectNode(app.RootNode);
        app.Pump();
        app.Click(app.ButtonWithText("Move the code"));
        app.WaitForAgent();
    }

    [AvaloniaFact]
    public void The_code_is_moved_in_one_task_on_main_and_the_features_start_from_it()
    {
        using var app = Opened();
        Assert.Equal(Arranged.Open, State(app));
        app.Store.Navigation.SelectNode(app.RootNode);
        app.Pump();
        app.Screenshot("arranging");

        // Work in a feature would be in the way, so it waits. Questions don't.
        app.Store.Navigation.SelectNode(Id(app, "Till"));
        Assert.Null(app.Store.Prompts.Start("Add a receipt"));
        Assert.Contains("First decide on main", app.Store.Notices.Problem?.Text);
        app.Store.Notices.SolveProblem();
        Assert.Equal(app.RootNode, app.Store.Data.U.Node);
        app.Wait(app.Store.Prompts.Send("What is this?"));
        Assert.Equal(Arranged.Open, State(app));

        Move(app);
        var t = app.Store.TaskBook.Task(app.Project.Arranged)!;
        Assert.Equal((app.RootNode, true, false), (t.Node, t.Works, app.Store.TaskBook.IsQuestion(t)));
        var request = app.Agent.Prompts[^1];
        Assert.Contains("stays exactly as it is", request.Prompt);
        Assert.Contains("- /Till: Sells it. Files: src/Till.cs", request.System);
        Assert.Equal(Ways.LikeSpaice.Rules, request.Rules);
        Assert.Equal(Arranged.Moving, State(app));
        app.Store.Navigation.SelectNode(Id(app, "Till"));
        Assert.Null(app.Store.Prompts.Start("Add a receipt"));
        Assert.Contains("is being moved", app.Store.Notices.Problem?.Text);

        app.Done(t.Id);
        Assert.Equal(Arranged.Settled, State(app));
        var s = app.Store.Solutions.Sol(app.Project.Id)!;
        Assert.Equal("r1", s.StartName);
        Assert.Equal(["src/Till/"], app.Project.Files["Till"]);
        Assert.Equal(["src/Bread/", "docs/bread.md"], app.Project.Files["Bread"]);
        Assert.False(app.Project.Files.ContainsKey("Nowhere"));
        Assert.Equal(["src/Till/Till.cs"], app.Store.FeatureMap.FilesUnder(app.Store.Tree.Node(Id(app, "Till"))!).Select(f => f.Path));
        Assert.Contains("src/Till/Till.cs", AppHarness.Git(app.Folder, "ls-tree", "-r", "--name-only", "Till"));

        // From now on the features take work, and main only questions.
        app.Store.Navigation.SelectNode(Id(app, "Till"));
        app.Prompt("Add a receipt", () => app.Write("src/Till/Receipt.cs", "namespace Shop;\n\npublic class Receipt;\n"));
        app.Done(app.Store.Data.U.Task!);
        Assert.Contains("src/Till/Receipt.cs", s.OwnFiles("Till").Keys);
        Assert.True(app.Store.TaskBook.TakesQuestions(app.Store.Tree.Node(app.RootNode)!));
    }

    [AvaloniaFact]
    public void The_code_can_be_left_where_it_is()
    {
        using var app = Opened();
        app.Store.Navigation.SelectNode(app.RootNode);
        app.Pump();
        app.Click(app.ButtonWithText("Leave it where it is"));
        app.Pump();
        Assert.Equal(Arranged.Settled, State(app));
        Assert.Empty(app.Texts("Move the code"));
        app.Store.Navigation.SelectNode(Id(app, "Till"));
        app.Prompt("Add a receipt", () => app.Write("src/Till/Receipt.cs", "namespace Shop;\n\npublic class Receipt;\n"));
        Assert.Equal(Ways.LikeSpaice.Rules, app.Agent.Prompts[^1].Rules);
    }

    [AvaloniaFact]
    public void Rejecting_or_deleting_the_move_asks_again()
    {
        using var app = Opened();
        Move(app);
        app.Store.SubTasks.AskDeleteTask();
        app.Store.Notices.Answer(true);
        app.Pump();
        Assert.Null(app.Project.Arranged);
        Assert.Equal(Arranged.Open, State(app));
        Assert.Contains("src/Till.cs", app.Store.Solutions.Sol(app.Project.Id)!.StartFiles());
    }

    [AvaloniaFact]
    public void A_reply_without_the_folders_still_moves_the_start_and_says_what_is_missing()
    {
        using var app = Opened();
        Move(app, "Moved both.");
        app.Done(app.Project.Arranged!);
        Assert.Equal(Arranged.Settled, State(app));
        Assert.Equal("r1", app.Store.Solutions.Sol(app.Project.Id)!.StartName);
        Assert.Contains("didn't say which folders", app.Store.Notices.Problem?.Text);
    }

    [AvaloniaFact]
    public void Without_the_features_files_they_are_to_be_planned_first()
    {
        using var app = Opened(files: false);
        app.Store.Navigation.SelectNode(app.RootNode);
        app.Pump();
        Assert.Empty(app.Texts("Move the code"));
        Assert.NotEmpty(app.Texts("Leave it where it is"));
        app.Wait(app.Store.PromptLine.Submit("/arrange now")!);
        Assert.Equal(Arranging.Unmapped, app.Store.Notices.Problem?.Text);
    }

    [AvaloniaFact]
    public void There_is_nothing_to_move_in_other_projects_or_once_features_have_work()
    {
        using var app = new AppHarness();
        Assert.Equal(Arranged.Settled, State(app));
        app.Project.Way = Ways.LikeSpaice.Id;   // its features have work
        Assert.Equal(Arranged.Settled, State(app));
    }
}
