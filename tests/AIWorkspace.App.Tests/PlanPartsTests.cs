using AIWorkspace.App.Agents;
using AIWorkspace.App.Base;
using AIWorkspace.App.Model;
using AIWorkspace.App.Tasks;
using Avalonia.Controls;
using Avalonia.Headless.XUnit;
using Xunit;

namespace AIWorkspace.App.Tests;

/// <summary>The parts of a plan that don't need each other are built at the same time, and one that is left off holds up only those that need it.</summary>
public sealed class PlanPartsTests
{
    /// <summary>A page that uses a button and a photo; the button uses an icon.</summary>
    private const string Page = """
        {"parts":[{"feature":"/Icon","new":true,"purpose":"Icons.","work":"Build an icon"},
                  {"feature":"/Button","new":true,"purpose":"Buttons.","work":"Build a button","uses":["/Icon"]},
                  {"feature":"/Photo","new":true,"purpose":"Photos.","work":"Build a photo"},
                  {"feature":"/Banner","work":"Build the page","uses":["/Button","/Photo"]}]}
        """;

    /// <summary>An agent whose runs end one by one, when the test says so.</summary>
    private sealed class Runs
    {
        private readonly AppHarness _app;
        private readonly Dictionary<string, TaskCompletionSource> _holds = [];

        /// <summary>The prompts in the order they were begun.</summary>
        public List<string> Begun { get; } = [];

        /// <summary>What a run answers; by default, that it is done.</summary>
        public Func<AgentRequest, string>? Answer { get; set; }

        public Runs(AppHarness app)
        {
            _app = app;
            app.Agent.Work = r =>
            {
                var prompt = r.Prompt.Split('\n')[0];
                Begun.Add(prompt);
                app.Agent.Hold = _holds[prompt] = new TaskCompletionSource();
                app.Write($"parts/{Begun.Count}.js", $"// {prompt}\n");
                return Answer?.Invoke(r) ?? "Built.";
            };
            // Describing what was recorded isn't held up.
            app.Agent.Describe = (path, _) => { app.Agent.Hold = null; return $"What {path} is for."; };
        }

        public void End(string prompt) => _holds[prompt].SetResult();

        public void Until(Func<bool> so)
        {
            for (var end = DateTime.UtcNow.AddSeconds(30); !so(); _app.Pump())
                Assert.True(DateTime.UtcNow < end, "It didn't come to that in half a minute. Begun: " + string.Join(", ", Begun));
            _app.Pump();
        }

        /// <summary>Waits until these were begun, in any order, and no more.</summary>
        public void UntilBegun(params string[] prompts)
        {
            Until(() => Begun.Count >= prompts.Length);
            Assert.Equal(prompts.Order(), Begun.Order());
        }
    }

    private static string NodeOf(AppHarness app, string feature) => Tree.NodeId(app.Project.Id, feature);

    /// <summary>A task in Banner with this plan, which waits for an answer.</summary>
    private static WorkTask Planned(AppHarness app, string plan)
    {
        app.Store.Navigation.SelectNode(app.BannerNode);
        app.Store.Navigation.ClearTask();
        app.Agent.TaskPlan = _ => plan;
        app.Wait(app.Store.Prompts.Send("Make the page"));
        app.Agent.TaskPlan = null;
        app.Pump();
        var t = app.Store.TaskBook.Task(app.Store.Data.U.Task)!;
        Assert.NotNull(t.Plan);
        return t;
    }

    private static WorkTask Part(AppHarness app, string feature) => app.Store.Data.D.Tasks.Single(t => t.PartOf is not null && t.Node == NodeOf(app, feature));

    private static string Status(AppHarness app, WorkTask t) => app.Store.Plans.PlanStatus(t)!.Value.Text;

    private static WorkItem? ItemOf(AppHarness app, WorkTask t) => app.Store.AllWork.Work().SingleOrDefault(w => w.Task == t);

