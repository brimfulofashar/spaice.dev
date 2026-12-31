using AIWorkspace.App.Base;
using AIWorkspace.App.Shipping;
using Avalonia.Controls;
using Avalonia.Headless.XUnit;
using Xunit;

namespace AIWorkspace.App.Tests;

/// <summary>Picking features, and publishing, releasing and pushing them.</summary>
public class ShippingTests
{
    [AvaloniaFact]
    public void Ticking_a_feature_ticks_those_under_it_and_a_feature_with_some_ticked_is_half_ticked()
    {
        using var app = new AppHarness();
        app.NewFeature("Close", app.BannerNode);
        var close = Tree.NodeId(app.Project.Id, "Banner/Close");

        app.Store.Picks.ToggleCheck(app.BannerNode);
        Assert.Equal([app.BannerNode, close], app.Store.Data.U.Checked.Order());
        var (picked, uses) = app.Store.Picks.Selection(app.Project.Id);
        Assert.Equal(["Banner", "Banner/Close"], picked);
        Assert.Empty(uses);   // Banner starts at the original code: it brings nothing along
        var used = uses.Select(f => Tree.NodeId(app.Project.Id, f)).ToHashSet();
        Assert.Equal(Tick.Full, app.Store.Picks.TickOf(app.BannerNode, used));
        Assert.Equal(Tick.Part, app.Store.Picks.TickOf(app.RootNode, used));   // main itself isn't ticked

        app.Store.Picks.ToggleCheck(close);   // untick the sub-feature: Banner is only half ticked
        Assert.Equal(Tick.Part, app.Store.Picks.TickOf(app.BannerNode, used));
        Assert.Equal(Tick.None, app.Store.Picks.TickOf(close, used));
        app.Store.Picks.ToggleCheck(app.BannerNode);   // not fully ticked: ticks it all again
        Assert.Equal(Tick.Full, app.Store.Picks.TickOf(app.BannerNode, used));
        app.Store.Picks.ToggleCheck(app.BannerNode);   // fully ticked: unticks it all
        Assert.Empty(app.Store.Data.U.Checked);

        app.Pump();
        var picked0 = app.Store.Data.U.Node;
        app.Click(app.All<Button>().First(b => b.Classes.Contains("tick")));   // the root's box, clicked
        Assert.Equal(picked0, app.Store.Data.U.Node);   // ticking doesn't pick the feature
        Assert.All(app.Store.Tree.Subtree(app.RootNode), id => Assert.Equal(Tick.Full, app.Store.Picks.TickOf(id, new HashSet<string>())));
        app.Pump();
        Assert.Equal(3, app.All<Button>().Count(b => b.Classes.Contains("tick") && b.Classes.Contains("on")));
        Assert.NotEmpty(app.Texts("Release…"));
        app.Screenshot("12-ticked");
    }

    [AvaloniaFact]
    public void The_features_the_ticked_ones_use_are_half_ticked_and_published_with_them()
    {
        using var app = new AppHarness(height: 1200, remote: true);
        var checkout = app.UsingBanner();

        app.Store.Picks.ToggleCheck(checkout);
        var (picked, uses) = app.Store.Picks.Selection(app.Project.Id);
        Assert.Equal(["Checkout"], picked);
        Assert.Equal(["Banner"], uses);   // the feature it is linked to
        var used = uses.Select(f => Tree.NodeId(app.Project.Id, f)).ToHashSet();
        Assert.Equal(Tick.Part, app.Store.Picks.TickOf(app.BannerNode, used));
        app.Pump();
        Assert.NotEmpty(app.Texts("1 ticked · 1 more they build on (half ticked): /Banner"));
        app.Screenshot("13-uses");

        app.Click(app.ButtonWithText("Publish"));
        Assert.Contains("• /Banner  →  Banner   (the ticked ones build on it)", app.Store.Notices.Confirm!.Text);
        app.Store.Notices.Answer(true);
        Assert.Equal("Publishing 2 features…", app.Store.Notices.Busy);   // in the top bar, with how much is sent once it goes
        app.WaitIdle();

        var branches = AppHarness.Git(app.Remote!, "branch", "--list");
        Assert.All(new[] { "main", "Banner", "Checkout" }, b => Assert.Contains(b, branches));
        Assert.Contains("navy", AppHarness.Git(app.Remote!, "show", "Checkout:css/checkout.css"));
        Assert.Contains("refs/cg/data", AppHarness.Git(app.Remote!, "for-each-ref"));   // what ChangeGraph knows goes along
        // main is the original code, and every feature starts there.
        var r0 = AppHarness.Git(app.Remote!, "rev-parse", "r0^{commit}").Trim();
        Assert.Equal(r0, AppHarness.Git(app.Remote!, "rev-parse", "main").Trim());
        Assert.All(new[] { "Banner", "Checkout" }, b => Assert.Equal(r0, AppHarness.Git(app.Remote!, "merge-base", "main", b).Trim()));
        Assert.True(app.Store.Notices.Problem is { Good: true }, app.Store.Notices.Problem?.Text);

        // Each branch holds only its feature's own work: Checkout's css, not Banner's edit to index.html, which is on
        // Banner's branch.
        Assert.DoesNotContain("banner", AppHarness.Git(app.Remote!, "show", "Checkout:index.html"));
        Assert.Contains("class=\"banner\"", AppHarness.Git(app.Remote!, "show", "Banner:index.html"));
        Assert.Equal("", AppHarness.Git(app.Remote!, "ls-tree", "-r", "--name-only", "Checkout", "css/banner.css"));
        Assert.StartsWith("Make checkout blue", AppHarness.Git(app.Remote!, "log", "-1", "--format=%s", "Checkout"));
        Assert.All(app.Store.Data.D.Tasks, t => Assert.False(app.Store.TaskBook.NotPushed(t)));
    }

