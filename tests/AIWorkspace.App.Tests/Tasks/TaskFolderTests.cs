using AIWorkspace.App.Model;
using AIWorkspace.App.Tasks;
using Avalonia.Controls;
using Avalonia.Headless.XUnit;
using Xunit;

namespace AIWorkspace.App.Tests;

/// <summary>Tasks at work in folders of their own, side by side, and what happens when their work clashes.</summary>
public class TaskFolderTests
{
    /// <summary>Starts a new task in the picked feature without waiting for it.</summary>
    private static (WorkTask Task, Task Run) Begin(AppHarness app, string text)
    {
        app.Store.Navigation.ClearTask();
        var run = app.Store.Prompts.Send(text);
        return (app.Store.TaskBook.Task(app.Store.Data.U.Task)!, run);
    }

    /// <summary>Runs the window's jobs until something is so.</summary>
    private static void Until(AppHarness app, Func<bool> so) => app.Wait(System.Threading.Tasks.Task.Run(() => { while (!so()) Thread.Sleep(5); }));

    private static string Css(AppHarness app, WorkTask t) => File.ReadAllText(Path.Combine(app.FolderOf(t), "css", "banner.css"));

    /// <summary>Two open tasks in Banner that each set the banner's background.</summary>
    private static (WorkTask Blue, WorkTask Red) TwoColours(AppHarness app)
    {
        app.Store.Navigation.SelectNode(app.BannerNode);
        app.Store.Navigation.ClearTask();
        app.Prompt("Make the banner blue", () => app.Write("css/banner.css", ".banner {\n  background: navy;\n  padding: 8px;\n}\n"));
        var blue = app.Store.TaskBook.Task(app.Store.Data.U.Task)!;
        app.Store.Navigation.ClearTask();
        app.Prompt("Make the banner red", () => app.Write("css/banner.css", ".banner {\n  background: red;\n  padding: 8px;\n}\n"));
        return (blue, app.Store.TaskBook.Task(app.Store.Data.U.Task)!);
    }

    [AvaloniaFact]
    public void Tasks_work_side_by_side_in_folders_of_their_own_and_the_solution_folder_is_left_alone()
    {
        using var app = new AppHarness();
        app.NewFeature("Menu");
        var menu = app.Store.Data.U.Node!;
        app.Agent.Work = r =>
        {
            app.Write(r.Prompt.Contains("menu") ? "menu.html" : "footer.html", r.Prompt + "\n");
            return "Done.";
        };
        app.Agent.Hold = new TaskCompletionSource();
        app.Store.Navigation.SelectNode(app.BannerNode);
        var (footer, first) = Begin(app, "Add a footer");
        app.Store.Navigation.SelectNode(menu);
        var (list, second) = Begin(app, "Add a menu");
        // Asked where the work goes first, both wait for the answer at the same time.
        Until(app, () => app.Agent.Requests.Count(r => r.Schema == TaskPlans.TaskPlanSchema && r.Prompt.Contains("Add a ")) >= 2);
        Assert.Equal(2, app.Store.Activity.Running.Count);
        app.Agent.Hold.SetResult();
        app.Wait(first);
        app.Wait(second);

        Assert.NotEqual(app.FolderOf(footer), app.FolderOf(list));
        Assert.True(File.Exists(Path.Combine(app.FolderOf(footer), "footer.html")));
        Assert.True(File.Exists(Path.Combine(app.FolderOf(footer), "css", "banner.css")));
        Assert.True(File.Exists(Path.Combine(app.FolderOf(list), "menu.html")));
        Assert.False(File.Exists(Path.Combine(app.FolderOf(list), "css", "banner.css")));   // Menu is beside Banner
        Assert.False(File.Exists(Path.Combine(app.Folder, "footer.html")) || File.Exists(Path.Combine(app.Folder, "menu.html")));
        Assert.Equal("", AppHarness.Git(app.Folder, "status", "--porcelain").Trim());
        Assert.Equal(["main", "Banner", "Menu"], AppHarness.Git(app.Folder, "branch", "--format=%(refname:short)").Split('\n', StringSplitOptions.RemoveEmptyEntries).Order(StringComparer.Ordinal).OrderBy(b => b != "main"));

        // Each shows its own edits.
        Assert.Equal(["menu.html"], app.Store.TaskChanges.Changes()!.Rows.Select(r => r.Path));
        app.Store.Navigation.SelectNode(app.BannerNode);
        app.Store.Navigation.SelectTask(footer.Id);
        Assert.Equal(["footer.html"], app.Store.TaskChanges.Changes()!.Rows.Select(r => r.Path));
        app.Pump();
        app.Screenshot("80-task-folders");

        // Done, each is in its feature; the folders go, and nothing is left in the repository.
        var folders = new[] { app.FolderOf(footer), app.FolderOf(list) };
        app.Done(footer.Id);
        app.Done(list.Id);
        app.Wait(app.Store.Tidier.Tidying);
        var s = app.Store.Solutions.Sol(app.Project.Id)!;
        Assert.Contains("footer.html", s.FilesOf("Banner"));
        Assert.Contains("menu.html", s.FilesOf("Menu"));
        Assert.All(folders, f => Assert.False(Directory.Exists(f)));
        Assert.Equal("Menu", s.Head);   // the last one recorded, with nothing else going on
        Assert.True(File.Exists(Path.Combine(app.Folder, "menu.html")));
        Assert.Single(AppHarness.Git(app.Folder, "worktree", "list").Split('\n', StringSplitOptions.RemoveEmptyEntries));
    }

