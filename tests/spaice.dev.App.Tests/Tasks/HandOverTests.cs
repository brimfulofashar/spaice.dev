using spaice.dev.App.Agents;
using spaice.dev.App.Base;
using spaice.dev.App.Model;
using spaice.dev.App.Tasks;
using Avalonia.Headless.XUnit;
using Xunit;

namespace spaice.dev.App.Tests;

/// <summary>Tasks whose agents ask for a change in another feature: who makes it, when, and where it is recorded.</summary>
public sealed class HandOverTests
{
    private static string Asks(string feature, string change = "Add a class .note to the footer's styles.") => $"I need the footer's styles.\n\n```handover\nfeature: /{feature}\nchange: {change}\n```";

    /// <summary>The app with a second feature, "Footer", and the agent doing as <paramref name="work"/> says.</summary>
    private static AppHarness Open(Func<AgentRequest, string> work)
    {
        var app = new AppHarness();
        app.NewFeature("Footer");
        app.Agent.Work = work;
        app.Agent.Requests.Clear();
        return app;
    }

    private static string NodeOf(AppHarness app, string feature) => Tree.NodeId(app.Project.Id, feature);

    /// <summary>Starts a task in a feature; returns it, and its run.</summary>
    private static (WorkTask Task, Task Run) Start(AppHarness app, string feature, string prompt)
    {
        app.Store.Navigation.SelectNode(NodeOf(app, feature));
        app.Store.Navigation.ClearTask();
        var run = app.Store.Prompts.Send(prompt);
        return (app.Store.Data.D.Tasks[^1], run);
    }

    /// <summary>Starts a task whose agent is at work until the source returned is set.</summary>
    private static (WorkTask Task, Task Run, TaskCompletionSource Hold) AtWork(AppHarness app, string feature, string prompt)
    {
        var (planned, hold) = (new TaskCompletionSource(), new TaskCompletionSource());
        app.Agent.Hold = planned;
        var (task, run) = Start(app, feature, prompt);
        while (app.Agent.Requests.Count == 0) app.Pump();
        app.Agent.Hold = hold;
        planned.SetResult();
        while (app.Agent.Prompts.Count == 0) app.Pump();
        app.Agent.Hold = null;
        return (task, run, hold);
    }

    private static void Settle(AppHarness app)
    {
        // What goes on may have more go on.
        for (Task? was = null; was != app.Store.Activity.GoingOn;)
        {
            app.Wait(was = app.Store.Activity.GoingOn);
            app.WaitForAgent();
            app.WaitForRecording();
        }
        app.Wait(app.Store.RepositoryNotes.Keeping);
        app.Pump();
    }

    private static WorkTask AskedOf(AppHarness app, WorkTask t) => Assert.Single(app.Store.Data.D.Tasks, x => x.AskedBy == t.Id);

    private static List<string> FilesIn(AppHarness app, string feature) => app.Store.Solutions.Sol(app.Project.Id)!.FilesOf(feature).ToList();

    private static bool Uses(AppHarness app, string feature, string used) => app.Store.Solutions.Sol(app.Project.Id)!.UsesOf().GetValueOrDefault(feature, []).Contains(used);

    private static void OnlyEdited(AppHarness app, WorkTask t, string path)
    {
        Assert.Equal(1, app.Store.Conversation.FileCount(t));
        Assert.True(File.Exists(Path.Combine(app.FolderOf(t), path)));
    }

    private static void Put(string folder, string path, string text)
    {
        var full = Path.Combine(folder, path);
        Directory.CreateDirectory(Path.GetDirectoryName(full)!);
        File.WriteAllText(full, text);
    }

    [Fact]
    public void A_request_is_read_from_the_end_of_a_reply()
    {
        Assert.Equal(("I need the footer's styles.", "Shop/Footer", (string?)null, "Add a class.\nIt is grey."), HandOvers.HandOverIn("I need the footer's styles.\r\n\r\n```handover\r\nfeature: `/main/Shop/Footer`\r\nchange: Add a class.\nIt is grey.\n```\n"));
        Assert.Equal(("", "Footer", (string?)null, "x: y"), HandOvers.HandOverIn("~~~Hand-over\nFeature: Footer\nChange:\nx: y\n"));   // not closed
        Assert.Equal("Use\n```css\na {}\n```", HandOvers.HandOverIn("````handover\nfeature: Footer\nchange: Use\n```css\na {}\n```\n````")!.Value.Work);
        foreach (var none in new[] { null, "", "Done.", "```\nfeature: Footer\nchange: x\n```", "```handover\nfeature: Footer\n```", "```handover\nchange: x\n```", "I could write ```handover to ask." })
            Assert.Null(HandOvers.HandOverIn(none));
    }

