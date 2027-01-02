using spaice.dev.App.Base;
using spaice.dev.Shipping;
using Avalonia.Controls;
using Avalonia.Headless.XUnit;
using Xunit;

namespace spaice.dev.App.Tests;

/// <summary>Two people on one repository: the app is one of them, and <see cref="Ada"/> works in a clone of her own.</summary>
public class TeammatesTests
{
    /// <summary>A teammate, with a clone and a name of her own.</summary>
    private sealed class Ada
    {
        private readonly Solution _s;

        public Ada(AppHarness app)
        {
            Folder = Path.Combine(Path.GetDirectoryName(app.Folder)!, "ada");
            _s = Solution.Clone(app.Remote!, Folder);
            AppHarness.Git(Folder, "config", "user.name", "Ada");
            AppHarness.Git(Folder, "config", "user.email", "ada@example.invalid");
            _s = Solution.Open(Folder);
        }

        public string Folder { get; }

        public Solution Solution => _s;

        /// <summary>Records a file in a feature (made when it isn't there) as a task of hers.</summary>
        public void Record(string feature, string title, string path, string text)
        {
            if (!_s.HasFeature(feature)) _s.NewFeature(feature);
            _s.Change(r => r.Switch("/" + feature));
            Directory.CreateDirectory(Path.GetDirectoryName(Path.Combine(Folder, path))!);
            File.WriteAllText(Path.Combine(Folder, path), text);
            Assert.NotNull(_s.Record(new TaskNotes("t-" + title, null, title, false, false, false, feature, "Claude Code", "Claude Code", [], null, null), "What Ada's agent said."));
        }

        public void Push(params string[] features) => _s.Push(features);

        public void GetMain() => _s.Get(trunk: true);

        public void Release(string name, params string[] features)
        {
            _s.Release(name, features);
            _s.PublishRelease(name);
        }
    }

    /// <summary>The app with Banner on GitHub, and Ada's clone of that.</summary>
    private static (AppHarness App, Ada Ada) Two()
    {
        var app = new AppHarness(remote: true);
        app.Wait(app.Store.Publishing.PushTask(app.Banner.Id));
        Assert.False(app.Store.TaskBook.NotPushed(app.Banner), app.Banner.Messages[^1].Text);
        // It has just looked, so what the tests see is what they ask for.
        app.Wait(app.Store.App.Get<Teammates>().Get(app.Project, app.Store.Solutions.Sol(app.Project.Id)!));
        return (app, new Ada(app));
    }

    private static void Get(AppHarness app)
    {
        app.Store.Navigation.SelectNode(app.RootNode);
        app.Wait(app.Store.PromptLine.Submit("/get")!);
        app.WaitIdle();
    }

    private static string There(AppHarness app, params string[] args) => AppHarness.Git(app.Remote!, args).Trim();

    private static string Problem(AppHarness app) => app.Store.Notices.Problem?.Text ?? "";

    [AvaloniaFact]
    public void Get_brings_a_teammates_features_tasks_and_releases_and_sends_nothing()
    {
        var (app, ada) = Two();
        using var _ = app;
        ada.Record("Reviews", "Show the reviews", "reviews.html", "<p>Lovely bread</p>\n");
        ada.Push("Reviews");
        ada.Release("v1", "Banner", "Reviews");
        ada.Record("Banner", "Make the banner blue", "css/blue.css", ".banner { background: blue; }\n");
        ada.Push("Banner");
        var there = There(app, "for-each-ref");

        app.Store.Navigation.SelectNode(app.RootNode);
        app.Pump();
        app.Click(app.ButtonWithText("Get"));
        app.WaitIdle();

        Assert.Equal("From GitHub: release v1 by Ada; new /Reviews; more in /Banner.", Problem(app));
        Assert.True(app.Store.Notices.Problem!.Good);
        app.Screenshot("60-from-github");
        var s = app.Store.Solutions.Sol(app.Project.Id)!;
        Assert.True(s.HasFeature("Reviews"));
        Assert.True(s.HasRelease("v1"));
        Assert.Equal(There(app, "rev-parse", "main"), AppHarness.Git(app.Folder, "rev-parse", "main").Trim());   // main goes along with releases
        // Her tasks are there at once, and are on GitHub, as the app says.
        Assert.All(new[] { "Show the reviews", "Make the banner blue" }, title => Assert.False(app.Store.TaskBook.NotPushed(app.Store.Data.D.Tasks.Single(t => t.Title == title))));
        Assert.Equal(there, There(app, "for-each-ref"));

        Get(app);
        Assert.StartsWith("Nothing new on ", Problem(app));
    }

