using AIWorkspace.App.Services;
using Avalonia.Headless.XUnit;
using Xunit;

namespace AIWorkspace.App.Tests;

/// <summary>
/// Everything the blades let you click has a command that does the same: projects, features, tasks, ticks, the
/// period, the files view, versions, the diff, questions, problems and blades. A click shows its command in the stream.
/// </summary>
public class ActionCommandTests
{
    static string LastOut(AppHarness app) => app.Store.Shell.Last(l => l.Who is "out" or "err").Text;

    static string LastCmd(AppHarness app) => app.Store.Shell.Last(l => l.Who == "cmd").Text;

    static void Run(AppHarness app, string line)
    {
        app.Wait(app.Store.Submit(line)!);
        app.Pump();
    }

    [AvaloniaFact]
    public void Projects_are_added_described_planned_and_changed_by_command()
    {
        using var app = new AppHarness();
        var where = Path.GetDirectoryName(app.Folder)!;
        Run(app, $"/project new Bakery in {where}");
        Assert.Equal("describe", app.Store.PForm?.Step);
        Assert.True(Directory.Exists(Path.Combine(where, "Bakery")));

        Run(app, "/project describe An online bakery.");
        Assert.Equal("review", app.Store.PForm?.Step);
        Assert.Contains("[x] Home", LastOut(app));
        Run(app, "/project drop Home");
        Assert.Contains("[ ] Home", LastOut(app));
        Run(app, "/project keep /main/Home");
        Assert.Contains("[x] Home", LastOut(app));
        Run(app, "/project create");
        Assert.Null(app.Store.PForm);
        var bakery = app.Store.D.Projects.Single(p => p.Name == "Bakery");
        Assert.Equal(bakery.Id, app.Store.U.Project);
        Assert.Contains("main/Home", app.Store.Sol(bakery.Id)!.Features().Select(f => f.Name));

        Run(app, "/project rename Cakes");
        Assert.Equal("Cakes", bakery.Name);
        Run(app, "/project allow npm test");
        Assert.Equal(["npm test"], bakery.Commands);
        Run(app, "/project deny npm test");
        Assert.Empty(bakery.Commands);

        // Removing asks first: /no keeps it, /yes takes it off the list.
        Run(app, "/project remove");
        Assert.NotNull(app.Store.Confirm);
        Assert.Contains("/yes or /no", LastOut(app));
        Run(app, "/no");
        Assert.Contains(bakery, app.Store.D.Projects);
        Run(app, "/project remove");
        Run(app, "/yes");
        Assert.DoesNotContain(bakery, app.Store.D.Projects);
        Run(app, "/yes");
        Assert.Equal("err", app.Store.Shell[^1].Who);   // nothing is asking now

        // The dialog's own steps have commands too.
        Run(app, "/project open");
        Assert.Equal("open", app.Store.PForm?.Mode);
        Run(app, "/project cancel");
        Assert.Null(app.Store.PForm);
    }

    [AvaloniaFact]
    public void Features_and_tasks_are_made_renamed_and_deleted_by_command()
    {
        using var app = new AppHarness();
        Run(app, "/cd /");
        Run(app, "/feature new Footer");
        var footer = WorkspaceStore.NodeId(app.Project.Id, "main/Footer");
        Assert.Equal(footer, app.Store.U.Node);
        Run(app, "/feature new bad name");
        Assert.Equal("err", app.Store.Shell[^1].Who);
        Run(app, "/feature rename Foot");
        Assert.Equal(WorkspaceStore.NodeId(app.Project.Id, "main/Foot"), app.Store.U.Node);
        Run(app, "/feature delete");
        Run(app, "/yes");
        Assert.DoesNotContain("main/Foot", app.Store.Sol(app.Project.Id)!.Features().Select(f => f.Name));

        Run(app, "/cd Banner");
        Run(app, "/task add a");
        Run(app, "/task sub Make it gold");
        var sub = app.Store.D.Tasks.Single(t => t.Title == "Make it gold");
        Assert.Equal((app.Banner.Id, sub.Id), (sub.Parent, app.Store.U.Task));
        Run(app, "/task rename Make it golden");
        Assert.Equal("Make it golden", sub.Title);
        Run(app, "/task delete");
        Run(app, "/no");
        Assert.Contains(sub, app.Store.D.Tasks);
        Run(app, "/task delete");
        Run(app, "/yes");
        Assert.DoesNotContain(sub, app.Store.D.Tasks);

        // The inline name boxes show what they did as the same commands.
        app.Store.SelectTask(app.Banner.Id);
        app.Store.BeginEdit(new InlineEdit('t', false, app.Banner.Id));
        app.Store.CommitEdit("Add a gold banner");
        Assert.Equal("/task rename Add a gold banner", LastCmd(app));
        app.NewFeature("Header");
        Assert.Equal("/feature new Header", LastCmd(app));
    }