    [AvaloniaFact]
    public void Only_as_many_agents_as_set_work_at_once_and_the_rest_wait_their_turn()
    {
        using var app = new AppHarness();
        app.Wait(app.Store.PromptLine.Submit("/jobs most 1"));
        Assert.Equal(1, app.Store.Data.U.AtOnce);
        app.Store.Navigation.SelectNode(app.BannerNode);
        app.Agent.Hold = new TaskCompletionSource();
        var (one, first) = Begin(app, "Add one");
        var (two, second) = Begin(app, "Add two");
        var (three, third) = Begin(app, "Add three");
        Assert.False(app.Store.AgentTurns.IsWaiting(one.Id));
        Assert.True(app.Store.AgentTurns.IsWaiting(two.Id) && app.Store.AgentTurns.IsWaiting(three.Id));
        app.Pump();
        Assert.Contains(app.All<TextBlock>(), t => t.Text?.StartsWith("Waits for another agent to finish: 1 agent may work at once", StringComparison.Ordinal) == true);
        app.Screenshot("81-waits-its-turn");

        // One that is stopped gives up its place.
        app.Store.Activity.Stop(two.Id);
        app.Wait(second);
        Assert.StartsWith("Stopped while planning", two.Messages[^1].Text);
        Assert.True(app.Store.AgentTurns.IsWaiting(three.Id));
        Assert.DoesNotContain(app.Agent.Prompts, r => r.Prompt is "Add two" or "Add three");

        app.Agent.Hold.SetResult();
        app.Wait(first);
        app.Wait(third);
        Assert.Equal(["Add one", "Add three"], app.Agent.Prompts.TakeLast(2).Select(r => r.Prompt));

        app.Wait(app.Store.PromptLine.Submit("/jobs most 0"));
        Assert.Equal(1, app.Store.Data.U.AtOnce);
    }

    [AvaloniaFact]
    public void Work_in_the_same_file_that_does_not_clash_is_put_together()
    {
        using var app = new AppHarness();
        app.Store.Navigation.SelectNode(app.BannerNode);
        app.Store.Navigation.ClearTask();
        app.Prompt("Rename the shop", () => app.Write("index.html", app.Read("index.html").Replace("<title>Shop", "<title>Bakery")));
        var title = app.Store.Data.U.Task!;
        app.Store.Navigation.ClearTask();
        app.Prompt("Move the shop", () => app.Write("index.html", app.Read("index.html").Replace("12 Mill Lane", "14 Mill Lane")));
        var address = app.Store.Data.U.Task!;
        app.Done(title);
        app.Done(address);

        Assert.True(app.Store.TaskBook.Task(title)!.Done && app.Store.TaskBook.Task(address)!.Done);
        var page = app.Read("index.html");
        Assert.Contains("<title>Bakery", page);
        Assert.Contains("14 Mill Lane", page);
    }