    private static void Command(AppHarness app, string command)
    {
        app.Wait(app.Store.PromptLine.Submit(command)!);
        app.Pump();
    }

    [AvaloniaFact]
    public void Parts_that_dont_need_each_other_are_built_at_the_same_time_and_the_others_after_what_they_need()
    {
        using var app = new AppHarness();
        var t = Planned(app, Page);

        // The plan says what begins when, in the chat and as text.
        Assert.Equal(2 * app.Texts("Where this work goes").Count(), app.Texts("Begins right away").Count());
        Assert.NotEmpty(app.Texts("Begins when 1 is done"));
        Assert.NotEmpty(app.Texts("Begins when the others are done"));
        app.Screenshot("61-plan-at-once");
        Command(app, "/plan");
        Assert.Contains("  2. /Button (new): Build a button (Begins when 1 is done)\n  3. /Photo (new): Build a photo (Begins right away)", app.Store.CommandLog.Shell[^1].Text);

        var runs = new Runs(app);
        var plan = app.Store.Planning.ApproveTaskPlan(t.Id);
        runs.UntilBegun("Build an icon", "Build a photo");
        Assert.Contains(t.Messages, m => m.Text.Contains("Those that don't need each other are built at the same time. Then this task"));
        Assert.Equal("Building 2 of 4 parts at the same time:\n- part 1, “Build an icon” in /Icon: being built\n- part 3, “Build a photo” in /Photo: being built", Status(app, t));
        Assert.Equal((WorkKind.Waiting, "building parts 1 and 3 of 4", "waits for “Build an icon” in /Icon and “Build a photo” in /Photo"), (ItemOf(app, t)!.Kind, ItemOf(app, t)!.State, ItemOf(app, t)!.Why));
        Assert.Contains("waits for its turn in the plan", app.Store.Conversation.StateOf(Part(app, "Button")));
        Assert.Contains("may be built at the same time by others", app.Agent.Prompts[^1].System);
        app.Screenshot("62-parts-at-once");

        // Each is on its own: the photo ends and is recorded, and nothing waited for it but the task.
        runs.End("Build a photo");
        runs.Until(() => Part(app, "Photo").Done && Status(app, t).StartsWith("Building part 1 of 4"));
        Assert.Equal(2, runs.Begun.Count);
        Assert.False(Part(app, "Icon").Done);

        // The button begins as soon as the icon is recorded, with the icon to read.
        runs.End("Build an icon");
        runs.Until(() => runs.Begun.Count == 3);
        Assert.Equal("Build a button", runs.Begun[2]);
        Assert.True(Part(app, "Icon").Done);
        Assert.True(File.Exists(Path.Combine(app.Agent.Prompts[^1].Read!, "parts", runs.Begun.IndexOf("Build an icon") + 1 + ".js")));

        // The task itself comes last, and stays open.
        runs.End("Build a button");
        runs.Until(() => runs.Begun.Count == 4);
        Assert.Equal("Make the page", runs.Begun[3]);
        Assert.Null(app.Store.Plans.PlanStatus(t));
        runs.End("Make the page");
        app.Wait(plan);
        Assert.False(t.Done);
        Assert.All(new[] { "Icon", "Button", "Photo" }, f => Assert.Single(Part(app, f).Recordings));
        Assert.Equal(1, t.Messages.Count(m => m.Who == "you"));
    }

