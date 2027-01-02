using spaice.dev.App.Agents;
using spaice.dev.App.Base;
using spaice.dev.App.Model;
using Avalonia.Controls;
using Avalonia.Headless.XUnit;
using Xunit;

namespace spaice.dev.App.Tests;

/// <summary>
/// An agent only edits: spaice builds and tests a task when the user asks for it, and has the agent fix what doesn't pass
/// when they ask for that. The command is the script of <see cref="CheckTests"/>, which passes when css/banner.css has the word "gold" in it.
/// </summary>
public class TaskCheckTests
{
    private const string Gold = ".banner {\n  background: gold;\n  padding: 9px;\n}\n", Red = ".banner {\n  background: red;\n}\n";

    private static string Command => CheckTests.Command;

    /// <summary>The app with the script recorded in Banner, and allowed as a command.</summary>
    private static AppHarness Open()
    {
        var app = new AppHarness();
        CheckTests.AddScript(app);
        app.Project.Commands = ["git log", Command];
        app.Agent.Requests.Clear();
        return app;
    }

    /// <summary>Has the agent work on a new task in Banner, writing the next of these each time it is asked; null leaves the file as it is.</summary>
    private static WorkTask Work(AppHarness app, params string?[] css)
    {
        var next = new Queue<string?>(css);
        app.Agent.Work = _ => { if (next.TryDequeue(out var text) && text is not null) app.Write("css/banner.css", text); return "It is done."; };
        app.Store.Navigation.SelectNode(app.BannerNode);
        app.Store.Navigation.ClearTask();
        app.Wait(app.Store.Prompts.Send("Change the banner"));
        app.Pump();
        return app.Store.TaskBook.Task(app.Store.Data.U.Task)!;
    }

    /// <summary>Types a command, and returns what it says last.</summary>
    private static string Says(AppHarness app, string command)
    {
        app.Wait(app.Store.PromptLine.Submit(command));
        app.Pump();
        return app.Store.CommandLog.Shell[^1].Text;
    }

    private static bool Offers(AppHarness app, string button)
        => app.All<Button>().Any(b => b.IsEffectivelyVisible && b.IsEffectivelyEnabled && Avalonia.VisualTree.VisualExtensions.GetVisualDescendants(b).OfType<TextBlock>().Any(t => t.Text == button));

    private static List<string> Ran(AppHarness app, string feature = "Banner")
        => File.Exists(Path.Combine(CheckTests.Folder(app, feature), "ran.txt")) ? [.. File.ReadAllLines(Path.Combine(CheckTests.Folder(app, feature), "ran.txt")).Select(l => l.Trim())] : [];

    private static void Until(AppHarness app, Func<bool> so)
    {
        for (var end = DateTime.UtcNow.AddMinutes(1); !so(); app.Pump())
            Assert.True(DateTime.UtcNow < end, "It didn't come to that in a minute.");
    }

    private static void Settle(AppHarness app)
    {
        app.Wait(app.Store.CheckQueue.Checking);
        app.Pump();
    }

    [AvaloniaFact]
    public void The_agent_only_edits_and_nothing_is_tested_until_the_user_asks()
    {
        using var app = Open();
        var t = Work(app, Gold);
        // It is neither allowed to build or test, nor asked to.
        var asked = Assert.Single(app.Agent.Prompts);
        Assert.Equal(["git log"], asked.Commands);
        Assert.Contains("Only edit: don't build, run or test anything yourself", asked.System);
        Assert.Empty(Ran(app));
        Assert.Equal("It is done.", t.Messages[^1].Text);

        app.Click(app.ButtonWithText("Test"));
        Until(app, () => t.Messages[^1].Text.StartsWith("Tested: ", StringComparison.Ordinal) && !app.Store.Activity.IsRunning(t.Id));
        Assert.Contains(app.Store.CommandLog.Shell, l => l.Text == "/test");
        Assert.Equal(["ran true"], Ran(app));
        Assert.Matches($"^Tested: {System.Text.RegularExpressions.Regex.Escape(Command)} passes \\(\\d+ s\\)\\.$", t.Messages[^1].Text);
        Assert.Single(app.Agent.Prompts);
        Assert.False(t.Done);
        // What it left behind isn't the task's.
        Assert.Equal(["css/banner.css"], app.Store.TaskChanges.FilesOf(t).Select(f => f.Path));
        Assert.False(File.Exists(Path.Combine(app.FolderOf(t), "ran.txt")));

        // Not when it goes on, and not when it is recorded.
        app.Prompt("Pad it more", () => app.Write("css/banner.css", Gold.Replace("9px", "10px")));
        app.Done(t.Id);
        Settle(app);
        Assert.Equal(["ran true"], Ran(app));
        Assert.Single(t.Recordings);
        Assert.False(Offers(app, "Test"));
        Assert.Equal("This task is recorded in its feature. /check tests the feature.", Says(app, "/test"));
        Assert.StartsWith("/Banner passes its check (", Says(app, "/check"));
    }

