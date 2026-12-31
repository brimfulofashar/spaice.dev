using AIWorkspace.App.Base;
using AIWorkspace.App.Changes;
using AIWorkspace.App.Model;
using AIWorkspace.App.Tasks;
using Avalonia.Controls;
using Avalonia.Headless.XUnit;
using Xunit;

namespace AIWorkspace.App.Tests;

/// <summary>The list of all work, with who waits for whom, and the warning when two tasks change the same places in a file.</summary>
public sealed class WorkListTests
{
    private const string Css = ".banner {\n  background: gold;\n  padding: 8px;\n}\n";

    private static void Run(AppHarness app, string command)
    {
        app.Wait(app.Store.PromptLine.Submit(command)!);
        app.Pump();
    }

    private static string Said(AppHarness app) => app.Store.CommandLog.Shell[^1].Text;

    private static string NodeOf(AppHarness app, string feature) => Tree.NodeId(app.Project.Id, feature);

    private static WorkItem ItemOf(AppHarness app, WorkTask t) => app.Store.AllWork.Work().Single(w => w.Task == t);

    /// <summary>A task in a feature that is left open with these edits.</summary>
    private static WorkTask Open(AppHarness app, string feature, string prompt, params (string Path, string Text)[] files)
    {
        app.Store.Navigation.SelectNode(NodeOf(app, feature));
        app.Store.Navigation.ClearTask();
        app.Prompt(prompt, () => { foreach (var (path, text) in files) app.Write(path, text); });
        Compared(app);
        return app.Store.TaskBook.Task(app.Store.Data.U.Task)!;
    }

    private static void Compared(AppHarness app)
    {
        app.Wait(app.Store.Overlaps.Comparing);
        app.Pump();
    }

    /// <summary>Runs the window's jobs until something is so, for a minute at most.</summary>
    private static void Until(AppHarness app, Func<bool> so)
    {
        for (var end = DateTime.UtcNow.AddMinutes(1); !so(); app.Pump())
            Assert.True(DateTime.UtcNow < end, "It didn't come to that in a minute.");
    }

    /// <summary>Starts tasks in Banner whose agents don't end until <see cref="AppHarness.Agent"/>'s Hold is set.</summary>
    private static List<(WorkTask Task, Task Run)> Begin(AppHarness app, params string[] prompts)
    {
        app.Agent.TaskPlan = null;
        app.Agent.Hold = new TaskCompletionSource();
        return prompts.Select(text =>
        {
            app.Store.Navigation.SelectNode(app.BannerNode);
            app.Store.Navigation.ClearTask();
            var run = app.Store.Prompts.Send(text);
            return (app.Store.TaskBook.Task(app.Store.Data.U.Task)!, run);
        }).ToList();
    }

    private static string Counts(AppHarness app) => string.Join(" · ", AllWork.WorkCounts(app.Store.AllWork.Work()).Select(c => c.Text));

    private static List<string> Notes(WorkTask t) => t.Messages.Where(m => m.Who == "note").Select(m => m.Text).ToList();

