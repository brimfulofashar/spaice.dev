using AIWorkspace.App.Model;
using AIWorkspace.App.Services;
using Avalonia.Controls;
using Avalonia.Headless.XUnit;
using Xunit;

namespace AIWorkspace.App.Tests;

/// <summary>A new task is planned among the features first; a plan that spreads waits for approval, then builds in order.</summary>
public class TaskPlanTests
{
    static readonly HashSet<string> Features = new(["Components", "Components/Hero", "Components/CallToAction", "Pages"], StringComparer.Ordinal);

    [Fact]
    public void Work_planned_for_main_is_the_tasks_own_and_a_feature_can_use_any_but_those_it_is_in()
    {
        // The task is in /Site: Claude Code put the page in /main/Pages (main is only where the tree starts), and had /Site use it.
        var parts = WorkspaceStore.ParseTaskPlan("""
            {"parts":[{"feature":"/main/Pages","work":"Build the home page.","uses":[]},
                      {"feature":"/main","work":"Link it from the site.","uses":["/Pages"]}]}
            """, "Site", new HashSet<string>(Features) { "Site" })!;

        Assert.Equal(["Pages", "Site"], parts.Select(x => x.Feature));
        Assert.Equal(["Pages"], parts[1].Uses);
        Assert.True(WorkspaceStore.Usable("Components/Hero", "Pages"));   // beside it
        Assert.True(WorkspaceStore.Usable("Components", "Components/Hero"));       // under it: nothing is copied into either
        Assert.False(WorkspaceStore.Usable("Components/Hero", "Components"));      // its parent: it has those files
    }

    [Fact]
    public void A_plan_is_put_in_build_order_with_full_paths_and_parents_for_new_features()
    {
        // Claude Code left out "", put Hero first and used Hero's own parent; it proposed a new feature two levels down.
        var parts = WorkspaceStore.ParseTaskPlan("""
            Here is the plan: {"parts":[
              {"feature":"Components/Hero","work":"Build the hero.","uses":["/Components/CallToAction","Components","Media/Image"]},
              {"feature":"/Components/CallToAction","new":true,"work":"Build a reusable call to action.","uses":[]},
              {"feature":"Media/Image","new":true,"purpose":"Responsive images.","work":"Build an image component.","uses":[]},
              {"feature":"Bad Name","work":"Ignored."}]}
            """, "Components/Hero", Features)!;

        Assert.Equal(["Components/CallToAction", "Media", "Media/Image", "Components/Hero"], parts.Select(x => x.Feature));
        Assert.False(parts[0].New);   // it's there already, whatever the plan said
        Assert.True(parts[1].New && parts[1].Work.Length == 0);   // made to hold the new feature
        Assert.Equal(("Responsive images.", true), (parts[2].Purpose, parts[2].New));
        Assert.Equal(["Components/CallToAction", "Media/Image"], parts[3].Uses);   // not its own parent
        Assert.True(WorkspaceStore.Spreads(parts));

        // All in the task's own feature: it doesn't spread, so the task just starts.
        var here = WorkspaceStore.ParseTaskPlan("""{"parts":[{"feature":"Components/Hero","work":"All of it.","uses":[]}]}""", "Components/Hero", Features)!;
        Assert.False(WorkspaceStore.Spreads(here));
        Assert.False(WorkspaceStore.Spreads(WorkspaceStore.ParseTaskPlan("""{"parts":[]}""", "Components/Hero", Features)!));
        Assert.Null(WorkspaceStore.ParseTaskPlan("I couldn't decide.", "Components/Hero", Features));

        // A "new" feature named like one that's there, elsewhere in the tree, is that one.
        var again = WorkspaceStore.ParseTaskPlan("""
            {"parts":[{"feature":"Shared/Call-To-Action","new":true,"purpose":"CTA.","work":"A CTA."},
                      {"feature":"Components/Hero","work":"The hero.","uses":["Shared/Call-To-Action"]}]}
            """, "Components/Hero", Features)!;
        Assert.Equal(["Components/CallToAction", "Components/Hero"], again.Select(x => x.Feature));
        Assert.False(again[0].New);
        Assert.Equal(["Components/CallToAction"], again[1].Uses);
    }