    [AvaloniaFact]
    public void The_agent_fixes_what_fails_only_when_the_user_asks()
    {
        using var app = Open();
        var t = Work(app, Red, Gold);
        Says(app, "/test");
        Assert.Single(app.Agent.Prompts);
        Assert.Equal("error", t.Messages[^1].Who);
        Assert.StartsWith($"“{Command}” doesn't pass (code 3, ", t.Messages[^1].Text);
        Assert.EndsWith("looking at css/banner.css\nthe banner has to be gold", t.Messages[^1].Text.ReplaceLineEndings("\n").Replace('\\', '/'));
        Assert.True(app.Store.Activity.IsTroubled(t.Id));
        Assert.True(Offers(app, "Test again"));
        app.Screenshot("96-tests-fail");

        // A question about it changes nothing, so it can still be fixed.
        app.Prompt("Why does it fail?", () => { }, "It isn't gold.");
        Assert.True(Offers(app, "Ask Claude Code to fix it"));
        app.Agent.Work = _ => { app.Write("css/banner.css", Gold); return "It is gold."; };
        app.Click(app.ButtonWithText("Ask Claude Code to fix it"));
        app.WaitForAgent();
        app.Pump();
        var (first, last) = (app.Agent.Prompts[0], app.Agent.Prompts[^1]);
        Assert.Equal((3, t.Session, first.Folder), (app.Agent.Prompts.Count, last.Session, last.Folder));
        Assert.StartsWith($"“{Command}” doesn't pass with your work\n", last.Prompt.ReplaceLineEndings("\n"));
        Assert.Contains("ended with code 3", last.Prompt);
        Assert.Contains("the banner has to be gold", last.Prompt);
        Assert.Contains(t.Messages, m => m.Who == "note" && m.Text == $"Claude Code is asked to make “{Command}” pass. When it has finished, test the task again.");
        Assert.DoesNotContain(t.Messages, m => m.Who == "you" && m.Text.Contains(Command));

        // It isn't tested again by itself, and what failed is of other edits now.
        Assert.Single(Ran(app));
        Assert.False(Offers(app, "Ask Claude Code to fix it"));
        Says(app, "/test fix");
        Assert.StartsWith("There is nothing to fix: ", app.Store.Notices.Problem!.Text);
        Says(app, "/test");
        Assert.StartsWith("Tested: ", t.Messages[^1].Text);
        Assert.False(app.Store.Activity.IsTroubled(t.Id));
    }

    [AvaloniaFact]
    public void A_task_can_be_marked_as_done_with_tests_that_fail()
    {
        using var app = Open();
        var t = Work(app, Red);
        Says(app, "/test");
        app.Done(t.Id);
        Assert.True(t.Done);
        Assert.Single(t.Recordings);
        Assert.False(Offers(app, "Ask Claude Code to fix it"));
    }

    [AvaloniaFact]
    public void What_cant_be_tested_says_why()
    {
        using var app = Open();
        app.Store.Navigation.SelectNode(app.BannerNode);
        app.Store.Navigation.ClearTask();
        Assert.StartsWith("Pick a task first.", Says(app, "/test"));
        var t = Work(app, null as string);
        Assert.Equal("This task has changed nothing yet, so there is nothing to test.", Says(app, "/test"));
        Assert.False(Offers(app, "Test"));
        app.Prompt("Pad it", () => app.Write("css/banner.css", Gold));
        Assert.True(Offers(app, "Test"));
        Assert.Equal("This task isn't being tested.", Says(app, "/test stop"));
        app.Project.Commands = [];
        Assert.StartsWith("There is nothing to build with yet: name the commands", Says(app, "/test"));
        Assert.Empty(Ran(app));
    }

    [AvaloniaFact]
    public void The_tests_show_how_far_they_are_and_can_be_stopped()
    {
        using var app = Open();
        app.Wait(app.Store.PromptLine.Submit("/project check " + (OperatingSystem.IsWindows() ? "ping -n 60 127.0.0.1" : "sleep 60")));
        var t = Work(app, Gold);
        var run = app.Store.PromptLine.Submit("/test");
        bool Shows(string text) => app.All<TextBlock>().Any(x => x.IsEffectivelyVisible && x.Text?.Contains(text, StringComparison.Ordinal) == true);
        Until(app, () => Shows("Testing it: ") && Shows("(Esc or /stop stops it)"));
        Assert.Equal(["css/banner.css"], app.Store.TaskChanges.FilesOf(t).Select(f => f.Path));
        Assert.Equal("testing", Assert.Single(app.Store.AllWork.Work(), w => w.Task == t).State);
        app.Screenshot("97-testing");
        Assert.Null(app.Store.PromptLine.Submit("Make it bigger"));
        app.Done(t.Id);
        Assert.False(t.Done);
        Assert.Equal("This task is being tested. Wait for it to finish, or stop it.", app.Store.Notices.Problem!.Text);

        app.Wait(app.Store.PromptLine.Submit("/stop"));
        app.Wait(run);
        Assert.StartsWith("Stopping the tests.", app.Store.CommandLog.Shell[^1].Text);
        Assert.Equal("The tests were stopped.", t.Messages[^1].Text);
        Assert.Single(app.Agent.Prompts);
        app.Done(t.Id);
        Assert.True(t.Done);
    }

