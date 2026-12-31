using spaice.dev.App.Base;
using spaice.dev.App.Model;
using Avalonia.Controls;
using Avalonia.Headless.XUnit;
using Avalonia.Media;
using Avalonia.VisualTree;
using Xunit;

namespace spaice.dev.App.Tests;

/// <summary>A task that isn't wanted can be closed without recording it: it stays, with its chat and what it changed, and can be taken up again.</summary>
public sealed class RejectTests
{
    private static WorkTask Edited(AppHarness app, string title = "Make the banner red")
    {
        app.Store.Navigation.SelectNode(app.BannerNode);
        app.Store.Navigation.ClearTask();
        app.Prompt(title, () =>
        {
            app.Write("css/banner.css", app.Read("css/banner.css") + ".red { color: red; }\n");
            app.Write("pages/red.html", "<p>Red</p>\n");
            app.Delete("js/banner.js");
        });
        app.Pump();
        return app.Store.TaskBook.Task(app.Store.Data.U.Task)!;
    }

    private static void Command(AppHarness app, string command)
    {
        app.Wait(app.Store.PromptLine.Submit(command)!);
        app.WaitForRecording();
        app.Wait(app.Store.RepositoryNotes.Keeping);
        app.Wait(app.Store.Tidier.Tidying);
        app.Pump();
    }

    private static string Files(AppHarness app) => string.Join(", ", app.Store.TaskChanges.Changes()!.Rows.Select(r => $"{r.Act} {r.Path}"));

    private static string KeptIn(AppHarness app) => Path.Combine(Path.GetDirectoryName(app.DataFile)!, "kept");

    private const string Changed = "M css/banner.css, D js/banner.js, A pages/red.html";

    [AvaloniaFact]
    public void A_rejected_task_keeps_its_chat_and_its_edits_and_records_nothing()
    {
        using var app = new AppHarness();
        var t = Edited(app);
        Assert.Equal(Changed, Files(app));
        var (folder, recorded, said) = (app.FolderOf(t), app.Store.Solutions.Sol(app.Project.Id)!.FilesOf("Banner").ToList(), t.Messages.Count);

        app.Click(app.ButtonWithText("Reject"));
        app.WaitForRecording();
        app.Wait(app.Store.Tidier.Tidying);
        app.Pump();
        Assert.True(t is { Done: true, Rejected: true, Recordings.Count: 0 });
        Assert.Equal("/reject", app.Store.CommandLog.Shell[^1].Text);
        Assert.Equal(recorded, app.Store.Solutions.Sol(app.Project.Id)!.FilesOf("Banner"));
        Assert.False(Directory.Exists(folder));   // only what it changed is kept
        Assert.Equal(4, Directory.EnumerateFiles(KeptIn(app), "*", SearchOption.AllDirectories).Count());

        // It is in the list, marked, with all that was said and what it changed.
        Assert.Contains(t, app.Store.Data.D.Tasks);
        Assert.Equal(said + 1, t.Messages.Count);
        Assert.Equal("Rejected. What it changed in 3 files isn't recorded. It is kept here, to look at.", t.Messages[^1].Text);
        Assert.Equal(Changed, Files(app));
        app.Store.Navigation.SelectFile("css/banner.css");
        app.Pump();
        var version = app.Store.TaskChanges.History()!.Sel;
        Assert.Equal("rejected edits", app.Store.TaskChanges.NameOf(version));
        var (before, after) = app.Store.TaskChanges.TextsOf(version);
        Assert.Equal(before + ".red { color: red; }\n", after);
        Assert.Equal("Task · rejected", app.Store.Conversation.PlaceStatus());
        Assert.NotEmpty(app.Texts("×"));
        Assert.NotEmpty(app.Texts("✔"));   // those that are done
        // The tick is the app's own, drawn to go with the monospace font: the boxes are as wide, and the titles in line.
        Assert.True(FontManager.Current.TryMatchCharacter('✔', FontStyle.Normal, FontWeight.Bold, FontStretch.Normal, null, null, out var typeface));
        Assert.Equal("Spaice Signs", typeface.FontFamily.Name);
        var boxes = app.All<Button>().Where(b => b.Classes.Contains("check") && b.Content is not null && b.GetVisualDescendants().OfType<TextBlock>().Any(x => x.Text is "✔" or "×")).ToList();
        Assert.Equal(3, boxes.Count);
        Assert.All(boxes, b => Assert.InRange(b.Bounds.Width, boxes[0].Bounds.Width - 0.6, boxes[0].Bounds.Width + 0.6));
        Assert.All(boxes, b => Assert.InRange(b.Bounds.Height, boxes[0].Bounds.Height - 0.6, boxes[0].Bounds.Height + 0.6));
        Assert.Empty(app.Texts("Discard edits"));
        Assert.False(app.ButtonWithText("Reject").IsEnabled);
        Assert.StartsWith("## Rejected\nThese edits aren't recorded in **/Banner**", app.Store.TaskChanges.WhyOf(version));
        app.Screenshot("65-rejected");

        // It isn't work any more, for the user or anybody, and takes no prompts.
        Assert.DoesNotContain(app.Store.AllWork.Work(), w => w.Task == t);
        Assert.False(app.Store.TaskBook.HasEdits(t));
        Assert.StartsWith("This task was rejected. /reopen it", app.Store.PromptLine.PromptBlocked());
        Command(app, "/ls");
        Assert.Contains("× Make the banner red   (rejected)", app.Store.CommandLog.Shell[^1].Text);
        Command(app, "/done");
        Assert.StartsWith("It was rejected. /reopen it first", app.Store.CommandLog.Shell[^1].Text);
        Command(app, "/cd /Banner");
        Assert.Equal("3 tasks, none open, 1 rejected", app.Store.Conversation.PlaceStatus());
    }

