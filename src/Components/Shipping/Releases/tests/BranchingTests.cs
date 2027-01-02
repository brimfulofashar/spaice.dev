using spaice.dev.App.Model;
using spaice.dev.App.Base;
using spaice.dev.App.Frame;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Headless.XUnit;
using Xunit;

namespace spaice.dev.App.Tests;

/// <summary>How features, main and releases lie in git: top-level features on r0, sub-features on their parent, releases on main.</summary>
public class BranchingTests
{
    static string Rev(string dir, string name) => AppHarness.Git(dir, "rev-parse", "--verify", "--quiet", name).Trim();

    static string Files(string dir, string commit) => AppHarness.Git(dir, "ls-tree", "-r", "--name-only", commit);

    static void Release(AppHarness app, string name, params string[] nodes)
    {
        app.Store.Picks.Clear();
        foreach (var n in nodes) app.Store.Picks.ToggleCheck(n);
        app.Store.Releases.BeginRelease();
        app.Wait(app.Store.Releases.Release(name));
    }

    [AvaloniaFact]
    public void Top_level_features_start_at_r0_whatever_was_released_and_sub_features_at_their_parent()
    {
        using var app = new AppHarness();
        var r0 = Rev(app.Folder, "r0^{commit}");
        Assert.Equal(r0, Rev(app.Folder, "main"));
        Release(app, "v1.0", app.BannerNode);
        Assert.True(app.Store.Notices.Problem is { Good: true }, app.Store.Notices.Problem?.Text);
        Assert.Equal(Rev(app.Folder, "v1.0^{commit}"), Rev(app.Folder, "main"));

        app.NewFeature("Checkout", app.RootNode);
        Assert.Equal(r0, Rev(app.Folder, "Checkout"));
        app.NewFeature("Close", app.BannerNode);
        Assert.Equal(Rev(app.Folder, "Banner"), Rev(app.Folder, "Banner+Close"));

        // In the tree both show under main, by their own paths.
        Assert.Equal(["Banner", "Checkout"], app.Store.Tree.Kids(app.RootNode).Select(n => n.Feature));
        Assert.Equal(["Banner/Close"], app.Store.Tree.Kids(app.BannerNode).Select(n => n.Feature));
    }

    [AvaloniaFact]
    public void A_sub_feature_is_released_with_its_parent()
    {
        using var app = new AppHarness();
        app.NewFeature("Close", app.BannerNode);
        var close = Tree.NodeId(app.Project.Id, "Banner/Close");
        app.Prompt("A round button", () => app.Write("css/close.css", ".close { border-radius: 50%; }\n"));
        app.Done(app.Store.Data.U.Task!);
        app.Store.Picks.ToggleCheck(close);
        Assert.Equal(["Banner"], app.Store.Picks.Selection(app.Project.Id).Uses);
        app.Store.Releases.BeginRelease();
        app.Wait(app.Store.Releases.Release("v1.0"));
        Assert.True(app.Store.Notices.Problem is { Good: true }, app.Store.Notices.Problem?.Text);
        Assert.Contains("css/banner.css", Files(app.Folder, "main"));
        Assert.Contains("css/close.css", Files(app.Folder, "main"));
    }

    [AvaloniaFact]
    public void Main_takes_only_questions_and_edits_made_there_go_along_to_the_first_feature()
    {
        using var app = new AppHarness(seed: false);
        app.OpenProject();
        Assert.Equal("main", app.Store.Solutions.Sol(app.Project.Id)!.Head);
        app.Store.Navigation.SelectNode(app.RootNode);
        app.Pump();
        Assert.Null(app.Store.PromptLine.PromptBlocked());
        Assert.Equal("Ask about the project…", app.Prompt()!.PlaceholderText);
        Assert.DoesNotContain(app.All<Avalonia.Controls.TextBlock>(), t => t.Text?.Contains("a task in main") == true);

        app.Write("notes.txt", "written by hand\n");
        app.NewFeature("Notes", app.RootNode);
        app.Prompt("Tidy the notes", () => app.Write("notes.txt", "tidied\n"));
        Assert.False(File.Exists(Path.Combine(app.Folder, "notes.txt")));   // it went to the task's folder
        app.Done(app.Store.Data.U.Task!);
        Assert.Equal("Notes", app.Store.Solutions.Sol(app.Project.Id)!.Head);
        Assert.Contains("notes.txt", Files(app.Folder, "Notes"));
        Assert.DoesNotContain("notes.txt", Files(app.Folder, "main"));
        Assert.Equal("", AppHarness.Git(app.Folder, "status", "--porcelain").Trim());
    }

