using spaice.dev.App.Base;
using spaice.dev.App.Model;
using Avalonia.Controls;
using Avalonia.Headless.XUnit;
using Avalonia.VisualTree;
using Xunit;

namespace spaice.dev.App.Tests;

/// <summary>Work that goes on where the user isn't: a line above the prompt says so, as a shell reports its background jobs.</summary>
public class JobTests
{
    static void Run(AppHarness app, string command)
    {
        app.Wait(app.Store.PromptLine.Submit(command)!);
        app.Pump();
    }

    static List<string> Jobs(AppHarness app) => app.Store.JobList.JobsElsewhere().Select(j => $"[{j.Number}] {app.Store.AllWork.JobText(j)}").ToList();

    /// <summary>The line above the Chat blade's prompt, as drawn; null when there is none.</summary>
    static string? Line(AppHarness app)
        => app.All<Border>().First(b => b.Classes.Contains("chat")).GetVisualDescendants().OfType<DockPanel>().FirstOrDefault(d => d.Classes.Contains("job"))
            ?.GetVisualDescendants().OfType<Button>().First(b => b.Classes.Contains("goto")).GetVisualDescendants().OfType<TextBlock>().First().Text;

    static WorkTask New(AppHarness app, string title) => app.Store.Data.D.Tasks.Single(t => t.Title == title);

    /// <summary>Sends a prompt whose run goes on until <see cref="Finish"/>, once its task is planned.</summary>
    static Task Begin(AppHarness app, string prompt, Action work)
    {
        app.Agent.Work = _ => { work(); return "Done so."; };
        app.Agent.Hold = new TaskCompletionSource();
        var run = app.Store.PromptLine.Submit(prompt)!;
        app.Pump();
        return run;
    }

    static void Finish(AppHarness app, Task run)
    {
        var hold = app.Agent.Hold!;
        app.Agent.Hold = null;
        hold.SetResult();
        app.Wait(run);
        app.Pump();
    }

    [AvaloniaFact]
    public void Work_goes_on_above_the_prompt_when_you_leave_it_and_its_end_is_told_until_you_have_been_there()
    {
        using var app = new AppHarness();
        app.NewFeature("Menu");
        app.Store.Navigation.SelectNode(app.BannerNode);
        var run = Begin(app, "Make the banner red", () => app.Write("css/banner.css", "red\n"));
        Assert.Empty(Jobs(app));   // it's here
        Assert.Null(Line(app));

        // In its feature the chat shows it; elsewhere, and on main, which only shows a line for it, the job does.
        Run(app, "/cd ..");
        Assert.Empty(Jobs(app));
        Run(app, "/cd /Menu");
        Assert.Equal("[1] planning: Make the banner red in /Banner", Line(app));
        Run(app, "/cd /");
        Assert.Single(Jobs(app));
        Run(app, "/cd /Menu");

        Finish(app, run);
        Assert.Equal("[1] finished: Make the banner red in /Banner", Line(app));
        app.Screenshot("64-job-finished");
        Run(app, "/cd /");
        Assert.Single(Jobs(app));

        // Typing its number, or clicking it, goes there: then it is no news any more.
        Run(app, "/jobs 1");
        Assert.Equal(New(app, "Make the banner red").Id, app.Store.Data.U.Task);
        Assert.Equal(app.Store.Places.Place, app.Store.CommandLog.Shell[^1].At);
        Assert.Null(Line(app));
        Run(app, "/cd /Menu");
        Assert.Empty(Jobs(app));
        Run(app, "/jobs");
        Assert.Equal("[1] edits not recorded yet: Make the banner red in /Banner", app.Store.CommandLog.Shell[^1].Text);
        Run(app, "/jobs 2");
        Assert.Equal(("err", "There's no job 2. /jobs lists them."), (app.Store.CommandLog.Shell[^1].Who, app.Store.CommandLog.Shell[^1].Text));
    }

    [AvaloniaFact]
    public void What_ends_where_you_are_or_was_stopped_is_not_told()
    {
        using var app = new AppHarness();
        app.NewFeature("Menu");
        app.Store.Navigation.SelectNode(app.BannerNode);
        app.Prompt("Make it red", () => app.Write("css/banner.css", "red\n"));
        Run(app, "/cd /Menu");
        Assert.Empty(Jobs(app));

        app.Store.Navigation.SelectTask(New(app, "Make it red").Id);
        var run = Begin(app, "Now blue", () => app.Write("css/banner.css", "blue\n"));
        Run(app, "/cd /Menu");
        Assert.Equal(["[1] working: Make it red in /Banner"], Jobs(app));
        Run(app, "/stop");
        app.Wait(run);
        app.Pump();
        Assert.Null(Line(app));
    }

