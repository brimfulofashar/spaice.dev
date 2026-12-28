using AIWorkspace.App.Services;
using Avalonia.Headless.XUnit;
using Xunit;

namespace AIWorkspace.App.Tests;

/// <summary>How features, main and releases lie in git: top-level features on r0, sub-features on their parent, releases on main.</summary>
public class BranchingTests
{
    static string Rev(string dir, string name) => AppHarness.Git(dir, "rev-parse", "--verify", "--quiet", name).Trim();

    static string Files(string dir, string commit) => AppHarness.Git(dir, "ls-tree", "-r", "--name-only", commit);

    static void Release(AppHarness app, string name, params string[] nodes)
    {
        app.Store.ClearChecks();
        foreach (var n in nodes) app.Store.ToggleCheck(n);
        app.Store.BeginRelease();
        app.Wait(app.Store.Release(name));
    }

    [AvaloniaFact]
    public void Top_level_features_start_at_r0_whatever_was_released_and_sub_features_at_their_parent()
    {
        using var app = new AppHarness();
        var r0 = Rev(app.Folder, "r0^{commit}");
        Assert.Equal(r0, Rev(app.Folder, "main"));
        Release(app, "v1.0", app.BannerNode);
        Assert.True(app.Store.Problem is { Good: true }, app.Store.Problem?.Text);
        Assert.Equal(Rev(app.Folder, "v1.0^{commit}"), Rev(app.Folder, "main"));

        app.NewFeature("Checkout", app.RootNode);
        Assert.Equal(r0, Rev(app.Folder, "Checkout"));
        app.NewFeature("Close", app.BannerNode);
        Assert.Equal(Rev(app.Folder, "Banner"), Rev(app.Folder, "Banner+Close"));

        // In the tree both show under main, by their own paths.
        Assert.Equal(["Banner", "Checkout"], app.Store.Kids(app.RootNode).Select(n => n.Feature));
        Assert.Equal(["Banner/Close"], app.Store.Kids(app.BannerNode).Select(n => n.Feature));
    }

    [AvaloniaFact]
    public void A_sub_feature_is_released_with_its_parent()
    {
        using var app = new AppHarness();
        app.NewFeature("Close", app.BannerNode);
        var close = WorkspaceStore.NodeId(app.Project.Id, "Banner/Close");
        app.Prompt("A round button", () => app.Write("css/close.css", ".close { border-radius: 50%; }\n"));
        app.Done(app.Store.U.Task!);
        app.Store.ToggleCheck(close);
        Assert.Equal(["Banner"], app.Store.Selection(app.Project.Id).Uses);
        app.Store.BeginRelease();
        app.Wait(app.Store.Release("v1.0"));
        Assert.True(app.Store.Problem is { Good: true }, app.Store.Problem?.Text);
        Assert.Contains("css/banner.css", Files(app.Folder, "main"));
        Assert.Contains("css/close.css", Files(app.Folder, "main"));
    }

    [AvaloniaFact]
    public void Main_takes_no_tasks_and_edits_made_there_go_along_to_the_first_feature()
    {
        using var app = new AppHarness(seed: false);
        app.OpenProject();
        Assert.Equal("main", app.Store.Sol(app.Project.Id)!.Head);
        app.Store.SelectNode(app.RootNode);
        app.Pump();
        Assert.Contains("only holds the releases", app.Store.PromptBlocked());
        Assert.NotEmpty(app.Texts("Pick a feature to start a task in it"));
        Assert.DoesNotContain(app.All<Avalonia.Controls.TextBlock>(), t => t.Text?.Contains("a task in main") == true);
        Assert.Null(app.Store.Start("Add a page"));
        Assert.Contains("only holds the releases", app.Store.Problem?.Text);
        Assert.Empty(app.Store.D.Tasks);

        app.Write("notes.txt", "written by hand\n");
        app.NewFeature("Notes", app.RootNode);
        app.Prompt("Tidy the notes", () => app.Write("notes.txt", "tidied\n"));
        Assert.Equal("Notes", app.Store.Sol(app.Project.Id)!.Head);
        app.Done(app.Store.U.Task!);
        Assert.Contains("notes.txt", Files(app.Folder, "Notes"));
        Assert.DoesNotContain("notes.txt", Files(app.Folder, "main"));
        Assert.Equal("", AppHarness.Git(app.Folder, "status", "--porcelain").Trim());
    }

