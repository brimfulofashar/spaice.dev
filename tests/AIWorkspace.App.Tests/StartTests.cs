using AIWorkspace.App.Base;
using Avalonia.Headless.XUnit;
using Xunit;

namespace AIWorkspace.App.Tests;

/// <summary>Where features start: the original code, or main as it is now once that has moved on and no feature has work.</summary>
public sealed class StartTests
{
    static void Commit(AppHarness app, string path, string text, string message)
    {
        app.Write(path, text);
        AppHarness.Git(app.Folder, "add", path);
        AppHarness.Git(app.Folder, "-c", "user.name=Me", "-c", "user.email=me@example.invalid", "commit", "--quiet", "-m", message);
        app.Store.Solutions.Sol(app.Project.Id)!.Touch();
    }

    static string[] Files(string folder, string branch) => AppHarness.Git(folder, "ls-tree", "-r", "--name-only", branch).Split('\n', StringSplitOptions.RemoveEmptyEntries);

    static string Rev(string folder, string name) => AppHarness.Git(folder, "rev-parse", name).Trim();

    [AvaloniaFact]
    public void Features_can_start_from_main_as_it_is_now_while_none_has_work()
    {
        using var app = new AppHarness(seed: false);
        app.OpenProject();
        var s = app.Store.Solutions.Sol(app.Project.Id)!;
        Assert.Null(s.Ahead);
        app.NewFeature("Shop");
        app.NewFeature("Banner", app.Store.Data.U.Node);
        s.Switch("main");
        Commit(app, "about.html", "<p>About us</p>\n", "Add an about page");
        Commit(app, "js/app.js", "function start() {\n  console.log('go');\n}\n\nstart();\n", "Say go");
        Assert.Equal(("r0", 2, true), (s.Ahead!.Start, s.Ahead.Commits, s.Ahead.CanMove));
        Assert.DoesNotContain("about.html", Files(app.Folder, "Shop"));
        var tip = Rev(app.Folder, "main");

        Assert.Equal("r1", s.StartFromTrunk());

        // main keeps its history: r1 is only a name for where it is. The features there were, and new ones, have its files.
        Assert.Equal((tip, tip), (Rev(app.Folder, "main"), Rev(app.Folder, "r1^{commit}")));
        Assert.Null(s.Ahead);
        Assert.Equal("r1", s.StartName);
        s.NewFeature("Hours");
        foreach (var f in new[] { "Shop", "Hours" }) Assert.Contains("about.html", Files(app.Folder, f));
        Assert.Contains("about.html", Files(app.Folder, s.BranchOf("Shop/Banner")));
        Assert.Contains("go", AppHarness.Git(app.Folder, "show", "Hours:js/app.js"));
        Assert.All(s.WorkFeatures(), f => Assert.Empty(f.Changes));

        // Work and a release go on from there, and a second move makes r2.
        app.Store.Navigation.SelectNode(Tree.NodeId(app.Project.Id, "Hours"));
        app.Prompt("Add the opening hours", () => app.Write("hours.html", "<p>9 to 5</p>\n"));
        app.Done(app.Store.Data.U.Task!);
        s.Release("v1", ["Hours"]);
        Assert.Contains("about.html", Files(app.Folder, "main"));
        Assert.Contains("hours.html", Files(app.Folder, "main"));
        Assert.True(s.Releases().Select(r => r.Name).SequenceEqual(["v1", "r1", "r0"]));
        Assert.Equal(["Hours"], s.Holds("v1"));
    }

    [AvaloniaFact]
    public void The_start_stays_where_it_is_once_a_feature_has_work()
    {
        using var app = new AppHarness();
        var s = app.Store.Solutions.Sol(app.Project.Id)!;
        s.Switch("main");
        Commit(app, "about.html", "<p>About us</p>\n", "Add an about page");
        Assert.False(s.Ahead!.CanMove);
        Assert.Equal(["Banner"], s.Ahead.Working);
        var error = Assert.ThrowsAny<Exception>(() => s.StartFromTrunk());
        Assert.Contains("/Banner", error.Message);
        Assert.Equal("r0", s.StartName);
    }

    [AvaloniaFact]
    public void A_clone_starts_from_the_same_place()
    {
        using var app = new AppHarness(seed: false, remote: true);
        app.OpenProject();
        var s = app.Store.Solutions.Sol(app.Project.Id)!;
        Commit(app, "about.html", "<p>About us</p>\n", "Add an about page");
        s.StartFromTrunk();
        app.NewFeature("Hours");
        app.Prompt("Add the opening hours", () => app.Write("hours.html", "<p>9 to 5</p>\n"));
        app.Done(app.Store.Data.U.Task!);
        s.Push(["Hours"]);

        var folder = Path.Combine(Path.GetDirectoryName(app.Folder)!, "clone");
        var clone = Solution.Clone(app.Remote!, folder);
        Assert.Equal("r1", clone.StartName);
        clone.NewFeature("Contact");
        Assert.Contains("about.html", Files(folder, "Contact"));
    }
}