    [AvaloniaFact]
    public void A_push_into_a_feature_a_teammate_went_on_with_sends_the_work_of_both()
    {
        var (app, ada) = Two();
        using var _ = app;
        ada.Record("Banner", "Make the banner blue", "css/blue.css", ".banner { background: blue; }\n");
        ada.Push("Banner");
        app.Store.Navigation.SelectNode(app.BannerNode);
        app.Prompt("Round the banner's corners", () => app.Write("css/round.css", ".banner { border-radius: 4px; }\n"));
        var task = app.Store.Data.U.Task!;
        app.Done(task);

        app.Wait(app.Store.Publishing.PushTask(task));

        Assert.Null(app.Store.Notices.Problem);
        var files = There(app, "ls-tree", "-r", "--name-only", "Banner");
        Assert.Contains("css/blue.css", files);
        Assert.Contains("css/round.css", files);
        Assert.Contains("What others had sent in /Banner is here now, too.", app.Store.TaskBook.Task(task)!.Messages[^1].Text);
        Assert.Contains(app.Store.Data.D.Tasks, t => t.Title == "Make the banner blue");
        Assert.DoesNotContain(app.Store.Data.D.Tasks, app.Store.TaskBook.NotPushed);
    }

    [AvaloniaFact]
    public void Two_versions_of_the_same_lines_are_both_kept_until_the_user_brings_them_together()
    {
        var (app, ada) = Two();
        using var _ = app;
        ada.Record("Banner", "Silver", "css/banner.css", ".banner {\n  background: silver;\n  padding: 8px;\n}\n");
        ada.Push("Banner");
        var hers = There(app, "rev-parse", "Banner");
        app.Store.Navigation.SelectNode(app.BannerNode);
        app.Prompt("Bronze", () => app.Write("css/banner.css", ".banner {\n  background: peru;\n  padding: 8px;\n}\n"));
        var task = app.Store.Data.U.Task!;
        app.Done(task);
        var mine = AppHarness.Git(app.Folder, "rev-parse", "Banner").Trim();

        app.Wait(app.Store.Publishing.PushTask(task));

        Assert.Equal("Not pushed. Someone else changed the same places as you in /Banner (css/banner.css). Both versions are kept: yours here, theirs on GitHub.", Problem(app));
        Assert.Equal(hers, There(app, "rev-parse", "Banner"));
        Assert.Equal(mine, AppHarness.Git(app.Folder, "rev-parse", "Banner").Trim());
        app.Pump();
        app.Screenshot("61-both-changed");

        app.Click(app.ButtonWithText("Bring both together"));
        app.WaitIdle();
        Assert.StartsWith("Both versions are in /Banner (css/banner.css) now", Problem(app));
        var both = AppHarness.Git(app.Folder, "show", "Banner:css/banner.css");
        Assert.Contains("silver", both);
        Assert.Contains("peru", both);

        app.Store.Navigation.SelectNode(app.BannerNode);
        app.Store.Navigation.ClearTask();
        app.Prompt("Settle on silver", () => app.Write("css/banner.css", ".banner {\n  background: silver;\n  padding: 8px;\n}\n"));
        app.Done(app.Store.Data.U.Task!);
        app.Wait(app.Store.Publishing.PushTask(app.Store.Data.U.Task!));
        Assert.DoesNotContain("peru", There(app, "show", "Banner:css/banner.css"));
        Assert.Equal("", There(app, "log", "--format=%H", "Banner.." + hers));   // hers is in it
    }