    [Fact]
    public void Each_agent_is_told_of_the_other_folder_in_its_own_way()
    {
        var request = new AgentRequest("D:\\c", "Go", "s-1", [], AgentMode.Edit, Read: "D:\\copy", Also: "D:\\b");
        var claude = ClaudeCodeAgent.Arguments(request);
        Assert.Equal(["--add-dir", "D:\\copy", "D:\\b"], claude.Skip(claude.IndexOf("--add-dir")).Take(3));
        var agy = AntigravityAgent.Arguments(request, "s.json", null);
        Assert.Equal(["--add-dir", "D:\\copy", "--add-dir", "D:\\b"], agy.Skip(agy.IndexOf("--add-dir")).Take(4));
        var codex = CodexAgent.Arguments(request, null);
        Assert.Equal(["--add-dir", "D:\\b", "resume", "s-1", "-"], codex.Skip(codex.IndexOf("--add-dir")));   // it reads everywhere anyway
        // One that only reads isn't told of a folder to change.
        var read = request with { Mode = AgentMode.ReadOnly };
        Assert.DoesNotContain("D:\\b", ClaudeCodeAgent.Arguments(read).Concat(AntigravityAgent.Arguments(read, "s.json", null)).Concat(CodexAgent.Arguments(read, null)));
    }

    [AvaloniaFact]
    public void With_nobody_there_the_agent_makes_the_change_itself_and_it_is_recorded_there()
    {
        using var app = Open(r =>
        {
            if (r.Also is null) { Put(r.Folder, "css/sale.css", ".sale {}\n"); return Asks("Footer"); }
            Put(r.Also, "css/footer.css", ".note {}\n");
            Put(r.Folder, "css/sale.css", ".sale { color: red; }\n");
            return "The sale banner uses the footer's note.";
        });
        var (t, run) = Start(app, "Banner", "Add a sale banner");
        app.Wait(run);
        Settle(app);

        var r = AskedOf(app, t);
        Assert.Equal(("Footer", true, "Add a class .note to the footer's styles."), (r.Feature, r.Done, r.Title));
        Assert.Contains("css/footer.css", FilesIn(app, "Footer"));
        Assert.DoesNotContain("css/footer.css", FilesIn(app, "Banner"));
        Assert.True(Uses(app, "Banner", "Footer"));
        Assert.Equal("Add a class .note to the footer's styles.", r.Recordings.Single().Reply);
        // The task itself stays open, with only its own edits.
        Assert.False(t.Done);
        Assert.Null(t.Handing);
        OnlyEdited(app, t, "css/sale.css");
        // The same conversation went on, with the other feature's files in a folder of their own.
        var asked = app.Agent.Prompts;
        Assert.Equal(2, asked.Count);
        Assert.Equal((t.Session, app.FolderOf(t)), (asked[1].Session, asked[1].Folder));
        Assert.Contains("You asked for this change in /Footer:\nAdd a class .note", asked[1].Prompt);
        Assert.Contains(asked[1].Also!, asked[1].Prompt);
        // It was told how to ask, and the chat shows its words without that.
        Assert.Contains("- /Footer: no purpose given", asked[0].System);
        Assert.Contains("```handover\nfeature: /", asked[0].System!.ReplaceLineEndings("\n"));
        Assert.Contains(t.Messages, m => m.Who == "claude" && m.Text == "I need the footer's styles.");
        Assert.DoesNotContain(t.Messages, m => m.Text.Contains("```"));
        Assert.Contains(t.Messages, m => m.Who == "note" && m.Text.StartsWith("Nobody is working in /Footer: Claude Code makes the change itself", StringComparison.Ordinal));
        app.Done(t.Id);
        Assert.True(t.Done);
        Assert.DoesNotContain("css/footer.css", FilesIn(app, "Banner"));
    }