    [AvaloniaFact]
    public void Releasing_while_the_folder_is_on_main_leaves_it_on_the_new_release()
    {
        using var app = new AppHarness();
        var s = app.Store.Solutions.Sol(app.Project.Id)!;
        s.Switch("main");
        Release(app, "v1.0", app.BannerNode);
        Assert.True(app.Store.Notices.Problem is { Good: true }, app.Store.Notices.Problem?.Text);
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
        var s = app.Store.Solutions.Sol(app.Project.Id)!;
        s.Switch("main");
        app.Write("stray.txt", "by hand\n");
        AppHarness.Git(app.Folder, "add", "stray.txt");
        AppHarness.Git(app.Folder, "-c", "user.name=Me", "-c", "user.email=me@example.invalid", "commit", "--quiet", "-m", "By hand");
        s.Touch();
        Release(app, "v1.0", app.BannerNode);
        Assert.True(app.Store.Notices.Problem is { Good: true }, app.Store.Notices.Problem?.Text);
        Assert.Contains("kept in /main-before-v1.0", app.Store.Notices.Problem!.Text);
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
            app.Done(app.Store.Data.U.Task!);
        }
        app.Store.Picks.Clear();
        app.Store.Picks.ToggleCheck(Tree.NodeId(app.Project.Id, "Loud"));
        app.Store.Picks.ToggleCheck(Tree.NodeId(app.Project.Id, "Calm"));
        app.Store.Releases.BeginRelease();
        app.Wait(System.Threading.Tasks.Task.Run(() => { while (app.Store.Releases.RForm is { Trial: null, Problem: null }) Thread.Sleep(5); }));
        app.Pump();
        var trial = app.Store.Releases.RForm!.Trial!;
        Assert.Contains("js/app.js", Assert.Single(trial.Conflicts));
        Assert.Contains("/Loud", trial.Conflicts[0]);
        Assert.Contains("/Calm", trial.Conflicts[0]);
        Assert.NotEmpty(app.Texts("It can't be released yet. Two features changed the same thing: change it in one of them, or untick one."));
        app.Screenshot("33-conflict");