    [AvaloniaFact]
    public void When_two_tasks_clash_the_second_stays_open_and_its_agent_puts_them_together_for_you_to_look_at()
    {
        using var app = new AppHarness();
        var (blue, red) = TwoColours(app);
        app.Done(blue.Id);
        Assert.True(blue.Done);

        string? seen = null;
        app.Agent.Work = _ =>
        {
            seen = app.Read("css/banner.css");
            app.Write("css/banner.css", ".banner {\n  background: purple;\n  padding: 8px;\n}\n");
            return "Blue and red make purple.";
        };
        app.Done(red.Id);

        // Its agent got both, marked, in the task's folder and conversation; nothing was recorded.
        Assert.False(red.Done);
        Assert.Empty(red.Recordings);
        Assert.Contains("<<<<<<< in the feature now", seen);
        Assert.Contains("navy", seen);
        Assert.Contains("red", seen);
        var asked = app.Agent.Prompts[^1];
        Assert.Equal(red.Session, asked.Session);
        Assert.Contains("- css/banner.css", asked.Prompt);
        Assert.Contains(red.Messages, m => m.Who == "note" && m.Text.StartsWith("Not recorded yet: other work recorded in /Banner meanwhile changed the same places (css/banner.css).", StringComparison.Ordinal));
        Assert.DoesNotContain(red.Messages, m => m.Who == "you" && m.Text == asked.Prompt);
        Assert.Contains("navy", app.Read("css/banner.css"));   // the solution folder keeps what is recorded

        // What the user sees is what this task changes in the feature as it is now.
        app.Store.Navigation.SelectTask(red.Id);
        app.Store.Navigation.SelectFile("css/banner.css");
        var (before, after) = app.Store.TaskChanges.TextsOf(app.Store.TaskChanges.History()!.Sel);
        Assert.Contains("navy", before);
        Assert.Contains("purple", after);
        app.Pump();
        app.Screenshot("82-clash-put-together");

        app.Done(red.Id);
        Assert.True(red.Done, app.Store.Notices.Problem?.Text);
        Assert.Single(red.Recordings);
        Assert.Contains("purple", app.Read("css/banner.css"));
    }

    [AvaloniaFact]
    public void Work_with_both_versions_still_marked_is_not_recorded()
    {
        using var app = new AppHarness();
        var (blue, red) = TwoColours(app);
        app.Done(blue.Id);
        app.Agent.Work = _ => "I couldn't decide.";
        app.Done(red.Id);
        app.Done(red.Id);
        Assert.False(red.Done);
        Assert.StartsWith("Both versions are still marked in css/banner.css.", app.Store.Notices.Problem!.Text);
        Assert.DoesNotContain("<<<<<<<", app.Read("css/banner.css"));

        // The message's button asks the agent again.
        app.Agent.Work = _ => { app.Write("css/banner.css", ".banner {\n  background: purple;\n  padding: 8px;\n}\n"); return "Purple."; };
        app.Pump();
        app.Click(app.ButtonWithText("Ask Claude Code"));
        app.WaitForAgent();
        app.Done(red.Id);
        Assert.True(red.Done, app.Store.Notices.Problem?.Text);
    }

    [AvaloniaFact]
    public void A_task_goes_on_in_its_folder_after_a_restart_even_when_the_app_was_closed_in_the_middle()
    {
        using var app = new AppHarness();
        app.Store.Navigation.SelectNode(app.BannerNode);
        app.Store.Navigation.ClearTask();
        app.Prompt("Make the banner blue", () => app.Write("css/banner.css", ".banner { background: navy; }\n"));
        var task = app.Store.TaskBook.Task(app.Store.Data.U.Task)!;
        task.Edited = false;   // as it is while the agent works for the first time
        app.Store.Data.Commit();

        var store = new Parts(app.DataFile, app.Agent);
        var same = store.TaskBook.Task(task.Id)!;
        Until(app, () => same.Edited);
        app.Pump();
        Assert.Contains("navy", Css(app, same));
        app.Wait(store.Reopening.ToggleDone(same.Id));
        app.Wait(store.RepositoryNotes.Keeping);
        app.Wait(store.Tidier.Tidying);
        Assert.True(same.Done);
        Assert.Contains("navy", app.Read("css/banner.css"));
        Assert.False(Directory.Exists(app.FolderOf(task)));

        // One that was being removed when the app was closed goes the next time.
        var left = Path.Combine(Path.GetDirectoryName(app.FolderOf(task))!, "t-left");
        Directory.CreateDirectory(left);
        File.WriteAllText(Path.Combine(left, "rest.txt"), "");
        app.Wait(new Parts(app.DataFile, app.Agent).Tidier.Tidying);
        Assert.False(Directory.Exists(left));
    }

