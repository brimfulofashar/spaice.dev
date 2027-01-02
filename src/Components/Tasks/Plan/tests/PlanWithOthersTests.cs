using spaice.dev.App.Agents;
using spaice.dev.App.Base;
using spaice.dev.App.Model;
using spaice.dev.Tasks;
using Avalonia.Controls;
using Avalonia.Headless.XUnit;
using Avalonia.VisualTree;
using Xunit;

namespace spaice.dev.App.Tests;

// How plans go together with what else tasks do. Each is a part of the class with the tests of that, whose helpers it uses.

public sealed partial class HandOverTests
{
    [AvaloniaFact]
    public void A_part_of_a_plan_can_ask_and_the_plan_goes_on_after()
    {
        using var app = Open(r =>
        {
            if (r.Also is not null) { Put(r.Also, "css/footer.css", ".note {}\n"); Put(r.Folder, "css/button.css", "b {}\n"); return "Built."; }
            return r.Prompt.StartsWith("Build a button", StringComparison.Ordinal) ? Asks("Footer") : "Done.";
        });
        app.Agent.TaskPlan = _ => """{"parts":[{"feature":"/Button","new":true,"purpose":"A button.","work":"Build a button"},{"feature":"/Banner","work":"Use it","uses":["/Button"]}]}""";
        var (t, run) = Start(app, "Banner", "Add a button to the banner");
        app.Wait(run);
        app.Agent.TaskPlan = null;
        app.Wait(app.Store.Planning.ApproveTaskPlan(t.Id));
        Settle(app);
        var part = app.Store.Data.D.Tasks.Single(x => x.PartOf == t.Id);
        Assert.Equal((true, true), (part.Done, AskedOf(app, part).Done));
        Assert.Equal((null, "Done."), (t.Queued, t.Reply));

        // With the other feature's edits in the way, the plan stops there, and goes on once that is answered.
        app.Agent.Work = r =>
        {
            if (r.Prompt == "Make the footer grey") { Put(r.Folder, "css/grey.css", "footer {}\n"); return "Grey."; }
            if (r.Also is not null) { Put(r.Also, "css/more.css", ".note {}\n"); Put(r.Folder, "css/link.css", "b {}\n"); return "Built."; }
            return r.Prompt.StartsWith("Build a link", StringComparison.Ordinal) ? Asks("Footer") : "Done with it.";
        };
        app.Done(t.Id);
        app.Wait(Start(app, "Footer", "Make the footer grey").Run);
        app.Agent.TaskPlan = _ => """{"parts":[{"feature":"/Link","new":true,"purpose":"A link.","work":"Build a link"},{"feature":"/Banner","work":"Use it","uses":["/Link"]}]}""";
        var (u, second) = Start(app, "Banner", "Add a link to the banner");
        app.Wait(second);
        app.Wait(app.Store.Planning.ApproveTaskPlan(u.Id));
        Settle(app);
        var link = app.Store.Data.D.Tasks.Single(x => x.PartOf == u.Id);
        Assert.False(link.Done);
        Assert.Contains("waits for a change in another feature", app.Store.Plans.PlanStatus(u)!.Value.Text);
        app.Wait(app.Store.HandOvers.HandOverGo(link.Id));
        Settle(app);
        Assert.True(link.Done);
        Assert.Equal((null, "Done with it."), (u.Queued, u.Reply));
    }
}