    [AvaloniaFact]
    public void A_planned_feature_whose_code_is_there_already_is_made_with_its_files_and_nothing_is_run_for_it()
    {
        using var app = new AppHarness();
        app.NewFeature("Site", app.RootNode);
        app.Agent.TaskPlan = _ => """
            {"parts":[{"feature":"Styles","new":true,"purpose":"How it looks.","work":"","files":["css/"],"uses":[]},
                      {"feature":"Site","work":"List what there is.","files":[],"uses":[]}]}
            """;
        var before = app.Agent.Prompts.Count;
        app.Prompt("Build a list of the features there are", () => { });
        Assert.NotNull(app.Store.Task(app.Store.U.Task)!.Plan);
        app.Wait(app.Store.Submit("/plan go")!);
        app.WaitForAgent();
        Assert.Contains("nobody is sent to build what is there", app.Agent.Requests.Last(r => r.Schema == WorkspaceStore.TaskPlanSchema).Prompt);
        Assert.Equal("Styles", app.Store.OwnersOf(app.Project.Id)["css/site.css"]);
        Assert.Equal("How it looks.", app.Project.Purposes["Styles"]);
        Assert.Equal(before + 1, app.Agent.Prompts.Count);   // the task itself, and none for Styles
        Assert.DoesNotContain(app.Store.D.Tasks, t => t.Node == WorkspaceStore.NodeId(app.Project.Id, "Styles"));
    }