    [AvaloniaFact]
    public void Releasing_while_the_folder_is_on_main_leaves_it_on_the_new_release()
    {
        using var app = new AppHarness();
        var s = app.Store.Sol(app.Project.Id)!;
        s.Switch("main");
        Release(app, "v1.0", app.BannerNode);
        Assert.True(app.Store.Problem is { Good: true }, app.Store.Problem?.Text);
        Assert.Equal("main", s.Head);
        Assert.False(s.IsDirty);
        Assert.Contains("banner", app.Read("index.html"));
        Assert.Equal("", AppHarness.Git(app.Folder, "status", "--porcelain").Trim());
        Assert.Empty(s.Feature("main")!.Changes);   // main got no work of its own
    }

    [AvaloniaFact]
    public void Commits_made_on_main_by_hand_are_kept_as_a_feature_when_a_release_takes_their_place()
    {
        using var app = new AppHarness();
        var s = app.Store.Sol(app.Project.Id)!;
        s.Switch("main");
        app.Write("stray.txt", "by hand\n");
        AppHarness.Git(app.Folder, "add", "stray.txt");
        AppHarness.Git(app.Folder, "-c", "user.name=Me", "-c", "user.email=me@example.invalid", "commit", "--quiet", "-m", "By hand");
        s.Touch();
        Release(app, "v1.0", app.BannerNode);
        Assert.True(app.Store.Problem is { Good: true }, app.Store.Problem?.Text);
        Assert.Contains("kept in /main-before-v1.0", app.Store.Problem!.Text);
        Assert.DoesNotContain("stray.txt", Files(app.Folder, "main"));
        Assert.Contains("stray.txt", Files(app.Folder, "main-before-v1.0"));
        Assert.True(s.HasFeature("main-before-v1.0"));
    }

    [AvaloniaFact]
    public void Two_features_that_change_the_same_thing_show_before_the_release_and_stop_it()
    {
        using var app = new AppHarness();
        foreach (var (name, word) in new[] { ("Loud", "WELCOME"), ("Calm", "welcome") })
        {
            app.NewFeature(name, app.RootNode);
            app.Prompt("Heading, " + name, () => app.Write("js/app.js", $"function start() {{\n  console.log('{word}');\n}}\n\nstart();\n"));
            app.Done(app.Store.U.Task!);
        }
        app.Store.ClearChecks();
        app.Store.ToggleCheck(WorkspaceStore.NodeId(app.Project.Id, "Loud"));
        app.Store.ToggleCheck(WorkspaceStore.NodeId(app.Project.Id, "Calm"));
        app.Store.BeginRelease();
        app.Wait(System.Threading.Tasks.Task.Run(() => { while (app.Store.RForm is { Trial: null, Problem: null }) Thread.Sleep(5); }));
        app.Pump();
        var trial = app.Store.RForm!.Trial!;
        Assert.Contains("js/app.js", Assert.Single(trial.Conflicts));
        Assert.Contains("/Loud", trial.Conflicts[0]);
        Assert.Contains("/Calm", trial.Conflicts[0]);
        Assert.NotEmpty(app.Texts("It can't be released yet. Two features changed the same thing: change it in one of them, or untick one."));
        app.Screenshot("33-conflict");

        var main = Rev(app.Folder, "main");
        app.Wait(app.Store.Release("v1.0"));
        Assert.StartsWith("Not released:", app.Store.Problem?.Text);
        Assert.Equal(main, Rev(app.Folder, "main"));
        Assert.False(app.Store.Sol(app.Project.Id)!.HasRelease("v1.0"));
    }

    [AvaloniaFact]
    public void A_clone_has_the_features_their_links_and_the_releases_and_goes_on_from_r0()
    {
        using var app = new AppHarness(remote: true);
        app.NewFeature("Checkout", app.RootNode);
        app.Store.Sol(app.Project.Id)!.Link("Checkout", ["Banner"]);
        app.Prompt("Pay by card", () => app.Write("pay.html", "<form></form>\n"));
        app.Done(app.Store.U.Task!);
        Release(app, "v1.0", WorkspaceStore.NodeId(app.Project.Id, "Checkout"));
        Assert.True(app.Store.Problem is { Good: true }, app.Store.Problem?.Text);

        var folder = Path.Combine(Path.GetDirectoryName(app.Folder)!, "clone");
        var s = Solution.Clone(app.Remote!, folder);
        Assert.Equal(["Banner", "Checkout", "main"], s.Features().Select(f => f.Name).Order(StringComparer.Ordinal));
        Assert.All(s.Features(), f => Assert.False(f.Remote));
        Assert.Equal(["v1.0", "r0"], s.Releases().Select(r => r.Name));
        Assert.Equal(["Banner"], s.UsesOf()["Checkout"]);
        Assert.True(s.IsPushed("Checkout"));
        Assert.Equal("main", s.Head);
        s.NewFeature("Hours");
        Assert.Equal(Rev(folder, "r0^{commit}"), Rev(folder, "Hours"));

        // Opened as a project, what was recorded elsewhere shows as done and pushed tasks.
        var store = new WorkspaceStore(Path.Combine(Path.GetDirectoryName(app.Folder)!, "second.json"), app.Agent);
        store.BeginProjectForm("open");
        store.PForm!.Folder = folder;
        store.SaveProjectForm();
        Assert.Null(store.PForm);
        var pay = Assert.Single(store.D.Tasks, t => t.Title == "Pay by card");
        Assert.True(pay.Done && pay.Recordings.All(r => r.Pushed));
        Assert.Equal(app.Remote, store.D.Projects.Single().Remote);
    }

