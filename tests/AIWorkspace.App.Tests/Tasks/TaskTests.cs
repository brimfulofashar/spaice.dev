using AIWorkspace.App.Agents;
using AIWorkspace.App.Base;
using AIWorkspace.App.Changes;
using AIWorkspace.App.Frame;
using AIWorkspace.App.Tasks;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Headless.XUnit;
using Xunit;

namespace AIWorkspace.App.Tests;

/// <summary>A task from its first prompt to its recording, with its sub-tasks.</summary>
public class TaskTests
{
    [AvaloniaFact]
    public void A_prompt_runs_Claude_Code_in_the_tasks_folder_and_the_task_lists_the_files_it_changed()
    {
        using var app = new AppHarness();
        app.Store.Navigation.SelectNode(app.BannerNode);
        app.Pump();
        var box = app.Prompt()!;
        box.Text = "Make the banner blue";
        app.Agent.Work = _ => { app.Write("css/banner.css", ".banner {\n  background: navy;\n  padding: 8px;\n}\n"); return "It is blue now."; };
        app.Pump();
        app.Click(app.ButtonWithText("Send"));
        app.WaitForAgent();

        var request = app.Agent.Prompts[^1];
        Assert.Equal(app.FolderOf(app.Store.TaskBook.Task(app.Store.Data.U.Task)!), request.Folder);
        Assert.NotEqual(app.Folder, request.Folder);
        Assert.Contains("a copy for this task alone", request.System);
        Assert.Equal("Make the banner blue", request.Prompt);
        Assert.Null(request.Session);
        Assert.Equal(["dotnet build", "npm test"], request.Commands);
        Assert.Equal(AgentMode.Edit, request.Mode);
        // The brief: the work already recorded in the feature, what its files are for, and to keep replies short.
        Assert.Contains("“Add a banner to the home page”", request.System);
        Assert.Contains("“Let visitors close the banner”", request.System);
        Assert.Contains("- css/banner.css: What css/banner.css is for.", request.System);
        Assert.Contains("Keep replies short", request.System);
        Assert.Contains("--append-system-prompt", ClaudeCodeAgent.Arguments(request));

        var task = app.Store.TaskBook.Task(app.Store.Data.U.Task)!;
        Assert.Equal("Make the banner blue", task.Title);
        Assert.Equal(app.BannerNode, task.Node);
        Assert.Equal("session-3", task.Session);
        Assert.Equal(["you", "tool", "claude"], task.Messages.Select(m => m.Who));
        Assert.True(app.Store.TaskBook.HasEdits(task));
        Assert.Contains("gold", app.Read("css/banner.css"));   // the solution folder has what is recorded
        Assert.Equal("", box.Text);

        // The file it changed is listed, not recorded yet, and its History starts with the edit.
        var row = Assert.Single(app.Store.TaskChanges.Changes()!.Rows);
        Assert.Equal(("css/banner.css", "M", true), (row.Path, row.Act, row.Pending));
        Assert.Equal("css/banner.css", app.Store.Data.U.File);
        var history = app.Store.TaskChanges.History()!;
        Assert.Equal(TaskChanges.Pending, history.Sel.Id);
        var (before, after) = app.Store.TaskChanges.TextsOf(history.Sel);
        Assert.Contains("gold", before);
        Assert.Contains("navy", after);
        Assert.NotEmpty(app.Texts("It is blue now."));
        app.Screenshot("02-after-prompt");

        // The next prompt continues the same Claude Code session.
        app.Prompt("And bold", () => app.Write("css/banner.css", ".banner {\n  background: navy;\n  font-weight: bold;\n}\n"));
        Assert.Equal("session-3", app.Agent.Prompts[^1].Session);
    }