    [AvaloniaFact]
    public void Releasing_the_ticked_features_makes_a_named_release_and_publishes_it_tagged()
    {
        using var app = new AppHarness(remote: true);
        var checkout = app.UsingBanner();
        app.Store.Picks.ToggleCheck(checkout);
        app.Store.Releases.BeginRelease();
        Assert.Equal("There is already a release “r0”.", app.Store.Releases.ReleaseNameProblem("r0"));
        Assert.NotNull(app.Store.Releases.ReleaseNameProblem("v 1"));

        app.Wait(app.Store.Releases.Release("v1.0"));

        Assert.True(app.Store.Notices.Problem is { Good: true }, app.Store.Notices.Problem?.Text);
        var release = app.Store.Solutions.Sol(app.Project.Id)!.Releases().Single(r => r.Name == "v1.0");
        Assert.Equal(["Banner", "Checkout"], release.Features.Keys.Order());
        Assert.Contains("v1.0", AppHarness.Git(app.Remote!, "tag", "--list"));
        Assert.Contains("navy", AppHarness.Git(app.Remote!, "show", "v1.0:css/checkout.css"));
        // main is that release, here and there.
        Assert.Equal(release.Commit, AppHarness.Git(app.Folder, "rev-parse", "main").Trim());
        Assert.Equal(release.Commit, AppHarness.Git(app.Remote!, "rev-parse", "main").Trim());
        Assert.Contains("class=\"banner\"", AppHarness.Git(app.Remote!, "show", "main:index.html"));
        Assert.Null(app.Store.Releases.RForm);
    }

    [AvaloniaFact]
    public void A_release_holds_only_the_ticked_features_so_one_that_shipped_before_is_left_out_by_not_ticking_it()
    {
        using var app = new AppHarness(remote: true);
        var checkout = app.UsingBanner();
        app.Store.Picks.ToggleCheck(checkout);
        app.Store.Releases.BeginRelease();
        app.Wait(app.Store.Releases.Release("v1.0"));
        Assert.Contains("navy", AppHarness.Git(app.Remote!, "show", "v1.0:css/checkout.css"));

        // Checkout (and the Banner it uses) turn out buggy: release another feature without them.
        app.NewFeature("Hours", app.RootNode);
        var hours = Tree.NodeId(app.Project.Id, "Hours");
        app.Store.Navigation.SelectNode(hours);
        app.Prompt("Add the opening hours", () => app.Write("hours.html", "<p>Open 8 till 6</p>\n"));
        app.Done(app.Store.Data.U.Task!);
        app.Store.Releases.ClearChecks();
        app.Store.Picks.ToggleCheck(hours);
        app.Store.Releases.BeginRelease();
        app.Wait(app.Store.Releases.Release("v1.1"));

        Assert.True(app.Store.Notices.Problem is { Good: true }, app.Store.Notices.Problem?.Text);
        var s = app.Store.Solutions.Sol(app.Project.Id)!;
        var release = s.Releases().Single(r => r.Name == "v1.1");
        Assert.Equal(["Hours"], release.Features.Keys.Order());
        var here = AppHarness.Git(app.Folder, "ls-tree", "-r", "--name-only", "v1.1");
        Assert.Contains("hours.html", here);
        Assert.DoesNotContain("banner", here);
        Assert.DoesNotContain("checkout", here);
        // Hours was made after v1.0, and still starts at the original code rather than at that release.
        Assert.Equal(AppHarness.Git(app.Folder, "rev-parse", "r0^{commit}").Trim(), AppHarness.Git(app.Folder, "rev-parse", "Hours^").Trim());
        Assert.Contains("nothing else from earlier releases", app.Store.Notices.Problem!.Text, StringComparison.OrdinalIgnoreCase);

        // On GitHub, main is the new release exactly: the banner's files are gone from it.
        var files = AppHarness.Git(app.Remote!, "ls-tree", "-r", "--name-only", "main");
        Assert.Contains("hours.html", files);
        Assert.DoesNotContain("banner", files);
        Assert.DoesNotContain("banner", AppHarness.Git(app.Remote!, "show", "main:index.html"));
        Assert.Contains("navy", AppHarness.Git(app.Remote!, "show", "v1.0:css/checkout.css"));   // the old release is still there
        Assert.Equal("v1.0", AppHarness.Git(app.Remote!, "describe", "--tags", "--abbrev=0", "main^2").Trim());   // and main only went forward
    }

