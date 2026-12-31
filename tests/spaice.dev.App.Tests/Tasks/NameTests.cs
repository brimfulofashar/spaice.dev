using spaice.dev.App.Base;
using spaice.dev.App.Model;
using spaice.dev.App.Shipping;
using spaice.dev.App.Tasks;
using Avalonia.Headless.XUnit;
using VersionControl.Engine;
using Xunit;

namespace spaice.dev.App.Tests;

/// <summary>What a task is called, and what of it others get: its name and not what was typed, once it recorded something or was rejected.</summary>
public sealed class NameTests
{
    private const string Typed = "Fix the login of Acme, the password is hunter2";

    private static WorkTask Open(AppHarness app) => app.Store.TaskBook.Task(app.Store.Data.U.Task)!;

    private static WorkTask Prompt(AppHarness app, string text, string file = "login.txt")
    {
        app.Store.Navigation.SelectNode(app.BannerNode);
        app.Store.Navigation.ClearTask();
        app.Prompt(text, () => app.Write(file, "x\n"));
        return Open(app);
    }

    private static void Push(AppHarness app)
    {
        app.Wait(app.Store.Publishing.PushTask(app.Banner.Id));
        Assert.Null(app.Store.Notices.Problem);
    }

    private static void Reject(AppHarness app, WorkTask t, string? why = null)
    {
        app.Wait(app.Store.Rejecting.Reject(t.Id, why));
        app.Wait(app.Store.RepositoryNotes.Keeping);
        app.Wait(app.Store.Tidier.Tidying);
    }

    /// <summary>Everything on GitHub as text: every commit's message, and every file of ChangeGraph's data in all its history.</summary>
    private static string OnGitHub(AppHarness app)
    {
        var all = AppHarness.Git(app.Remote!, "log", "--all", "--format=%B");
        foreach (var line in AppHarness.Git(app.Remote!, "rev-list", "--objects", "--all").Split('\n').Where(l => l.Contains(" notes/")))
            all += AppHarness.Git(app.Remote!, "cat-file", "-p", line.Split(' ')[0]);
        return all;
    }

    /// <summary>The project as another person has it, in a clone.</summary>
    private static Parts Cloned(AppHarness app)
    {
        var place = Path.GetDirectoryName(app.Folder)!;
        var other = new Parts(Path.Combine(place, "other.json"), app.Agent);
        other.ProjectForms.BeginProjectForm("clone");
        (other.ProjectForms.PForm!.Folder, other.ProjectForms.PForm.Remote) = (Path.Combine(place, "clone"), app.Remote!);
        other.ProjectForms.SaveProjectForm();
        var until = DateTime.UtcNow.AddSeconds(60);
        while (other.Notices.Busy is not null && DateTime.UtcNow < until) { app.Pump(); Thread.Sleep(10); }
        Assert.Null(other.Notices.Problem);
        return other;
    }

    [AvaloniaFact]
    public void A_task_gets_a_short_name_with_its_plan_and_what_was_typed_stays_here()
    {
        using var app = new AppHarness(remote: true);
        app.Agent.Name = _ => "Fix signing in";
        var t = Prompt(app, Typed);
        Assert.Equal("Fix signing in", t.Title);
        Assert.False(t.Unnamed);
        Assert.DoesNotContain(TaskNames.Ask, app.Agent.Prompts[^1].System);   // it has one already
        Assert.Equal(Typed, t.Messages.First(m => m.Who == "you").Text);
        app.Done(t.Id);
        Push(app);
        var there = OnGitHub(app);
        Assert.Contains("Fix signing in", there);
        Assert.DoesNotContain("Acme", there);
        Assert.DoesNotContain("hunter2", there);
    }

    [AvaloniaFact]
    public void Without_a_plan_the_first_reply_names_it_and_the_user_does_not_see_that()
    {
        using var app = new AppHarness();
        app.Agent.TaskPlan = _ => "no plan";
        app.Agent.Name = _ => "**Fix signing in.**";
        var t = Prompt(app, Typed);
        Assert.Contains(TaskNames.Ask, app.Agent.Prompts[^1].System);
        Assert.Equal("Fix signing in", t.Title);
        Assert.Equal("Done.", t.Reply);
        Assert.DoesNotContain(t.Messages, m => m.Text.Contains("Task name"));
        Assert.Single(t.Messages, m => m.Who is "claude" or "step");

        // Questions on main are named that way as well.
        app.Store.Navigation.SelectNode(app.RootNode);
        app.Store.Navigation.ClearTask();
        app.Agent.Work = _ => "It sells bread.";
        app.Agent.Name = _ => "What the shop sells";
        app.Wait(app.Store.Prompts.Send("What does Acme sell?"));
        Assert.Equal(("What the shop sells", "It sells bread."), (Open(app).Title, Open(app).Reply));
    }