    [AvaloniaFact]
    public void Completing_a_task_records_its_edits_in_its_feature_with_its_title()
    {
        using var app = new AppHarness();
        var s = app.Store.Solutions.Sol(app.Project.Id)!;

        var rec = Assert.Single(app.Banner.Recordings);
        var changes = s.Group(rec.Group);
        Assert.NotEmpty(changes);
        Assert.All(changes, c => Assert.Equal("Add a banner to the home page", c.Intent));
        Assert.All(changes, c => Assert.Equal("Banner", c.Origin));
        Assert.Equal("Added a gold banner above the heading, styled in css/banner.css.", rec.Reply);
        Assert.False(s.IsDirty);
        Assert.Null(app.Project.Editing);

        // The task's files: one created, one edited; the recorded text is what Claude Code wrote.
        var rows = app.Store.TaskChanges.Changes()!.Rows;
        Assert.Equal([("css/banner.css", "A"), ("index.html", "M")], rows.Select(r => (r.Path, r.Act)));
        Assert.All(rows, r => Assert.False(r.Pending));
        var (before, after) = app.Store.TaskChanges.TaskTexts(app.Banner, "index.html");
        Assert.Equal(AppHarness.IndexHtml, before);
        Assert.Contains("Half price on Fridays</div>", after);
        Assert.DoesNotContain("<button>", after);
        Assert.Contains(app.Banner.Messages, m => m.Who == "note" && m.Text.StartsWith("No GitHub repository is set"));

        // Then Claude Code, reading only in a copy of the task's session, described the files it created.
        var describe = app.Agent.Describes.First();
        Assert.Equal(("session-1", true), (describe.Session, describe.Fork));
        Assert.Equal(Descriptions.AboutSchema, describe.Schema);
        Assert.Contains("- `css/banner.css` (created): no description yet", describe.Prompt);
        Assert.Equal(new Dictionary<string, string> { ["css/banner.css"] = "What css/banner.css is for.", ["index.html"] = "What index.html is for." }, rec.About);
    }

    [AvaloniaFact]
    public void A_task_and_its_sub_task_take_turns_and_a_refused_prompt_stays_in_the_box()
    {
        using var app = new AppHarness();
        app.Store.Navigation.SelectNode(app.BannerNode);
        app.Prompt("Make the banner blue", () => { });
        var blue = app.Store.Data.U.Task!;
        app.Store.InlineNames.BeginEdit(new InlineEdit('t', true, Parent: blue));
        app.Store.InlineNames.CommitEdit("Add a footer");
        var sub = app.Store.Data.U.Task!;
        app.Store.Navigation.SelectTask(blue);
        app.Prompt("Darker", () => app.Write("css/banner.css", ".banner { background: black; }\n"));

        app.Store.Navigation.SelectTask(sub);
        var asked = app.Agent.Prompts.Count;
        app.Prompt("Add a footer", () => app.Write("footer.html", "<footer></footer>\n"));

        Assert.Equal(asked, app.Agent.Prompts.Count);
        Assert.StartsWith("“Make the banner blue”, which this is a sub-task of, has edits not recorded yet.", app.Store.Notices.Problem?.Text);

        // Sent from the chat, the refused prompt stays in the box.
        app.Pump();
        var box = app.Prompt()!;
        box.Text = "Add a footer";
        app.Pump();
        app.Click(app.ButtonWithText("Send"));
        Assert.Equal("Add a footer", box.Text);
        Assert.Equal(asked, app.Agent.Prompts.Count);
        app.Screenshot("17-one-task-at-a-time");

        // Another task may prompt beside it.
        app.Store.Notices.DismissProblem();
        app.Store.Navigation.ClearTask();
        app.Prompt("Add a footer", () => app.Write("footer.html", "<footer></footer>\n"));
        Assert.Equal(asked + 1, app.Agent.Prompts.Count);
    }

