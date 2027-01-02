using spaice.dev.App.Base;
using spaice.dev.Checks;
using spaice.dev.Shipping;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Headless.XUnit;
using Xunit;

namespace spaice.dev.App.Tests;

/// <summary>
/// Building the ticked features together before a release, and putting releases into a folder. The build here is a small
/// script of the project's own, build.cmd (or build.sh): it makes dist/files.txt, and a gold banner and the page with the
/// opening hours don't go together.
/// </summary>
public class TogetherTests
{
    internal static readonly string Command = OperatingSystem.IsWindows() ? "./build" : "sh build.sh";

    /// <summary>A project whose Banner has the build, and with a second feature, Hours. Each passes alone.</summary>
    internal static AppHarness Shop(bool remote = false)
    {
        var app = new AppHarness(height: 1200, remote: remote);
        app.Store.Navigation.SelectNode(app.BannerNode);
        app.Store.Navigation.ClearTask();
        app.Prompt("Add the build", () =>
        {
            app.Write("build.cmd", "@echo off\r\nif not exist dist mkdir dist\r\ndir /b > dist\\files.txt\r\necho ran>>ran.txt\r\nif not exist hours.html exit /b 0\r\nfindstr gold css\\banner.css >nul || exit /b 0\r\necho the banner hides the hours\r\nexit /b 4\r\n");
            app.Write("build.sh", "mkdir -p dist\nls > dist/files.txt\necho ran >> ran.txt\n[ -f hours.html ] || exit 0\ngrep -q gold css/banner.css || exit 0\necho 'the banner hides the hours'\nexit 4\n");
            app.Write(".gitignore", "ran.txt\ndist/\n");
        });
        app.Done(app.Store.Data.U.Task!);
        app.NewFeature("Hours", app.RootNode);
        app.Store.Navigation.SelectNode(Hours(app));
        app.Prompt("Add the opening hours", () => app.Write("hours.html", "<p>Open 8 till 6</p>\n"));
        app.Done(app.Store.Data.U.Task!);
        Says(app, "/project check " + Command);
        return app;
    }

    internal static string Hours(AppHarness app) => Tree.NodeId(app.Project.Id, "Hours");

    internal static Together Together(AppHarness app) => app.Store.App.Get<Together>();

    internal static string Built(AppHarness app, string path = "") => Path.Combine(Together(app).FolderOf(app.Project), path);

    /// <summary>A folder beside the project's, for releases.</summary>
    private static string Place(AppHarness app) => Path.Combine(Path.GetDirectoryName(app.Folder)!, "releases");

    /// <summary>Runs a command to its end and returns what it said.</summary>
    internal static string Says(AppHarness app, string command)
    {
        var before = app.Store.CommandLog.Shell.Count;
        app.Wait(app.Store.PromptLine.Submit(command));
        app.WaitIdle();
        return string.Join("\n", app.Store.CommandLog.Shell.Skip(before).Where(l => l.Who is "out" or "err").Select(l => l.Text));
    }

    internal static void PaintBlue(AppHarness app)
    {
        app.Store.Navigation.SelectNode(app.BannerNode);
        app.Store.Navigation.ClearTask();
        app.Prompt("Make the banner blue", () => app.Write("css/banner.css", ".banner {\n  background: blue;\n}\n"));
        app.Done(app.Store.Data.U.Task!);
        app.Wait(app.Store.CheckQueue.Checking);
    }

    internal static CheckState State(AppHarness app) => Together(app).StateOf(app.Project, null);

    internal static bool Shows(AppHarness app, string text) => app.All<TextBlock>().Any(t => t.IsEffectivelyVisible && t.Text?.Contains(text, StringComparison.Ordinal) == true);

    private static TextBox Field(AppHarness app, string name) => app.All<TextBox>().Single(b => AutomationProperties.GetName(b) == name);

    private static TextBox NameBox(AppHarness app) => app.All<TextBox>().Single(b => b.PlaceholderText == "Release name, for example v1.0");

    private static string[] Tags(AppHarness app) => AppHarness.Git(app.Folder, "tag", "--list").Split('\n', StringSplitOptions.RemoveEmptyEntries);