    [AvaloniaFact]
    public void A_release_after_a_teammates_builds_on_theirs_and_keeps_it()
    {
        var (app, ada) = Two();
        using var _ = app;
        ada.Record("Reviews", "Show the reviews", "reviews.html", "<p>Lovely bread</p>\n");
        ada.Release("v1", "Reviews");

        // The box was open before the app knew of it.
        app.Store.Picks.ToggleCheck(app.BannerNode);
        app.Store.Releases.BeginRelease();
        app.Wait(app.Store.Releases.Release("v2"));
        Assert.StartsWith("Not released yet: Ada has released v1 meanwhile.", Problem(app));
        Assert.Equal("v1", app.Store.Releases.RForm!.On);
        Assert.False(app.Store.Solutions.Sol(app.Project.Id)!.HasRelease("v2"));
        app.Pump();
        app.Screenshot("62-on-top-of-theirs");

        app.Wait(app.Store.Releases.Release("v2"));
        Assert.True(app.Store.Notices.Problem is { Good: true }, Problem(app));
        Assert.Null(app.Store.Notices.Confirm);
        var files = There(app, "ls-tree", "-r", "--name-only", "main");
        Assert.Contains("reviews.html", files);
        Assert.Contains("css/banner.css", files);
        Assert.Equal(There(app, "rev-parse", "v1^{commit}"), There(app, "merge-base", "main", "v1"));   // main only went forward
    }

    [AvaloniaFact]
    public void A_release_without_a_teammates_work_says_what_it_would_leave_out()
    {
        var (app, ada) = Two();
        using var _ = app;
        ada.Record("Reviews", "Show the reviews", "reviews.html", "<p>Lovely bread</p>\n");
        ada.Release("v1", "Reviews");
        Get(app);

        app.Store.Picks.ToggleCheck(app.BannerNode);
        app.Store.Releases.BeginRelease();
        Assert.Equal("v1", app.Store.Releases.RForm!.On);
        app.Store.Releases.BuildOn(null);
        var until = DateTime.UtcNow.AddSeconds(30);
        while (app.Store.Releases.RForm!.Trial is null && DateTime.UtcNow < until) { app.Pump(); Thread.Sleep(10); }
        Assert.Equal("v1, which Ada released, has /Reviews, and this one won't: build on v1 to keep that", app.Store.Releases.RForm!.Trial!.Warnings[0]);
        Assert.Equal(" on r0", app.Store.Releases.OnOf(app.Store.Releases.RForm));   // what the chat shows does the same when typed

        // Leaving it out is still the user's to choose; hers stays in the history, and main goes forward.
        app.Wait(app.Store.Releases.Release("v2"));
        Assert.True(app.Store.Notices.Problem is { Good: true }, Problem(app));
        Assert.DoesNotContain("reviews.html", There(app, "ls-tree", "-r", "--name-only", "main"));
        Assert.Equal(There(app, "rev-parse", "v1^{commit}"), There(app, "merge-base", "main", "v1"));
    }