    [AvaloniaFact]
    public void A_new_folder_gets_the_files_git_ignores_and_the_commands_the_project_asks_for()
    {
        using var app = new AppHarness();
        app.Write(".gitignore", File.Exists(Path.Combine(app.Folder, ".gitignore")) ? app.Read(".gitignore") + "\n.env\nkeys/\nset.txt\n" : ".env\nkeys/\nset.txt\n");
        app.Write(".env", "MODE=test\n");
        app.Write("keys/a.txt", "a\n");
        foreach (var line in new[] { "/project copy .env", "/project copy keys", "/project copy ../secret.txt", "/project prepare git config --file set.txt a.b c", "/project prepare no-such-program-here" })
            app.Wait(app.Store.PromptLine.Submit(line));
        Assert.Equal([".env", "keys", "../secret.txt"], app.Project.Copies);
        app.Wait(app.Store.PromptLine.Submit("/project prepare npm install && del x"));
        Assert.Equal(2, app.Project.Prepare.Count);   // one plain command only

        app.Store.Navigation.SelectNode(app.BannerNode);
        app.Store.Navigation.ClearTask();
        string? env = null;
        app.Prompt("Anything", () => env = app.Read(".env") + app.Read("keys/a.txt") + app.Read("set.txt"));
        var task = app.Store.TaskBook.Task(app.Store.Data.U.Task)!;
        Assert.True(env?.StartsWith("MODE=test\na\n[a]", StringComparison.Ordinal) == true, env + " | " + string.Join(" | ", task.Messages.Select(m => m.Text)));
        Assert.Contains(task.Messages, m => m.Text.StartsWith("Not copied to this task's folder: ../secret.txt (not in the solution folder)", StringComparison.Ordinal));
        Assert.Contains(task.Messages, m => m.Text.StartsWith("“no-such-program-here” didn't work in this task's folder:", StringComparison.Ordinal));
        // The .gitignore edited by hand goes along, and stays: what it names must never count as work to record.
        Assert.Equal([".gitignore"], app.Store.TaskChanges.Changes()!.Rows.Select(r => r.Path));
        Assert.True(File.Exists(Path.Combine(app.Folder, ".env")));
        Assert.DoesNotContain(".env", AppHarness.Git(app.Folder, "status", "--porcelain"));
        app.Done(task.Id);
        Assert.True(task.Done, app.Store.Notices.Problem?.Text);
        Assert.Equal([".gitignore"], app.Store.Solutions.Sol(app.Project.Id)!.Group(task.Recordings[^1].Group).SelectMany(c => app.Store.Solutions.Sol(app.Project.Id)!.ActsOf([c]).Keys).Distinct());
        Assert.Equal("", AppHarness.Git(app.Folder, "status", "--porcelain").Trim());

        // The project's settings have the same.
        app.Store.ProjectForms.BeginProjectForm("settings");
        app.Pump();
        app.Screenshot("83-project-settings");
        Assert.Equal(".env\nkeys\n../secret.txt", app.Store.ProjectForms.PForm!.Copies);
        app.Store.ProjectForms.PForm.Copies = ".env";
        app.Store.ProjectForms.PForm.Prepare = "";
        app.Store.ProjectForms.SaveProjectForm();
        Assert.Equal([".env"], app.Project.Copies);
        Assert.Empty(app.Project.Prepare);
    }