    [AvaloniaFact]
    public void With_an_agent_at_work_there_the_change_waits_and_is_made_in_that_features_role()
    {
        using var app = Open(r =>
        {
            if (r.Prompt == "Make the footer grey") { Put(r.Folder, "css/grey.css", "footer {}\n"); return "It is grey."; }
            if (r.Prompt.StartsWith("Add a class", StringComparison.Ordinal)) { Put(r.Folder, "css/footer.css", ".note {}\n"); return "Use the class .note."; }
            if (r.Prompt.StartsWith("The change you asked for", StringComparison.Ordinal)) { Put(r.Folder, "css/sale.css", ".sale {}\n"); return "Done with .note."; }
            return Asks("Footer");
        });
        app.Store.Navigation.SelectNode(NodeOf(app, "Footer"));
        app.Wait(app.Store.PromptLine.Submit("/feature model opus")!);
        var (grey, going, hold) = AtWork(app, "Footer", "Make the footer grey");
        var (t, run) = Start(app, "Banner", "Add a sale banner");
        app.Wait(run);
        app.Pump();

        var r = AskedOf(app, t);
        Assert.NotNull(r.Queued);
        Assert.DoesNotContain(t.Id, app.Store.Activity.Running);
        Assert.Equal("waits for a change in /Footer", app.Store.TaskStates.StateOf(t));
        Assert.Contains("In line: it starts when the work on “Make the footer grey” there ends.", app.Store.HandOvers.HandOverOf(t)!.Text);
        Assert.Equal("This task waits for a change in /Footer. /handover says how far it is; /handover drop goes on without it.", app.Store.PromptLine.PromptBlocked());
        app.Screenshot("90-handover-in-line");
        app.Store.Navigation.SelectNode(NodeOf(app, "Footer"));
        Assert.Contains("waiting for a change in /Footer: Add a sale banner in /Banner", app.Store.JobList.JobsElsewhere().Select(app.Store.AllWork.JobText));
        // The list of all work says who waits for whom.
        var item = app.Store.AllWork.Work().Single(w => w.Task == t);
        Assert.Equal((WorkKind.Waiting, true, $"waits for “{r.Title}” there, which starts when “Make the footer grey” is out of the way"), (item.Kind, item.CanStop, item.Why));
        Assert.Equal(2, app.Store.AllWork.Work().Count);
        app.Wait(app.Store.PromptLine.Submit("/jobs open")!);
        app.Screenshot("92-who-waits");

        hold.SetResult();
        app.Wait(going);
        Settle(app);
        // Its own task, beside the other's edits, which are the user's to record.
        Assert.True(r.Done);
        Assert.False(grey.Done);
        Assert.True(app.Store.TaskBook.HasEdits(grey));
        Assert.Contains("css/footer.css", FilesIn(app, "Footer"));
        Assert.DoesNotContain("css/grey.css", FilesIn(app, "Footer"));
        var there = app.Agent.Prompts.Single(x => x.Folder.EndsWith(r.Id, StringComparison.Ordinal));
        Assert.Equal(("opus", null, "Add a class .note to the footer's styles."), (there.Model, there.Session, there.Prompt));
        Assert.Contains("The task “Add a sale banner” in /Banner needs this change, and waits for it.", there.System);
        Assert.Contains("The task “Make the footer grey” has changes in the same feature that aren't recorded yet, and you don't see them. They are in css/grey.css", there.System);
        // And the agent that asked goes on where it was, knowing what was said and where to read it.
        var back = app.Agent.Prompts[^1];
        Assert.Equal((t.Session, app.FolderOf(t), (string?)null), (back.Session, back.Folder, back.Model));
        Assert.Contains("Whoever works there said:\nUse the class .note.", back.Prompt);
        Assert.Contains("The files: css/footer.css", back.Prompt);
        Assert.Contains(back.Read!, back.Prompt);
        Assert.True(File.Exists(Path.Combine(back.Read!, "css/footer.css")));
        Assert.Equal((false, null, "Done with .note."), (t.Done, t.Handing, t.Reply));
        Assert.Contains("“Add a class .note to the footer's styles” is recorded in /Footer. Claude Code goes on here.", t.Messages.Select(m => m.Text));
    }