    [AvaloniaFact]
    public void A_commit_made_on_main_outside_spaice_is_named_and_replaced_only_once_you_say_so()
    {
        using var app = new AppHarness(remote: true);
        app.Store.Picks.ToggleCheck(app.BannerNode);
        app.Store.Releases.BeginRelease();
        app.Wait(app.Store.Releases.Release("v1.0"));

        // Someone commits straight to main, outside spaice.
        var clone = Path.Combine(Path.GetDirectoryName(app.Folder)!, "someone");
        AppHarness.Git(Path.GetDirectoryName(app.Folder)!, "clone", "--quiet", "--branch", "main", app.Remote!, clone);
        File.WriteAllText(Path.Combine(clone, "notes.txt"), "a note\n");
        AppHarness.Git(clone, "add", "notes.txt");
        AppHarness.Git(clone, "-c", "user.name=Someone", "-c", "user.email=someone@example.invalid", "commit", "--quiet", "-m", "Add a note");
        AppHarness.Git(clone, "push", "--quiet", "origin", "main");
        Assert.Contains("notes.txt", AppHarness.Git(app.Remote!, "ls-tree", "-r", "--name-only", "main"));

        app.Store.Releases.BeginRelease();
        app.Wait(app.Store.Releases.Release("v1.1"));
        Assert.NotNull(app.Store.Notices.Confirm);
        Assert.Contains("Add a note", app.Store.Notices.Confirm!.Text);
        Assert.Equal("Publish anyway", app.Store.Notices.Confirm.Verb);
        app.Store.Notices.Answer(false);
        Assert.Contains("not published", app.Store.Notices.Problem!.Text);
        Assert.DoesNotContain("v1.1", AppHarness.Git(app.Remote!, "tag", "--list"));

        app.Store.Notices.Problem.Action!();   // Try again: still there, so it asks again
        app.WaitIdle();
        Assert.Contains("Add a note", app.Store.Notices.Confirm!.Text);
        app.Store.Notices.Answer(true);
        app.WaitIdle();

        Assert.True(app.Store.Notices.Problem is { Good: true }, app.Store.Notices.Problem?.Text);
        Assert.Contains("replaced the commits made there outside spaice", app.Store.Notices.Problem!.Text);
        Assert.Contains("v1.1", AppHarness.Git(app.Remote!, "tag", "--list"));
        Assert.DoesNotContain("notes.txt", AppHarness.Git(app.Remote!, "ls-tree", "-r", "--name-only", "main"));
        Assert.DoesNotContain("Add a note", AppHarness.Git(app.Remote!, "log", "--format=%s", "main"));   // main holds releases only
    }

