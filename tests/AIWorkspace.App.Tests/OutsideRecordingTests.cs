using AIWorkspace.App.Services;
using Avalonia.Headless.XUnit;
using ChangeGraph.Engine;
using Xunit;

namespace AIWorkspace.App.Tests;

public class OutsideRecordingTests
{
    [AvaloniaFact]
    public void Recordings_made_outside_the_app_show_as_done_tasks_and_a_delete_names_the_work_it_drops()
    {
        using var app = new AppHarness();
        var made = app.Store.D.Tasks.Count;

        // As the cg command line would: switch to /main/Banner, edit a file, record it there.
        var repo = Repository.Open(app.Folder);
        repo.Switch("/main/Banner");
        File.WriteAllText(Path.Combine(app.Folder, "css", "banner.css"), ".banner { background: green; }\n");
        repo.Record("make it green");

        // The app opens again: the recording is a done task in Banner, with its file in Changes.
        var store = new WorkspaceStore(app.DataFile, app.Agent);
        var green = Assert.Single(store.D.Tasks, t => t.Title == "make it green");
        Assert.Equal(made + 1, store.D.Tasks.Count);   // the app's own recordings are not adopted twice
        Assert.True(green.Done);
        Assert.Equal(WorkspaceStore.NodeId(app.Project.Id, "main/Banner"), green.Node);
        Assert.Contains("Recorded outside this app", green.Messages.Single().Text);
        Assert.Contains("css/banner.css", green.Messages.Single().Text);
        store.SelectProject(app.Project.Id);
        store.SelectNode(green.Node);
        store.SelectTask(green.Id);
        Assert.Equal(["css/banner.css"], store.Changes()!.Rows.Select(r => r.Path));
        store.SelectFile("css/banner.css");
        Assert.Contains(store.History()!.Shown, v => v.Title == "make it green" && v.Task == green.Id);

        // Deleting the feature says what goes with it, and does it on Delete instead of failing.
        store.SelectTask(null);
        store.SelectNode(WorkspaceStore.NodeId(app.Project.Id, "main/Banner"));
        store.AskDeleteNode();
        Assert.Contains("in no release and no other feature", store.Confirm!.Text);
        Assert.Contains("make it green", store.Confirm.Text);
        Assert.DoesNotContain("--force", store.Confirm.Text);
        store.Answer(true);
        Assert.Null(store.Problem);
        Assert.DoesNotContain(store.D.Tasks, t => t.Node.EndsWith(":main/Banner"));

        // A task deleted after it was adopted doesn't come back the next time the app opens.
        var again = new WorkspaceStore(app.DataFile, app.Agent);
        Assert.DoesNotContain(again.D.Tasks, t => t.Title == "make it green");
    }
}