    [AvaloniaFact]
    public void Edits_made_by_hand_go_along_with_the_task_started_there_and_no_others()
    {
        using var app = new AppHarness();
        var s = app.Store.Solutions.Sol(app.Project.Id)!;
        app.NewFeature("Menu");
        Assert.Equal("Banner", s.Head);
        app.Write("notes.txt", "by hand\n");

        app.Prompt("Add a menu", () => app.Write("menu.html", "<nav></nav>\n"));
        var menu = app.Store.TaskBook.Task(app.Store.Data.U.Task)!;
        Assert.True(File.Exists(Path.Combine(app.Folder, "notes.txt")));   // it's in the folder of another feature
        app.Done(menu.Id);
        Assert.True(menu.Done);
        Assert.Equal("Banner", s.Head);   // the folder with edits stays as it is
        Assert.Contains("/folder show", menu.Messages.Last(m => m.Text.StartsWith("Recorded", StringComparison.Ordinal)).Text);

        app.Store.Navigation.SelectNode(app.BannerNode);
        app.Store.Navigation.ClearTask();
        app.Prompt("Tidy the notes", () => app.Write("notes.txt", app.Read("notes.txt") + "tidied\n"));
        var tidy = app.Store.TaskBook.Task(app.Store.Data.U.Task)!;
        Assert.False(File.Exists(Path.Combine(app.Folder, "notes.txt")));
        Assert.Contains(tidy.Messages, m => m.Text.StartsWith("The solution folder had edits not recorded yet (notes.txt).", StringComparison.Ordinal));
        app.Done(tidy.Id);
        Assert.Equal("by hand\ntidied\n", app.Read("notes.txt").ReplaceLineEndings("\n"));
    }

    [AvaloniaFact]
    public void Edits_by_hand_in_the_same_file_hold_up_the_recording_until_they_are_settled()
    {
        using var app = new AppHarness();
        app.Store.Navigation.SelectNode(app.BannerNode);
        app.Store.Navigation.ClearTask();
        app.Prompt("Make the banner blue", () => app.Write("css/banner.css", ".banner { background: navy; }\n"));
        var task = app.Store.TaskBook.Task(app.Store.Data.U.Task)!;
        app.Write("css/banner.css", ".banner { background: green; }\n");
        app.Done(task.Id);
        Assert.False(task.Done);
        Assert.Contains("css/banner.css", app.Store.Notices.Problem!.Text);
        Assert.Contains("green", app.Read("css/banner.css"));
        Assert.Contains("navy", Css(app, task));

        app.Pump();
        app.Click(app.ButtonWithText("Discard them…"));
        app.Store.Notices.Answer(true);
        app.Done(task.Id);
        Assert.True(task.Done, app.Store.Notices.Problem?.Text);
        Assert.Contains("navy", app.Read("css/banner.css"));
    }

    [AvaloniaFact]
    public void Discarding_and_deleting_touch_only_the_task_they_are_for()
    {
        using var app = new AppHarness();
        var (blue, red) = TwoColours(app);
        app.Store.Navigation.SelectTask(red.Id);
        app.Wait(app.Store.PromptLine.Submit("/discard"));
        Assert.Contains("css/banner.css", app.Store.Notices.Confirm!.Text);
        app.Store.Notices.Answer(true);
        Assert.Contains("gold", Css(app, red));
        Assert.Contains("navy", Css(app, blue));
        Assert.Empty(app.Store.TaskChanges.Changes()!.Rows);

        var folder = app.FolderOf(blue);
        app.Store.Navigation.SelectTask(blue.Id);
        app.Store.SubTasks.AskDeleteTask();
        Assert.Contains("not recorded yet (1 file)", app.Store.Notices.Confirm!.Text);
        app.Store.Notices.Answer(true);
        app.Wait(app.Store.Tidier.Tidying);
        Assert.False(Directory.Exists(folder));
        Assert.True(Directory.Exists(app.FolderOf(red)));
        Assert.Contains("gold", app.Read("css/banner.css"));
    }

    [AvaloniaFact]
    public void A_task_begun_before_there_were_task_folders_goes_on_in_the_solution_folder()
    {
        using var app = new AppHarness();
        var task = app.Banner;
        task.Own = false;   // as an earlier version of the app saved it
        app.Store.Navigation.SelectNode(app.BannerNode);
        app.Store.Navigation.SelectTask(task.Id);
        app.Done(task.Id);   // reopened
        app.Prompt("Make it silver", () => app.Write("css/banner.css", ".banner { background: silver; }\n"));
        Assert.Equal(app.Folder, app.Agent.Prompts[^1].Folder);
        Assert.Equal(task.Id, app.Project.Editing);
        Assert.Contains("silver", app.Read("css/banner.css"));
        Assert.Equal(["css/banner.css"], app.Store.TaskChanges.Changes()!.Rows.Where(r => r.Pending).Select(r => r.Path));

        // A new task works beside it, in its own folder, without those edits.
        app.Store.Navigation.ClearTask();
        app.Prompt("Add a footer", () => app.Write("footer.html", "<footer></footer>\n"));
        var footer = app.Store.TaskBook.Task(app.Store.Data.U.Task)!;
        Assert.Contains("gold", Css(app, footer));
        app.Done(task.Id);
        app.Done(footer.Id);
        Assert.Null(app.Project.Editing);
        Assert.Contains("silver", app.Read("css/banner.css"));
        Assert.True(File.Exists(Path.Combine(app.Folder, "footer.html")));
    }