    [AvaloniaFact]
    public void A_recorded_task_moves_the_folder_to_its_feature_unless_the_folder_has_edits()
    {
        using var app = new AppHarness();
        var s = app.Store.Solutions.Sol(app.Project.Id)!;
        app.NewFeature("Heading", app.RootNode);
        app.Prompt("Fix the typo in the heading", () => app.Write("index.html", AppHarness.IndexHtml.Replace("Welcome", "Welcome!")));

        Assert.Equal("Banner", s.Head);
        app.Done(app.Store.Data.U.Task!);
        Assert.Equal("Heading", s.Head);
        Assert.DoesNotContain("banner", app.Read("index.html"));   // a feature beside Banner doesn't have the banner

        app.Store.Navigation.SelectNode(app.BannerNode);
        app.Write("notes.txt", "edited by hand\n");
        app.Store.Navigation.ClearTask();
        app.Prompt("Anything", () => app.Write("any.txt", "thing\n"));
        app.Done(app.Store.Data.U.Task!);
        Assert.Contains("any.txt", s.FilesOf("Banner"));
        Assert.Equal("Heading", s.Head);
        Assert.Equal("edited by hand\n", app.Read("notes.txt"));
    }

    [AvaloniaFact]
    public void A_task_cannot_be_done_while_a_sub_task_is_open()
    {
        using var app = new AppHarness();
        app.Store.Navigation.SelectNode(app.BannerNode);
        app.Prompt("Animate the banner", () => { });
        var parent = app.Store.Data.U.Task!;
        app.Store.InlineNames.BeginEdit(new InlineEdit('t', true, Parent: parent));
        app.Store.InlineNames.CommitEdit("Respect reduced motion");
        var sub = app.Store.Data.U.Task!;
        app.Store.Navigation.SelectTask(parent);
        app.Prompt("Make it slide", () => app.Write("css/banner.css", ".banner { animation: slide 1s; }\n"));

        app.Done(parent);
        Assert.False(app.Store.TaskBook.Task(parent)!.Done);
        Assert.StartsWith("1 sub-task is not done yet: “Respect reduced motion”", app.Store.Notices.Problem?.Text);

        // The parent's edits are the parent's: the sub-task waits until they are recorded.
        app.Store.Notices.DismissProblem();
        app.Store.Navigation.SelectTask(sub);
        app.Prompt("Turn it off for reduced motion", () => app.Write("css/motion.css", "@media (prefers-reduced-motion) { .banner { animation: none; } }\n"));
        Assert.StartsWith("“Animate the banner”, which this is a sub-task of, has edits not recorded yet.", app.Store.Notices.Problem?.Text);

        // Done with nothing of its own, the sub-task lets the parent finish and record.
        app.Done(sub);
        app.Done(parent);
        Assert.True(app.Store.TaskBook.Task(parent)!.Done);
        Assert.Single(app.Store.TaskBook.Task(parent)!.Recordings);
        Assert.Empty(app.Store.TaskBook.Task(sub)!.Recordings);
    }

