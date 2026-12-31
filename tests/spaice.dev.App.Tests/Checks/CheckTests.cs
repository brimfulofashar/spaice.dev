using spaice.dev.App.Base;
using spaice.dev.App.Checks;
using spaice.dev.App.Model;
using Avalonia.Controls;
using Avalonia.Headless.XUnit;
using Xunit;

namespace spaice.dev.App.Tests;

/// <summary>
/// The project's build and test commands, run on a feature with everything recorded in it when the user asks. The command here is a small
/// script of the solution's own, check.cmd (or check.sh), that reads the files as a build would.
/// </summary>
public class CheckTests
{
    internal static readonly string Command = OperatingSystem.IsWindows() ? "./check" : "sh check.sh";

    /// <summary>Passes unless css/banner.css is there without the word "gold" in it, and counts how often it ran in the folder.</summary>
    internal static void AddScript(AppHarness app)
    {
        app.Store.Navigation.SelectNode(app.BannerNode);
        app.Store.Navigation.ClearTask();
        app.Prompt("Add the check", () => WriteScript(app));
        app.Done(app.Store.Data.U.Task!);
    }

    internal static void WriteScript(AppHarness app)
    {
        app.Write("check.cmd", "@echo off\r\necho ran %CI%>>ran.txt\r\necho looking at %CD%\\css\\banner.css\r\nfindstr gold css\\banner.css >nul || (echo the banner has to be gold& exit /b 3)\r\nexit /b 0\r\n");
        app.Write("check.sh", "echo ran $CI>>ran.txt\necho looking at $PWD/css/banner.css\ngrep -q gold css/banner.css || { echo 'the banner has to be gold'; exit 3; }\n");
        app.Write(".gitignore", "ran.txt\n");
    }

    private static void Settle(AppHarness app)
    {
        app.Wait(app.Store.FeatureChecks.Checking);
        app.Wait(app.Store.Tidier.Tidying);
        app.Pump();
    }

    private static string Check(AppHarness app)
    {
        app.Wait(app.Store.PromptLine.Submit("/check"));
        Settle(app);
        return app.Store.CommandLog.Shell[^1].Text;
    }

    private static WorkTask Record(AppHarness app, string title, string css)
    {
        app.Store.Navigation.ClearTask();
        app.Prompt(title, () => app.Write("css/banner.css", css));
        var t = app.Store.TaskBook.Task(app.Store.Data.U.Task)!;
        app.Done(t.Id);
        return t;
    }

    internal static string Folder(AppHarness app, string feature = "Banner") => app.Store.FeatureChecks.CheckFolder(app.Project.Id, feature);

    private static bool Shows(AppHarness app, string text) => app.All<TextBlock>().Any(t => t.IsEffectivelyVisible && t.Text?.Contains(text, StringComparison.Ordinal) == true);

    /// <summary>Whether a feature in the tree has this mark.</summary>
    private static bool Marked(AppHarness app, string mark) => app.All<TextBlock>().Any(t => t.IsEffectivelyVisible && t.Classes.Contains("head") && t.Text == mark);

    [AvaloniaFact]
    public void A_feature_is_checked_when_asked_in_a_folder_of_its_own()
    {
        using var app = new AppHarness();
        AddScript(app);
        Settle(app);
        Assert.False(Directory.Exists(Folder(app)));   // nothing to check with
        app.Wait(app.Store.PromptLine.Submit("/project check " + Command));
        Assert.Equal([Command], app.Project.Checks);
        Assert.Equal(CheckState.None, app.Store.FeatureChecks.CheckOf(app.Project, "Banner"));

        var one = Record(app, "Pad the banner", ".banner {\n  background: gold;\n  padding: 9px;\n}\n");
        Settle(app);
        Assert.False(Directory.Exists(Folder(app)));   // not by itself
        Assert.Equal([one.Id], app.Project.Checked["Banner"].Tasks);
        Assert.StartsWith($"/Banner passes its check ({Command}; ", Check(app));
        Assert.Equal(CheckState.Passed, app.Store.FeatureChecks.CheckOf(app.Project, "Banner"));
        Assert.Empty(app.Project.Checked["Banner"].Tasks);
        Assert.Null(app.Store.Notices.Problem);
        Assert.Equal(File.ReadAllText(Path.Combine(app.Folder, "css", "banner.css")), File.ReadAllText(Path.Combine(Folder(app), "css", "banner.css")));
        Assert.True(Marked(app, "passes"));

        // The next one runs in the same folder, with what builds left there, and is told that nobody watches. What a
        // build changed or left beside the files is not there any more.
        File.WriteAllText(Path.Combine(Folder(app), "index.html"), "changed by a build");
        File.WriteAllText(Path.Combine(Folder(app), "left.txt"), "left by a build");
        Record(app, "Pad it more", ".banner {\n  background: gold;\n  padding: 10px;\n}\n");
        Assert.Equal(CheckState.None, app.Store.FeatureChecks.CheckOf(app.Project, "Banner"));
        Check(app);
        Assert.Equal(["ran true", "ran true"], File.ReadAllLines(Path.Combine(Folder(app), "ran.txt")).Select(l => l.Trim()));
        Assert.Equal(File.ReadAllText(Path.Combine(app.Folder, "index.html")), File.ReadAllText(Path.Combine(Folder(app), "index.html")));
        Assert.False(File.Exists(Path.Combine(Folder(app), "left.txt")));
        // Nothing of it is in the project.
        Assert.Equal("", AppHarness.Git(app.Folder, "status", "--porcelain", "--ignored").Trim());
        Assert.Equal(["main", "Banner"], AppHarness.Git(app.Folder, "branch", "--format=%(refname:short)").Split('\n', StringSplitOptions.RemoveEmptyEntries).OrderBy(b => b != "main"));
        Assert.Equal("", AppHarness.Git(Folder(app), "status", "--porcelain").Trim());

        // Nothing to check with any more: all of it goes.
        app.Wait(app.Store.PromptLine.Submit("/project check not " + Command));
        Settle(app);
        Assert.Empty(app.Project.Checked);
        Assert.False(Directory.Exists(Folder(app)));
        Assert.Single(AppHarness.Git(app.Folder, "worktree", "list").Split('\n', StringSplitOptions.RemoveEmptyEntries));
        Assert.False(Marked(app, "passes"));
    }

