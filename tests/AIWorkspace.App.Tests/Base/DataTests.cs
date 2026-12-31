using Avalonia.Headless.XUnit;
using Xunit;

namespace AIWorkspace.App.Tests;

/// <summary>What the app keeps between runs.</summary>
public class DataTests
{
    [AvaloniaFact]
    public void Data_is_saved_and_read_back()
    {
        using var app = new AppHarness();

        var again = new Parts(app.DataFile, new FakeAgent());

        Assert.Equal(app.Store.Data.D.Tasks.Select(t => (t.Id, t.Title, t.Done, t.Session)), again.Data.D.Tasks.Select(t => (t.Id, t.Title, t.Done, t.Session)));
        Assert.Equal(app.Banner.Recordings[0].Group, again.TaskBook.Task(app.Banner.Id)!.Recordings[0].Group);
        Assert.Equal(app.Project.Folder, again.Data.D.Projects.Single().Folder);
        Assert.NotNull(again.Tree.Node(app.BannerNode));
    }
}