    [AvaloniaFact]
    public void A_task_that_needs_another_feature_builds_it_there_first_and_then_builds_on_it()
    {
        using var app = new AppHarness();
        app.NewFeature("Components");
        var components = WorkspaceStore.NodeId(app.Project.Id, "Components");
        app.NewFeature("Hero", components);
        app.NewFeature("CallToAction", components);
        var hero = WorkspaceStore.NodeId(app.Project.Id, "Components/Hero");
        app.Store.SelectNode(hero);
        app.Store.SelectTask(null);

        // Claude Code plans: the call to action in its (empty) feature, using a new Icon feature; the hero uses the call to action.
        app.Agent.TaskPlan = r => """
            {"parts":[
              {"feature":"/Components/Hero","work":"Build the hero with an image, title, text and the call to action.","uses":["/Components/CallToAction"]},
              {"feature":"/Components/CallToAction","work":"Build a reusable call-to-action button component.","uses":["/Components/Icon"]},
              {"feature":"/Components/Icon","new":true,"purpose":"Small inline icons.","work":"Build an icon component.","uses":[]}]}
            """;
        var before = app.Agent.Prompts.Count;   // the seeded tasks'
        List<AgentRequest> Prompts() => app.Agent.Prompts.Skip(before).ToList();
        string? heroRead = null;
        var lockedOut = false;
        app.Agent.Work = r =>
        {
            if (r.System!.Contains("in the feature /Components/Icon of")) { app.Write("components/icon.js", "export const icon = 1;\n"); return "Made the icon."; }
            if (r.System.Contains("in the feature /Components/CallToAction of"))
            {
                // While the plan builds, its tasks' done boxes are shut: the icon part, done already, can't be reopened.
                var iconPart = app.Store.D.Tasks.Single(t => t.Node.EndsWith(":Components/Icon"));
                lockedOut = app.Store.ToggleDone(iconPart.Id).IsCompleted && iconPart.Done && app.Store.Problem?.Text.StartsWith("Its plan is building now") == true;
                app.Write("components/cta.js", "import './icon.js';\n");
                return "Made the call to action.";
            }
            heroRead = r.Read;
            Assert.False(File.Exists(Path.Combine(r.Folder, "components", "cta.js")));   // the folder holds only the hero's own work
            app.Write("components/hero.js", "import './cta.js';\n");
            return "Made the hero.";
        };
        app.Wait(app.Store.Send("Create the hero component with an image, title, text and a CTA"));
        app.Pump();

        // It spreads, so nothing is made yet: the plan waits, in build order, and the chat is shut until it's settled.
        var task = Assert.Single(app.Store.D.Tasks, t => t.Title.StartsWith("Create the hero"));
        Assert.Equal(["Components/Icon", "Components/CallToAction", "Components/Hero"], task.Plan!.Select(x => x.Feature));
        Assert.Empty(Prompts());
        Assert.False(app.Store.Sol(app.Project.Id)!.HasFeature("Components/Icon"));
        Assert.NotEmpty(app.Texts("Where this work goes"));
        Assert.NotEmpty(app.Texts("new feature"));
        // No more prompts until it's settled; the box still takes commands (/plan go, /plan here, /plan cancel).
        Assert.False(app.ButtonWithText("Send").IsEnabled);
        Assert.Equal("Review the plan first: /plan go, /plan here or /plan cancel.", app.Store.PromptBlocked());
        app.Screenshot("25-task-plan");

        app.Click(app.ButtonWithText("Go ahead"));
        app.Wait(Task.Run(() => { while (app.Store.Activity.Running.Count > 0 || Prompts().Count < 3) Thread.Sleep(5); }));
        app.WaitIdle();
        app.Pump();

        // The new feature was made with its purpose; each part ran as its own task in its feature, recorded there, in order.
        var s = app.Store.Sol(app.Project.Id)!;
        Assert.True(s.HasFeature("Components/Icon"));
        Assert.Equal("Small inline icons.", app.Project.Purposes["Components/Icon"]);
        var icon = Assert.Single(app.Store.D.Tasks, t => t.Node.EndsWith(":Components/Icon"));
        var cta = Assert.Single(app.Store.D.Tasks, t => t.Node.EndsWith(":Components/CallToAction"));
        Assert.All([icon, cta], x => Assert.True(x.Done && x.Recordings.Count == 1 && x.PartOf == task.Id,
            $"{x.Title}: done={x.Done} recs={x.Recordings.Count} | " + string.Join(" | ", x.Messages.Select(m => m.Who + ": " + m.Text))));
        Assert.Equal(["Build an icon component.", "Build a reusable call-to-action button component.", "Create the hero component with an image, title, text and a CTA"],
            Prompts().Select(r => r.Prompt));

        // The hero got a copy with the call to action's code (and the icon it uses) to read, outside the folder, and none of it
        // became the hero's: it is linked to them. The hero is left open.
        Assert.NotNull(heroRead);
        Assert.True(File.Exists(Path.Combine(heroRead, "components", "cta.js")) && File.Exists(Path.Combine(heroRead, "components", "icon.js")));
        Assert.False(Path.GetFullPath(heroRead).StartsWith(Path.GetFullPath(app.Folder), StringComparison.OrdinalIgnoreCase));
        var heroSet = s.SetOf("Components/Hero");
        Assert.All(icon.Recordings.Concat(cta.Recordings).SelectMany(r => s.Group(r.Group)), c => Assert.DoesNotContain(c.Id, heroSet));
        Assert.False(task.Done);
        Assert.True(app.Store.HasEdits(task));
        Assert.Contains(task.Messages, m => m.Who == "note" && m.Text.StartsWith("/Components/Hero uses /Components/CallToAction from now on"));
        Assert.True(lockedOut);
        Assert.Null(app.Store.PlanStatus(task));   // the parts are built; it's this task's turn, open as any task

        // Hero uses what the plan linked it to, though its code only names the call to action as a tag (no symbol ChangeGraph follows):
        // the Features panel's links and the half ticks of what a ticked feature uses say so.
        Assert.True(app.Store.HasDependencies(app.Project.Id));
        var (uses, _) = app.Store.LinksOf(hero);
        Assert.Contains(WorkspaceStore.NodeId(app.Project.Id, "Components/CallToAction"), uses);
        var (_, usedBy) = app.Store.LinksOf(WorkspaceStore.NodeId(app.Project.Id, "Components/CallToAction"));
        Assert.Contains(hero, usedBy);
        app.Store.ToggleCheck(hero);
        Assert.Contains("Components/CallToAction", app.Store.Selection(app.Project.Id).Uses);
        Assert.Contains("Components/Icon", app.Store.Selection(app.Project.Id).Uses);
        app.Pump();
        app.Screenshot("26-uses-after-plan");

        // The briefs: the part knows what it is part of, the hero what it uses, and every task that features aren't folders.
        var ctaBrief = Prompts()[1].System!;
        Assert.Contains("It is one part of the task “Create the hero component", ctaBrief);
        var heroBrief = Prompts()[2].System!;
        Assert.Contains("This feature uses the features below", heroBrief);
        Assert.Contains($"A copy of the solution with all of it is in {heroRead}", heroBrief);
        Assert.Null(Prompts()[0].Read);   // the icon uses nothing
        Assert.Contains("- /Components/CallToAction: “Build a reusable call-to-action button component.”", heroBrief);
        Assert.All(Prompts(), r => Assert.Contains("Feature names are not folder names", r.System));
        Assert.Contains("Feature names are not folder names", app.Agent.Requests.Last(r => r.Schema == WorkspaceStore.TaskPlanSchema).Prompt);
    }