    [AvaloniaFact]
    public void A_sub_task_cannot_be_added_while_the_task_has_edits_not_recorded()
    {
        using var app = new AppHarness();
        app.Store.Navigation.SelectNode(app.BannerNode);
        // Nor while the agent works on it: its edits are on their way.
        string? meanwhile = null;
        app.Prompt("Animate the banner", () =>
        {
            app.Store.InlineNames.BeginEdit(new InlineEdit('t', true, Parent: app.Store.Data.U.Task!));
            meanwhile = app.Store.Notices.Problem?.Text;
            app.Write("css/banner.css", ".banner { animation: slide 1s; }\n");
        });
        var parent = app.Store.Data.U.Task!;
        Assert.Equal("Claude Code is working on “Animate the banner”. Wait for it to finish, then mark the task as done before adding a sub-task.", meanwhile);
        app.Store.Notices.DismissProblem();

        // By the button: it says why, and no name is asked for.
        app.Pump();
        app.Click(app.ButtonWithText("Sub-task"));
        app.Pump();
        Assert.Null(app.Store.Navigation.Edit);
        Assert.Equal("“Animate the banner” has edits not recorded yet. Mark it as done to record them, or discard them, before adding a sub-task.", app.Store.Notices.Problem?.Text);
        app.Store.Notices.DismissProblem();

        // By the command.
        app.Wait(app.Store.PromptLine.Submit("/task sub Respect reduced motion")!);
        Assert.Empty(app.Store.TaskBook.TaskKids(parent));
        Assert.StartsWith("“Animate the banner” has edits not recorded yet.", app.Store.Notices.Problem?.Text);

        // The bar's button records the edits. The task can then have sub-tasks, and they can take prompts.
        Assert.Equal("Mark it as done", app.Store.Notices.Problem?.ActionLabel);
        app.Store.Notices.SolveProblem();
        app.WaitForRecording();
        app.Wait(app.Store.RepositoryNotes.Keeping);
        Assert.True(app.Store.TaskBook.Task(parent)!.Done);
        Assert.Single(app.Store.TaskBook.Task(parent)!.Recordings);
        app.Wait(app.Store.PromptLine.Submit("/task sub Respect reduced motion")!);
        Assert.Null(app.Store.Notices.Problem);
        var sub = app.Store.TaskBook.TaskKids(parent).Single();
        app.Prompt("Turn it off for reduced motion", () => app.Write("css/motion.css", "@media (prefers-reduced-motion) { .banner { animation: none; } }\n"));
        Assert.Null(app.Store.Notices.Problem);

        // The same holds for a sub-task's own sub-tasks.
        app.Store.InlineNames.BeginEdit(new InlineEdit('t', true, Parent: sub.Id));
        Assert.StartsWith("“Respect reduced motion” has edits not recorded yet.", app.Store.Notices.Problem?.Text);
        app.Store.Notices.DismissProblem();
        app.Done(sub.Id);
        Assert.Single(sub.Recordings);
    }

    [AvaloniaFact]
    public void A_sub_task_cannot_be_reopened_while_the_task_has_edits_not_recorded()
    {
        using var app = new AppHarness();
        app.Store.Navigation.SelectNode(app.BannerNode);
        app.Prompt("Animate the banner", () => { });
        var parent = app.Store.Data.U.Task!;
        app.Wait(app.Store.PromptLine.Submit("/task sub Respect reduced motion")!);
        var sub = app.Store.Data.U.Task!;
        app.Done(sub);
        app.Store.Navigation.SelectTask(parent);
        app.Prompt("Make it slide", () => app.Write("css/banner.css", ".banner { animation: slide 1s; }\n"));

        app.Done(sub);   // reopen
        Assert.True(app.Store.TaskBook.Task(sub)!.Done);
        Assert.Equal("“Animate the banner” has edits not recorded yet. Mark it as done to record them, or discard them, before reopening its sub-task.", app.Store.Notices.Problem?.Text);
        app.Store.Notices.DismissProblem();

        app.Done(parent);
        Assert.True(app.Store.TaskBook.Task(parent)!.Done);
        app.Done(sub);   // now it reopens, and with it the task above it
        Assert.False(app.Store.TaskBook.Task(sub)!.Done);
        Assert.False(app.Store.TaskBook.Task(parent)!.Done);
    }

    [AvaloniaFact]
    public void Reopening_a_task_and_completing_it_again_adds_a_second_recording()
    {
        using var app = new AppHarness();
        var task = app.Banner;
        app.Store.Navigation.SelectNode(app.BannerNode);
        app.Store.Navigation.SelectTask(task.Id);

        app.Done(task.Id);   // reopen
        Assert.False(task.Done);
        app.Prompt("Make it gold on black", () => app.Write("css/banner.css", ".banner {\n  background: black;\n  color: gold;\n}\n"));
        Assert.Equal("session-1", app.Agent.Prompts[^1].Session);   // it carries on where it left off
        app.Done(task.Id);

        Assert.True(task.Done);
        Assert.Equal(2, task.Recordings.Count);
        Assert.NotEqual(task.Recordings[0].Group, task.Recordings[1].Group);
        var (before, after) = app.Store.TaskChanges.TaskTexts(task, "css/banner.css");
        Assert.Null(before);
        Assert.Contains("black", after);
        Assert.Equal("A", app.Store.TaskChanges.Changes()!.Rows.Single(r => r.Path == "css/banner.css").Act);
    }