    [AvaloniaFact]
    public void Features_that_pass_alone_and_not_together_are_told_before_they_are_released()
    {
        using var app = Shop();
        app.Store.Picks.ToggleCheck(app.BannerNode);
        Assert.StartsWith($"Built together: {Command} passes (", Says(app, "/build"));
        app.Store.Picks.ToggleCheck(app.BannerNode);

        app.Store.Picks.ToggleCheck(app.BannerNode);
        app.Store.Picks.ToggleCheck(Hours(app));
        Assert.Equal(CheckState.None, State(app));   // other features are ticked now
        Assert.Equal("The ticked features weren't built together as they are now. /build does it.", Says(app, "/build show"));
        app.Pump();
        app.Click(app.ButtonWithText("Build together"));
        app.Pump();
        Assert.True(Shows(app, "Building /Banner and /Hours"));
        app.Wait(app.Store.CheckQueue.Checking);
        app.Pump();
        Assert.Equal(CheckState.Failed, State(app));
        Assert.True(Shows(app, $"“{Command}” doesn't pass with these features together"));
        Assert.EndsWith("the banner hides the hours", Says(app, "/build show"));
        app.Screenshot("86-together-fails");

        // It has both, and nothing of it is in the project.
        Assert.True(File.Exists(Built(app, "hours.html")) && File.Exists(Built(app, "js/banner.js")));
        Assert.Equal(["r0"], Tags(app));
        Assert.Equal("", AppHarness.Git(app.Folder, "status", "--porcelain").Trim());
        Assert.Equal(["Banner", "Hours", "main"], AppHarness.Git(app.Folder, "branch", "--format=%(refname:short)").Split('\n', StringSplitOptions.RemoveEmptyEntries).Order());

        // Fixed in one of them: what was built isn't what is ticked any more, and passes when it is built again.
        PaintBlue(app);
        Assert.Equal(CheckState.None, State(app));
        Assert.StartsWith("Built together: ", Says(app, "/build"));
        Assert.Equal(2, File.ReadAllLines(Built(app, "ran.txt")).Length - 1);   // in the same folder, so there is less to do
        string? opened = null;
        app.Store.SolutionFolder.OpenPath = f => opened = f;
        Says(app, "/build open");
        Assert.Equal(Together(app).FolderOf(app.Project), opened);

        // What was built is what is released.
        var built = app.Project.Together!.Commit!;
        Says(app, "/release v1.0");
        Assert.Equal(AppHarness.Git(app.Folder, "rev-parse", "v1.0^{tree}"), AppHarness.Git(app.Folder, "rev-parse", built + "^{tree}"));
    }

    [AvaloniaFact]
    public void A_release_that_did_not_pass_its_build_asks_first_and_can_be_made_all_the_same()
    {
        using var app = Shop();
        app.Store.Picks.ToggleCheck(app.BannerNode);
        app.Store.Picks.ToggleCheck(Hours(app));
        Says(app, "/build");
        Assert.Equal(CheckState.Failed, State(app));
        Says(app, "/release v1.0");
        Assert.Contains($"“{Command}” doesn't pass with these features together", app.Store.Notices.Confirm!.Text);
        Assert.Equal(["r0"], Tags(app));
        app.Pump();
        app.Screenshot("90-release-anyway");

        // No keeps the box as it was, and the button there asks as well.
        app.Store.Notices.Answer(false);
        Assert.Equal("v1.0", app.Store.Releases.RForm!.Name);
        app.Pump();
        app.Click(app.ButtonWithText("Release"));
        app.Pump();
        Assert.Equal("Release anyway", app.Store.Notices.Confirm!.Verb);
        app.Store.Notices.Answer(true);
        app.Wait(Task.Run(() => { while (app.Store.Notices.Problem is null) Thread.Sleep(5); }));
        app.WaitIdle();
        Assert.True(app.Store.Notices.Problem is { Good: true }, app.Store.Notices.Problem?.Text);
        Assert.Equal(["r0", "v1.0"], Tags(app).Order());
    }