    [AvaloniaFact]
    public void A_check_that_fails_is_told_and_its_last_task_is_opened_again_to_fix_it()
    {
        using var app = new AppHarness();
        AddScript(app);
        app.Wait(app.Store.PromptLine.Submit("/project check " + Command));
        var red = Record(app, "Make the banner red", ".banner {\n  background: red;\n}\n");
        var told = Check(app);
        Assert.True(red.Done);   // it stays recorded
        Assert.StartsWith($"“{Command}” doesn't pass in /Banner (", told);
        Assert.Contains("looking at css/banner.css\nthe banner has to be gold", told.Replace('\\', '/'));   // not where it was checked
        Assert.Equal(CheckState.Failed, app.Store.FeatureChecks.CheckOf(app.Project, "Banner"));
        Assert.True(Marked(app, "fails") && Shows(app, "Check again") && Shows(app, "Ask Claude Code to fix it"));
        app.Screenshot("85-check-fails");

        // The next task didn't break it; both are named to whoever fixes it.
        var blue = Record(app, "Make the banner blue", ".banner {\n  background: blue;\n}\n");
        app.Pump();
        // What failed is of the feature as it was: it has to be checked again first.
        Assert.True(Marked(app, "fails") && Shows(app, "Something was recorded since, so check it again.") && !Shows(app, "Ask Claude Code to fix it"));
        app.Wait(app.Store.PromptLine.Submit("/check fix"));
        Assert.EndsWith("Something was recorded since, so check it again.", app.Store.Notices.Problem!.Text);
        Check(app);
        Assert.Equal([red.Id, blue.Id], app.Project.Checked["Banner"].Tasks);

        // Saved: another run of the app knows it.
        using (var saved = System.Text.Json.JsonDocument.Parse(File.ReadAllText(app.DataFile)))
            Assert.Contains("the banner has to be gold", saved.RootElement.GetProperty("projects")[0].GetProperty("checked").GetProperty("Banner").GetProperty("said").GetString());

        app.Agent.Work = _ => { app.Write("css/banner.css", ".banner {\n  background: gold;\n}\n"); return "It is gold again."; };
        app.Click(app.ButtonWithText("Ask Claude Code to fix it"));
        app.WaitForAgent();
        app.Wait(app.Store.RepositoryNotes.Keeping);
        Assert.Equal(blue.Id, app.Store.Data.U.Task);
        Assert.False(blue.Done);
        var asked = app.Agent.Prompts[^1];
        Assert.Equal(blue.Session, asked.Session);
        Assert.StartsWith($"Make “{Command}” pass again\n", asked.Prompt.ReplaceLineEndings("\n"));
        Assert.Contains("- Make the banner red\n- Make the banner blue\n", asked.Prompt.ReplaceLineEndings("\n"));
        Assert.Contains("the banner has to be gold", asked.Prompt);
        Assert.Contains(blue.Messages, m => m.Who == "note" && m.Text.StartsWith($"Claude Code is asked to make “{Command}” pass.", StringComparison.Ordinal));
        Assert.DoesNotContain(blue.Messages, m => m.Who == "you" && m.Text.Contains(Command));

        app.Done(blue.Id);
        Assert.StartsWith($"/Banner passes its check ({Command}; ", Check(app));
        Assert.Equal(CheckState.Passed, app.Store.FeatureChecks.CheckOf(app.Project, "Banner"));
        Assert.Empty(app.Project.Checked["Banner"].Tasks);
    }