    [AvaloniaFact]
    public void Ticks_the_period_and_the_blades_have_commands()
    {
        using var app = new AppHarness();
        Run(app, "/cd /");
        Run(app, "/tick Banner");
        Assert.Contains(app.BannerNode, app.Store.U.Checked);
        Assert.Contains("Ticked: /main/Banner", LastOut(app));
        Run(app, "/untick /main/Banner");
        Assert.DoesNotContain(app.BannerNode, app.Store.U.Checked);
        Run(app, "/tick Banner");
        Run(app, "/untick all");
        Assert.Empty(app.Store.U.Checked);

        // The period: some days, the last n days, all of it.
        app.Backdate(app.Banner, 10);
        Run(app, "/period today");
        Assert.True(app.Store.Filtering);
        Assert.Equal("/period " + WorkspaceStore.FormatDay(WorkspaceStore.Now) + ".." + WorkspaceStore.FormatDay(WorkspaceStore.Now), app.Store.PeriodCommand());
        Run(app, "/period all");
        Assert.False(app.Store.Filtering);
        Run(app, "/period 3d");
        Assert.True(app.Store.Filtering);
        Run(app, "/period someday");
        Assert.Equal("err", app.Store.Shell[^1].Who);
        Run(app, "/period all");

        Run(app, "/files tree");
        Assert.Equal("tree", app.Store.U.FilesView);
        Run(app, "/files list");
        Assert.Equal("list", app.Store.U.FilesView);

        Run(app, "/fold projects");
        Run(app, "/unfold projects");
        Run(app, "/fold chat");
        Assert.Contains("Chat", app.Store.U.Collapsed);
        Run(app, "/unfold chat");
        Assert.DoesNotContain("Chat", app.Store.U.Collapsed);
        Run(app, "/close chat");
        Assert.Contains("/fold chat", LastOut(app));   // the chat folds; it never closes
        Run(app, "/close ch");
        Assert.Contains("/fold chat", LastOut(app));   // a bare prefix picks the first blade that starts with it
        foreach (var blade in new[] { "Features", "Tasks", "Changes" })
        {
            Run(app, "/fold " + blade.ToLowerInvariant());
            Assert.Contains(blade, app.Store.U.Collapsed);
            Run(app, "/unfold " + blade.ToLowerInvariant());
            Assert.DoesNotContain(blade, app.Store.U.Collapsed);
        }
        Run(app, "/fold task-chat");
        Assert.Contains(WorkspaceStore.TaskChat, app.Store.U.Collapsed);
        Run(app, "/unfold task-chat");
        Assert.DoesNotContain(WorkspaceStore.TaskChat, app.Store.U.Collapsed);
        Run(app, "/chat full");
        Assert.True(app.Store.ChatFull);
        Run(app, "/chat partial");
        Assert.Empty(app.Store.U.Collapsed);
        Run(app, "/chat strip");
        Assert.Equal(["Chat"], app.Store.U.Collapsed);
        Run(app, "/chat partial");
        Run(app, "/fold files");
        Assert.Contains("Files", app.Store.U.Collapsed);
        Run(app, "/unfold files");
        Assert.DoesNotContain("Files", app.Store.U.Collapsed);
        Run(app, "/cd /main/Banner; /ls; /task 1; /diff index.html");
        Assert.Equal("index.html", app.Store.U.File);
        Run(app, "/close file");   // the file, not the blade: the task stays picked
        Assert.Null(app.Store.U.File);
        Assert.NotNull(app.Store.U.Task);
        Run(app, "/close changes");
        Assert.Null(app.Store.U.Task);
        Run(app, "/close tasks");
        Assert.Null(app.Store.U.Node);
    }

    [AvaloniaFact]
    public void Versions_compare_and_the_diffs_look_have_commands()
    {
        using var app = new AppHarness();
        Run(app, "/close file");
        Run(app, "/version");
        Assert.Equal("err", app.Store.Shell[^1].Who);   // no file picked
        Run(app, "/diff index.html");
        Run(app, "/version");
        var list = LastOut(app);
        Assert.Contains("index.html", list);
        Assert.Contains("  1 ", list.Replace("›", " "));
        Run(app, "/version 1");
        Assert.NotNull(app.Store.U.Version);

        Run(app, "/diffview inline");
        Assert.True(app.Store.U.InlineDiff);
        Run(app, "/diffview side");
        Assert.False(app.Store.U.InlineDiff);
        Run(app, "/diffview whole");
        Assert.True(app.Store.U.WholeFile);
        Run(app, "/diffview changes");
        Assert.False(app.Store.U.WholeFile);
        Run(app, "/compare before");
        Assert.Null(app.Store.U.Compare);
    }