    [AvaloniaFact]
    public void A_part_can_be_put_in_another_feature_and_a_stalled_plan_waits_once_then_goes_on_by_itself()
    {
        using var app = new AppHarness();
        app.NewFeature("Components");
        var components = WorkspaceStore.NodeId(app.Project.Id, "Components");
        app.NewFeature("Hero", components);
        app.NewFeature("CallToAction", components);
        var hero = WorkspaceStore.NodeId(app.Project.Id, "Components/Hero");
        app.Store.SelectNode(hero);
        app.Store.SelectTask(null);
        var before = app.Agent.Prompts.Count;

        // Claude Code proposes a new Button feature, though CallToAction is there: put the part in CallToAction instead.
        app.Agent.TaskPlan = _ => """
            {"parts":[{"feature":"Components/Button","new":true,"purpose":"Buttons.","work":"Build a CTA button."},
                      {"feature":"Components/Hero","work":"Build the hero.","uses":["Components/Button"]}]}
            """;
        app.Wait(app.Store.Send("Create a hero with a CTA"));
        var task = app.Store.D.Tasks.Single(t => t.Title == "Create a hero with a CTA");
        app.Pump();
        // The plan shows in both chats, the Chat blade's first.
        var place = app.All<ComboBox>().First(c => Avalonia.Automation.AutomationProperties.GetName(c) == "Put it in, for /Components/Button");
        place.SelectedItem = place.Items.Cast<object>().Single(o => o.ToString() == "/Components/CallToAction");
        app.Pump();
        Assert.Equal(["Components/CallToAction", "Components/Hero"], task.Plan!.Select(x => x.Feature));
        Assert.False(task.Plan[0].New);
        Assert.Equal(["Components/CallToAction"], task.Plan[1].Uses);
        Assert.Empty(app.Texts("new feature"));

        // The call to action's run has a problem: the plan stops there and says so once, with the task to open.
        app.Agent.Work = r =>
        {
            if (!r.System!.Contains("/Components/CallToAction of")) return "Made the hero.";
            app.Write("components/cta.js", "export const cta = 1;\n");
            return "Partly done.";
        };
        app.Agent.Error = "Claude Code stopped: too many turns.";
        app.Click(app.ButtonWithText("Go ahead"));
        app.Wait(Task.Run(() => { while (app.Store.Activity.Running.Count > 0) Thread.Sleep(5); }));
        app.WaitIdle();
        app.Agent.Error = null;
        Assert.False(app.Store.Sol(app.Project.Id)!.HasFeature("Components/Button"));
        var cta = app.Store.D.Tasks.Single(t => t.PartOf == task.Id);
        Assert.False(cta.Done);
        var status = app.Store.PlanStatus(task)!.Value;
        Assert.StartsWith("Waiting for “Build a CTA button.” in /Components/CallToAction", status.Text);
        Assert.Same(cta, status.Waiting);
        Assert.False(app.Store.CanContinuePlan(task));   // nothing to continue until it's done
        app.Store.SelectTask(task.Id);
        app.Pump();
        Assert.Empty(app.Texts("Continue the plan"));
        Assert.NotEmpty(app.Texts("Open that task"));
        app.Screenshot("27-plan-waiting");
        Assert.DoesNotContain(task.Messages, m => m.Text.StartsWith("Waiting for"));

        // Marking the part as done records it, and the plan goes on by itself: the hero takes it in and starts.
        app.Done(cta.Id);
        app.Wait(Task.Run(() => { while (app.Store.Activity.Running.Count > 0) Thread.Sleep(5); }));
        app.WaitIdle();
        Assert.True(cta.Done);
        Assert.Equal(1, cta.Recordings.Count);
        Assert.Equal("Create a hero with a CTA", app.Agent.Prompts.Last().Prompt);
        Assert.Equal(before + 2, app.Agent.Prompts.Count);
        Assert.Contains(task.Messages, m => m.Text.StartsWith("/Components/Hero uses /Components/CallToAction from now on"));
        Assert.Null(app.Store.PlanStatus(task));
    }