    [AvaloniaFact]
    public void Without_a_name_the_first_line_shows_here_and_others_get_only_its_feature()
    {
        using var app = new AppHarness(remote: true);
        app.Agent.Name = _ => null;
        var t = Prompt(app, Typed);
        Assert.Equal((Typed, true), (t.Title, t.Unnamed));
        app.Done(t.Id);
        Push(app);
        var there = OnGitHub(app);
        Assert.Contains("Task in /Banner", there);
        Assert.DoesNotContain("Acme", there);
        Assert.Equal(Typed, t.Title);   // still here

        // Read again from the repository, it keeps what it is called here.
        Assert.Equal(Typed, new Parts(app.DataFile, app.Agent).TaskBook.Task(t.Id)!.Title);
    }

    [AvaloniaFact]
    public void A_name_the_user_gave_counts_and_the_ones_before_are_not_sent()
    {
        using var app = new AppHarness(remote: true);
        app.Agent.Name = _ => "Fix the Acme login";
        var t = Prompt(app, Typed);
        app.Store.RepositoryNotes.RenameTask(t, "Repair signing in");
        app.Agent.Name = _ => "Something else";
        app.Prompt("And more", () => app.Write("login.txt", "y\n"));
        Assert.Equal("Repair signing in", t.Title);
        app.Done(t.Id);
        app.Store.RepositoryNotes.RenameTask(t, "Repair the sign-in");
        app.Wait(app.Store.RepositoryNotes.Keeping);
        Push(app);
        var there = OnGitHub(app);
        Assert.Contains("Repair the sign-in", there);
        Assert.DoesNotContain("Acme", there);
        Assert.Equal("Repair the sign-in", Assert.Single(Cloned(app).Data.D.Tasks, x => x.Title.StartsWith("Repair")).Title);
    }

    [AvaloniaFact]
    public void Questions_and_open_tasks_stay_here_until_something_is_recorded()
    {
        using var app = new AppHarness(remote: true);
        app.Agent.Name = text => text;
        var t = Prompt(app, "An open task");
        app.Store.Navigation.SelectNode(app.RootNode);
        app.Store.Navigation.ClearTask();
        app.Agent.Work = _ => "Yes.";
        app.Wait(app.Store.Prompts.Send("A question on main"));
        Push(app);
        Assert.DoesNotContain("An open task", OnGitHub(app));
        Assert.DoesNotContain("A question on main", OnGitHub(app));
        app.Done(t.Id);
        Push(app);
        Assert.Contains("An open task", OnGitHub(app));
        Assert.DoesNotContain("A question on main", OnGitHub(app));
    }

    [AvaloniaFact]
    public void Rejected_tasks_are_a_log_that_others_get()
    {
        using var app = new AppHarness(remote: true);
        app.Agent.Name = _ => "Sign in without a password";
        var t = Prompt(app, Typed);
        Reject(app, t, "Acme would never agree");
        Assert.Equal("Banner", Repository.Open(app.Folder).Tasks()[t.Cg!].RejectedIn);
        Push(app);
        Assert.DoesNotContain("Acme", OnGitHub(app));   // neither what was typed nor why

        var other = Cloned(app);
        var there = Assert.Single(other.Data.D.Tasks, x => x.Rejected);
        Assert.Equal(("Sign in without a password", "Banner", true), (there.Title, there.Feature, there.LeftNothing));
        Assert.StartsWith("Rejected by ", Assert.Single(there.Messages).Text);
        Assert.Equal(3, other.Data.D.Tasks.Count);
        // It is there once, and deleted it stays away.
        var p = other.Data.D.Projects.Single();
        var s = other.Solutions.Sol(p.Id)!;
        Assert.False(other.RepositoryNotes.Opened(p, s));
        other.Navigation.SelectNode(there.Node);
        other.Navigation.SelectTask(there.Id);
        other.SubTasks.AskDeleteTask();
        other.Notices.Answer(true);
        Assert.False(other.RepositoryNotes.Opened(p, s));
        Assert.DoesNotContain(other.Data.D.Tasks, x => x.Rejected);
    }