    [AvaloniaFact]
    public void Of_two_releases_with_the_same_name_the_first_one_stays_and_the_other_is_made_again_on_top()
    {
        var (app, ada) = Two();
        using var _ = app;
        // This release is made without a connection, so only its publishing finds out.
        var remote = app.Remote!;
        Directory.Move(remote, remote + "-away");
        app.Store.Picks.ToggleCheck(app.BannerNode);
        app.Store.Releases.BeginRelease();
        var place = Path.Combine(Path.GetDirectoryName(app.Folder)!, "releases");
        app.Project.ReleaseTo = place;
        app.Wait(app.Store.Releases.Release("v1"));
        Assert.StartsWith("Released v1 in this folder, but not all of it is on GitHub", Problem(app));
        Assert.True(File.Exists(Path.Combine(place, "v1", "css", "banner.css")), Problem(app));   // it stays, so it goes into the folder for releases all the same
        Directory.Move(remote + "-away", remote);
        ada.Record("Reviews", "Show the reviews", "reviews.html", "<p>Lovely bread</p>\n");
        ada.Release("v1", "Reviews");
        var hers = There(app, "rev-parse", "v1");

        app.Store.Notices.SolveProblem();   // Try again
        app.WaitIdle();

        Assert.StartsWith("v1 wasn't released: v1 by Ada came first.", Problem(app));
        Assert.EndsWith("v1 still has it as it was: delete that folder.", Problem(app));
        app.Project.ReleaseTo = null;
        Assert.Null(app.Store.Notices.Confirm);   // replacing hers isn't offered
        Assert.Equal(hers, There(app, "rev-parse", "v1"));
        Assert.Equal(hers, AppHarness.Git(app.Folder, "rev-parse", "v1").Trim());
        Assert.Equal("v1", app.Store.Releases.RForm!.On);
        Assert.Equal("There is already a release “v1”.", app.Store.Releases.ReleaseNameProblem("v1"));

        app.Wait(app.Store.Releases.Release("v2"));
        Assert.True(app.Store.Notices.Problem is { Good: true }, Problem(app));
        var files = There(app, "ls-tree", "-r", "--name-only", "main");
        Assert.Contains("reviews.html", files);
        Assert.Contains("css/banner.css", files);
        Assert.Equal(hers, There(app, "rev-parse", "v1"));
    }

    [AvaloniaFact]
    public void Publishing_anyway_replaces_what_was_shown_and_not_a_release_that_came_since()
    {
        var (app, ada) = Two();
        using var _ = app;
        app.Store.Picks.ToggleCheck(app.BannerNode);
        app.Store.Releases.BeginRelease();
        // Someone commits straight to main, outside spaice.
        var clone = Path.Combine(Path.GetDirectoryName(app.Folder)!, "someone");
        AppHarness.Git(Path.GetDirectoryName(app.Folder)!, "clone", "--quiet", "--branch", "main", app.Remote!, clone);
        File.WriteAllText(Path.Combine(clone, "notes.txt"), "a note\n");
        AppHarness.Git(clone, "add", "notes.txt");
        AppHarness.Git(clone, "-c", "user.name=Someone", "-c", "user.email=someone@example.invalid", "commit", "--quiet", "-m", "Add a note");
        AppHarness.Git(clone, "push", "--quiet", "origin", "main");
        app.Wait(app.Store.Releases.Release("v1"));
        Assert.Contains("Add a note", app.Store.Notices.Confirm!.Text);

        // While that question is open, Ada puts main right, and releases.
        ada.Record("Reviews", "Show the reviews", "reviews.html", "<p>Lovely bread</p>\n");
        ada.Solution.Release("v9", ["Reviews"]);
        ada.Solution.PublishRelease("v9", There(app, "rev-parse", "main"));
        var main = There(app, "rev-parse", "main");
        app.Store.Notices.Answer(true);
        app.WaitIdle();

        Assert.Equal(main, There(app, "rev-parse", "main"));
        Assert.StartsWith("v1 wasn't released: v9 by Ada came first.", Problem(app));
        Assert.Equal("v9", app.Store.Releases.RForm!.On);
    }