    [AvaloniaFact]
    public void The_check_has_the_code_of_the_features_used_and_only_what_is_recorded()
    {
        using var app = new AppHarness();
        AddScript(app);
        app.NewFeature("Menu");
        var menu = app.Store.Data.U.Node!;
        // Menu's own branch has neither the banner nor the script.
        app.Wait(app.Store.PromptLine.Submit("/project check " + Command));
        app.Store.Solutions.Sol(app.Project.Id)!.Link("Menu", ["Banner"]);
        app.Store.Navigation.ClearTask();
        app.Prompt("Add a menu", () => app.Write("menu.html", "<nav></nav>\n"));
        var t = app.Store.TaskBook.Task(app.Store.Data.U.Task)!;
        app.Done(t.Id);
        Check(app);
        Assert.Equal(CheckState.Passed, app.Store.FeatureChecks.CheckOf(app.Project, "Menu"));
        Assert.True(File.Exists(Path.Combine(Folder(app, "Menu"), "menu.html")) && File.Exists(Path.Combine(Folder(app, "Menu"), "css", "banner.css")));

        // The solution folder's own edits aren't checked: an edited, a new and a deleted file.
        app.Wait(app.Store.SolutionFolder.ShowInFolder(app.Store.Tree.Node(menu)!));
        app.Write("menu.html", "<nav>half done</nav>\n");
        app.Write("extra.html", "new\n");
        app.Delete("js/app.js");
        app.Store.Navigation.SelectNode(menu);
        app.Wait(app.Store.PromptLine.Submit("/check"));
        Settle(app);
        Assert.Equal("<nav></nav>", File.ReadAllText(Path.Combine(Folder(app, "Menu"), "menu.html")).Trim());
        Assert.False(File.Exists(Path.Combine(Folder(app, "Menu"), "extra.html")));
        Assert.True(File.Exists(Path.Combine(Folder(app, "Menu"), "js", "app.js")));
        Assert.StartsWith($"/Menu passes its check ({Command}; ", app.Store.CommandLog.Shell[^1].Text);
        Assert.Equal("<nav>half done</nav>\n", app.Read("menu.html"));
    }

    [AvaloniaFact]
    public void One_check_runs_at_a_time_and_it_can_be_stopped()
    {
        using var app = new AppHarness();
        app.NewFeature("Menu");
        var slow = OperatingSystem.IsWindows() ? "ping -n 60 127.0.0.1" : "sleep 60";
        app.Wait(app.Store.PromptLine.Submit("/project check " + slow));
        app.Store.Navigation.SelectNode(app.BannerNode);
        var first = app.Store.PromptLine.Submit("/check")!;
        app.Wait(System.Threading.Tasks.Task.Run(async () => { while (app.Store.FeatureChecks.CheckText(app.Project, "Banner")?.Contains(slow) != true) await System.Threading.Tasks.Task.Delay(5); }));
        app.Store.Navigation.SelectNode(Tree.NodeId(app.Project.Id, "Menu"));
        var second = app.Store.PromptLine.Submit("/check")!;
        Assert.Equal(CheckState.Running, app.Store.FeatureChecks.CheckOf(app.Project, "Banner"));
        Assert.Equal(CheckState.Waiting, app.Store.FeatureChecks.CheckOf(app.Project, "Menu"));
        app.Pump();
        Assert.True(Marked(app, "checking") && Marked(app, "to check") && Shows(app, "/Menu is checked after /Banner."));
        app.Screenshot("86-checking");

        app.Wait(app.Store.PromptLine.Submit("/check stop"));
        app.Wait(second);
        Assert.Equal(CheckState.None, app.Store.FeatureChecks.CheckOf(app.Project, "Menu"));
        Assert.False(first.IsCompleted);
        app.Wait(app.Store.PromptLine.Submit("/stop"));
        app.Wait(first);
        Settle(app);
        Assert.Equal(CheckState.None, app.Store.FeatureChecks.CheckOf(app.Project, "Banner"));
        Assert.Null(app.Store.Notices.Problem);

        // Closing the window stops it too.
        app.Store.Navigation.SelectNode(app.BannerNode);
        var last = app.Store.PromptLine.Submit("/check")!;
        app.Window.Close();
        app.Wait(last);
        Assert.False(app.Window.IsVisible);
    }