        var main = Rev(app.Folder, "main");
        app.Wait(app.Store.Releases.Release("v1.0"));
        Assert.StartsWith("Not released:", app.Store.Notices.Problem?.Text);
        Assert.Equal(main, Rev(app.Folder, "main"));
        Assert.False(app.Store.Solutions.Sol(app.Project.Id)!.HasRelease("v1.0"));
    }

    [AvaloniaFact]
    public void A_release_built_on_an_earlier_one_keeps_what_that_has()
    {
        using var app = new AppHarness();
        app.NewFeature("Checkout", app.RootNode);
        app.Prompt("Pay by card", () => app.Write("pay.html", "<form></form>\n"));
        app.Done(app.Store.Data.U.Task!);
        app.Store.Picks.ToggleCheck(app.BannerNode);
        app.Store.Releases.BeginRelease();
        app.Pump();
        Assert.DoesNotContain(app.All<ComboBox>(), c => AutomationProperties.GetName(c) == "Build on");   // only the original code yet
        app.Wait(app.Store.Releases.Release("v1.0"));

        // The box starts at the original code; picking v1.0 puts it together again and says what stays.
        app.Store.Picks.Clear();
        app.Store.Picks.ToggleCheck(Tree.NodeId(app.Project.Id, "Checkout"));
        app.Store.Releases.BeginRelease();
        Trial(app);
        var fresh = app.Store.Releases.RForm!.Trial!.Files;
        var box = app.All<ComboBox>().Single(c => AutomationProperties.GetName(c) == "Build on");
        Assert.Equal(["r0, the original code", "v1.0"], box.Items.Select(i => i!.ToString()));
        Assert.Equal(0, box.SelectedIndex);
        box.SelectedIndex = 1;
        app.Pump();
        Assert.Equal("v1.0", app.Store.Releases.RForm!.On);
        Trial(app);
        Assert.Equal(fresh + 2, app.Store.Releases.RForm!.Trial!.Files);   // css/banner.css and js/banner.js
        Assert.NotEmpty(app.Texts("Keeps everything in v1.0, ticked or not: /Banner."));
        app.Screenshot("34-build-on");
        app.Wait(app.Store.Releases.Release("v1.1"));
        Assert.True(app.Store.Notices.Problem is { Good: true }, app.Store.Notices.Problem?.Text);
        Assert.Contains("/Checkout on v1.0, with everything v1.0 has.", app.Store.Notices.Problem!.Text);
        Assert.Contains("css/banner.css", Files(app.Folder, "main"));
        Assert.Contains("pay.html", Files(app.Folder, "main"));
        Assert.Equal(Rev(app.Folder, "v1.0^{commit}"), Rev(app.Folder, "main^"));
        Assert.Equal(["Banner", "Checkout"], app.Store.Solutions.Sol(app.Project.Id)!.Holds("v1.1"));

        // The next one is on the original code again, unless it is told otherwise.
        app.Store.Releases.BeginRelease();
        Assert.Null(app.Store.Releases.RForm!.On);
        app.Wait(app.Store.Releases.Release("v2.0"));
        Assert.True(app.Store.Notices.Problem is { Good: true }, app.Store.Notices.Problem?.Text);
        Assert.DoesNotContain("css/banner.css", Files(app.Folder, "main"));

        // On an older one than the latest: main still goes forward, and nothing of the latest comes along.
        app.Store.Picks.Clear();
        app.Store.Picks.ToggleCheck(app.BannerNode);
        app.Store.Releases.BeginRelease("v1.0");
        Trial(app);
        Assert.Contains("/Banner adds nothing: v1.0 has all of it", app.Store.Releases.RForm!.Trial!.Warnings);
        app.Wait(app.Store.Releases.Release("v1.0.1"));
        Assert.True(app.Store.Notices.Problem is { Good: true }, app.Store.Notices.Problem?.Text);
        Assert.Contains("css/banner.css", Files(app.Folder, "main"));
        Assert.DoesNotContain("pay.html", Files(app.Folder, "main"));
        AppHarness.Git(app.Folder, "merge-base", "--is-ancestor", "v2.0", "main");
        Assert.Equal(Rev(app.Folder, "v1.0.1^{commit}"), Rev(app.Folder, "main"));
    }

    [AvaloniaFact]
    public void The_release_command_takes_the_release_to_build_on()
    {
        using var app = new AppHarness();
        app.NewFeature("Checkout", app.RootNode);
        app.Prompt("Pay by card", () => app.Write("pay.html", "<form></form>\n"));
        app.Done(app.Store.Data.U.Task!);
        Release(app, "v1.0", app.BannerNode);
        app.Store.Picks.Clear();
        app.Store.Picks.ToggleCheck(Tree.NodeId(app.Project.Id, "Checkout"));
        var s = app.Store.Solutions.Sol(app.Project.Id)!;

        Assert.Equal(["/release v1.1 on v1.0", "/release v1.1 on r0"], app.Store.Completion.Suggest("/release v1.1 ").Select(x => x.Insert));
        app.Wait(app.Store.PromptLine.Submit("/release v1.1 on v9")!);
        app.Wait(app.Store.PromptLine.Submit("/release v1.1 on")!);
        Assert.False(s.HasRelease("v1.1"));
        Assert.False(s.HasRelease("v1.1 on"));

        app.Wait(app.Store.PromptLine.Submit("/release v1.1 --on V1.0")!);
        Assert.True(app.Store.Notices.Problem is { Good: true }, app.Store.Notices.Problem?.Text);
        Assert.Contains("css/banner.css", Files(app.Folder, "v1.1"));
        Assert.Contains("pay.html", Files(app.Folder, "v1.1"));

        app.Wait(app.Store.PromptLine.Submit("/release v2.0 on r0")!);
        Assert.Contains("on the original code", app.Store.Notices.Problem!.Text);
        Assert.DoesNotContain("css/banner.css", Files(app.Folder, "v2.0"));
    }

    [AvaloniaFact]
    public void A_release_names_the_features_that_could_be_in_it_and_are_not()
    {
        using var app = new AppHarness();
        var s = app.Store.Solutions.Sol(app.Project.Id)!;
        foreach (var (feature, file) in new[] { ("Checkout", "pay.html"), ("Tips", "tips.html"), ("Hours", "hours.html") })
        {
            app.NewFeature(feature, app.RootNode);
            app.Prompt("Add " + file, () => app.Write(file, "<p></p>\n"));
            app.Done(app.Store.Data.U.Task!);
        }
        s.Link("Checkout", ["Banner"]);
        s.Link("Tips", ["Checkout"]);

        // /Hours has nothing to do with the banner, and /Tips needs more than that.
        app.Store.Picks.ToggleCheck(app.BannerNode);
        app.Store.Releases.BeginRelease(null);
        Trial(app);
        Assert.Equal(["Checkout"], app.Store.Releases.RForm!.Trial!.LeftOut);
        app.Screenshot("91-release-left-out");
        app.Wait(app.Store.Releases.Release("v1.0"));
        Assert.EndsWith("Left out, though all it builds on is in it: /Checkout.", app.Store.Notices.Problem!.Text.Replace(" No GitHub repository is set, so it stays in this folder.", ""));

        Release(app, "v2.0", app.BannerNode, Tree.NodeId(app.Project.Id, "Tips"));
        Assert.DoesNotContain("Left out", app.Store.Notices.Problem!.Text);
    }

    static void Trial(AppHarness app)
    {
        app.Wait(System.Threading.Tasks.Task.Run(() => { while (app.Store.Releases.RForm is { Trial: null, Problem: null }) Thread.Sleep(5); }));
        app.Pump();
    }

    [AvaloniaFact]
    public void A_clone_has_the_features_their_links_and_the_releases_and_goes_on_from_r0()
    {
        using var app = new AppHarness(remote: true);
        app.NewFeature("Checkout", app.RootNode);
        app.Store.Solutions.Sol(app.Project.Id)!.Link("Checkout", ["Banner"]);
        app.Prompt("Pay by card", () => app.Write("pay.html", "<form></form>\n"));
        app.Done(app.Store.Data.U.Task!);
        Release(app, "v1.0", Tree.NodeId(app.Project.Id, "Checkout"));
        Assert.True(app.Store.Notices.Problem is { Good: true }, app.Store.Notices.Problem?.Text);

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
        var store = new Parts(Path.Combine(Path.GetDirectoryName(app.Folder)!, "second.json"), app.Agent);
        store.ProjectForms.BeginProjectForm("open");
        store.ProjectForms.PForm!.Folder = folder;
        store.ProjectForms.SaveProjectForm();
        store.ProjectForms.ChooseWay(Ways.NewFeatures);
        Assert.Null(store.ProjectForms.PForm);
        var pay = Assert.Single(store.Data.D.Tasks, t => t.Title == "Pay by card");
        Assert.True(pay.Done && pay.Recordings.All(r => r.Pushed));
        Assert.Equal(app.Remote, store.Data.D.Projects.Single().Remote);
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
        var s = app.Store.Solutions.Sol(app.Project.Id)!;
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
        app.Store.Data.Commit();
        var again = new Parts(app.DataFile, app.Agent);
        Assert.Contains("made with an earlier ChangeGraph", again.Solutions.ProjectProblem(again.Data.D.Projects.Single().Id));
    }

    [AvaloniaFact]
    public void Renaming_or_deleting_a_published_feature_doesnt_bring_its_old_name_back()
    {
        using var app = new AppHarness(remote: true);
        app.Store.Picks.ToggleCheck(app.BannerNode);
        app.Store.Publishing.AskPublish();
        app.Store.Notices.Answer(true);
        app.WaitIdle();
        Assert.True(app.Store.Notices.Problem is { Good: true }, app.Store.Notices.Problem?.Text);
        app.Store.Navigation.SelectNode(app.BannerNode);
        app.Store.InlineNames.BeginEdit(new InlineEdit('n', false, app.BannerNode));
        app.Store.InlineNames.CommitEdit("Promo");
        var s = app.Store.Solutions.Sol(app.Project.Id)!;
        Assert.Equal(["Promo", "main"], s.Features().Select(f => f.Name).Order(StringComparer.Ordinal));

        app.Store.Picks.Clear();
        app.Store.Picks.ToggleCheck(Tree.NodeId(app.Project.Id, "Promo"));
        app.Store.Publishing.AskPublish();
        app.Store.Notices.Answer(true);
        app.WaitIdle();
        app.Store.Navigation.SelectNode(Tree.NodeId(app.Project.Id, "Promo"));
        app.Store.FeatureEdits.AskDeleteNode();
        Assert.Contains("Its branch on GitHub stays there.", app.Store.Notices.Confirm!.Text);
        app.Store.Notices.Answer(true);
        Assert.Equal(["main"], s.Features().Select(f => f.Name));
        Assert.Contains("Promo", AppHarness.Git(app.Remote!, "branch", "--list"));
    }

    [AvaloniaFact]
    public void Feature_names_that_git_cant_keep_apart_are_refused()
    {
        using var app = new AppHarness();
        app.NewFeature("banner", app.RootNode);
        Assert.Contains("There is a feature /Banner already", app.Store.Notices.Problem?.Text);
        app.NewFeature("Latest", app.RootNode);
        Assert.Contains("can't be called Latest", app.Store.Notices.Problem?.Text);
    }

    [AvaloniaFact]
    public void Features_that_change_the_same_page_are_not_linked_by_what_the_other_added()
    {
        using var app = new AppHarness();
        List<string> UsedBy(string f) => app.Store.Solutions.Sol(app.Project.Id)!.UsesOf().GetValueOrDefault(f, []).ToList();
        void Do(string feature, string text, Action work)
        {
            app.Store.Navigation.SelectNode(Tree.NodeId(app.Project.Id, feature));
            app.Store.Navigation.ClearTask();
            app.Prompt(text, work);
            app.Done(app.Store.Data.U.Task!);
        }
        void Page(string find, string with) => app.Write("index.html", app.Read("index.html").Replace(find, with));

        app.NewFeature("Footer");
        Do("Footer", "Style the footer", () =>
        {
            app.Write("css/footer.css", "footer {\n  color: white;\n}\n");
            Page("</head>", "  <link rel=\"stylesheet\" href=\"css/footer.css\">\n</head>");
        });
        Do("Banner", "Round corners", () => app.Write("css/banner.css", app.Read("css/banner.css") + ".round {\n  border-radius: 8px;\n}\n"));
        Assert.DoesNotContain("footer.css", app.Read("index.html"));
        Assert.Empty(UsedBy("Banner"));

        // What its own page names is a use.
        Do("Banner", "Use the footer's style", () => Page("<body>", "<body>\n  <link rel=\"stylesheet\" href=\"css/footer.css\">"));
        Assert.Equal(["Footer"], UsedBy("Banner"));
    }
}