    [AvaloniaFact]
    public void A_command_that_cant_be_run_isnt_for_the_agent_to_fix()
    {
        using var app = Open();
        Says(app, "/project check no-such-program-here");
        var t = Work(app, Gold);
        Says(app, "/test");
        Assert.False(Offers(app, "Ask Claude Code to fix it"));
        Assert.Single(app.Agent.Prompts);
        Assert.StartsWith("This isn't tested: “no-such-program-here” can't be run. The project's settings have the commands.", t.Messages[^1].Text);
        Assert.False(app.Store.Activity.IsTroubled(t.Id));
        app.Done(t.Id);
        Assert.True(t.Done);
    }

    [AvaloniaFact]
    public void A_task_is_tested_with_the_features_it_uses_and_what_was_recorded_meanwhile()
    {
        using var app = Open();
        app.NewFeature("Menu");
        var menu = app.Store.Data.U.Node!;
        app.Store.Solutions.Sol(app.Project.Id)!.Link("Menu", ["Banner"]);
        // Two tasks, begun on the same files.
        app.Store.Navigation.ClearTask();
        app.Prompt("Add a menu", () => app.Write("menu.html", "one\n\n\n\nfive\n"));
        var base1 = app.Store.TaskBook.Task(app.Store.Data.U.Task)!;
        app.Done(base1.Id);
        WorkTask Begin(string text)
        {
            app.Store.Navigation.SelectNode(menu);
            app.Store.Navigation.ClearTask();
            app.Prompt("Write " + text.Trim(), () => app.Write("menu.html", text));
            Says(app, "/test");
            return app.Store.TaskBook.Task(app.Store.Data.U.Task)!;
        }
        var (a, b, c) = (Begin("ONE\n\n\n\nfive\n"), Begin("one\n\n\n\nFIVE\n"), Begin("eins\n\n\n\nfive\n"));
        var folder = CheckTests.Folder(app, "Menu");
        Assert.True(File.Exists(Path.Combine(folder, "css", "banner.css")));
        // The third also changes what the first does, which is told whenever it is seen.
        Assert.All([a, b, c], t => Assert.Contains(t.Messages, m => m.Text.StartsWith("Tested: ", StringComparison.Ordinal)));

        app.Done(a.Id);
        app.Store.Navigation.SelectTask(b.Id);
        app.Prompt("Add a page", () => app.Write("page.html", "a page\n"));
        Says(app, "/test");
        Assert.StartsWith("Tested: ", b.Messages[^1].Text);
        Assert.Equal("ONE\n\n\n\nFIVE\n", File.ReadAllText(Path.Combine(folder, "menu.html")).ReplaceLineEndings("\n"));
        Assert.True(File.Exists(Path.Combine(folder, "page.html")));

        // Both changed the same line: that is settled when it is recorded.
        app.Store.Navigation.SelectTask(c.Id);
        Says(app, "/test");
        Assert.Equal("This isn't tested: others changed the same places in menu.html meanwhile.", c.Messages[^1].Text);
        Assert.Equal("eins\n\n\n\nfive\n", File.ReadAllText(Path.Combine(app.FolderOf(c), "menu.html")).ReplaceLineEndings("\n"));
    }

    [AvaloniaFact]
    public void Closing_the_window_stops_the_tests()
    {
        using var app = Open();
        app.Wait(app.Store.PromptLine.Submit("/project check " + (OperatingSystem.IsWindows() ? "ping -n 60 127.0.0.1" : "sleep 60")));
        var t = Work(app, Gold);
        var run = app.Store.PromptLine.Submit("/test");
        Until(app, () => app.Store.Activity.IsTesting(t.Id));
        app.Window.Close();
        Until(app, () => !app.Window.IsVisible);
        app.Wait(run);
        Assert.StartsWith("The tests were stopped.", t.Messages[^1].Text);
        Assert.StartsWith("The tests were stopped.", AppData.Load(app.DataFile)!.Tasks.Single(x => x.Id == t.Id).Messages[^1].Text);
    }
}