    [AvaloniaFact]
    public void Edits_there_that_arent_recorded_are_asked_about_and_can_be_waited_for()
    {
        using var app = Open(r =>
        {
            if (r.Prompt == "Make the footer grey") { Put(r.Folder, "css/grey.css", "footer {}\n"); return "It is grey."; }
            if (r.Also is null) return Asks("Footer");
            Put(r.Also, "css/footer.css", ".note {}\n");
            return "Done.";
        });
        var (grey, first) = Start(app, "Footer", "Make the footer grey");
        app.Wait(first);
        var (t, run) = Start(app, "Banner", "Add a sale banner");
        app.Wait(run);
        app.Pump();
        var status = app.Store.HandOvers.HandOverOf(t)!;
        Assert.Equal((false, true, true), (status.Begun, status.Asks, status.CanWait));
        Assert.Contains("“Make the footer grey” there has edits not recorded yet, and nobody is working on it.", status.Text);
        Assert.Equal(2, app.Agent.Prompts.Count);
        app.Screenshot("91-handover-asks");
        app.Click(app.ButtonWithText("Wait"));
        Assert.Contains("Waits until the edits of “Make the footer grey” there are recorded.", app.Store.HandOvers.HandOverOf(t)!.Text);
        Assert.Contains("/handover wait", app.Store.Conversation.Chat().Blocks.SelectMany(b => b.Entries).Select(e => e.Line?.Text));
        Assert.Equal(2, app.Agent.Prompts.Count);
        // Recorded, it goes on by itself, from what is recorded there now.
        app.Done(grey.Id);
        Settle(app);
        Assert.True(AskedOf(app, t).Done);
        Assert.Null(t.Handing);
        Assert.True(File.Exists(Path.Combine(app.Store.Solutions.Sol(app.Project.Id)!.Folder, "index.html")));
        Assert.Superset(new HashSet<string> { "css/grey.css", "css/footer.css" }, FilesIn(app, "Footer").ToHashSet());
    }

    [AvaloniaFact]
    public void The_user_can_have_it_go_ahead_have_it_done_here_or_leave_it()
    {
        using var app = Open(r =>
        {
            if (r.Prompt == "Make the footer grey") { Put(r.Folder, "css/grey.css", "footer {}\n"); return "It is grey."; }
            if (r.Also is not null) { Put(r.Also, "css/footer.css", ".note {}\n"); return "Made it there."; }
            if (r.Prompt.StartsWith("The user wants", StringComparison.Ordinal)) { Put(r.Folder, "css/own-note.css", ".note {}\n"); return "Made it here."; }
            return r.Prompt == "Without it, then" ? "Fine." : Asks("Footer");
        });
        var (grey, first) = Start(app, "Footer", "Make the footer grey");
        app.Wait(first);

        var (one, run) = Start(app, "Banner", "First");
        app.Wait(run);
        app.Wait(app.Store.PromptLine.Submit("/handover")!);
        Assert.Contains("Answer with /handover go, /handover wait, /handover here (in /Banner after all) or /handover drop.", app.Store.Conversation.Chat().Blocks.SelectMany(b => b.Entries).Last(e => e.Line is not null).Line!.Text);
        app.Wait(app.Store.PromptLine.Submit("/handover go")!);
        Settle(app);
        Assert.True(AskedOf(app, one).Done);
        Assert.False(grey.Done);
        Assert.Contains("has changes in the same feature that aren't recorded yet", app.Agent.Prompts[^1].Prompt);
        app.Done(one.Id);

        var (two, again) = Start(app, "Banner", "Second");
        app.Wait(again);
        app.Wait(app.Store.PromptLine.Submit("/handover here")!);
        Settle(app);
        Assert.DoesNotContain(app.Store.Data.D.Tasks, x => x.AskedBy == two.Id);
        OnlyEdited(app, two, "css/own-note.css");
        app.Done(two.Id);

        var (three, last) = Start(app, "Banner", "Third");
        app.Wait(last);
        Assert.Null(app.Store.PromptLine.Submit("Without it, then"));   // it waits for an answer
        app.Wait(app.Store.PromptLine.Submit("/handover drop")!);
        Assert.Null(three.Handing);
        Assert.DoesNotContain(app.Store.Data.D.Tasks, x => x.AskedBy == three.Id);
        app.Wait(app.Store.PromptLine.Submit("Without it, then")!);
        Assert.Equal("Fine.", three.Reply);
    }