    [AvaloniaFact]
    public void Several_jobs_show_the_last_that_ended_with_the_number_of_others_and_the_list_has_them_all()
    {
        using var app = new AppHarness();
        app.NewFeature("Menu");
        app.Store.Navigation.SelectNode(app.RootNode);
        var ask = Begin(app, "What is this?", () => { });
        Run(app, "/cd /Menu");
        Assert.Equal("[1] answering: What is this?", Line(app));
        Finish(app, ask);

        app.Store.Navigation.SelectNode(app.BannerNode);
        var run = Begin(app, "Make the banner red", () => app.Write("css/banner.css", "red\n"));
        app.Store.Navigation.SelectNode(Tree.NodeId(app.Project.Id, "Menu"));
        app.Pump();
        // What ended comes before what goes on.
        Assert.Equal(["[1] answered: What is this?", "[2] planning: Make the banner red in /Banner"], Jobs(app));
        app.Agent.Error = "Out of tokens.";
        Finish(app, run);
        app.Agent.Error = null;
        Assert.Equal("[2] problem: Make the banner red in /Banner", Line(app));
        app.Screenshot("65-jobs");
        app.Click(app.ButtonWithText("1 more"));
        Assert.Equal("[1] answered: What is this?\n[2] problem: Make the banner red in /Banner\n    Out of tokens.", app.Store.CommandLog.Shell[^1].Text);

        app.Click(app.All<Button>().First(b => Avalonia.Automation.AutomationProperties.GetName(b) == "Drop the reports"));   // both chats have it
        Assert.Empty(Jobs(app));
        Assert.Equal("/jobs clear", app.Store.CommandLog.Shell[^1].Text);
        // Its edits are still there to record or discard.
        Assert.Equal(["2", "open", "clear", "most "], app.Store.Completion.Suggest("/jobs ").Select(s => s.Label));
    }

    [AvaloniaFact]
    public void A_recording_you_walk_away_from_is_told_too()
    {
        using var app = new AppHarness();
        app.NewFeature("Menu");
        app.Store.Navigation.SelectNode(app.BannerNode);
        app.Prompt("Make the banner red", () => app.Write("css/banner.css", "red\n"));
        var done = app.Store.PromptLine.Submit("/done")!;
        app.Store.Navigation.SelectNode(Tree.NodeId(app.Project.Id, "Menu"));
        Assert.Equal(["[1] recording: Make the banner red in /Banner"], Jobs(app));
        app.Wait(done);
        app.Pump();
        Assert.Equal(["[1] recorded: Make the banner red in /Banner"], Jobs(app));
        app.Store.Data.D.Tasks.Remove(New(app, "Make the banner red"));
        Assert.Empty(Jobs(app));
    }

