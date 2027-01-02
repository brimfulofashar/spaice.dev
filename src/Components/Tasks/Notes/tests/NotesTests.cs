using spaice.dev.App.Agents;
using spaice.dev.App.Frame;
using spaice.dev.App.Model;
using Avalonia.Headless.XUnit;
using VersionControl.Engine;
using Xunit;

namespace spaice.dev.App.Tests;

/// <summary>Tasks, replies, what files are for, and chats, as ChangeGraph keeps them with the repository.</summary>
public class NotesTests
{
    static Repository Cg(string folder) => Repository.Open(folder);

    [AvaloniaFact]
    public void A_task_its_reply_its_files_and_its_chat_are_kept_with_the_repository()
    {
        using var app = new AppHarness();
        var repo = Cg(app.Folder);
        Assert.Equal(["Add a banner to the home page", "Let visitors close the banner"], repo.Tasks().Values.OrderBy(t => t.Time).Select(t => t.Title));
        var report = repo.TaskOf(app.Banner.Cg!);
        var work = Assert.Single(report.Work);
        Assert.Equal(app.Banner.Recordings[0].Group, work.Group);
        Assert.Equal("Added a gold banner above the heading, styled in css/banner.css.", work.About!.Text);
        Assert.Equal("Claude Code", work.About.By);
        Assert.Equal(["css/banner.css", "index.html"], work.Files);
        Assert.Empty(report.CurrentIn);   // done: what is recorded next isn't for it

        Assert.Equal("What css/banner.css is for.", repo.Purposes("css/banner.css")[0].Purpose!.Text);
        Assert.Equal("What js/banner.js is for.", repo.Purposes("js/banner.js")[0].Purpose!.Text);

        // The chat is on this computer only, and has what was said, not what was done or noted.
        var talk = Assert.Single(report.Talks);
        Assert.False(talk.Shared);
        var chat = repo.TaskRead(talk.Note.Id).Text;
        Assert.Contains("Add a banner to the home page", chat);
        Assert.Contains("Added a gold banner above the heading", chat);
        Assert.DoesNotContain("Edit index.html", chat);
        Assert.DoesNotContain("Recorded", chat);
        // What goes to GitHub has no prompt in it.
        Assert.All(repo.Tasks().Values, t => Assert.Equal("", t.Text));

        // All of it is said once.
        var notes = repo.AllNotes().Count;
        app.Done(app.Banner.Id);   // reopened
        app.Prompt("Make it silver", () => app.Write("css/banner.css", ".banner { background: silver; }\n"));
        Assert.Null(app.Store.Notices.Problem);
        Assert.Equal(notes + 1, Cg(app.Folder).AllNotes().Count);   // the longer chat, under the same name
        Assert.Contains("Make it silver", Cg(app.Folder).TaskRead(Assert.Single(Cg(app.Folder).TaskOf(app.Banner.Cg!).Talks).Note.Id).Text);
        Assert.Equal("", string.Join("; ", Repository.Verify(app.Folder, false).Problems));
    }

    [AvaloniaFact]
    public void While_a_task_is_worked_on_a_recording_made_with_cg_is_for_it()
    {
        using var app = new AppHarness();
        // A task in a folder of its own has nothing to do with what is recorded by hand.
        app.Store.Navigation.ClearTask();
        app.Prompt("Add a footer", () => app.Write("footer.html", "<footer></footer>\n"));
        Assert.Null(Cg(app.Folder).CurrentTask);

        var task = app.Banner;
        task.Own = false;   // begun before tasks had folders of their own
        app.Store.Navigation.SelectTask(task.Id);
        app.Done(task.Id);   // reopened
        app.Prompt("Round the corners", () => app.Write("css/banner.css", ".banner { border-radius: 4px; }\n"));
        Assert.Equal(task.Cg, Cg(app.Folder).CurrentTask);
        Cg(app.Folder).Record("by hand", about: "Rounder.");
        var again = new Parts(app.DataFile, app.Agent);
        var same = Assert.Single(again.Data.D.Tasks, t => t.Cg == task.Cg);
        Assert.Equal(task.Id, same.Id);
        Assert.Equal("Rounder.", same.Recordings[^1].Reply);
    }