    [AvaloniaFact]
    public void An_image_is_released_byte_for_byte_and_left_out_with_its_feature()
    {
        using var app = new AppHarness(remote: true);
        app.NewFeature("Logo", app.RootNode);
        var logo = Tree.NodeId(app.Project.Id, "Logo");
        app.Store.Navigation.SelectNode(logo);
        var png = new byte[] { 0x89, 0x50, 0x4E, 0x47, 0x0D, 0x0A, 0x1A, 0x0A, 0, 0, 0, 0x0D, 0x49, 0x48, 0x44, 0x52 };
        app.Prompt("Add the logo", () =>
        {
            var folder = app.FolderOf(app.Store.TaskBook.Task(app.Store.Data.U.Task)!);
            Directory.CreateDirectory(Path.Combine(folder, "img"));
            File.WriteAllBytes(Path.Combine(folder, "img", "logo.png"), png);
            app.Write("index.html", app.Read("index.html").Replace("<h1>Welcome</h1>", "<img src=\"img/logo.png\"><h1>Welcome</h1>"));
        });

        // Its size stands in for line counts, and for the diff.
        app.Pump();
        Assert.NotEmpty(app.Texts("binary, 16 B"));
        app.Store.Navigation.SelectFile("img/logo.png");
        app.Pump();
        Assert.NotEmpty(app.Texts("A binary file (binary, 16 B): its contents can't be shown as lines."));
        app.Screenshot("31-binary");

        app.Done(app.Store.Data.U.Task!);
        app.Store.Picks.ToggleCheck(logo);
        app.Store.Releases.BeginRelease();
        app.Wait(app.Store.Releases.Release("v1.0"));
        Assert.True(app.Store.Notices.Problem is { Good: true }, app.Store.Notices.Problem?.Text);
        Assert.Contains("img/logo.png", AppHarness.Git(app.Folder, "ls-tree", "-r", "--name-only", "v1.0"));
        var local = AppHarness.Git(app.Folder, "hash-object", Path.Combine(app.Folder, "img", "logo.png")).Trim();
        Assert.Equal(local, AppHarness.Git(app.Remote!, "rev-parse", "v1.0:img/logo.png").Trim());

        // A release without Logo leaves the image out, on GitHub too.
        app.Store.Releases.ClearChecks();
        app.Store.Picks.ToggleCheck(app.BannerNode);
        app.Store.Releases.BeginRelease();
        app.Wait(app.Store.Releases.Release("v1.1"));
        Assert.True(app.Store.Notices.Problem is { Good: true }, app.Store.Notices.Problem?.Text);
        Assert.DoesNotContain("img/logo.png", AppHarness.Git(app.Remote!, "ls-tree", "-r", "--name-only", "main"));
        Assert.Contains("img/logo.png", AppHarness.Git(app.Remote!, "ls-tree", "-r", "--name-only", "v1.0"));
    }

    [AvaloniaFact]
    public void Done_only_records_and_Push_sends_the_task_to_GitHub()
    {
        using var app = new AppHarness(remote: true);
        var remote = app.Remote!;

        // Both seeded tasks are done: recorded, but nothing pushed or published.
        Assert.Equal("", AppHarness.Git(remote, "branch", "--list").Trim());
        Assert.True(app.Store.TaskBook.NotPushed(app.Banner));
        Assert.Contains(app.Banner.Messages, m => m.Text.EndsWith("Push the task to send it to GitHub."));
        app.Pump();
        Assert.Equal(2, NotPushedMarks(app));

        app.Click(app.ButtonWithText("Push"));
        app.WaitIdle();

        var branches = AppHarness.Git(remote, "branch", "--list");
        Assert.Contains("Banner", branches);
        Assert.Contains("refs/cg/data", AppHarness.Git(remote, "for-each-ref"));
        Assert.Equal("r0", AppHarness.Git(remote, "tag", "--list").Trim());   // nothing released
        Assert.False(app.Store.TaskBook.NotPushed(app.Banner));
        Assert.False(app.Store.TaskBook.NotPushed(app.Close));   // pushed with it: they are in the same feature
        Assert.Contains(app.Banner.Messages, m => m.Text.StartsWith("Pushed to " + remote));
        Assert.Equal(0, NotPushedMarks(app));
    }

    private static int NotPushedMarks(AppHarness app) => app.All<TextBlock>().Count(t => t.Text?.Contains("not pushed") == true);

    [AvaloniaFact]
    public void Reading_the_solution_does_not_wait_for_a_change_in_progress_such_as_a_publish()
    {
        using var app = new AppHarness();
        var s = app.Store.Solutions.Sol(app.Project.Id)!;
        s.Touch();
        using var started = new ManualResetEventSlim();
        using var finish = new ManualResetEventSlim();
        var slow = System.Threading.Tasks.Task.Run(() => s.Change(_ => { started.Set(); finish.Wait(TimeSpan.FromSeconds(30)); }));
        Assert.True(started.Wait(TimeSpan.FromSeconds(10)));

        var watch = System.Diagnostics.Stopwatch.StartNew();
        var features = s.Features();
        var head = s.Head;
        watch.Stop();
        finish.Set();
        slow.Wait();

        Assert.Contains(features, f => f.Name == "Banner");
        Assert.NotEmpty(head);
        Assert.True(watch.Elapsed < TimeSpan.FromSeconds(5), $"reading waited {watch.Elapsed}");
    }
}