    [AvaloniaFact]
    public void Tasks_that_would_wait_for_each_other_are_told_apart()
    {
        using var app = Open(r =>
        {
            Put(r.Folder, "css/x.css", "a {}\n");
            return Asks(r.Prompt == "In the banner" ? "Footer" : "Banner");
        });
        app.Agent.Work = r =>
        {
            if (r.Also is not null) return "Nothing to do.";
            Put(r.Folder, r.Prompt == "In the banner" ? "css/x.css" : "css/y.css", "a {}\n");
            return Asks(r.Prompt == "In the banner" ? "Footer" : "Banner");
        };
        // Somebody's edits are in both places, so that each has to be answered.
        var plain = app.Agent.Work;
        app.Agent.Work = r => { Put(r.Folder, "css/z.css", "a {}\n"); return "Done."; };
        app.Wait(Start(app, "Footer", "Edits of the footer").Run);
        app.Agent.Work = plain;
        var (banner, one) = Start(app, "Banner", "In the banner");
        app.Wait(one);
        app.Store.HandOvers.HandOverWait(banner.Id);
        var (footer, two) = Start(app, "Footer", "In the footer");
        app.Wait(two);
        // The banner's task waits for the footer's to be recorded, so that can't wait for the banner's.
        var status = app.Store.HandOvers.HandOverOf(footer)!;
        Assert.Contains("“In the banner” there has edits not recorded yet, and waits for this task itself", status.Text);
        Assert.Equal((true, false), (status.Asks, status.CanWait));
        app.Store.HandOvers.HandOverWait(footer.Id);
        Assert.Null(footer.Handing!.Way);
        Assert.Equal("There are no edits to wait for, or their task waits for this one.", app.Store.Notices.Problem!.Text);
        app.Wait(app.Store.HandOvers.HandOverGo(footer.Id));
        Settle(app);
        Assert.Null(footer.Handing);
        Assert.Contains("Nothing was changed in /Banner after all.", footer.Messages.Select(m => m.Text));
        Assert.DoesNotContain(app.Store.Data.D.Tasks, x => x.AskedBy == footer.Id);
    }

    [AvaloniaFact]
    public void Many_requests_in_a_row_are_asked_about()
    {
        var made = 0;
        using var app = Open(r =>
        {
            if (r.Also is not null) Put(r.Also, $"css/{++made}.css", "a {}\n");
            return Asks("Footer", $"Change {made + 1}");
        });
        var (t, run) = Start(app, "Banner", "Go on for ever");
        app.Wait(run);
        Settle(app);
        Assert.Equal(HandOvers.HandOversMost, made);
        Assert.Contains($"This would be change number {made + 1} in other features since your last prompt.", app.Store.HandOvers.HandOverOf(t)!.Text);
        Assert.Equal(made + 1, app.Store.Data.D.Tasks.Count(x => x.AskedBy == t.Id));
        app.Wait(app.Store.HandOvers.HandOverGo(t.Id));
        Settle(app);
        Assert.Equal(2 * HandOvers.HandOversMost, made);
    }

    [AvaloniaFact]
    public void An_agent_that_cant_change_the_other_folder_has_it_done_there()
    {
        using var app = Open(r =>
        {
            if (r.Prompt.StartsWith("Add a class", StringComparison.Ordinal)) { Put(r.Folder, "css/footer.css", ".note {}\n"); return "Use .note."; }
            return r.Prompt.StartsWith("The change you asked for", StringComparison.Ordinal) ? "Done." : Asks("Footer");
        });
        var (t, run) = Start(app, "Banner", "Add a sale banner");
        app.Wait(run);
        Settle(app);
        var r = AskedOf(app, t);
        Assert.True(r.Done);
        Assert.NotNull(r.Session);
        Assert.Contains("css/footer.css", FilesIn(app, "Footer"));
        Assert.Equal(("Done.", 1), (t.Reply, t.Asked));
        Assert.Contains("Claude Code couldn't make the change itself, so it is made in /Footer on its own.", t.Messages.Select(m => m.Text));
    }