    [AvaloniaFact]
    public void What_cannot_be_built_together_says_why()
    {
        using var app = Shop();
        Says(app, "/project check not " + Command);
        app.Project.Commands = [];
        app.Store.Picks.ToggleCheck(app.BannerNode);
        Assert.Contains("There is nothing to build with yet: name the commands", Says(app, "/build"));
        Says(app, "/project allow dotnet run");
        Assert.Contains("none of the project's allowed commands (dotnet run) is known to build or test it", Says(app, "/build"));
        Says(app, "/project check " + Command);
        Assert.Contains("There is no release “v9” to build on.", Says(app, "/build on v9"));
        Assert.Contains("Nothing was built together yet", Says(app, "/build open"));

        // Two that changed the same function.
        app.Store.Navigation.SelectNode(Hours(app));
        app.Store.Navigation.ClearTask();
        app.Prompt("Say hello", () => app.Write("js/app.js", app.Read("js/app.js").Replace("'ready'", "'hello'")));
        app.Done(app.Store.Data.U.Task!);
        app.NewFeature("Title", app.RootNode);
        var title = Tree.NodeId(app.Project.Id, "Title");
        app.Store.Navigation.SelectNode(title);
        app.Prompt("Say good morning", () => app.Write("js/app.js", app.Read("js/app.js").Replace("'ready'", "'good morning'")));
        app.Done(app.Store.Data.U.Task!);
        app.Wait(app.Store.CheckQueue.Checking);
        app.Store.Picks.Clear();
        app.Store.Picks.ToggleCheck(Hours(app));
        app.Store.Picks.ToggleCheck(title);
        var said = Says(app, "/build");
        Assert.StartsWith("/Hours and /Title can't be built together: two features changed the same thing. js/app.js", said);
        Assert.Equal(CheckState.None, State(app));
    }

    [AvaloniaFact]
    public void Without_check_commands_the_allowed_ones_that_build_are_used()
    {
        using var app = Shop();
        app.Wait(app.Store.CheckQueue.Checking);
        Says(app, "/project check not " + Command);
        app.Project.Commands = ["dotnet run", Command, "git log"];
        app.Store.Picks.ToggleCheck(app.BannerNode);
        Assert.StartsWith($"Built together: {Command} passes (", Says(app, "/build"));
        Assert.True(File.Exists(Built(app, "dist/files.txt")));

        app.Store.Picks.ToggleCheck(Hours(app));
        Assert.StartsWith($"“{Command}” doesn't pass with these features together", Says(app, "/build"));
        PaintBlue(app);
        Assert.StartsWith("Built together: ", Says(app, "/build"));
        Says(app, "/project allow npm test");   // it wasn't built with that
        Assert.Equal(CheckState.None, State(app));

        // Check commands go before them.
        Says(app, "/project check " + Command);
        Assert.Equal([Command], BuildsWith.All(app.Project));
    }

    [Fact]
    public void Only_allowed_commands_that_build_or_test_are_used_after_those_that_install()
    {
        static List<string> Used(params string[] allowed) => BuildsWith.All(new() { Commands = [.. allowed], Prepare = ["npm ci"] });
        Assert.Equal(["npm ci", "npm install", "npm run build", "npm test"], Used("npm run build", "npm run dev", "npm test", "npm install", "npm ci", "npx", "npm run test:watch"));
        Assert.Equal(["npm ci", "dotnet build src/New.App", "dotnet test"], Used("dotnet build src/New.App", "dotnet run --project tests/Shop", "dotnet format", "dotnet add package", "dotnet test", "dotnet watch test"));
        Assert.Equal(["npm ci", "pytest", "make"], Used("python", "pip install", "pytest", "git status", "make", "npm test && del x"));
        Assert.Empty(Used("npm install", "dotnet run"));   // nothing that builds
    }