    [AvaloniaFact]
    public void The_list_has_what_is_at_work_and_what_waits_its_turn_and_each_can_be_reached_and_stopped()
    {
        using var app = new AppHarness();
        app.NewFeature("Menu");
        app.Store.Navigation.SelectNode(app.BannerNode);
        Assert.Empty(app.Store.AllWork.Work());
        Assert.DoesNotContain(app.All<Button>(), b => Avalonia.Automation.AutomationProperties.GetName(b) == "Work");
        Run(app, "/jobs");
        Assert.Equal("Nothing is going on, and nothing waits for you.", Said(app));

        Run(app, "/jobs most 1");
        var begun = Begin(app, "Add one", "Add two", "Add three");
        var (one, two, three) = (begun[0].Task, begun[1].Task, begun[2].Task);
        app.Store.Navigation.SelectNode(NodeOf(app, "Menu"));
        app.Pump();
        Assert.Equal("1 working · 2 waiting", Counts(app));
        Assert.Equal([(1, WorkKind.Working), (2, WorkKind.Waiting), (3, WorkKind.Waiting)], app.Store.AllWork.Work().Select(w => (w.Number, w.Kind)));
        Assert.Equal("next, when “Add one” ends; 1 agent may work at once", ItemOf(app, two).Why);
        Assert.Equal("1 task before it; 1 agent may work at once", ItemOf(app, three).Why);

        // The top bar opens the drawer, by a command that does the same. It lies over the blades, which stay as they
        // are and can be used.
        List<Avalonia.Rect> Blades() => app.All<Border>().Where(b => b.Classes.Contains("blade")).Select(b => b.Bounds).ToList();
        var before = Blades();
        app.Click(app.Named("Work"));
        Assert.True(app.Store.AllWork.WorkOpen);
        Assert.Equal(before, Blades());
        Assert.Equal("/jobs open", app.Store.CommandLog.Shell[^1].Text);
        app.Screenshot("90-work-list");
        Assert.NotEmpty(app.Texts("[2] Add two"));
        app.Store.Navigation.SelectNode(app.RootNode);
        app.Pump();
        Assert.NotEmpty(app.Texts("[2] Add two"));

        // Stopped from the list, one gives up its place, and the next moves up under the number it had.
        app.Click(app.Named("Stop job 2"));
        app.Wait(begun[1].Run);
        app.Pump();
        Assert.DoesNotContain(app.Store.AllWork.Work(), w => w.Task == two);
        Assert.Equal((3, "next, when “Add one” ends; 1 agent may work at once"), (ItemOf(app, three).Number, ItemOf(app, three).Why));
        Assert.Equal(["1", "3", "all"], app.Store.Completion.Suggest("/stop ").Select(s => s.Label));
        Run(app, "/stop 2");
        Assert.Equal("There's no job 2. /jobs lists them.", Said(app));

        // Its own button and Esc close it, and so does going to a task, which it would lie over.
        app.Click(app.Named("Close the list"));
        Assert.False(app.Store.AllWork.WorkOpen);
        app.Click(app.Named("Work"));
        app.PressKey(Avalonia.Input.Key.Escape, Avalonia.Input.PhysicalKey.Escape);
        Assert.False(app.Store.AllWork.WorkOpen);
        app.Click(app.Named("Work"));
        app.Click(app.ButtonWithText("[3] Add three"));
        Assert.Equal((three.Id, false), (app.Store.Data.U.Task, app.Store.AllWork.WorkOpen));
        Assert.Empty(app.Texts("[3] Add three"));
        app.Agent.Hold!.SetResult();
        app.Wait(begun[0].Run);
        app.Wait(begun[2].Run);
        Assert.Contains(one, app.Store.Data.D.Tasks);
    }

    [AvaloniaFact]
    public void Icons_beside_a_feature_say_what_goes_on_in_it_and_under_it_when_folded()
    {
        using var app = new AppHarness();
        app.NewFeature("Colours", app.BannerNode);
        // The icons beside a feature: what each says, by the look it has.
        List<string> Icons(string name)
            => app.All<StackPanel>().Where(p => p.Classes.Contains("marks") && p.Parent is DockPanel row && row.Children.OfType<TextBlock>().Any(t => t.Text == name))
                .SelectMany(p => p.Children).Select(c => c is PathIcon i ? i.Classes.Single(x => x is "working" or "waiting" or "you" or "clash" or "ended") + " " + Avalonia.Automation.AutomationProperties.GetName(i) : ((TextBlock)c).Text!).ToList();
        Assert.Empty(Icons("Banner"));

        Open(app, "Banner/Colours", "Make it blue", ("css/banner.css", Css.Replace("gold", "navy")));
        Open(app, "Banner/Colours", "Make it red", ("css/banner.css", Css.Replace("gold", "red")));
        Run(app, "/jobs most 1");
        app.Agent.Work = null;
        var begun = Begin(app, "Add one", "Add two");
        Until(app, () => Icons("Banner").Contains("working Add one: planning"));
        Assert.Equal(["working Add one: planning", "waiting Add two: waiting for its turn"], Icons("Banner"));
        var under = Icons("Colours");
        Assert.Equal(["you Make it blue: edits not recorded yet\nMake it red: edits not recorded yet", "2"], under.Take(2));
        Assert.StartsWith("clash “Make it red” changes the same places in css/banner.css", Assert.Single(under.Skip(2)));
        app.Screenshot("93-feature-icons");
        Run(app, "/theme dark");
        Run(app, "/jobs open");
        app.Screenshot("94-drawer-dark");
        Run(app, "/theme light");

        // Folded, a feature stands for those under it.
        app.Store.Navigation.SetFold(app.BannerNode, false);
        app.Pump();
        Assert.Equal(5, Icons("Banner").Count);
        app.Agent.Hold!.SetResult();
        foreach (var (_, run) in begun) app.Wait(run);
        app.Pump();
        app.Store.Navigation.SetFold(app.BannerNode, true);
        app.Pump();
        Assert.Empty(Icons("Banner"));
    }