    [AvaloniaFact]
    public void A_rejected_task_that_is_taken_up_again_leaves_the_log_and_comes_back_done()
    {
        using var app = new AppHarness(remote: true);
        app.Agent.Name = _ => "Sign in without a password";
        var t = Prompt(app, Typed);
        Reject(app, t);
        Push(app);
        var other = Cloned(app);
        var (p, s) = (other.Data.D.Projects.Single(), other.Solutions.Sol(other.Data.D.Projects.Single().Id)!);
        Assert.Single(other.Data.D.Tasks, x => x.Rejected);

        app.Wait(app.Store.Reopening.ToggleDone(t.Id));
        app.Wait(app.Store.RepositoryNotes.Keeping);
        Assert.Null(Repository.Open(app.Folder).Tasks()[t.Cg!].RejectedIn);
        app.Done(t.Id);
        Push(app);
        app.Wait(other.App.Get<Teammates>().Get(p, s));
        var now = Assert.Single(other.Data.D.Tasks, x => x.Title == "Sign in without a password");
        Assert.True(now is { Done: true, Rejected: false, Recordings.Count: 1 });
    }

    [AvaloniaFact]
    public void Others_hear_of_a_rejection_and_what_they_make_of_the_task_leaves_the_edits_kept_here()
    {
        using var app = new AppHarness(remote: true);
        Push(app);
        var other = Cloned(app);
        var (p, s) = (other.Data.D.Projects.Single(), other.Solutions.Sol(other.Data.D.Projects.Single().Id)!);
        app.Agent.Name = _ => "Sign in without a password";
        var t = Prompt(app, Typed);
        Reject(app, t);
        Assert.NotNull(t.Kept);
        app.Wait(app.Store.Publishing.PushTask(app.Banner.Id));
        app.Wait(other.App.Get<Teammates>().Ask(p));
        Assert.Equal("From GitHub: 1 rejected task in /Banner.", other.Notices.Problem!.Text);
        app.Wait(other.App.Get<Teammates>().Ask(p));
        Assert.StartsWith("Nothing new on ", other.Notices.Problem!.Text);

        // Someone takes it up and records something for it.
        var there = Assert.Single(other.Data.D.Tasks, x => x.Rejected);
        app.Wait(other.Reopening.ToggleDone(there.Id));
        app.Wait(other.RepositoryNotes.Keeping);
        s.Change(r => r.Switch("/Banner"));
        File.WriteAllText(Path.Combine(s.Folder, "theirs.txt"), "x\n");
        Assert.NotNull(s.Record(other.RepositoryNotes.NotesOf(there)!, "Done."));
        s.Push(["Banner"]);
        app.Wait(app.Store.App.Get<Teammates>().Get(app.Project, app.Store.Solutions.Sol(app.Project.Id)!));
        Assert.True(t is { Rejected: true, Kept: not null, Recordings.Count: 1 });
        Assert.StartsWith("Recorded for this task by ", t.Messages[^1].Text);
        Assert.Equal("Sign in without a password", t.Title);
    }

    [Fact]
    public void A_name_is_taken_out_of_what_the_agent_says_and_nothing_else_is()
    {
        static (string Title, string Shown) Take(string said, bool unnamed = true)
        {
            var t = new WorkTask { Node = "p:F", Title = "typed", Unnamed = unnamed };
            return (TaskNames.Take(t, said), t.Title) is var (rest, title) ? (title, rest) : default;
        }
        Assert.Equal(("Add a cart", "Added it."), Take("Task name: Add a cart\n\nAdded it."));
        Assert.Equal(("Add a cart", "Added it."), Take("**Task name:** `Add a cart.`\r\nAdded it."));
        Assert.Equal(("Add a cart", "Added it."), Take("Added it.\n\nTask name: Add a cart"));
        Assert.Equal(("Add a cart", ""), Take("Task name: Add a cart"));
        Assert.Equal(("typed", "Added it."), Take("Task name: Add a cart\nAdded it.", unnamed: false));
        Assert.Equal(("typed", "Task name: Add a cart"), Take("Task name: Add a cart", unnamed: false));
        foreach (var none in new[] { "Added it.", "The field\nTask name: is\nnew.", "Task name:\n", "" }) Assert.Equal(("typed", none), Take(none));
        Assert.Equal(("Style the footer", "Add a class."), HandOvers.HandOverIn("```handover\nfeature: Footer\nname: Style the footer\nchange: Add a class.\n```") is var (_, _, name, work) ? (name, work) : default);
        var parts = TaskPlans.ParseTaskPlan("""{"name":"All","parts":[{"feature":"Icons","new":true,"name":"Draw icons.","work":"w"},{"feature":"F","work":"x"}]}""", "F", new HashSet<string> { "F" })!;
        Assert.Equal(["Draw icons", ""], parts.Select(x => x.Name));
    }
}