    [AvaloniaFact]
    public void A_part_that_is_left_off_holds_up_only_those_that_need_it_and_can_be_finished_while_others_are_built()
    {
        using var app = new AppHarness();
        var t = Planned(app, Page);
        var runs = new Runs(app);
        var plan = app.Store.Planning.ApproveTaskPlan(t.Id);
        runs.UntilBegun("Build an icon", "Build a photo");
        var (icon, photo) = (Part(app, "Icon"), Part(app, "Photo"));

        app.Store.Activity.Stop(icon.Id);
        runs.Until(() => !app.Store.Activity.IsRunning(icon.Id));
        Assert.Contains(photo.Id, app.Store.Activity.Running);
        Assert.True(app.Store.Workers.IsBuilding(photo) && app.Store.Workers.IsBuilding(t) && !app.Store.Workers.IsBuilding(icon));
        Assert.StartsWith("Building part 3 of 4: “Build a photo” in /Photo…\nWaiting for “Build an icon” in /Icon: it isn't marked as done", Status(app, t));
        Assert.Same(icon, app.Store.Plans.PlanStatus(t)!.Value.Waiting);
        Assert.Equal((WorkKind.You, "its plan waits for it", "check it, and mark it as done"), (ItemOf(app, icon)!.Kind, ItemOf(app, icon)!.State, ItemOf(app, icon)!.Why));
        app.Pump();
        Assert.NotEmpty(app.Texts("Open that task"));
        Assert.NotEmpty(app.Texts("Stop the plan"));
        app.Screenshot("63-part-left-off");

        // It can be marked as done now. What needed it begins beside the part that is still being built.
        app.Store.Navigation.SelectTask(null);
        var done = app.Store.Reopening.ToggleDone(icon.Id);
        runs.Until(() => runs.Begun.Count == 3);
        Assert.Equal("Build a button", runs.Begun[2]);
        Assert.True(icon.Done);
        Assert.Contains(photo.Id, app.Store.Activity.Running);
        app.Wait(done);

        // A part that is done stays so while the plan builds.
        app.Wait(app.Store.Reopening.ToggleDone(icon.Id));
        Assert.True(icon.Done);
        Assert.StartsWith("Its plan is building now", app.Store.Notices.Problem!.Text);

        runs.End("Build a photo");
        runs.End("Build a button");
        runs.Until(() => runs.Begun.Count == 4);
        runs.End("Make the page");
        app.Wait(plan);
        Assert.All(new[] { icon, photo, Part(app, "Button") }, x => Assert.True(x.Done && x.Recordings.Count == 1));
    }

    [AvaloniaFact]
    public void Parts_take_turns_and_stopping_the_plan_stops_them_all_and_what_wasnt_begun_can_go_on_later()
    {
        using var app = new AppHarness();
        Command(app, "/jobs most 1");
        var t = Planned(app, """
            {"parts":[{"feature":"/One","new":true,"work":"Build one"},{"feature":"/Two","new":true,"work":"Build two"},
                      {"feature":"/Three","new":true,"work":"Build three","uses":["/One"]},{"feature":"/Banner","work":"Use them","uses":["/Two","/Three"]}]}
            """);
        var runs = new Runs(app);
        var plan = app.Store.Planning.ApproveTaskPlan(t.Id);
        runs.UntilBegun("Build one");
        var (one, two) = (Part(app, "One"), Part(app, "Two"));
        Assert.True(app.Store.AgentTurns.IsWaiting(two.Id));
        Assert.Contains("\n- part 2, “Build two” in /Two: waits for its turn", Status(app, t));

        // From the plan's own task, Stop stops them all.
        app.Store.Navigation.SelectTask(t.Id);
        app.Pump();
        app.Click(app.ButtonWithText("Stop the plan"));
        app.Wait(plan);
        app.Pump();
        Assert.Contains(app.Store.CommandLog.Shell, l => l.Text == "Stopping the work on “Build one” in /One and “Build two” in /Two. The rest of the plan waits.");
        Assert.Equal(["Build one"], runs.Begun);
        Assert.Empty(app.Store.Activity.Running);

        // The one that was at work has to be looked at. The one that wasn't begun can go on, and the one that needs the first can't.
        Assert.Equal((null, "Build two"), (one.Queued, two.Queued));
        Assert.StartsWith("Waiting for “Build one” in /One: it isn't marked as done", Status(app, t));
        Assert.EndsWith("\nNext: “Build two” in /Two.", Status(app, t));
        Assert.True(app.Store.Plans.CanContinuePlan(t));
        Command(app, "/jobs most 3");
        app.Store.Navigation.SelectTask(t.Id);
        var next = app.Store.PromptLine.Submit("/plan next")!;
        runs.Until(() => runs.Begun.Count == 2);
        runs.End("Build two");
        app.Wait(next);
        Assert.True(two.Done);
        Assert.Equal(1, two.Messages.Count(m => m.Who == "you"));
        Assert.False(app.Store.Plans.CanContinuePlan(t));

        // Marked as done, the rest follows by itself.
        var done = app.Store.Reopening.ToggleDone(one.Id);
        runs.Until(() => runs.Begun.Count == 3);
        runs.End("Build three");
        runs.Until(() => runs.Begun.Count == 4);
        runs.End("Make the page");
        app.Wait(done);
        Assert.Equal(["Build one", "Build two", "Build three", "Make the page"], runs.Begun);
    }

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