    [AvaloniaFact]
    public void Checks_follow_a_feature_that_is_renamed_and_go_with_one_that_is_deleted()
    {
        using var app = new AppHarness();
        AddScript(app);
        app.Wait(app.Store.PromptLine.Submit("/project check " + Command));
        Record(app, "Make the banner red", ".banner {\n  background: red;\n}\n");
        Check(app);
        app.Store.Navigation.SelectNode(app.BannerNode);
        app.Wait(app.Store.PromptLine.Submit("/feature rename Sign"));
        Settle(app);
        Assert.Equal(["Sign"], app.Project.Checked.Keys);
        Assert.Equal(CheckState.Failed, app.Store.FeatureChecks.CheckOf(app.Project, "Sign"));
        Assert.False(Directory.Exists(Folder(app)));

        // A task that is gone can't be asked: a new one is started.
        foreach (var t in app.Store.Data.D.Tasks.Where(t => t.Title == "Make the banner red").ToList()) app.Store.Data.D.Tasks.Remove(t);
        app.Agent.Work = _ => { app.Write("css/banner.css", ".banner {\n  background: gold;\n}\n"); return "Done."; };
        app.Wait(app.Store.PromptLine.Submit("/check fix"));
        app.Wait(app.Store.RepositoryNotes.Keeping);
        Assert.Equal($"Make “{Command}” pass again", app.Store.TaskBook.Task(app.Store.Data.U.Task)!.Title);
        app.Done(app.Store.Data.U.Task!);
        Check(app);
        Assert.Equal(CheckState.Passed, app.Store.FeatureChecks.CheckOf(app.Project, "Sign"));

        app.Store.FeatureEdits.AskDeleteNode();
        app.Store.Notices.Answer(true);
        Settle(app);
        Assert.Empty(app.Project.Checked);
        Assert.False(Directory.Exists(Folder(app, "Sign")));
    }

    [AvaloniaFact]
    public void Without_commands_of_its_own_the_allowed_ones_that_build_are_used()
    {
        using var app = new AppHarness();
        AddScript(app);
        app.Project.Commands = ["dotnet run", Command];
        Record(app, "Pad the banner", ".banner {\n  background: gold;\n  padding: 9px;\n}\n");
        Assert.StartsWith($"/Banner passes its check ({Command}; ", Check(app));
        app.Pump();
        Assert.True(Marked(app, "passes"));
    }

    [AvaloniaFact]
    public void The_folders_for_checks_go_when_they_werent_used_for_two_weeks()
    {
        using var app = new AppHarness();
        app.Project.Commands = [Command];
        var checks = app.Store.FeatureChecks;
        var together = checks.TogetherFolder(app.Project.Id);
        Directory.CreateDirectory(together);
        Directory.CreateDirectory(Folder(app));
        app.Project.Together = new TogetherCheck { Id = "b-1", Time = Words.Now };
        checks.Starts();
        Settle(app);
        Assert.True(Directory.Exists(together) && Directory.Exists(Folder(app)));
        app.Project.Together.Time = Words.Now - 15 * Words.Day;
        Directory.SetLastWriteTimeUtc(Folder(app), DateTime.UtcNow.AddDays(-15));
        checks.Starts();
        Settle(app);
        Assert.False(Directory.Exists(together) || Directory.Exists(Folder(app)));
    }

    [AvaloniaFact]
    public void A_command_that_cannot_run_is_told_as_that()
    {
        using var app = new AppHarness();
        app.Store.Navigation.SelectNode(app.BannerNode);
        app.Wait(app.Store.PromptLine.Submit("/check"));
        Assert.Contains("There is nothing to build with yet", app.Store.CommandLog.Shell[^1].Text);
        app.Wait(app.Store.PromptLine.Submit("/project check npm test && del x"));
        Assert.Empty(app.Project.Checks);   // one plain command only

        app.Store.ProjectForms.BeginProjectForm("settings");
        app.Store.ProjectForms.PForm!.Checks = "no-such-program-here\nnpm test";
        app.Store.ProjectDialogCommands.EchoProjectForm();
        Assert.Equal(["/project check no-such-program-here", "/project check npm test"], app.Store.CommandLog.Shell.TakeLast(2).Select(l => l.Text));
        app.Pump();
        app.Screenshot("87-check-settings");
        app.Store.ProjectForms.SaveProjectForm();
        Assert.Equal(2, app.Project.Checks.Count);
        Record(app, "Pad the banner", ".banner {\n  background: gold;\n}\n");
        Assert.StartsWith("“no-such-program-here” can't be run in /Banner", Check(app));
        Assert.False(Shows(app, "Ask Claude Code to fix it"));
        app.Wait(app.Store.PromptLine.Submit("/check fix"));
        Assert.Contains("That isn't for an agent to fix", app.Store.Notices.Problem!.Text);
        Assert.DoesNotContain(app.Agent.Prompts, r => r.Prompt.Contains("no-such-program-here"));
    }
}