    [AvaloniaFact]
    public void A_rejected_task_is_taken_up_again_as_it_was_left_even_after_a_restart()
    {
        using var app = new AppHarness();
        var t = Edited(app);
        var session = t.Session;
        Command(app, "/reject Too loud for the shop");
        Assert.StartsWith("Rejected: Too loud for the shop. What it changed", t.Messages[^1].Text);

        // Other work goes into the same file meanwhile.
        app.Store.Navigation.ClearTask();
        app.Prompt("Say it louder", () => app.Write("css/banner.css", "/* loud */\n" + app.Read("css/banner.css")));
        app.Done(app.Store.Data.U.Task!);

        // Another window on the same data has it all.
        app.Wait(app.Store.Tidier.Tidying);
        var again = new Parts(app.DataFile, app.Agent);
        var same = again.TaskBook.Task(t.Id)!;
        again.Navigation.SelectNode(same.Node);
        again.Navigation.SelectTask(same.Id);
        Assert.True(same is { Done: true, Rejected: true });
        Assert.Equal(Changed, string.Join(", ", again.TaskChanges.Changes()!.Rows.Select(r => $"{r.Act} {r.Path}")));

        app.Store.Navigation.SelectTask(t.Id);
        Command(app, "/reopen");
        Assert.True(t is { Done: false, Rejected: false, Kept: null, Edited: true });
        Assert.Equal(session, t.Session);
        Assert.Equal("Taken up again. Its edits in 3 files are back in its folder.", t.Messages[^1].Text);
        Assert.Equal(Changed, Files(app));
        Assert.EndsWith(".red { color: red; }\n", File.ReadAllText(Path.Combine(app.FolderOf(t), "css/banner.css")));
        Assert.False(File.Exists(Path.Combine(app.FolderOf(t), "js/banner.js")));
        Assert.Empty(Directory.EnumerateFiles(KeptIn(app), "*", SearchOption.AllDirectories));

        // Its agent, whose session holds nothing of it, is told why with the next prompt, and only then.
        app.Prompt("Try once more", () => { });
        Assert.StartsWith("Try once more\n\n(Since your last reply the user rejected this task, saying: “Too loud for the shop”.", app.Agent.Prompts[^1].Prompt);
        Assert.Contains(t.Messages, m => m is { Who: "you", Text: "Try once more" });
        app.Prompt("And again", () => { });
        Assert.Equal("And again", app.Agent.Prompts[^1].Prompt);

        // Marked as done, it goes in with what was recorded since.
        app.Done(t.Id);
        Assert.True(t is { Done: true, Rejected: false, Recordings.Count: 1 });
        var css = app.Read("css/banner.css");
        Assert.StartsWith("/* loud */", css);
        Assert.Contains(".red { color: red; }", css);
    }

