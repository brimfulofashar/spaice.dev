using spaice.dev.App.Base;
using spaice.dev.App.Model;
using Avalonia.Controls;
using Avalonia.Headless.XUnit;
using Avalonia.VisualTree;
using Xunit;

namespace spaice.dev.App.Tests;

/// <summary>Work that goes on where the user isn't: a line above the prompt says so, as a shell reports its background jobs.</summary>
public partial class JobTests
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

    /// <summary>Sends a prompt whose run goes on until <see cref="Finish"/>.</summary>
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
        Assert.Equal($"[1] {(app.PlansTasks ? "planning" : "working")}: Make the banner red in /Banner", Line(app));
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
        var run = Begin(app, "Make the banner red", () => { app.Write("css/banner.css", "red\n"); app.Agent.Error = "Out of tokens."; });
        app.Store.Navigation.SelectNode(Tree.NodeId(app.Project.Id, "Menu"));
        app.Pump();
        // What ended comes before what goes on.
        Assert.Equal(["[1] answered: What is this?", $"[2] {(app.PlansTasks ? "planning" : "working")}: Make the banner red in /Banner"], Jobs(app));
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
}