    [AvaloniaFact]
    public void Folders_made_and_changed_at_the_same_moment_wait_for_each_other()
    {
        using var app = new AppHarness();
        var s = app.Store.Solutions.Sol(app.Project.Id)!;
        var dir = Path.Combine(Path.GetDirectoryName(app.DataFile)!, "many");
        var problems = new System.Collections.Concurrent.ConcurrentQueue<Exception>();
        app.Wait(System.Threading.Tasks.Task.Run(() => Parallel.ForEach(Enumerable.Range(0, 8), new ParallelOptions { MaxDegreeOfParallelism = 8 }, i =>
        {
            try
            {
                for (var round = 0; round < 4; round++)
                {
                    var folder = s.MakeFolder(Path.Combine(dir, $"t-{i}"), "Banner");
                    File.WriteAllText(Path.Combine(folder.Folder, "new.txt"), $"{i} {round}");
                    folder.LookAgain();
                    folder.Stage();
                    folder.Discard();
                    if (folder.IsDirty) throw new InvalidOperationException("It still has edits.");
                }
            }
            catch (Exception e) { problems.Enqueue(e); }
        })));
        Assert.Empty(problems);
    }

    [AvaloniaFact]
    public void An_agent_that_commits_in_its_folder_does_not_hide_its_work()
    {
        using var app = new AppHarness();
        app.Store.Navigation.SelectNode(app.BannerNode);
        app.Store.Navigation.ClearTask();
        app.Prompt("Make the banner blue", () =>
        {
            app.Write("css/banner.css", ".banner { background: navy; }\n");
            var folder = app.FolderOf(app.Store.TaskBook.Task(app.Store.Data.U.Task)!);
            AppHarness.Git(folder, "-c", "user.name=x", "-c", "user.email=x@example.com", "commit", "-am", "by the agent");
        });
        var task = app.Store.TaskBook.Task(app.Store.Data.U.Task)!;
        Assert.Equal(["css/banner.css"], app.Store.TaskChanges.Changes()!.Rows.Select(r => r.Path));
        app.Done(task.Id);
        Assert.Single(task.Recordings);
        Assert.Contains("navy", app.Read("css/banner.css"));
    }

    [AvaloniaFact]
    public void The_folder_command_says_where_the_files_are_and_shows_a_feature_in_the_solution_folder()
    {
        using var app = new AppHarness();
        var s = app.Store.Solutions.Sol(app.Project.Id)!;
        app.NewFeature("Menu");
        app.Pump();
        app.Click(app.Named("Show in folder"));
        app.WaitIdle();
        Assert.Equal("Menu", s.Head);
        Assert.DoesNotContain("banner", app.Read("index.html"));

        app.Store.Navigation.SelectNode(app.BannerNode);
        app.Store.Navigation.ClearTask();
        app.Prompt("Make the banner blue", () => app.Write("css/banner.css", ".banner { background: navy; }\n"));
        var task = app.Store.TaskBook.Task(app.Store.Data.U.Task)!;
        app.Wait(app.Store.PromptLine.Submit("/folder"));
        Assert.Contains(app.FolderOf(task), app.Store.CommandLog.Shell[^1].Text);
        Assert.Contains("with the files of /Menu", app.Store.CommandLog.Shell[^1].Text);
        string? opened = null;
        app.Store.SolutionFolder.OpenPath = f => opened = f;
        app.Wait(app.Store.PromptLine.Submit("/folder open"));
        Assert.Equal(app.FolderOf(task), opened);

        app.Write("notes.txt", "by hand\n");
        app.Wait(app.Store.PromptLine.Submit("/folder show"));
        Assert.Equal("Menu", s.Head);
        Assert.StartsWith("The solution folder has edits not recorded yet in /Menu.", app.Store.Notices.Problem?.Text);
        app.Delete("notes.txt");
        app.Wait(app.Store.PromptLine.Submit("/folder show"));
        Assert.Equal("Banner", s.Head);
    }
}