public partial class JobTests
{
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

public sealed partial class RejectTests
{
    [AvaloniaFact]
    public void A_plan_goes_on_without_a_rejected_part()
    {
        using var app = new AppHarness();
        app.Store.Navigation.SelectNode(app.BannerNode);
        app.Store.Navigation.ClearTask();
        app.Agent.TaskPlan = _ => """
            {"parts":[{"feature":"/Icon","new":true,"work":"Build an icon"},{"feature":"/Button","new":true,"work":"Build a button","uses":["/Icon"]},{"feature":"/Banner","work":"Use it","uses":["/Button"]}]}
            """;
        app.Wait(app.Store.Prompts.Send("Make the page"));
        app.Agent.TaskPlan = null;
        var t = app.Store.TaskBook.Task(app.Store.Data.U.Task)!;

        // A task whose plan waits for an answer can be rejected, and has its plan back afterwards.
        Command(app, "/reject");
        Assert.True(t is { Rejected: true, Plan: not null });
        Assert.Empty(app.Texts("Where this work goes"));
        Assert.Empty(app.Store.AllWork.Work());
        Command(app, "/plan go");
        Assert.StartsWith("This task was rejected.", app.Store.CommandLog.Shell[^1].Text);
        Assert.Single(app.Store.Data.D.Tasks, x => x.Node == t.Node && !x.Done || x.Rejected);
        Command(app, "/reopen");
        Assert.NotEmpty(app.Texts("Where this work goes"));

        // The icon fails: the button, which needs it, waits.
        app.Agent.Error = "No more today.";
        app.Wait(app.Store.Planning.ApproveTaskPlan(t.Id));
        app.Agent.Error = null;
        WorkTask Part(string f) => app.Store.Data.D.Tasks.Single(x => x.PartOf == t.Id && x.Node == Tree.NodeId(app.Project.Id, f));
        var (icon, button) = (Part("Icon"), Part("Button"));
        Assert.True(!icon.Done && button.Queued is not null && !app.Store.Plans.CanContinuePlan(t));

        // Rejected, it isn't waited for: the plan can go on when the user says so, and the button does without it.
        var runs = app.Agent.Prompts.Count;
        app.Wait(app.Store.Rejecting.Reject(icon.Id, "No pictures"));
        Assert.Equal(runs, app.Agent.Prompts.Count);
        Assert.True(app.Store.Plans.CanContinuePlan(t));
        app.Agent.Work = _ => { app.Write("button.html", "<b>\n"); return "Built."; };
        app.Wait(app.Store.Plans.ContinuePlan(t.Id));
        Assert.Contains(app.Agent.Prompts, r => r.Prompt.StartsWith("Build a button", StringComparison.Ordinal) && r.Prompt.Contains("“Build an icon” in /Icon was to come before this. The user rejected it, saying: “No pictures”. So it isn't there: do without it. Don't build it"));
        // What the agent is told of the plan doesn't name it as something that is there, or that others build.
        foreach (var brief in app.Agent.Prompts.Skip(runs).Select(r => r.System!))
        {
            Assert.Contains("The user rejected a part of the plan for this work, so nothing of it is there: “Build an icon” in /Icon, saying: “No pictures”.", brief);
            Assert.DoesNotContain("/Icon: Build an icon", brief);
            Assert.DoesNotContain("- /Icon", string.Concat(brief.Split("This feature uses the features below").Skip(1)));
        }
        Assert.Contains("- /Button: “Build a button”", app.Agent.Prompts[^1].System);
        Assert.True(button is { Done: true, Rejected: false });
        Assert.DoesNotContain(button.Messages, m => m.Text.Contains("uses /Icon"));   // it's empty
        Assert.Null(t.Queued);
        Assert.StartsWith("Make the page\n\n“Build an icon” in /Icon was to come before this. The user rejected it", app.Agent.Prompts[^1].Prompt);

        // Rejecting a task whose plan wasn't built takes the parts nobody began along, and brings them back.
        app.Store.Navigation.ClearTask();
        app.Store.Navigation.SelectNode(app.BannerNode);
        app.Agent.TaskPlan = _ => """{"parts":[{"feature":"/Icon","work":"Build a star"},{"feature":"/Button","work":"Build a switch","uses":["/Icon"]},{"feature":"/Banner","work":"Use both"}]}""";
        app.Wait(app.Store.Prompts.Send("Make another"));
        app.Agent.TaskPlan = null;
        var two = app.Store.TaskBook.Task(app.Store.Data.U.Task)!;
        app.Agent.Error = "No more today.";
        app.Wait(app.Store.Planning.ApproveTaskPlan(two.Id));
        app.Agent.Error = null;
        var parts = app.Store.Data.D.Tasks.Where(x => x.PartOf == two.Id).ToList();
        app.Wait(app.Store.Rejecting.Reject(two.Id));
        Assert.Equal([false, true], parts.Select(x => x.Rejected));
        Assert.Null(app.Store.Plans.PlanStatus(two));
        app.Wait(app.Store.Reopening.ToggleDone(two.Id));
        Assert.All(parts, x => Assert.False(x.Rejected));
    }
}

public sealed partial class WorkListTests
{
    [AvaloniaFact]
    public void A_plan_shows_the_part_it_waits_for()
    {
        using var app = new AppHarness();
        app.Store.Navigation.SelectNode(app.BannerNode);
        app.Store.Navigation.ClearTask();
        app.Agent.TaskPlan = _ => """{"parts":[{"feature":"Icons","new":true,"work":"Build an icon."},{"feature":"Banner","work":"Use it.","uses":["Icons"]}]}""";
        app.Wait(app.Store.Prompts.Send("Add an icon"));
        var whole = app.Store.Data.D.Tasks.Single(t => t.Title == "Add an icon");
        Assert.Equal((WorkKind.You, "plan to review"), (ItemOf(app, whole).Kind, ItemOf(app, whole).State));
        app.Agent.Hold = new TaskCompletionSource();
        var plan = app.Store.PromptLine.Submit("/plan go")!;
        Until(app, () => app.Store.Activity.Running.Count > 0);
        var part = app.Store.Data.D.Tasks.Single(t => t.Title == "Build an icon.");
        Assert.Equal((WorkKind.Waiting, "building part 1 of 2", "waits for “Build an icon.” in /Icons"), (ItemOf(app, whole).Kind, ItemOf(app, whole).State, ItemOf(app, whole).Why));
        Assert.Equal((WorkKind.Working, "part of the plan of “Add an icon”"), (ItemOf(app, part).Kind, ItemOf(app, part).Why));
        Assert.Equal(2, app.Store.AllWork.Work().Count);

        // Stopping the plan stops the part it is at.
        Run(app, $"/stop {ItemOf(app, whole).Number}");
        Assert.Equal("Stopping the work on “Build an icon.” in /Icons. The rest of the plan waits.", Said(app));
        app.Wait(plan);
        Assert.Equal(WorkKind.You, ItemOf(app, whole).Kind);
    }
}

public sealed partial class PlanPartsTests
{
    [AvaloniaFact]
    public void A_part_can_ask_for_a_change_where_another_part_is_being_built_and_the_plan_goes_on_after()
    {
        using var app = new AppHarness();
        var t = Planned(app, """
            {"parts":[{"feature":"/One","new":true,"work":"Build one"},{"feature":"/Two","new":true,"work":"Build two"},{"feature":"/Banner","work":"Use them","uses":["/One","/Two"]}]}
            """);
        var runs = new Runs(app) { Answer = r => r.Prompt == "Build one" ? "Two has to help.\n\n```handover\nfeature: /Two\nchange: Add help\n```" : "Built." };
        var plan = app.Store.Planning.ApproveTaskPlan(t.Id);
        runs.UntilBegun("Build one", "Build two");
        var (one, two) = (Part(app, "One"), Part(app, "Two"));

        runs.End("Build one");
        runs.Until(() => app.Store.TaskBook.IsHanding(one));
        Assert.StartsWith("Building part 2 of 3: “Build two” in /Two…\n“Build one” in /One waits for a change in another feature.", Status(app, t));
        Assert.Equal(2, runs.Begun.Count);

        // The change is made once the other part is recorded, then the first goes on and is recorded too, and the task follows.
        app.Agent.Hold = null;
        app.Agent.Work = r => { runs.Begun.Add(r.Prompt.Split('\n')[0]); app.Agent.Hold = null; app.Write($"parts/{runs.Begun.Count}.js", "// more\n"); return "Went on."; };
        runs.End("Build two");
        app.Wait(plan);
        runs.Until(() => runs.Begun.Contains("Make the page") && app.Store.Activity.Running.Count == 0);
        app.WaitIdle();
        Assert.True(one.Done && two.Done);
        Assert.Equal("Add help", runs.Begun[2]);
        Assert.Equal("Make the page", runs.Begun[^1]);
        Assert.Null(app.Store.Plans.PlanStatus(t));
    }
}