    [AvaloniaFact]
    public void A_plan_can_be_ignored_or_cancelled_and_a_task_that_fits_its_feature_just_starts()
    {
        using var app = new AppHarness();
        app.Store.SelectNode(app.BannerNode);
        app.Store.SelectTask(null);
        var before = app.Agent.Prompts.Count;   // the seeded tasks'
        var spreads = """{"parts":[{"feature":"Buttons","new":true,"work":"A close button."},{"feature":"Banner","work":"Use it.","uses":["Buttons"]}]}""";

        // Fits the feature: no plan to review, Claude Code starts at once.
        app.Prompt("Make the banner taller", () => app.Write("css/banner.css", ".banner { height: 80px; }\n"));
        Assert.Equal(before + 1, app.Agent.Prompts.Count);
        Assert.Null(app.Store.D.Tasks.Single(t => t.Title == "Make the banner taller").Plan);
        app.Done(app.Store.D.Tasks.Single(t => t.Title == "Make the banner taller").Id);

        // All here: the plan is dropped, nothing else is made, and Claude Code does all of it in the task's feature.
        app.Agent.TaskPlan = _ => spreads;
        app.Store.SelectTask(null);
        app.Agent.Work = _ => { app.Write("js/close.js", "close();\n"); return "Done."; };
        app.Wait(app.Store.Send("Add a close button"));
        var close = app.Store.D.Tasks.Single(t => t.Title == "Add a close button");
        Assert.NotNull(close.Plan);
        app.Wait(app.Store.AllHere(close.Id));
        Assert.Null(close.Plan);
        Assert.Equal(before + 2, app.Agent.Prompts.Count);
        Assert.False(app.Store.Sol(app.Project.Id)!.HasFeature("Buttons"));
        Assert.Equal(1, close.Messages.Count(m => m.Who == "you"));
        app.Done(close.Id);

        // Cancel: the task goes, and nothing was made.
        app.Store.SelectTask(null);
        app.Wait(app.Store.Send("Add another button"));
        var other = app.Store.D.Tasks.Single(t => t.Title == "Add another button");
        app.Store.CancelTaskPlan(other.Id);
        Assert.DoesNotContain(app.Store.D.Tasks, t => t.Title == "Add another button");
        Assert.Equal(before + 2, app.Agent.Prompts.Count);
    }
}