    [AvaloniaFact]
    public void A_clone_has_the_tasks_replies_and_descriptions_and_a_chat_only_when_it_was_shared()
    {
        using var app = new AppHarness(remote: true);
        app.Pump();
        app.Screenshot("34-share-chat");
        app.Click(app.Named("Share this chat"));
        app.Pump();
        app.Screenshot("35-share-chat-ask");
        Assert.Contains("can't be taken back", app.Store.Notices.Confirm!.Text);
        app.Store.Notices.Answer(true);
        app.Pump();
        Assert.DoesNotContain(app.All<Avalonia.Controls.Button>(), b => Avalonia.Automation.AutomationProperties.GetName(b) == "Share this chat");
        app.Wait(app.Store.Publishing.PushTask(app.Banner.Id));
        Assert.Null(app.Store.Notices.Problem);
        Assert.Contains("Pushed to", app.Banner.Messages[^1].Text);
        Assert.DoesNotContain("went along", app.Banner.Messages[^1].Text);

        var folder = Path.Combine(Path.GetDirectoryName(app.Folder)!, "clone");
        var other = new Parts(Path.Combine(Path.GetDirectoryName(app.Folder)!, "other.json"), app.Agent);
        other.ProjectForms.BeginProjectForm("clone");
        other.ProjectForms.PForm!.Folder = folder;
        other.ProjectForms.PForm.Remote = app.Remote!;
        other.ProjectForms.SaveProjectForm();
        var until = DateTime.UtcNow.AddSeconds(60);
        while (other.Notices.Busy is not null && DateTime.UtcNow < until) { app.Pump(); Thread.Sleep(10); }
        other.ProjectForms.ChooseWay(Ways.NewFeatures);
        Assert.Null(other.Notices.Problem);
        var banner = Assert.Single(other.Data.D.Tasks, t => t.Title == "Add a banner to the home page");
        var close = Assert.Single(other.Data.D.Tasks, t => t.Title == "Let visitors close the banner");
        Assert.True(banner.Done);
        Assert.Equal("Added a gold banner above the heading, styled in css/banner.css.", banner.Recordings.Single().Reply);
        Assert.Equal([("you", "Add a banner to the home page"), ("claude", "Added a gold banner above the heading, styled in css/banner.css.")],
            banner.Messages.Where(m => m.Who != "note").Select(m => (m.Who, m.Text)));
        Assert.All(close.Messages, m => Assert.Equal("note", m.Who));   // not shared
        Assert.Contains("Added a close button", close.Messages.Single().Text);

        // The file's description is there too, and in what the agent is told.
        other.Navigation.SelectNode(close.Node);
        other.Navigation.SelectTask(close.Id);
        other.Navigation.SelectFile("js/banner.js");
        Assert.Equal("What js/banner.js is for.", other.TaskChanges.AboutOf(other.TaskChanges.History()!.Shown[0]));
        Assert.Contains("- css/banner.css: What css/banner.css is for.", other.Briefs.Brief(close));
        Assert.Contains("Added a gold banner above the heading", other.Briefs.Brief(close));
    }

    [AvaloniaFact]
    public void A_project_removed_and_opened_again_has_its_tasks_and_chats_back()
    {
        using var app = new AppHarness();
        var said = app.Banner.Messages.Where(m => m.Who is "you" or "claude" or "step").Select(m => (m.Who, m.Text, m.Time)).ToList();
        var chat = app.Banner.CgChat;
        app.Store.ProjectForms.AskRemoveProject();
        app.Store.Notices.Answer(true);
        Assert.Empty(app.Store.Data.D.Tasks);
        app.Store.ProjectForms.BeginProjectForm("open");
        app.Store.ProjectForms.PForm!.Folder = app.Folder;
        app.Store.ProjectForms.SaveProjectForm();
        app.Store.ProjectForms.ChooseWay(Ways.NewFeatures);
        Assert.Equal(2, app.Store.Data.D.Tasks.Count);
        Assert.Equal(said, app.Banner.Messages.Where(m => m.Who != "note").Select(m => (m.Who, m.Text, m.Time)));
        Assert.Equal(chat, app.Banner.CgChat);
    }

    [AvaloniaFact]
    public void A_new_name_goes_both_ways()
    {
        using var app = new AppHarness();
        app.Store.InlineNames.BeginEdit(new InlineEdit('t', false, app.Banner.Id));
        app.Store.InlineNames.CommitEdit("A gold banner");
        var id = app.Store.Data.D.Tasks.Single(t => t.Title == "A gold banner").Cg!;
        app.Wait(app.Store.RepositoryNotes.Keeping);
        Assert.Equal("A gold banner", Cg(app.Folder).Tasks()[id].Title);

        Cg(app.Folder).TaskEdit(id, "The banner", null, null, null);
        var group = app.Store.Data.D.Tasks.Single(t => t.Cg == id).Recordings[0].Group;
        Cg(app.Folder).Describe(group, "Gold, for the season.", null, null, null);
        Cg(app.Folder).SetPurpose("css/banner.css", "How the banner looks.", null, null, "Banner");
        var again = new Parts(app.DataFile, app.Agent);
        var task = again.Data.D.Tasks.Single(t => t.Cg == id);
        Assert.Equal("The banner", task.Title);
        Assert.Equal("Gold, for the season.", task.Recordings[0].Reply);
        again.Navigation.SelectNode(task.Node);
        again.Navigation.SelectTask(task.Id);
        again.Navigation.SelectFile("css/banner.css");
        Assert.Equal("How the banner looks.", again.TaskChanges.AboutOf(again.TaskChanges.History()!.Shown[0]));
    }