    [AvaloniaFact]
    public void A_plans_parts_show_under_the_task_that_started_them_and_are_one_job()
    {
        using var app = new AppHarness();
        app.NewFeature("Components");
        app.NewFeature("Hero", Tree.NodeId(app.Project.Id, "Components"));
        app.NewFeature("Menu");
        var hero = Tree.NodeId(app.Project.Id, "Components/Hero");
        app.Store.Navigation.SelectNode(hero);
        app.Agent.TaskPlan = _ => """
            {"parts":[{"feature":"Icons","new":true,"purpose":"Icons.","work":"Build an icon."},
                      {"feature":"Buttons","new":true,"purpose":"Buttons.","work":"Build a button.","uses":["Icons"]},
                      {"feature":"Components/Hero","work":"Build the hero.","uses":["Buttons"]}]}
            """;
        app.Agent.Hold = new TaskCompletionSource();
        var planned = app.Store.PromptLine.Submit("Create a hero")!;
        app.Store.Navigation.SelectNode(Tree.NodeId(app.Project.Id, "Menu"));
        Finish(app, planned);
        Assert.Equal("[1] plan to review: Create a hero in /Components/Hero", Line(app));
        var task = New(app, "Create a hero");
        app.Store.Navigation.GoTo(task);

        app.Agent.Work = r =>
        {
            var name = r.System!.Contains("in the feature /Icons of") ? "icon" : r.System.Contains("in the feature /Buttons of") ? "button" : "hero";
            app.Write(name + ".js", name + "\n");
            return $"Made the {name}.";
        };
        app.Agent.Hold = new TaskCompletionSource();
        var plan = app.Store.PromptLine.Submit("/plan go")!;
        // Its agent is at work, and has said what the part is called.
        var until = DateTime.UtcNow.AddSeconds(60);
        while (!app.Store.Activity.Running.Select(app.Store.TaskBook.Task).Any(x => x is { Unnamed: false }) && DateTime.UtcNow < until) app.Pump(1);
        app.Pump();

        // Under the task: the part being built, which its agent has named by now, then the one that waits, each with its feature and no heading for it.
        string[] Shown() => app.Store.Conversation.Chat().Blocks.Where(b => b.Depth > 0).Select(b => $"{b.Depth} {b.Task!.Title} {(b.IsPart ? "part" : "")} {b.Feature}".TrimEnd()).ToArray();
        Assert.Equal(["1 Build an icon part", "1 Build a button. part"], Shown());
        Assert.NotEmpty(app.Texts("[ ] ↳ Build a button."));
        Assert.Contains(app.All<TextBlock>(), t => t.Text?.StartsWith("part in /Buttons · waits for its turn in the plan") == true);
        app.Screenshot("66-plan-parts");

        // Elsewhere, it is one job, whichever part is being built.
        Run(app, "/cd /Menu");
        Assert.Equal(["[1] building part 1 of 3: Create a hero in /Components/Hero"], Jobs(app));
        app.Screenshot("67-plan-job");
        var hold = app.Agent.Hold;
        app.Agent.Hold = null;
        hold.SetResult();
        app.Wait(plan);
        app.WaitForAgent();
        Assert.Equal(["[1] finished: Create a hero in /Components/Hero"], Jobs(app));

        // In the task, the parts come before its own turn, with what was asked, answered and recorded.
        Run(app, "/jobs 1");
        Assert.Equal(["1 Build an icon part", "1 Build a button part"], Shown());
        var icon = app.Store.Conversation.Chat().Blocks.First(b => b.IsPart);
        Assert.Equal(["you", "claude", "note"], icon.Entries.Select(e => e.Message!.Who));
        Assert.True(icon.Task!.Done);
        app.Screenshot("68-plan-done");

        // A part goes to its own feature, by a command that does the same; there it is a task like any other.
        app.MouseClick(app.All<Button>().First(b => b.Classes.Contains("task") && b.GetVisualDescendants().OfType<TextBlock>().Any(t => t.Text == "[✔] ↳ Build an icon")));
        Assert.Equal((icon.Task.Node, icon.Task.Id), (app.Store.Data.U.Node, app.Store.Data.U.Task));
        Assert.Equal("/cd /Icons; /task Build an icon", app.Store.CommandLog.Shell[^1].Text);
        Run(app, "/cd ..");
        Assert.Equal(["1 Build an icon"], Shown());

        // From the task's feature the parts are a level further down, still under it; from main too, once.
        app.Store.Navigation.SelectNode(hero);
        Assert.Equal(["1 Create a hero", "2 Build an icon part", "2 Build a button part", "1 Create a hero"], Shown());
        app.Store.Navigation.SelectNode(app.RootNode);
        Assert.Equal(1, app.Store.Conversation.Chat().Blocks.Count(b => b.Task == icon.Task));
        Assert.DoesNotContain(app.Store.Conversation.Chat().Blocks, b => b.Feature == "/Icons");
        // /clear in the task clears what was typed in its parts too, as that shows there.
        app.Store.Navigation.GoTo(icon.Task);
        Run(app, "/why");
        app.Store.Navigation.GoTo(task);
        Assert.Contains(app.Store.CommandLog.Shell, l => l.At.Task == icon.Task.Id);
        Run(app, "/clear");
        Assert.DoesNotContain(app.Store.CommandLog.Shell, l => l.At.Task == icon.Task.Id);
    }

    [AvaloniaFact]
    public void A_plan_that_stops_at_a_part_says_so_elsewhere()
    {
        using var app = new AppHarness();
        app.NewFeature("Menu");
        app.Store.Navigation.SelectNode(app.BannerNode);
        app.Agent.TaskPlan = _ => """{"parts":[{"feature":"Icons","new":true,"work":"Build an icon."},{"feature":"Banner","work":"Use it.","uses":["Icons"]}]}""";
        app.Wait(app.Store.Prompts.Send("Add an icon"));
        app.Agent.Hold = new TaskCompletionSource();
        app.Agent.Error = "Too many turns.";
        var plan = app.Store.PromptLine.Submit("/plan go")!;
        while (app.Store.Activity.Running.Count == 0) app.Pump(1);
        Run(app, "/cd /Menu");
        Finish(app, plan);
        app.Agent.Error = null;
        Assert.Equal("[1] plan waits for “Build an icon”: Add an icon in /Banner", Line(app));
    }
}