    [Fact]
    public void What_features_use_already_counts_for_the_order_unless_the_plan_says_otherwise()
    {
        var there = new HashSet<string>(["Shop", "Shop/Basket", "Shop/Basket/Total", "Prices", "Tax", "Page"], StringComparer.Ordinal);
        List<PlanPart> Parse(string parts) => TaskPlans.ParseTaskPlan($$"""{"parts":[{{parts}}]}""", "Page", there)!;
        string[] Begins(List<PlanPart> plan) => TaskPlans.Steps(plan, "Page").Select(x => $"{x.Number} {x.Part.Feature}: {x.Begins}").ToArray();

        // Prices uses Tax already: the agent didn't say so, and it isn't said to be new either.
        var plan = Parse("""{"feature":"Prices","work":"a"},{"feature":"Tax","work":"b"},{"feature":"Page","work":"c"}""");
        plan = TaskPlans.WithUsesNow(plan, "Page", f => f == "Prices" ? ["Tax"] : []);
        Assert.Equal(["1 Tax: Begins right away", "2 Prices: Begins when 1 is done", "3 Page: Begins when the others are done"], Begins(plan));
        Assert.Empty(plan[1].Uses);

        // The plan has it the other way round: that goes, and neither waits for the other for ever.
        plan = Parse("""{"feature":"Tax","work":"b","uses":["Prices"]},{"feature":"Prices","work":"a"},{"feature":"Page","work":"c"}""");
        plan = TaskPlans.WithUsesNow(plan, "Page", f => f == "Prices" ? ["Tax"] : []);
        Assert.Equal(["1 Prices: Begins right away", "2 Tax: Begins when 1 is done", "3 Page: Begins when the others are done"], Begins(plan));
        plan = Parse("""{"feature":"Tax","work":"b","uses":["Prices"]},{"feature":"Prices","work":"a","uses":["Tax"]},{"feature":"Page","work":"c"}""");
        Assert.Equal(["1 Prices: Begins right away", "2 Tax: Begins when 1 is done", "3 Page: Begins when the others are done"], Begins(plan));

        // A feature comes after those it is in, however far up; through a new one that nothing is built in, too.
        plan = Parse("""
            {"feature":"Shop/Basket/Total","work":"a"},{"feature":"Shop","work":"b"},{"feature":"Media/Photo","new":true,"work":"d","uses":["Media/Frame"]},
            {"feature":"Media/Frame","new":true,"work":"e","uses":["Tax"]},{"feature":"Tax","work":"f"},{"feature":"Page","work":"c"}
            """);
        Assert.Equal(["1 Shop: Begins right away", "2 Shop/Basket/Total: Begins when 1 is done", "0 Media: ", "3 Tax: Begins right away",
            "4 Media/Frame: Begins when 3 is done", "5 Media/Photo: Begins when 4 is done", "6 Page: Begins when the others are done"], Begins(plan));

        // With one part before the task there is nothing to say.
        Assert.Equal(["1 Tax: ", "2 Page: "], Begins(Parse("""{"feature":"Tax","work":"f"},{"feature":"Page","work":"c"}""")));
    }