    [AvaloniaFact]
    public void A_feature_that_isnt_there_is_said_to_the_agent()
    {
        var asked = 0;
        using var app = Open(r => ++asked == 1 ? Asks("Header") : asked == 2 ? Asks("Banner") : "Done without.");
        var (t, run) = Start(app, "Banner", "Add a sale banner");
        app.Wait(run);
        Assert.Contains("There is no feature /Header. The features are: /Footer.", app.Agent.Prompts[1].Prompt);
        Assert.Contains("/Banner is the feature you are working in", app.Agent.Prompts[2].Prompt);
        Assert.Equal((null, "Done without."), (t.Handing, t.Reply));
        // One that never gets it is not asked for ever.
        app.Agent.Work = _ => Asks("Header");
        app.Agent.Requests.Clear();
        app.Wait(app.Store.Prompts.Send("Again")!);
        Assert.Equal(HandOvers.HandOversMost + 1, app.Agent.Prompts.Count);
        Assert.Contains("asked for a change in another feature that can't be made", t.Messages[^1].Text);
    }

    [AvaloniaFact]
    public void A_change_that_fails_or_isnt_needed_goes_back_to_who_asked()
    {
        using var app = Open(r => r.Prompt == "Make the footer grey" ? "Nothing to change." : Asks("Footer"));
        var (grey, going, hold) = AtWork(app, "Footer", "Make the footer grey");
        var (t, run) = Start(app, "Banner", "Add a sale banner");
        app.Wait(run);
        // It fails there: the task that asked says so, and where to look.
        app.Agent.Error = "No quota left";
        hold.SetResult();
        app.Agent.Work = _ => "";
        app.Wait(going);
        Settle(app);
        app.Agent.Error = null;
        var r = AskedOf(app, t);
        Assert.False(r.Done);
        var status = app.Store.HandOvers.HandOverOf(t)!;
        Assert.Equal((true, true), (status.Begun, status.Asks));
        Assert.Contains("isn't marked as done (it was stopped, had a problem, or needs a look)", status.Text);
        // The user takes it over: it isn't recorded behind their back, and the first task goes on once they mark it.
        app.Store.HandOvers.HandOverOf(t);
        app.Wait(app.Store.PromptLine.Submit("/handover open")!);
        Assert.Equal(r.Id, app.Store.Data.U.Task);
        app.Agent.Work = _ => "There is a class .muted already: use that.";
        app.Wait(app.Store.Prompts.Send("Try again")!);
        Assert.False(r.Done);
        Assert.True(app.Store.TaskBook.IsHanding(t));
        app.Agent.Work = _ => "Used .muted.";
        app.Done(r.Id);
        Settle(app);
        Assert.Empty(r.Recordings);
        var back = app.Agent.Prompts[^1].Prompt;
        Assert.Contains("Nothing was changed in /Footer", back);
        Assert.Contains("There is a class .muted already: use that.", back);
        Assert.Equal((null, "Used .muted."), (t.Handing, t.Reply));
        Assert.False(Uses(app, "Banner", "Footer"));
    }

    [AvaloniaFact]
    public void Rejecting_either_task_leaves_nothing_waiting()
    {
        using var app = Open(r => r.Prompt == "Make the footer grey" ? "Nothing to change." : Asks("Footer"));
        var (_, going, hold) = AtWork(app, "Footer", "Make the footer grey");
        var (t, run) = Start(app, "Banner", "Add a sale banner");
        app.Wait(run);
        var (other, second) = Start(app, "Banner", "Add a winter banner");
        app.Wait(second);

        // A change nobody has begun isn't rejected by itself: the task that waits for it says what is to happen.
        var r = AskedOf(app, t);
        app.Wait(app.Store.Rejecting.Reject(r.Id));
        Assert.False(r.Rejected);
        Assert.Contains("“Add a sale banner” waits for it", app.Store.Notices.Problem!.Text);

        // With the task that asked, it goes: it was only for that one.
        app.Wait(app.Store.Rejecting.Reject(other.Id));
        Assert.True(other is { Rejected: true, Handing: null });
        Assert.DoesNotContain(app.Store.Data.D.Tasks, x => x.AskedBy == other.Id);

        // One that was begun, and failed, can be: the task that waited says so, and takes prompts again.
        app.Agent.Error = "No quota left";
        hold.SetResult();
        app.Wait(going);
        Settle(app);
        app.Agent.Error = null;
        Assert.True(app.Store.TaskBook.IsHanding(t) && r.Queued is null);
        app.Wait(app.Store.Rejecting.Reject(r.Id));
        Assert.True(r.Rejected);
        Assert.Null(t.Handing);
        Assert.Equal("“Add a class .note to the footer's styles” in /Footer, which this one waited for, was rejected. Say how to go on.", t.Messages[^1].Text);
        app.Agent.Work = _ => "Done without.";
        app.Store.Navigation.SelectTask(t.Id);
        app.Wait(app.Store.Prompts.Send("Do without it")!);
        Assert.Equal("Done without.", t.Reply);
    }

