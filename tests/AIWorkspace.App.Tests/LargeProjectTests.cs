using AIWorkspace.App.Services;
using Avalonia.Headless.XUnit;
using Xunit;

namespace AIWorkspace.App.Tests;

/// <summary>Projects with thousands of files: nothing is looked up again for each of them, and the window stays free.</summary>
public class LargeProjectTests
{
    [AvaloniaFact]
    public void A_prompt_in_a_large_project_reaches_the_agent_while_something_is_being_saved()
    {
        using var app = new AppHarness(seed: false);
        for (var i = 0; i < 2000; i++) app.Write($"lib/part{i % 40}/file{i}.txt", $"This is file {i}.\n");
        app.OpenProject();
        app.NewFeature("Banner");
        app.Store.SelectNode(app.BannerNode);
        app.Prompt("Add a banner", () => app.Write("css/banner.css", ".banner { color: gold; }\n"));
        var task = app.Store.U.Task!;
        app.Done(task);
        app.Done(task);   // reopened

        // Something else changes the repository, and isn't finished until the agent has started.
        using var started = new ManualResetEventSlim();
        using var changing = new ManualResetEventSlim();
        var solution = app.Store.Sol(app.Project.Id)!;
        var saving = Task.Run(() => solution.Change(_ =>
        {
            changing.Set();
            return started.Wait(TimeSpan.FromSeconds(20));
        }));
        changing.Wait();
        app.Agent.Work = _ => { started.Set(); return "Done."; };
        app.Wait(app.Store.Send("Make it bigger"));
        app.Wait(saving);

        Assert.True(saving.Result, "The agent didn't start within 20 seconds.");
        Assert.Contains("- css/banner.css: What css/banner.css is for.", app.Agent.Prompts[^1].System);
        Assert.DoesNotContain("lib/part", app.Agent.Prompts[^1].System);
    }

    [AvaloniaFact]
    public void What_the_agent_edits_shows_while_something_is_still_being_saved()
    {
        using var app = new AppHarness();
        app.Store.SelectNode(app.BannerNode);
        app.Store.ClearTask();
        app.Prompt("Restyle the banner", () => app.Write("css/banner.css", "first\n"));
        var task = app.Store.Task(app.Store.U.Task)!;

        using var finish = new ManualResetEventSlim();
        using var changing = new ManualResetEventSlim();
        var solution = app.Store.Sol(app.Project.Id)!;
        var saving = Task.Run(() => solution.Change(_ =>
        {
            changing.Set();
            return finish.Wait(TimeSpan.FromSeconds(50));
        }));
        changing.Wait();
        try
        {
            foreach (var text in new[] { "second\n", "third\n" })
            {
                app.Agent.Work = _ => { app.Write("css/banner.css", text); return "Done."; };
                app.Wait(app.Store.Send("Again"));
                Assert.False(saving.IsCompleted);
                Assert.Equal(text, app.Store.TaskTexts(task, "css/banner.css").After);
            }
        }
        finally { finish.Set(); }
        app.Wait(saving);
        app.Wait(app.Store.Keeping);
    }

    [AvaloniaFact]
    public void The_window_is_free_while_a_prompt_is_prepared_and_it_can_be_stopped()
    {
        using var app = new AppHarness();
        app.Store.SelectNode(app.BannerNode);
        app.Prompt("Animate the banner", () => { });
        var task = app.Store.U.Task!;
        var before = app.Agent.Prompts.Count;

        // This test holds the window's thread, so what waits for it can't go on until Wait lets it.
        var run = app.Store.Send("Make it slide");
        Assert.Equal(before, app.Agent.Prompts.Count);
        Assert.Contains(task, app.Store.Running);
        app.Wait(run);
        Assert.Equal(before + 1, app.Agent.Prompts.Count);

        run = app.Store.Send("Make it faster");
        app.Store.Stop(task);
        app.Wait(run);
        Assert.Equal(before + 1, app.Agent.Prompts.Count);
        Assert.Equal("Stopped.", app.Store.Task(task)!.Messages[^1].Text);
        Assert.DoesNotContain(task, app.Store.Running);
    }
}
