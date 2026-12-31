using spaice.dev.App.Changes;
using spaice.dev.App.Model;
using Avalonia.Controls;
using Avalonia.Headless.XUnit;
using Xunit;

namespace spaice.dev.App.Tests;

/// <summary>What is seen of an agent while it is still at work, and what becomes of it when the window is closed.</summary>
public sealed class AtWorkTests
{
    /// <summary>Runs the window's jobs until something is so, for a minute at most.</summary>
    private static void Until(AppHarness app, Func<bool> so)
    {
        for (var end = DateTime.UtcNow.AddMinutes(1); !so(); app.Pump())
            Assert.True(DateTime.UtcNow < end, "It didn't come to that in a minute.");
    }

    /// <summary>Sends a prompt in Banner to an agent that doesn't end until its Hold is set.</summary>
    private static (WorkTask Task, Task Run) Begin(AppHarness app, string prompt, Action work)
    {
        // Held from its work on, and not while it plans.
        app.Agent.Work = _ => { work(); app.Agent.Hold = new TaskCompletionSource(); return "Done."; };
        app.Store.Navigation.SelectNode(app.BannerNode);
        app.Store.Navigation.ClearTask();
        var run = app.Store.Prompts.Send(prompt);
        return (app.Store.TaskBook.Task(app.Store.Data.U.Task)!, run);
    }

    private static List<(string, string)> Files(AppHarness app, WorkTask t) => app.Store.TaskChanges.FilesOf(t).Select(r => (r.Path, r.Act)).ToList();

    [AvaloniaFact]
    public void The_files_a_task_changes_show_while_its_agent_is_still_at_work()
    {
        using var app = new AppHarness();
        var (task, run) = Begin(app, "Make the banner red", () => app.Write("css/banner.css", ".banner {\n  background: red;\n}\n"));
        Until(app, () => Files(app, task).Count > 0);
        Assert.Equal([("css/banner.css", "M")], Files(app, task));
        Assert.True(app.Store.Activity.IsRunning(task.Id));
        Until(app, () => app.All<TextBlock>().Any(t => t.Text == "css/banner.css" && t.Classes.Contains("path")));
        Assert.DoesNotContain(app.All<TextBlock>(), t => t.Text?.EndsWith("the files it changes appear here.", StringComparison.Ordinal) == true);
        app.Screenshot("95-files-at-work");

        // A command can change files too, long after the agent began it. What a file holds is as new as the list.
        var folder = app.FolderOf(task);
        File.WriteAllText(Path.Combine(folder, "css", "red.css"), ".red { color: red; }\n");
        File.WriteAllText(Path.Combine(folder, "css", "banner.css"), ".banner {\n  background: crimson;\n}\n");
        Until(app, () => Files(app, task).Count > 1);
        Assert.Equal([("css/banner.css", "M"), ("css/red.css", "A")], Files(app, task));
        Assert.Contains("crimson", app.Store.TaskChanges.TaskTexts(task, "css/banner.css").After);

        // What it takes back goes from the list as well.
        File.Delete(Path.Combine(folder, "css", "red.css"));
        app.Agent.Hold!.SetResult();
        app.Wait(run);
        Assert.Equal([("css/banner.css", "M")], Files(app, task));
        app.Done(task.Id);
        Assert.Single(task.Recordings);
    }

    [AvaloniaFact]
    public void Closing_the_window_stops_the_agents_and_keeps_what_they_changed()
    {
        using var app = new AppHarness();
        app.Wait(app.Store.PromptLine.Submit("/jobs most 1")!);
        var (one, first) = Begin(app, "Make the banner red", () => app.Write("css/banner.css", "red\n"));
        Until(app, () => Files(app, one).Count > 0);
        var (two, second) = Begin(app, "Make it blue", () => app.Write("css/banner.css", "blue\n"));
        var asked = app.Agent.Prompts.Count;

        app.Window.Close();
        app.Pump();
        Until(app, () => !app.Window.IsVisible);
        Assert.True(first.IsCompleted && second.IsCompleted);
        Assert.Empty(app.Store.Activity.Running);
        Assert.Equal(asked, app.Agent.Prompts.Count);   // the one that waited for its turn didn't begin
        foreach (var t in new[] { one, two })
            Assert.Equal("spaice was closed, which stopped Claude Code. Send a prompt to go on.", t.Messages[^1].Text);

        // It is all there when the app is opened again.
        var saved = Base.AppData.Load(app.DataFile)!.Tasks.Single(t => t.Id == one.Id);
        Assert.True(saved.Edited);
        Assert.StartsWith("spaice was closed", saved.Messages[^1].Text);
        Assert.Equal("red\n", File.ReadAllText(Path.Combine(app.FolderOf(one), "css", "banner.css")));
    }

    [AvaloniaFact]
    public void The_agent_leaves_testing_to_spaice_even_without_commands_for_it()
    {
        using var app = new AppHarness();
        Assert.Contains("Only edit: don't build, run or test anything yourself", app.Store.Briefs.Brief(app.Banner));
    }
}