    [AvaloniaFact]
    public void A_change_in_the_feature_it_is_in_reaches_the_task_too()
    {
        using var app = Open(r =>
        {
            if (r.Also is null) return Asks("Banner");
            Put(r.Also, "css/shared.css", ".shared {}\n");
            return "Done.";
        });
        app.NewFeature("Sale", app.BannerNode);
        var (t, run) = Start(app, "Banner/Sale", "Add a sale");
        app.Wait(run);
        Settle(app);
        Assert.True(AskedOf(app, t).Done);
        Assert.Contains("css/shared.css", FilesIn(app, "Banner"));
        Assert.Contains("css/shared.css", FilesIn(app, "Banner/Sale"));
        Assert.DoesNotContain("couldn't be linked", string.Join("\n", t.Messages.Select(m => m.Text)));
    }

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

    [AvaloniaFact]
    public void What_waits_is_kept_and_asks_after_a_restart()
    {
        using var app = Open(r => r.Prompt == "Make the footer grey" ? "Grey." : Asks("Footer"));
        var (_, going, hold) = AtWork(app, "Footer", "Make the footer grey");
        var (t, run) = Start(app, "Banner", "Add a sale banner");
        app.Wait(run);
        var copy = app.DataFile + ".2";
        File.Copy(app.DataFile, copy);
        var other = new Parts(copy, new FakeAgent());
        var again = other.TaskBook.Task(t.Id)!;
        Assert.Contains("It wasn't begun before the app was closed.", other.HandOvers.HandOverOf(again)!.Text);
        Assert.True(other.HandOvers.HandOverOf(again)!.Asks);
        app.Wait(other.Activity.GoingOn);
        hold.SetResult();
        app.Wait(going);
        Settle(app);
    }

    [AvaloniaFact]
    public void Deleting_either_task_leaves_nothing_waiting()
    {
        using var app = Open(r =>
        {
            if (r.Prompt == "Make the footer grey") { Put(r.Folder, "css/grey.css", "footer {}\n"); return "It is grey."; }
            return Asks("Footer");
        });
        app.Wait(Start(app, "Footer", "Make the footer grey").Run);
        var (one, run) = Start(app, "Banner", "First");
        app.Wait(run);
        app.Store.Navigation.SelectTask(one.Id);
        app.Store.SubTasks.AskDeleteTask();
        app.Store.Notices.Answer(true);
        Assert.DoesNotContain(app.Store.Data.D.Tasks, x => x.AskedBy is not null);

        var (two, again) = Start(app, "Banner", "Second");
        app.Wait(again);
        app.Store.Navigation.GoTo(AskedOf(app, two));
        app.Store.SubTasks.AskDeleteTask();
        app.Store.Notices.Answer(true);
        Assert.Null(two.Handing);
        Assert.Equal("The task with the change this one waited for was deleted. Say how to go on.", two.Messages[^1].Text);
    }

    [AvaloniaFact]
    public void Stopping_a_task_that_waits_stops_only_what_it_waits_for()
    {
        using var app = Open(r => r.Prompt == "Make the footer grey" ? "Grey." : Asks("Footer"));
        var (grey, going, hold) = AtWork(app, "Footer", "Make the footer grey");
        var (t, run) = Start(app, "Banner", "Add a sale banner");
        app.Wait(run);
        app.Store.Navigation.SelectNode(app.BannerNode);
        app.Store.Navigation.SelectTask(t.Id);
        app.Wait(app.Store.PromptLine.Submit("/stop")!);
        Assert.Contains(grey.Id, app.Store.Activity.Running);
        Assert.Null(t.Handing);
        Assert.Null(app.Store.PromptLine.PromptBlocked());
        hold.SetResult();
        app.Wait(going);
    }
}