    [AvaloniaFact]
    public void Edits_left_open_wait_for_you_and_their_folder_opens_from_the_list()
    {
        using var app = new AppHarness();
        var red = Open(app, "Banner", "Make it red", ("css/banner.css", Css.Replace("gold", "red")));
        app.Store.Navigation.SelectNode(app.RootNode);
        app.Pump();
        Assert.Equal((WorkKind.You, "edits not recorded yet", false), (ItemOf(app, red).Kind, ItemOf(app, red).State, ItemOf(app, red).CanStop));
        string? opened = null;
        app.Store.SolutionFolder.OpenPath = f => opened = f;
        Run(app, "/folder open 1");
        Assert.Equal(app.FolderOf(red), opened);
        Run(app, "/stop 1");
        Assert.Equal("Nothing goes on for “Make it red” that can be stopped.", Said(app));
        app.Done(red.Id);
        Assert.Equal("1 ended", Counts(app));
        Run(app, "/jobs clear");
        Assert.Empty(app.Store.AllWork.Work());
        Assert.DoesNotContain(app.All<Button>(), b => Avalonia.Automation.AutomationProperties.GetName(b) == "Work");
    }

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

    [AvaloniaFact]
    public void Two_tasks_in_the_same_places_are_told_once_and_until_one_is_out_of_the_way()
    {
        using var app = new AppHarness();
        var blue = Open(app, "Banner", "Make it blue", ("css/banner.css", Css.Replace("gold", "navy")));
        Assert.Empty(Notes(blue));
        var red = Open(app, "Banner", "Make it red", ("css/banner.css", Css.Replace("gold", "red")));
        Assert.Equal(new Overlap(red.Id, blue.Id, "css/banner.css", true), Assert.Single(app.Store.Overlaps.OverlapsOf(red)));
        Assert.StartsWith("“Make it blue” changes the same places in css/banner.css, and isn't recorded yet either.", Assert.Single(Notes(red)));
        Assert.StartsWith("“Make it red” changes the same places in css/banner.css", Assert.Single(Notes(blue)));
        Run(app, "/jobs open");
        Run(app, "/jobs");
        Assert.Equal("""
            [1] edits not recorded yet: Make it blue in /Banner
                “Make it red” changes the same places in css/banner.css
            [2] edits not recorded yet: Make it red in /Banner
                “Make it blue” changes the same places in css/banner.css
            """.ReplaceLineEndings("\n"), Said(app));
        app.Screenshot("91-same-places");
        Assert.NotEmpty(app.Texts("[1] Make it blue"));
        Assert.NotEmpty(app.Texts("same places"));
        Assert.Contains(app.All<TextBlock>(), t => t.Text?.Contains("changes the same places as “Make it red”") == true);

        // Another prompt in one of them doesn't say it again.
        app.Store.Navigation.GoTo(red);
        app.Prompt("A darker one", () => app.Write("css/banner.css", Css.Replace("gold", "darkred")));
        Compared(app);
        Assert.Single(Notes(red));

        // Recorded, it is no longer beside the other.
        app.Done(blue.Id);
        Compared(app);
        Assert.Empty(app.Store.Overlaps.OverlapsOf(red));
        Assert.DoesNotContain(app.All<TextBlock>(), t => t.Classes.Contains("more") && t.Text!.Contains("changes"));   // nor in the list
        Assert.Equal(["For you", "Ended"], app.All<TextBlock>().Where(t => t.Parent is StackPanel p && p.Classes.Contains("group")).Select(t => t.Text));
        Assert.Empty(app.Texts("same places"));
    }