    [AvaloniaFact]
    public void Two_people_work_on_main_of_a_project_that_carries_on_as_it_is()
    {
        using var app = new AppHarness(seed: false, remote: true);
        var forms = app.Store.ProjectForms;
        forms.BeginProjectForm("open");
        (forms.PForm!.Folder, forms.PForm.Remote) = (app.Folder, app.Remote!);
        forms.SaveProjectForm();
        app.Wait(forms.ChooseWay(Model.Ways.AsItIs));
        void Work(string title, string path)
        {
            app.Store.Navigation.ClearTask();
            app.Prompt(title, () => app.Write(path, $"<p>{title}</p>\n"));
            app.Done(app.Store.Data.U.Task!);
            app.Wait(app.Store.Publishing.PushTask(app.Store.Data.U.Task!));
            Assert.Contains(app.Store.TaskBook.Task(app.Store.Data.U.Task)!.Messages, m => m.Text.StartsWith("Pushed to", StringComparison.Ordinal));
        }
        Work("Add opening hours", "hours.html");
        Assert.Contains("hours.html", There(app, "ls-tree", "-r", "--name-only", "main"));

        // Ada goes on with main, and so does this one before hearing of it: the push brings both together.
        var ada = new Ada(app);
        ada.Record("main", "Show the reviews", "reviews.html", "<p>Lovely bread</p>\n");
        ada.Push("main");
        Work("Say where we are", "place.html");
        var files = There(app, "ls-tree", "-r", "--name-only", "main");
        foreach (var file in new[] { "hours.html", "reviews.html", "place.html" }) Assert.Contains(file, files);
        Assert.Contains(app.Store.Data.D.Tasks, t => t is { Title: "Show the reviews", Done: true } && !app.Store.TaskBook.IsQuestion(t));

        ada.Record("main", "Add cakes", "cakes.html", "<p>Cakes</p>\n");
        ada.GetMain();
        ada.Push("main");
        Get(app);
        Assert.Contains("cakes.html", app.Store.Solutions.Sol(app.Project.Id)!.FilesOf("main"));
    }

    [AvaloniaFact]
    public void A_feature_deleted_here_does_not_come_back_with_the_next_get()
    {
        var (app, ada) = Two();
        using var _ = app;
        ada.Record("Reviews", "Show the reviews", "reviews.html", "<p>Lovely bread</p>\n");
        ada.Push("Reviews");
        Get(app);
        var s = app.Store.Solutions.Sol(app.Project.Id)!;
        s.DeleteFeature("Reviews", force: true);
        ada.Record("Reviews", "Show more reviews", "more.html", "<p>And cakes</p>\n");
        ada.Push("Reviews");

        Get(app);
        Assert.False(s.HasFeature("Reviews"));
        Assert.Contains("reviews.html", There(app, "ls-tree", "-r", "--name-only", "Reviews"));   // nothing changes there

        // A new one of that name is the same branch: what others do in it counts again.
        s.NewFeature("Reviews");
        Get(app);
        Assert.Equal("From GitHub: more in /Reviews.", Problem(app));
    }

    [AvaloniaFact]
    public void The_project_being_worked_in_gets_a_teammates_work_by_itself()
    {
        var (app, ada) = Two();
        using var _ = app;
        app.Wait(app.Store.App.Get<Teammates>().Looking);
        ada.Record("Reviews", "Show the reviews", "reviews.html", "<p>Lovely bread</p>\n");
        ada.Push("Reviews");

        // spaice is started again.
        app.Store.Data.Save();
        var again = new Parts(app.DataFile, app.Agent);
        app.Wait(again.App.Get<Teammates>().Looking);

        Assert.Equal("From GitHub: new /Reviews.", again.Notices.Problem?.Text);
        Assert.Contains(again.Data.D.Tasks, t => t.Title == "Show the reviews");
        Assert.Null(again.Notices.Busy);
    }

    [AvaloniaFact]
    public void The_original_file_has_its_own_date_and_a_deleted_one_shows_what_it_was()
    {
        using var app = new AppHarness();
        app.Store.Navigation.SelectNode(app.BannerNode);
        app.Store.Navigation.ClearTask();
        app.Prompt("Drop the script", () => app.Delete("js/app.js"));
        app.Done(app.Store.Data.U.Task!);
        app.Store.Navigation.SelectFile("js/app.js");
        app.Pump();
        Assert.Empty(app.Texts("Deleted, with no earlier version to show."));

        var original = app.Store.TaskChanges.History()!.Shown[^1];
        Assert.Equal("The original file", original.Title);
        Assert.InRange(original.Time, Words.Now - Words.Day, Words.Now);
        app.Store.Navigation.SelectVersion(original.Id);
        Assert.Contains($"(release r0), {Words.When(original.Time)}.", app.Store.TaskChanges.WhyOf(original));
    }
}
