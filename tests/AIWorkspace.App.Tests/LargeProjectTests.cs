using AIWorkspace.App.Model;
using AIWorkspace.App.Services;
using Avalonia.Controls;
using Avalonia.Headless.XUnit;
using Xunit;

namespace AIWorkspace.App.Tests;

/// <summary>Projects with thousands of files or hundreds of tasks: nothing is looked up again for each of them, and the window stays free.</summary>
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
        Assert.Contains(task, app.Store.Activity.Running);
        app.Wait(run);
        Assert.Equal(before + 1, app.Agent.Prompts.Count);

        run = app.Store.Send("Make it faster");
        app.Store.Activity.Stop(task);
        app.Wait(run);
        Assert.Equal(before + 1, app.Agent.Prompts.Count);
        Assert.Equal("Stopped.", app.Store.Task(task)!.Messages[^1].Text);
        Assert.DoesNotContain(task, app.Store.Activity.Running);
    }

    [AvaloniaFact]
    public void The_window_is_free_while_a_task_is_recorded_and_the_folder_is_left_alone()
    {
        using var app = new AppHarness();
        var store = app.Store;
        store.SelectNode(app.BannerNode);
        store.ClearTask();
        app.Prompt("Restyle the banner", () => app.Write("css/banner.css", "recorded\n"));
        var task = store.Task(store.U.Task)!;
        var prompts = app.Agent.Prompts.Count;

        // Something else has the repository, so the recording can't be finished yet.
        using var finish = new ManualResetEventSlim();
        using var changing = new ManualResetEventSlim();
        var saving = Task.Run(() => store.Sol(app.Project.Id)!.Change(_ => { changing.Set(); return finish.Wait(TimeSpan.FromSeconds(50)); }));
        changing.Wait();
        try
        {
            var recording = store.ToggleDone(task.Id);
            Assert.False(recording.IsCompleted);
            Assert.True(store.Activity.IsRecording(task.Id));
            app.Pump();
            Assert.Contains(app.All<TextBlock>(), t => t.Text?.StartsWith("being recorded", StringComparison.Ordinal) == true);
            app.Screenshot("31-being-recorded");

            // Nothing that would change the folder or the task is let through meanwhile, and it says why.
            const string why = "“Restyle the banner” is being recorded. Wait a moment for it to finish.";
            Assert.Null(store.Start("Make it green"));
            Assert.Equal(why, store.Problem?.Text);
            Assert.Equal(why, store.PromptBlocked());
            store.ClearTask();
            Assert.Null(store.PromptBlocked());   // another task may start beside it
            store.SelectTask(task.Id);
            store.DismissProblem();
            store.AskDeleteTask();
            Assert.Null(store.Confirm);
            Assert.Equal(why, store.Problem?.Text);
            store.AskDiscardEdits(task);
            Assert.Null(store.Confirm);
            Assert.True(store.ToggleDone(task.Id).IsCompleted);   // ticked twice
            Assert.False(task.Done);

            // Closed now, the window waits for it.
            app.Window.Close();
            app.Pump();
            Assert.True(app.Window.IsVisible);

            finish.Set();
            app.Wait(recording);
        }
        finally { finish.Set(); }
        app.Wait(saving);
        app.Wait(store.Keeping);

        Assert.True(task.Done);
        Assert.False(store.IsInUse(app.Project.Id));
        Assert.Single(task.Recordings);
        Assert.Equal("recorded\n", store.TaskTexts(task, "css/banner.css").After);
        Assert.Equal(prompts, app.Agent.Prompts.Count);
        app.Pump();
        Assert.False(app.Window.IsVisible);
    }

    [AvaloniaFact]
    public void The_brief_of_a_feature_with_many_tasks_keeps_the_rules_and_the_newest_work()
    {
        using var app = new AppHarness();
        for (var i = 1; i <= 300; i++)
            app.Store.D.Tasks.Add(new WorkTask
            {
                Id = "t-old" + i, Node = app.BannerNode, Title = $"Change number {i}", Time = i, Done = true,
                Recordings = [new Recording { Group = "none" + i, Time = WorkspaceStore.Now + i, Reply = $"Reply {i}: " + new string('x', 250) }],
            });
        var brief = app.Store.Brief(app.Banner).ReplaceLineEndings("\n");

        Assert.InRange(brief.Length, WorkspaceStore.BriefLimit * 3 / 4, WorkspaceStore.BriefLimit);
        Assert.Contains("Feature names are not folder names", brief);
        Assert.Contains("Keep replies short", brief);
        Assert.Contains("\n- css/banner.css: What css/banner.css is for.\n", brief);
        // The newest in full, then titles only, then how many there is no room for.
        Assert.Contains("“Change number 300”. Reply 300: x", brief);
        Assert.Contains("“Change number 299”. Reply 299: x", brief);
        var lines = brief.Split('\n');
        var titles = lines.Where(l => l.EndsWith("”.", StringComparison.Ordinal)).ToList();
        Assert.True(titles.Count > 50, $"{titles.Count} older tasks are named.");
        var shown = lines.Count(l => l.StartsWith("- /Banner: “", StringComparison.Ordinal));
        Assert.Equal($"- and {301 - shown} older tasks.", lines[^1]);
        Assert.Equal(Enumerable.Range(0, shown).Select(i => $"“Change number {300 - i}”"),
            lines.Where(l => l.StartsWith("- /Banner: “", StringComparison.Ordinal)).Select(l => l[11..(l.IndexOf('”') + 1)]));
    }

    [AvaloniaFact]
    public void An_agents_steps_are_drawn_a_few_times_a_second_and_none_is_left_out()
    {
        using var app = new AppHarness();
        app.Store.SelectNode(app.BannerNode);
        app.Prompt("Look around", () => { });
        var agent = new Stepping();
        app.Store.Runner = _ => agent;
        var drawn = 0;
        app.Store.Changed += () => drawn++;

        var run = app.Store.Send("Look at everything");
        var until = DateTime.UtcNow.AddSeconds(30);
        // The last step is shown while the agent goes on working.
        while (!app.Texts("Read file 200").Any())
        {
            Assert.True(DateTime.UtcNow < until, "The last step isn't shown.");
            app.Pump(1);
            Thread.Sleep(5);
        }
        Assert.False(run.IsCompleted);
        Assert.InRange(drawn, 1, 60);
        Assert.Contains("Read file 200", File.ReadAllText(app.DataFile));
        agent.Finish.SetResult();
        app.Wait(run);
        Assert.Equal(200, app.Store.Task(app.Store.U.Task)!.Messages.Count(m => m.Text.StartsWith("Read file ", StringComparison.Ordinal)));
    }

    /// <summary>Takes 200 steps at once, and finishes when it is told to.</summary>
    private sealed class Stepping : IAgent
    {
        public TaskCompletionSource Finish { get; } = new();

        public async Task<AgentResult> RunAsync(AgentRequest request, Action<AgentEvent> onEvent, CancellationToken cancel)
        {
            for (var i = 1; i <= 200; i++) onEvent(new AgentEvent("tool", "Read file " + i));
            await Finish.Task;
            return new AgentResult("session", "Done.", null);
        }
    }
}