    [AvaloniaFact]
    public void Opening_a_git_repository_starts_at_its_main_and_leaves_earlier_ChangeGraph_data_out()
    {
        using var app = new AppHarness(seed: false);
        void Git(params string[] a) => AppHarness.Git(app.Folder, ["-c", "user.name=Me", "-c", "user.email=me@example.invalid", .. a]);
        Git("init", "--quiet", "--initial-branch=main");
        Git("add", ".");
        Git("commit", "--quiet", "-m", "First");
        app.Write("second.txt", "2\n");
        Git("add", ".");
        Git("commit", "--quiet", "-m", "Second");
        Git("switch", "--quiet", "-c", "ahead");
        app.Write("third.txt", "3\n");
        Git("add", ".");
        Git("commit", "--quiet", "-m", "Third");
        app.Write(".cg/HEAD", "main\n");

        app.OpenProject();
        var s = app.Store.Sol(app.Project.Id)!;
        Assert.Equal(Rev(app.Folder, "main"), Rev(app.Folder, "r0^{commit}"));
        Assert.Equal("Second", AppHarness.Git(app.Folder, "log", "-1", "--format=%s", "r0").Trim());
        Assert.Equal(["ahead", "main"], s.Features().Select(f => f.Name).Order(StringComparer.Ordinal));
        Assert.False(s.IsDirty);                                       // .cg isn't taken for an edit
        Assert.True(File.Exists(Path.Combine(app.Folder, ".cg", "HEAD")));   // and it is left alone
        Assert.False(File.Exists(Path.Combine(app.Folder, ".gitignore")));

        // A project with only the earlier data says so.
        var old = Path.Combine(Path.GetDirectoryName(app.Folder)!, "old");
        Directory.CreateDirectory(Path.Combine(old, ".cg"));
        app.Project.Folder = old;
        app.Store.Commit();
        var again = new WorkspaceStore(app.DataFile, app.Agent);
        Assert.Contains("made with an earlier ChangeGraph", again.ProjectProblem(again.D.Projects.Single().Id));
    }

    [AvaloniaFact]
    public void Renaming_or_deleting_a_published_feature_doesnt_bring_its_old_name_back()
    {
        using var app = new AppHarness(remote: true);
        app.Store.ToggleCheck(app.BannerNode);
        app.Store.AskPublish();
        app.Store.Answer(true);
        app.WaitIdle();
        Assert.True(app.Store.Problem is { Good: true }, app.Store.Problem?.Text);
        app.Store.SelectNode(app.BannerNode);
        app.Store.BeginEdit(new InlineEdit('n', false, app.BannerNode));
        app.Store.CommitEdit("Promo");
        var s = app.Store.Sol(app.Project.Id)!;
        Assert.Equal(["Promo", "main"], s.Features().Select(f => f.Name).Order(StringComparer.Ordinal));

        app.Store.ClearChecks();
        app.Store.ToggleCheck(WorkspaceStore.NodeId(app.Project.Id, "Promo"));
        app.Store.AskPublish();
        app.Store.Answer(true);
        app.WaitIdle();
        app.Store.SelectNode(WorkspaceStore.NodeId(app.Project.Id, "Promo"));
        app.Store.AskDeleteNode();
        Assert.Contains("Its branch on GitHub stays there.", app.Store.Confirm!.Text);
        app.Store.Answer(true);
        Assert.Equal(["main"], s.Features().Select(f => f.Name));
        Assert.Contains("Promo", AppHarness.Git(app.Remote!, "branch", "--list"));
    }

    [AvaloniaFact]
    public void Feature_names_that_git_cant_keep_apart_are_refused()
    {
        using var app = new AppHarness();
        app.NewFeature("banner", app.RootNode);
        Assert.Contains("There is a feature /Banner already", app.Store.Problem?.Text);
        app.NewFeature("Latest", app.RootNode);
        Assert.Contains("can't be called Latest", app.Store.Problem?.Text);
    }
}