    [AvaloniaFact]
    public void A_build_can_be_stopped_and_builds_wait_for_each_other()
    {
        using var app = Shop();
        var slow = OperatingSystem.IsWindows() ? "ping -n 60 127.0.0.1" : "sleep 60";
        Says(app, "/project check not " + Command);
        Says(app, "/project check " + slow);
        app.Store.Picks.ToggleCheck(app.BannerNode);
        app.Store.FeatureChecks.CheckSoon(app.Project, "Hours");
        var building = app.Store.PromptLine.Submit("/build");
        Assert.Equal(CheckState.Waiting, State(app));
        Assert.Equal("/Banner waits for the check of /Hours.", Together(app).TextOf(app.Project, null));
        Assert.Contains("is being built already", Says(app, "/build"));
        app.Store.CheckQueue.StopChecks(c => c.Feature == "Hours");
        var until = DateTime.UtcNow.AddSeconds(30);
        while (Together(app).TextOf(app.Project, null) != $"Building /Banner: {slow}…" && DateTime.UtcNow < until) app.Pump(1);
        Assert.StartsWith("Stopping the build.", Says(app, "/build stop"));
        app.Wait(building);
        app.Wait(app.Store.CheckQueue.Checking);
        Assert.Contains(app.Store.CommandLog.Shell, l => l.Text == "The build is stopped.");
        Assert.Equal(CheckState.None, State(app));
        Assert.Equal("Nothing is being built together.", Says(app, "/build stop"));
    }

    [AvaloniaFact]
    public void A_release_goes_into_a_folder_as_well()
    {
        using var app = Shop(remote: true);
        app.Store.Picks.ToggleCheck(app.BannerNode);
        app.Store.Releases.BeginRelease();
        app.Pump();
        Field(app, "Folder for releases").Text = Place(app);
        app.Pump();
        app.Screenshot("87-release-folder");
        app.Wait(app.Store.Releases.Release("v1.0"));

        Assert.True(app.Store.Notices.Problem is { Good: true }, app.Store.Notices.Problem?.Text);
        var made = Path.Combine(Place(app), "v1.0");
        Assert.EndsWith($"Its files are in {made}.", app.Store.Notices.Problem!.Text);
        Assert.Contains("v1.0", AppHarness.Git(app.Remote!, "tag", "--list"));   // GitHub has it, too
        var files = Directory.EnumerateFiles(made, "*", SearchOption.AllDirectories).Select(f => Path.GetRelativePath(made, f).Replace('\\', '/')).Order(StringComparer.Ordinal);
        Assert.Equal(AppHarness.Git(app.Folder, "ls-tree", "-r", "--name-only", "v1.0").Split('\n', StringSplitOptions.RemoveEmptyEntries).Order(StringComparer.Ordinal), files);

        // It is kept for the next one, which gets a folder of its own; one that is there is never replaced.
        Directory.CreateDirectory(Path.Combine(Place(app), "v1.1"));
        File.WriteAllText(Path.Combine(Place(app), "v1.1", "mine.txt"), "mine");
        Says(app, "/release v1.1");
        Assert.Contains("There is something in", app.Store.Notices.Problem!.Text);
        Assert.Equal(["r0", "v1.0"], Tags(app).Order());
        Assert.Equal(["mine.txt"], Directory.EnumerateFileSystemEntries(Path.Combine(Place(app), "v1.1")).Select(Path.GetFileName));
        using (var again = new Parts2(app.DataFile)) Assert.Equal(Place(app), again.ReleaseTo);

        Says(app, "/release v1.2 to none");
        Assert.True(app.Store.Notices.Problem is { Good: true }, app.Store.Notices.Problem?.Text);
        Assert.Null(app.Project.ReleaseTo);
        Assert.False(Directory.Exists(Path.Combine(Place(app), "v1.2")));
    }