    [AvaloniaFact]
    public void Clicks_show_their_commands_in_the_stream()
    {
        using var app = new AppHarness();
        app.Click(app.ButtonWithText("New"));
        Assert.Equal("/project new", LastCmd(app));
        app.Click(app.ButtonWithText("Cancel"));
        Assert.Equal("/project cancel", LastCmd(app));

        app.Store.SelectNode(app.BannerNode);
        app.Store.SelectTask(app.Banner.Id);
        app.Pump();
        app.Click(app.ButtonWithText("Delete"));
        Assert.Equal("/feature delete", LastCmd(app));   // Features' Delete comes first
        app.Click(app.ButtonWithText("Cancel"));
        Assert.Equal("/no", LastCmd(app));
    }

    [Fact]
    public void A_line_of_commands_splits_at_its_semicolons()
    {
        Assert.Equal(["/cd /main/Banner", "/tick", "/publish"], WorkspaceStore.SplitChain("/cd /main/Banner; /tick ;/publish"));
        Assert.Equal(["/cd /", "/ls"], WorkspaceStore.SplitChain("/cd /; /ls;"));   // a trailing semicolon is fine
        Assert.Null(WorkspaceStore.SplitChain("/ls"));
        Assert.Null(WorkspaceStore.SplitChain("/project describe A shop; it sells bread"));   // not every piece is a command
        Assert.Null(WorkspaceStore.SplitChain("Make it red; then /ls"));                       // a prompt stays whole
        Assert.Null(WorkspaceStore.SplitChain("/task rename \"Bread; cakes\""));          // quoted semicolons don't split
    }

    [AvaloniaFact]
    public void Chained_commands_run_in_order_and_stop_at_the_first_failure()
    {
        using var app = new AppHarness();
        Run(app, "/cd /main/Banner; /tick; /files tree");
        Assert.Equal(app.BannerNode, app.Store.U.Node);
        Assert.Contains(app.BannerNode, app.Store.U.Checked);
        Assert.Equal("tree", app.Store.U.FilesView);
        Assert.Equal(["/cd /main/Banner", "/tick", "/files tree"], app.Store.Shell.Where(l => l.Who == "cmd").TakeLast(3).Select(l => l.Text));
        Assert.Equal("/cd /main/Banner; /tick; /files tree", app.Store.U.History[^1]);   // remembered as typed

        // A failing /cd stops the chain, so /untick all doesn't act on the feature we're still in.
        Run(app, "/cd /main/Nowhere; /untick all");
        Assert.Contains(app.BannerNode, app.Store.U.Checked);
        Assert.Contains("didn't run: /untick all", LastOut(app));

        // A question and its answer can go in one line.
        Run(app, "/feature new Footer; /feature delete; /yes");
        Assert.DoesNotContain("main/Banner/Footer", app.Store.Sol(app.Project.Id)!.Features().Select(f => f.Name));
        Assert.Null(app.Store.Confirm);

        // Completion works on the last command of a chain.
        Assert.Equal("/cd /main/Banner; /files tree", app.Store.Complete("/cd /main/Banner; /files tr"));
        Assert.Equal("/ls; /peek ", app.Store.Complete("/ls; /pee"));
    }

    [Fact]
    public void Days_are_read_as_people_write_them()
    {
        var today = WorkspaceStore.DayStart(WorkspaceStore.Now);
        Assert.Equal(today, WorkspaceStore.ParseDay("today"));
        Assert.Equal(WorkspaceStore.DayStart(today, -1), WorkspaceStore.ParseDay("Yesterday"));
        var d = WorkspaceStore.ParseDay("2026-03-04");
        Assert.Equal(new DateTime(2026, 3, 4), WorkspaceStore.Local(d!.Value));
        Assert.Equal((3, 4), (WorkspaceStore.Local(WorkspaceStore.ParseDay("4 Mar")!.Value).Month, WorkspaceStore.Local(WorkspaceStore.ParseDay("Mar 4")!.Value).Day));
        Assert.Null(WorkspaceStore.ParseDay("someday"));
    }

    [Fact]
    public void Every_kind_of_click_has_a_command()
    {
        string[] mapped = ["project", "feature", "period", "task", "tick", "untick", "files", "discard", "version", "compare", "diffview", "yes", "no", "problem", "close", "fold", "unfold", "chat"];
        Assert.All(mapped, n => Assert.NotNull(SpaiceCommands.Find(n)));
    }
}
