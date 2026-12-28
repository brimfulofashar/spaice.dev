using Avalonia.Controls;
using Avalonia.Headless.XUnit;
using Avalonia.LogicalTree;
using Avalonia.Threading;
using Avalonia.VisualTree;
using Blazonia.Controls;
using Xunit;

namespace Blazonia.Tests;

public class TreeViewTests
{
    [AvaloniaFact]
    public async Task Item_children_make_every_level_use_the_item_template()
    {
        var (window, tree) = await ShowAsync();

        Assert.Equal(["docs", "src (open)"], Texts(tree, level: 0));
        Assert.Equal(["app", "lib"], Texts(tree, level: 1));
        Assert.True(Node(tree, "app").ItemCount == 1, "app has its child, though it is closed");
        window.Close();
    }

    [AvaloniaFact]
    public async Task Expansion_follows_IsItemExpanded_when_created_and_after_renders()
    {
        var (window, tree) = await ShowAsync();
        Assert.True(Node(tree, "src").IsExpanded);
        Assert.False(Node(tree, "app").IsExpanded);

        await FolderTree.Current.SetOpenAsync("app", true);
        await PumpAsync();
        Assert.True(Node(tree, "app").IsExpanded);
        Assert.Equal(["pages"], Texts(tree, level: 2));

        await FolderTree.Current.SetOpenAsync("src", false);
        await PumpAsync();
        Assert.False(Node(tree, "src").IsExpanded);
        window.Close();
    }

    [AvaloniaFact]
    public async Task A_user_toggle_reaches_OnItemExpandedChanged()
    {
        var (window, tree) = await ShowAsync();

        Node(tree, "docs").IsExpanded = true;
        Node(tree, "src").IsExpanded = false;
        await PumpAsync();

        Assert.Equal(["docs:True", "src:False"], FolderTree.Current.Events);
        Assert.DoesNotContain("src", FolderTree.Current.Open);
        window.Close();
    }

    private static async Task<(Window, TreeView)> ShowAsync()
    {
        var host = new BlazoniaControl<FolderTree>();
        var window = new Window { Width = 400, Height = 400, Content = host };
        window.Show();
        await PumpAsync(() => host.Content is TreeView tv && tv.GetRealizedTreeContainers().Count() >= 4);
        return (window, (TreeView)host.Content!);
    }

    private static TreeViewItem Node(TreeView tree, string name)
        => tree.GetRealizedTreeContainers().OfType<TreeViewItem>()
            .Single(n => ((FolderTree.Folder)n.DataContext!).Name == name);

    private static string[] Texts(TreeView tree, int level)
        => tree.GetRealizedTreeContainers().OfType<TreeViewItem>()
            .Where(n => n.Level == level && n.IsEffectivelyVisible)
            .Select(n => n.GetVisualDescendants().OfType<TextBlock>().First(t => t.Text is { Length: > 0 }).Text!)
            .Order().ToArray();

    private static async Task PumpAsync(Func<bool>? until = null)
    {
        for (var i = 0; i < 200; i++)
        {
            Dispatcher.UIThread.RunJobs();
            await Task.Delay(5);
            Dispatcher.UIThread.RunJobs();
            if (until is null ? i > 10 : until())
                return;
        }
        throw new TimeoutException("The tree never rendered.");
    }
}
