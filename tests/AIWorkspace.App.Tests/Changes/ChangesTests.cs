using Avalonia.Controls;
using Avalonia.Headless.XUnit;
using Avalonia.VisualTree;
using MarkView.Avalonia;
using Xunit;

namespace AIWorkspace.App.Tests;

/// <summary>What changed: the diffs, the history, the files and the period.</summary>
public class ChangesTests
{
    [AvaloniaFact]
    public void History_shows_what_changed_for_which_task_and_feature_and_opens_the_other_task()
    {
        using var app = new AppHarness(height: 1500);
        var history = app.Store.TaskChanges.History()!;

        // One entry per recording that changed index.html, newest first: each task's, then the original file.
        Assert.Equal([app.Close.Recordings[0].Group, app.Banner.Recordings[0].Group], history.Shown.Take(2).Select(v => v.Id));
        Assert.Equal(["Let visitors close the banner", "Add a banner to the home page", "The original file"], history.Shown.Select(v => v.Title));
        Assert.Equal(app.Banner.Recordings[0].Group, history.Sel.Id);   // the picked task's
        Assert.Equal("Banner", history.Shown[0].Feature);
        Assert.Contains("/Banner", app.Store.TaskChanges.DetailOf(history.Shown[0]));

        // Each is compared with the file as the recording before it left it.
        var (before, after) = app.Store.TaskChanges.TextsOf(history.Shown[0]);
        Assert.Contains("Half price on Fridays</div>", before);
        Assert.Contains("<button>×</button>", after);
        Assert.Equal(app.Store.TaskChanges.TextsOf(history.Shown[1]).After, before);

        // Why it changed, then what the file is for.
        var viewers = app.All<MarkdownViewer>().ToList();
        Assert.Equal(2, viewers.Count);
        Assert.Contains("Added a gold banner", viewers[0].Markdown);
        Assert.Contains("**In this file**", viewers[0].Markdown);
        Assert.Equal("What index.html is for.", viewers[1].Markdown);
        app.Screenshot("01-start");

        // History is a row of versions above the diff; "Open task" shows for a version another task made.
        Assert.DoesNotContain(app.All<Button>(), b => b.Classes.Contains("ghost") && b.GetVisualDescendants().OfType<TextBlock>().Any(t => t.Text == "Open task"));
        var versions = app.All<Button>().Where(b => b.Classes.Contains("ver")).ToList();
        Assert.Equal(3, versions.Count);
        Assert.True(versions[1].Classes.Contains("on"));
        app.Click(versions[0]);
        Assert.Equal(app.Close.Recordings[0].Group, app.Store.TaskChanges.History()!.Sel.Id);
        app.Click(app.ButtonWithText("Open task"));
        Assert.Equal(app.Close.Id, app.Store.Data.U.Task);
        Assert.Equal("index.html", app.Store.Data.U.File);
        app.Screenshot("05-open-task");
    }

    [AvaloniaFact]
    public void About_this_file_follows_the_recordings_and_changes_only_when_the_file_does_something_new()
    {
        using var app = new AppHarness(height: 1500);

        // The close task changed index.html without changing what it is for: it keeps the banner task's description.
        Assert.False(app.Close.Recordings[0].About.ContainsKey("index.html"));
        Assert.Equal("What js/banner.js is for.", app.Close.Recordings[0].About["js/banner.js"]);
        var closePrompt = app.Agent.Describes.Last().Prompt;
        Assert.Contains("- `index.html` (changed): current description: What index.html is for.", closePrompt);
        var history = app.Store.TaskChanges.History()!;
        Assert.Equal("What index.html is for.", app.Store.TaskChanges.AboutOf(history.Shown[0]));
        Assert.Null(app.Store.TaskChanges.AboutOf(history.Shown[^1]));   // the original file: no task had described it yet
        Assert.DoesNotContain(app.All<Button>(), b => b.GetVisualDescendants().OfType<TextBlock>().Any(t => t.Text?.StartsWith("Describe") == true));

        // A task that changes what the file does gets a new description, from its version on.
        app.Store.Navigation.SelectNode(app.BannerNode);
        app.Agent.Describe = (path, had) => path == "index.html" ? "The home page, with a sign-up form." : had ? null : "New.";
        app.Prompt("Add a sign-up form", () => app.Write("index.html", app.Read("index.html").Replace("<footer>", "<form>Sign up</form>\n  <footer>")));
        app.Done(app.Store.Data.U.Task!);
        app.Store.Navigation.SelectFile("index.html");
        history = app.Store.TaskChanges.History()!;
        Assert.Equal("The home page, with a sign-up form.", app.Store.TaskChanges.AboutOf(history.Sel));
        Assert.Equal("What index.html is for.", app.Store.TaskChanges.AboutOf(history.Shown[1]));
        app.Pump();
        Assert.Contains(app.All<MarkdownViewer>(), v => v.Markdown == "The home page, with a sign-up form.");
    }

    [AvaloniaFact]
    public void Tree_view_shows_the_solution_with_changed_files()
    {
        using var app = new AppHarness();

        app.Store.Blades.SetFilesView("tree");
        app.Pump();

        Assert.NotEmpty(app.Texts("banner.css"));
        Assert.NotEmpty(app.Texts("site.css"));   // unchanged, in a folder that holds a changed file
        Assert.Contains(app.All<TextBlock>(), t => t.Text == "6 files in the solution");   // with the .gitignore the new repository got
        app.Screenshot("03-tree");
    }

    [AvaloniaFact]
    public void Period_greys_out_tasks_and_hides_changes_outside_it()
    {
        using var app = new AppHarness();
        app.Backdate(app.Banner, 2);
        app.Store.Navigation.SelectNode(app.BannerNode);
        var span = app.Store.Period.SpanOf(app.Store.Data.U.Project)!;
        Assert.Equal(3, span.Days);

        // Only today: the banner task was two days ago.
        app.Store.Period.SetPeriod(span, 2, 2, movingFrom: true);
        app.Pump();

        Assert.True(app.Store.Period.Filtering);
        Assert.Contains(app.All<Grid>(), g => g.Classes.Contains("out"));
        Assert.Contains(app.All<TextBlock>(), t => t.Text?.Contains("greyed: outside the period") == true);
        app.Store.Navigation.SelectTask(app.Banner.Id);
        Assert.Empty(app.Store.TaskChanges.Changes()!.Rows);
        Assert.Equal(2, app.Store.TaskChanges.Changes()!.Hidden);
        app.Screenshot("04-period");
    }
}
