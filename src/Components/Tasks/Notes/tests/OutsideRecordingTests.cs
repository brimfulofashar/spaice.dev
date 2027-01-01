using spaice.dev.App.Base;
using Avalonia.Headless.XUnit;
using VersionControl.Engine;
using Xunit;

namespace spaice.dev.App.Tests;

public class OutsideRecordingTests
{
    [AvaloniaFact]
    public void Recordings_made_outside_the_app_show_as_done_tasks_and_a_delete_names_the_work_it_drops()
    {
        using var app = new AppHarness();
        var made = app.Store.Data.D.Tasks.Count;

        // As the cg command line would: switch to /Banner, edit a file, record it there.
        var repo = Repository.Open(app.Folder);
        repo.Switch("/Banner");
        File.WriteAllText(Path.Combine(app.Folder, "css", "banner.css"), ".banner { background: green; }\n");
        repo.Record("make it green");

        // The app opens again: the recording is a done task in Banner, with its file in Changes.
        var store = new Parts(app.DataFile, app.Agent);
        var green = Assert.Single(store.Data.D.Tasks, t => t.Title == "make it green");
        Assert.Equal(made + 1, store.Data.D.Tasks.Count);   // the app's own recordings are not adopted twice
        Assert.True(green.Done);
        Assert.Equal(Tree.NodeId(app.Project.Id, "Banner"), green.Node);
        Assert.Contains("Recorded outside this app", green.Messages.Single().Text);
        Assert.Contains("css/banner.css", green.Messages.Single().Text);
        store.Navigation.SelectProject(app.Project.Id);
        store.Navigation.SelectNode(green.Node);
        store.Navigation.SelectTask(green.Id);
        Assert.Equal(["css/banner.css"], store.TaskChanges.Changes()!.Rows.Select(r => r.Path));
        store.Navigation.SelectFile("css/banner.css");
        Assert.Contains(store.TaskChanges.History()!.Shown, v => v.Title == "make it green" && v.Task == green.Id);

        // Deleting the feature says what goes with it, and does it on Delete instead of failing.
        store.Navigation.SelectTask(null);
        store.Navigation.SelectNode(Tree.NodeId(app.Project.Id, "Banner"));
        store.FeatureEdits.AskDeleteNode();
        Assert.Contains("in no release and no other feature", store.Notices.Confirm!.Text);
        Assert.Contains("make it green", store.Notices.Confirm.Text);
        Assert.DoesNotContain("--force", store.Notices.Confirm.Text);
        store.Notices.Answer(true);
        Assert.Null(store.Notices.Problem);
        Assert.DoesNotContain(store.Data.D.Tasks, t => t.Node.EndsWith(":Banner"));

        // A task deleted after it was adopted doesn't come back the next time the app opens.
        var again = new Parts(app.DataFile, app.Agent);
        Assert.DoesNotContain(again.Data.D.Tasks, t => t.Title == "make it green");
    }
}