    [AvaloniaFact]
    public void The_same_file_in_other_places_is_listed_but_no_warning()
    {
        using var app = new AppHarness();
        var page = app.Read("index.html");
        Assert.Contains("12 Mill Lane", page);
        var top = Open(app, "Banner", "Rename the shop", ("index.html", page.Replace("<title>Shop", "<title>Bakery")));
        var foot = Open(app, "Banner", "Move the shop", ("index.html", page.Replace("12 Mill Lane", "3 High Street")));
        Assert.Equal(new Overlap(foot.Id, top.Id, "index.html", false), Assert.Single(app.Store.Overlaps.OverlapsOf(foot)));
        Assert.Empty(Notes(foot));
        Run(app, "/jobs");
        Assert.Contains("“Rename the shop” changes index.html too", Said(app));
        Assert.Empty(app.Texts("same places"));
    }

    [AvaloniaFact]
    public void Tasks_in_different_features_are_compared_too()
    {
        using var app = new AppHarness();
        app.NewFeature("Menu");
        var site = app.Read("css/site.css");
        var one = Open(app, "Banner", "Grey headings", ("css/site.css", site.Replace("#333", "#666")));
        var other = Open(app, "Menu", "Blue headings", ("css/site.css", site.Replace("#333", "navy")));
        Assert.StartsWith("“Grey headings” in /Banner changes the same places in css/site.css", Assert.Single(Notes(other)));
        Assert.Contains("before a release can hold both", Assert.Single(Notes(one)));
    }

    [AvaloniaFact]
    public void The_warning_comes_while_the_agent_is_still_at_work()
    {
        using var app = new AppHarness();
        var blue = Open(app, "Banner", "Make it blue", ("css/banner.css", Css.Replace("gold", "navy")));
        app.Agent.Work = _ => { app.Write("css/banner.css", Css.Replace("gold", "red")); return "Red now."; };
        var (red, run) = Begin(app, "Make it red")[0];
        Until(app, () => app.Agent.Requests[^1].Schema == TaskPlans.TaskPlanSchema);
        var planned = app.Agent.Hold!;
        app.Agent.Hold = new TaskCompletionSource();
        planned.SetResult();
        Until(app, () => Notes(blue).Count > 0);
        Assert.Contains(red.Id, app.Store.Activity.Running);
        Assert.True(ItemOf(app, red).Overlaps[0].Clash);

        // Stopped from the list, with its edits discarded, nothing is in the way any more.
        Run(app, $"/stop {ItemOf(app, red).Number}");
        app.Wait(run);
        Compared(app);
        app.Store.SolutionFolder.AskDiscardEdits(red);
        app.Store.Notices.Answer(true);
        app.Pump();
        Compared(app);
        Assert.Empty(app.Store.Overlaps.OverlapsOf(blue));
    }

    [AvaloniaFact]
    public void What_another_task_recorded_meanwhile_is_not_taken_for_an_open_tasks_doing()
    {
        using var app = new AppHarness();
        var red = Open(app, "Banner", "Make it red", ("css/banner.css", Css.Replace("gold", "red")));
        var blue = Open(app, "Banner", "Make it blue", ("css/banner.css", Css.Replace("gold", "navy")));
        app.Done(blue.Id);
        // It begins from what is recorded, and changes other lines of it than the red one does.
        var wide = Open(app, "Banner", "More room", ("css/banner.css", Css.Replace("gold", "navy") + "\n.wide {\n  margin: 1em;\n}\n"));
        Assert.False(Assert.Single(app.Store.Overlaps.OverlapsOf(wide)).Clash);
        Assert.Empty(Notes(wide).Where(n => n.Contains("same places")));
        Assert.Equal(red.Id, app.Store.Overlaps.OverlapsOf(wide)[0].Other);
    }
}