    [AvaloniaFact]
    public void Moving_a_part_goes_by_the_number_shown_and_puts_the_plan_in_order_again()
    {
        using var app = new AppHarness();
        app.NewFeature("Forms");
        var t = Planned(app, """
            {"parts":[{"feature":"/Forms","work":"Build a form"},{"feature":"/Media/Photo","new":true,"work":"Build a photo"},
                      {"feature":"/Label","new":true,"work":"Build a label"},{"feature":"/Field","new":true,"work":"Build a field","uses":["/Label"]},{"feature":"/Banner","work":"Use them"}]}
            """);
        Assert.Equal(["Forms", "Media", "Media/Photo", "Label", "Field", "Banner"], t.Plan!.Select(x => x.Feature));

        // Number 4 is the field: the new feature Media, which only holds another, has no number. In Forms, the form needs the label.
        Command(app, "/plan move 4 /Forms");
        Assert.Equal(["Label", "Forms", "Media", "Media/Photo", "Banner"], t.Plan!.Select(x => x.Feature));
        Assert.Equal("Build a form\nBuild a field", t.Plan![1].Work);
        Command(app, "/plan move 9 /Forms");
        Assert.Contains("/plan move <1–4> <feature>", app.Store.CommandLog.Shell[^1].Text);
    }

    [AvaloniaFact]
    public void A_task_leads_to_the_one_it_was_made_for()
    {
        using var app = new AppHarness();
        var t = Planned(app, Page);
        app.Wait(app.Store.Planning.ApproveTaskPlan(t.Id));
        var icon = Part(app, "Icon");

        // The part's row names the task, and so does the chat's heading when the part is open.
        app.Store.Navigation.SelectNode(icon.Node);
        app.Store.Navigation.ClearTask();
        app.Pump();
        Assert.Single(app.Texts("part of “Make the page”"));
        app.Store.Navigation.SelectTask(icon.Id);
        app.Pump();
        Assert.Equal(2, app.Texts("part of “Make the page”").Count());
        app.Screenshot("64-part-of");

        // Clicking either goes to the task, in its own feature, and says how to type it.
        foreach (var where in new[] { 0, 1 })
        {
            app.Store.Navigation.SelectNode(icon.Node);
            app.Store.Navigation.SelectTask(icon.Id);
            app.Pump();
            app.MouseClick(app.All<Button>().Where(b => b.Classes.Contains("goto") && b.Content is TextBlock { Text: "part of “Make the page”" }).ElementAt(where));
            Assert.Equal((t.Id, t.Node), (app.Store.Data.U.Task, app.Store.Data.U.Node));
            Assert.Equal("/cd /Banner; /task Make the page", app.Store.CommandLog.Shell[^1].Text);
            Assert.Empty(app.Texts("part of “Make the page”"));
        }

        // The row of one that isn't picked goes straight there as well, without opening the part on the way.
        app.Store.Navigation.SelectNode(icon.Node);
        app.Store.Navigation.ClearTask();
        app.Pump();
        var said = app.Store.CommandLog.Shell.Count;
        app.MouseClick(app.All<Button>().Single(b => b.Classes.Contains("goto") && b.Content is TextBlock { Text: "part of “Make the page”" }));
        Assert.Equal(t.Id, app.Store.Data.U.Task);
        Assert.Equal(said + 1, app.Store.CommandLog.Shell.Count);

        // A change another task asked for leads there in the same way. With that task gone, there is nothing to go to.
        (icon.PartOf, icon.AskedBy) = (null, t.Id);
        Assert.Equal("asked for by “Make the page”", app.Store.AllWork.MadeForText(icon));
        app.Store.Data.D.Tasks.Remove(t);
        Assert.Null(app.Store.AllWork.MadeForText(icon));
    }
}