    [AvaloniaFact]
    public void Deleting_a_task_asks_first_and_cancel_keeps_it()
    {
        using var app = new AppHarness();
        app.Store.SubTasks.AskDeleteTask();
        app.Pump();
        Assert.NotEmpty(app.Texts("Delete task"));
        Assert.Contains("What it recorded (1 recording) stays in /Banner.", app.Store.Notices.Confirm!.Text);
        app.Screenshot("06-confirm");
        app.Click(app.ButtonWithText("Cancel"));

        Assert.Null(app.Store.Notices.Confirm);
        Assert.NotNull(app.Store.TaskBook.Task(app.Banner.Id));
    }

    [AvaloniaFact]
    public void A_done_task_locks_the_chat_until_it_is_marked_as_not_done()
    {
        using var app = new AppHarness();
        var task = app.Banner;
        Assert.True(task.Done);
        var box = app.Prompt()!;
        var send = app.ButtonWithText("Send");
        box.Text = "A draft written before the task was done";
        app.Pump();

        // Done: Send is off, the box says why, and nothing can be added to the task. The box still takes commands.
        Assert.True(box.IsEnabled);
        Assert.False(send.IsEnabled);
        Assert.Equal("This task is done. Mark it as not done to add to it.", box.PlaceholderText);
        var messages = task.Messages.Count;
        app.Wait(app.Store.Prompts.Send("Sent anyway"));
        Assert.Equal(messages, task.Messages.Count);
        app.Screenshot("15-done-task-chat");

        // A command can be sent: /reopen would give it more prompts.
        box.Text = "/reopen";
        app.Pump();
        Assert.True(send.IsEnabled);
        box.Text = "A draft written before the task was done";
        app.Pump();

        // Marking it as not done with its tick turns Send back on, with the draft kept.
        app.Click(app.All<Button>().First(b => ToolTip.GetTip(b) as string == "Mark as not done, to give it more prompts (Space)"));
        Assert.False(task.Done);
        Assert.True(box.IsEnabled);
        Assert.True(send.IsEnabled);
        Assert.StartsWith("Add to this task", box.PlaceholderText);
        Assert.Equal("A draft written before the task was done", box.Text);

        // Marking it as done again turns Send off again.
        app.Done(task.Id);
        app.Pump();
        Assert.True(task.Done);
        Assert.False(send.IsEnabled);
    }

    [AvaloniaFact]
    public void Enter_in_the_chat_sends_and_shift_enter_does_not()
    {
        using var app = new AppHarness();
        app.Store.Navigation.SelectNode(app.BannerNode);
        app.Pump();
        var box = app.Prompt()!;
        box.Focus();
        app.Pump();

        app.Window.KeyTextInput("First line");
        app.PressKey(Avalonia.Input.Key.Enter, Avalonia.Input.PhysicalKey.Enter, Avalonia.Input.RawInputModifiers.Shift);
        var asked = app.Agent.Prompts.Count;
        Assert.Null(app.Store.Data.U.Task);

        app.Window.KeyTextInput("second line");
        app.PressKey(Avalonia.Input.Key.Enter, Avalonia.Input.PhysicalKey.Enter);
        app.WaitForAgent();
        Assert.Equal(asked + 1, app.Agent.Prompts.Count);
        Assert.Equal("First line" + box.NewLine + "second line", app.Agent.Prompts[^1].Prompt.Replace("\r\n", box.NewLine));
        Assert.Equal("First line", app.Store.TaskBook.Task(app.Store.Data.U.Task)!.Title);
    }
}