    [AvaloniaFact]
    public void What_the_build_makes_goes_into_the_folder_once_the_features_pass_together()
    {
        using var app = Shop();
        app.Store.Picks.ToggleCheck(app.BannerNode);
        app.Store.Picks.ToggleCheck(Hours(app));
        Says(app, $"/release v1.0 to {Place(app)} with dist");
        Assert.Equal("Not released: Build these features together first (/build): the folder gets dist from a build that passes and was made after you named it here.", app.Store.Notices.Problem!.Text);
        app.Pump();
        Assert.Equal("v1.0", NameBox(app).Text);
        Assert.NotNull(app.Store.Releases.RForm!.Trial);   // and what it would be is still told
        Assert.Equal((Place(app), "dist"), (Field(app, "Folder for releases").Text, Field(app, "What goes into the folder").Text));   // the box is open, with what was typed
        Says(app, "/build");
        Says(app, "/release v1.0");
        Assert.StartsWith("Not released: Build these", app.Store.Notices.Problem!.Text);   // it doesn't pass
        Assert.Equal(["r0"], Tags(app));

        PaintBlue(app);
        app.Store.Releases.CancelRelease();
        Directory.CreateDirectory(Built(app, "dist"));
        File.WriteAllText(Built(app, "dist/old.txt"), "from an earlier build");
        app.Store.Releases.BeginRelease();
        app.Pump();
        Assert.Equal("", NameBox(app).Text ?? "");   // a box opened anew has no name yet
        NameBox(app).Text = "v1.0";
        app.Pump();
        Assert.False(app.ButtonWithText("Release").IsEnabled);
        Says(app, "/build");
        app.Pump();
        Assert.True(app.ButtonWithText("Release").IsEnabled);
        app.Screenshot("88-release-built");
        app.Click(app.ButtonWithText("Release"));
        app.WaitIdle();

        var made = Path.Combine(Place(app), "v1.0");
        Assert.EndsWith($"What the build made (dist) is in {made}.", app.Store.Notices.Problem!.Text);
        Assert.Equal(["files.txt"], Directory.EnumerateFiles(made, "*", SearchOption.AllDirectories).Select(Path.GetFileName));   // no source, and nothing old
        Assert.Contains("hours.html", File.ReadAllText(Path.Combine(made, "dist", "files.txt")));
        Assert.Contains(app.Store.CommandLog.Shell, l => l.Who == "cmd" && l.Text == $"/release v1.0 to {Place(app)} with dist");

        // A build that doesn't make it.
        Says(app, $"/release v1.1 to {Place(app)} with dist, out");
        Says(app, "/build");
        Says(app, "/release v1.1");
        Assert.Equal("Not released: The build made no out.", app.Store.Notices.Problem!.Text);
        Assert.Equal(["r0", "v1.0"], Tags(app).Order());
    }

    [AvaloniaFact]
    public void A_folder_that_releases_cannot_go_to_is_refused_or_tried_again()
    {
        using var app = Shop();
        app.Store.Picks.ToggleCheck(app.BannerNode);
        Assert.Contains("the project's own folder", Says(app, $"/release v1.0 to {Path.Combine(app.Folder, "out")}"));
        Assert.Contains("the whole path", Says(app, "/release v1.0 to releases"));
        Assert.Contains("isn't a path in the project", Says(app, $"/release v1.0 to {Place(app)} with ../x"));
        Assert.Null(app.Project.ReleaseTo);
        Assert.Equal(["r0"], Tags(app));

        // Something is in the way that only shows when it is put there.
        File.WriteAllText(Place(app), "a file");
        Says(app, $"/release v1.0 to {Path.Combine(Place(app), "shop")}");
        Assert.Equal(["r0", "v1.0"], Tags(app).Order());
        Assert.Contains("It isn't in ", app.Store.Notices.Problem!.Text);
        Assert.Equal("Try again", app.Store.Notices.Problem.ActionLabel);
        File.Delete(Place(app));
        app.Store.Notices.SolveProblem();
        app.WaitIdle();
        Assert.True(app.Store.Notices.Problem is { Good: true }, app.Store.Notices.Problem?.Text);
        Assert.True(File.Exists(Path.Combine(Place(app), "shop", "v1.0", "index.html")));
    }

    /// <summary>The saved data, read as another run of the app would.</summary>
    private sealed class Parts2(string file) : IDisposable
    {
        private readonly System.Text.Json.JsonDocument _saved = System.Text.Json.JsonDocument.Parse(File.ReadAllText(file));
        public string? ReleaseTo => _saved.RootElement.GetProperty("projects")[0].GetProperty("releaseTo").GetString();
        public void Dispose() => _saved.Dispose();
    }
}