    [AvaloniaFact]
    public void A_rejected_task_can_be_rejected_again_or_deleted_with_what_was_kept()
    {
        using var app = new AppHarness();
        var t = Edited(app);
        Command(app, "/task delete");
        Assert.EndsWith("To keep it in the list with its chat and its edits, reject it instead.", app.Store.Notices.Confirm!.Text);
        app.Store.Notices.Answer(false);

        app.Wait(app.Store.Rejecting.Reject(t.Id));
        app.Wait(app.Store.Reopening.ToggleDone(t.Id));
        app.Wait(app.Store.Rejecting.Reject(t.Id));
        app.Wait(app.Store.Tidier.Tidying);
        Assert.True(t.Rejected, app.Store.Notices.Problem?.Text);
        Assert.Equal(Changed, Files(app));

        Command(app, "/task delete");
        Assert.Contains("The rejected edits kept with it go too.", app.Store.Notices.Confirm!.Text);
        app.Store.Notices.Answer(true);
        app.Wait(app.Store.Tidier.Tidying);
        Assert.Null(app.Store.TaskBook.Task(t.Id));
        Assert.Empty(Directory.EnumerateFiles(KeptIn(app), "*", SearchOption.AllDirectories));
    }

    [AvaloniaFact]
    public void What_is_done_or_at_work_cant_be_rejected()
    {
        using var app = new AppHarness();
        app.Store.Navigation.SelectNode(app.BannerNode);
        app.Store.Navigation.SelectTask(app.Banner.Id);
        app.Pump();
        Assert.False(app.ButtonWithText("Reject").IsEnabled);
        Command(app, "/reject");
        Assert.False(app.Banner.Rejected);
        Assert.Contains("is in its feature", app.Store.CommandLog.Shell[^1].Text);

        app.Store.Navigation.ClearTask();
        app.Agent.Work = _ => "Built.";
        app.Agent.Hold = new TaskCompletionSource();
        var run = app.Store.Prompts.Send("Take your time");
        app.Pump();
        var t = app.Store.TaskBook.Task(app.Store.Data.U.Task)!;
        app.Wait(app.Store.Rejecting.Reject(t.Id));
        Assert.False(t.Done);
        Assert.Contains("is working on", app.Store.Notices.Problem!.Text);
        app.Agent.Hold.SetResult();
        app.Wait(run);

        // One that changed nothing has nothing to keep.
        app.Wait(app.Store.Rejecting.Reject(t.Id));
        Assert.True(t is { Rejected: true, Kept: null });
        Assert.Equal("Rejected.", t.Messages[^1].Text);
    }

    [AvaloniaFact]
    public void Sub_tasks_go_along_and_do_not_hold_up_the_task_above()
    {
        using var app = new AppHarness();
        app.Store.Navigation.SelectNode(app.BannerNode);
        app.Store.Navigation.ClearTask();
        app.Prompt("Make it bigger", () => { });
        var top = app.Store.TaskBook.Task(app.Store.Data.U.Task)!;
        Command(app, "/task sub One");
        app.Prompt("Write one", () => app.Write("one.txt", "1\n"));
        var one = app.Store.TaskBook.Task(app.Store.Data.U.Task)!;

        // Rejected, a sub-task isn't counted, and what it changed isn't the task's.
        Command(app, "/reject");
        app.Store.Navigation.SelectTask(top.Id);
        app.Pump();
        Assert.Equal("", Files(app));
        app.Wait(app.Store.Reopening.ToggleDone(top.Id));
        Assert.True(top.Done);
        app.Wait(app.Store.Reopening.ToggleDone(one.Id));
        Assert.True(top is { Done: false } && one is { Done: false, Edited: true });

        // With the task above it, both are rejected, and both come back.
        app.Wait(app.Store.Rejecting.Reject(top.Id, "Not now"));
        Assert.True(top.Rejected && one.Rejected);
        Assert.Equal("Rejected with “Make it bigger”. What it changed in 1 file isn't recorded. It is kept here, to look at.", one.Messages[^1].Text);
        Assert.Equal("A one.txt", Files(app));
        app.Wait(app.Store.Reopening.ToggleDone(top.Id));
        Assert.True(top is { Done: false, Rejected: false } && one is { Done: false, Rejected: false, Edited: true });
        Assert.True(File.Exists(Path.Combine(app.FolderOf(one), "one.txt")));

        // The reason holds for the sub-task too. An agent's own command goes as it is, and a prompt that failed told nothing.
        app.Store.Navigation.SelectTask(one.Id);
        app.Prompt("Go on", () => throw new IOException("It didn't start."));
        Assert.Equal("Not now", one.RejectedFor);
        app.Prompt("/compact", () => { });
        Assert.Equal("/compact", app.Agent.Prompts[^1].Prompt);
        app.Prompt("Go on now", () => { });
        Assert.Contains("the user rejected this task, saying: “Not now”.", app.Agent.Prompts[^1].Prompt);
        Assert.Null(one.RejectedFor);
    }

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