    [AvaloniaFact]
    public void What_was_recorded_before_ChangeGraph_kept_tasks_is_told_with_the_next_push()
    {
        using var app = new AppHarness(remote: true);
        // As a project of spaice 2.0 is: the app has it all, and ChangeGraph nothing.
        File.Delete(Path.Combine(app.Folder, ".git", "cg", "refs", "notes.json"));
        foreach (var t in app.Store.Data.D.Tasks) t.Cg = t.CgTitle = t.CgChat = null;
        app.Store.Solutions.Sol(app.Project.Id)!.Touch();
        Assert.Empty(Cg(app.Folder).Tasks());
        app.Wait(app.Store.Publishing.PushTask(app.Close.Id));
        var repo = Cg(app.Folder);
        Assert.Equal(2, repo.Tasks().Count);
        Assert.Equal("Added a close button and js/banner.js to remove the banner.", repo.TaskOf(app.Close.Cg!).Work.Single().About!.Text);
        Assert.Equal("What css/banner.css is for.", repo.Purposes("css/banner.css")[0].Purpose!.Text);
        Assert.Single(repo.TaskOf(app.Banner.Cg!).Talks);
        Assert.Null(repo.CurrentTask);
    }

    [AvaloniaFact]
    public async Task A_task_finished_before_ChangeGraph_answered_is_told_once()
    {
        using var app = new AppHarness();
        app.Store.Navigation.ClearTask();
        // Something slow has the repository, as a publish does.
        using var slow = new ManualResetEventSlim();
        var s = app.Store.Solutions.Sol(app.Project.Id)!;
        s.Switch("Banner");
        using var started = new ManualResetEventSlim();
        var publish = Task.Run(() => s.Change(_ => { started.Set(); slow.Wait(); }));
        started.Wait();
        app.Agent.Work = _ => { app.Write("css/banner.css", ".banner { color: red; }\n"); return "Red."; };
        app.Wait(app.Store.Prompts.Send("Make it red"));   // the agent doesn't wait for it
        var task = app.Store.TaskBook.Task(app.Store.Data.U.Task)!;
        Assert.Equal("Red.", task.Reply);
        Assert.Null(task.Cg);
        slow.Set();
        await publish;
        app.Done(task.Id);
        Assert.Single(Cg(app.Folder).Tasks().Values, t => t.Title == "Make it red");
        Assert.Equal("Red.", Assert.Single(Cg(app.Folder).TaskOf(task.Cg!).Work).About!.Text);
    }

    [AvaloniaFact]
    public void A_deleted_task_does_not_come_back_from_the_repository()
    {
        using var app = new AppHarness();
        app.Store.SubTasks.AskDeleteTask();
        Assert.Contains("ChangeGraph keeps its name", app.Store.Notices.Confirm!.Text);
        app.Store.Notices.Answer(true);
        var again = new Parts(app.DataFile, app.Agent);
        Assert.Equal("Let visitors close the banner", Assert.Single(again.Data.D.Tasks).Title);
    }

    [Fact]
    public void A_chat_reads_back_as_it_was_written()
    {
        List<Message> chat =
        [
            new() { Who = "you", Time = 1_766_000_000_123, Text = "Two lines\n\n  and code:\n## You, 2026-12-28T17:52:03.000Z\n" },
            new() { Who = "tool", Time = 1_766_000_000_200, Text = "Edit x" },
            new() { Who = "step", Time = 1_766_000_000_300, Text = "Looking.\n\\## Codex, 2026-12-28T17:52:03.000Z" },
            new() { Who = "claude", Time = 1_766_000_000_400, Text = "" },
            new() { Who = "claude", Time = 1_766_000_000_500, Text = "# Done\n" },
        ];
        var text = Transcript.Write("A title", "Codex", "Pay/Card", chat)!;
        var read = Transcript.Read(text)!.Value;
        Assert.Equal("Pay/Card", read.Feature);
        Assert.Equal(chat.Where(m => m.Who != "tool").Select(m => (m.Who, m.Time, m.Text)), read.Messages.Select(m => (m.Who, m.Time, m.Text)));
        Assert.Null(Transcript.Read("# Some other text\n\nThat is not a chat.\n\nAt all."));
        Assert.Null(Transcript.Write("A title", "Codex", "Pay", [new() { Who = "note", Text = "x" }]));
    }
}
