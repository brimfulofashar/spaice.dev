using AIWorkspace.App.Frame;
using AIWorkspace.App.Controls;
using Avalonia.Controls;
using Avalonia.Headless.XUnit;
using Avalonia.Input;
using Avalonia.Headless;
using Avalonia.VisualTree;
using Xunit;

namespace AIWorkspace.App.Tests;

/// <summary>The blades' tree views, the period's range slider and BlazorTextDiff's diff in the Context blade.</summary>
public class TreeSliderDiffTests
{
    [AvaloniaFact]
    public void Features_are_a_tree_view_that_picks_and_folds_through_the_store()
    {
        using var app = new AppHarness();
        var tree = Tree(app, "tree");

        // The project at the root, ChangeGraph's features below it.
        app.NewFeature("Close", app.BannerNode);
        app.Pump();
        tree = Tree(app, "tree");
        Assert.Equal(app.Store.Data.U.Node, ((TreeItem)tree.SelectedItem!).Key);
        var root = Node(app, tree, "main");
        tree.SelectedItem = root.DataContext;
        app.Pump();
        Assert.Equal("main", app.Store.Tree.Node(app.Store.Data.U.Node)!.Feature);
        Assert.Null(app.Store.Data.U.Task);

        var banner = Node(app, tree, "Banner");
        var id = ((TreeItem)banner.DataContext!).Key;
        Assert.True(banner.IsExpanded);
        banner.IsExpanded = false;
        app.Pump();
        Assert.Contains(id, app.Store.Data.U.Folded);

        app.Store.Navigation.SetFold(id, true);
        app.Pump();
        Assert.True(Node(app, tree, "Banner").IsExpanded);
        Assert.Equal("Banner/Close", app.Store.Tree.Node(((TreeItem)Node(app, tree, "Close").DataContext!).Key)!.Feature);
    }

    [AvaloniaFact]
    public void F2_in_the_feature_tree_renames_the_picked_feature()
    {
        using var app = new AppHarness();
        var tree = Tree(app, "tree");
        Node(app, tree, "Banner").Focus();
        app.Pump();

        app.PressKey(Key.F2, PhysicalKey.F2);

        Assert.Equal(new InlineEdit('n', false, app.Store.Data.U.Node), app.Store.Navigation.Edit);
        Assert.Single(app.All<TextBox>(), t => t.Classes.Contains("inline"));
    }

    [AvaloniaFact]
    public void Tasks_are_a_tree_with_their_sub_tasks_inside()
    {
        using var app = new AppHarness();
        var t1 = app.Banner.Id;
        app.Done(t1);   // reopened, to take a sub-task
        app.Store.InlineNames.BeginEdit(new InlineEdit('t', true, Parent: t1));
        app.Store.InlineNames.CommitEdit("Check the contrast");
        app.Store.Navigation.SelectTask(t1);
        app.Pump();
        var tree = Tree(app, "tasks");

        var task = tree.GetRealizedTreeContainers().OfType<TreeViewItem>().Single(n => ((TreeItem)n.DataContext!).Key == t1);
        Assert.Equal(1, task.ItemCount);
        Assert.Equal(t1, ((TreeItem)tree.SelectedItem!).Key);

        var sub = app.Store.TaskBook.TaskKids(t1).Single().Id;
        tree.SelectedItem = ((TreeItem)task.DataContext!).Children.First(c => c.Key == sub);
        app.Pump();
        Assert.Equal(sub, app.Store.Data.U.Task);
    }

    [AvaloniaFact]
    public void Solution_tree_opens_folders_with_changes_and_picks_changed_files()
    {
        using var app = new AppHarness();
        app.Store.Blades.SetFilesView("tree");
        app.Pump();
        var tree = Tree(app, "files");

        var css = tree.GetRealizedTreeContainers().OfType<TreeViewItem>().Single(n => ((TreeItem)n.DataContext!).Key == "d:css");
        Assert.True(css.IsExpanded, "css holds a changed file, so it starts open");
        var js = tree.GetRealizedTreeContainers().OfType<TreeViewItem>().Single(n => ((TreeItem)n.DataContext!).Key == "d:js");
        Assert.False(js.IsExpanded, "this task changed nothing in js");
        Assert.Equal("f:index.html", ((TreeItem)tree.SelectedItem!).Key);

        var other = app.Store.TaskChanges.Changes()!.Rows.First(c => c.Path != "index.html").Path;
        tree.SelectedItem = Find(tree.ItemsSource!.Cast<TreeItem>(), "f:" + other);
        app.Pump();
        Assert.Equal(other, app.Store.Data.U.File);
    }

    [AvaloniaFact]
    public void Period_is_one_range_slider_whose_thumbs_move_by_a_day()
    {
        using var app = new AppHarness();
        app.Backdate(app.Banner, 2);
        Assert.Empty(app.All<Slider>());
        var slider = Assert.Single(app.All<RangeSlider>());
        var span = app.Store.Period.SpanOf(app.Store.Data.U.Project)!;
        Assert.Equal((0, span.Days - 1), ((int)slider.LowerValue, (int)slider.UpperValue));

        slider.LowerThumb.Focus();
        app.PressKey(Key.Right, PhysicalKey.ArrowRight);
        slider.UpperThumb.Focus();
        app.PressKey(Key.Home, PhysicalKey.Home);

        // The upper thumb stops at the lower one: the period is the second day only.
        Assert.Equal((1, 1), app.Store.Period.PeriodDays(span));
        Assert.True(app.Store.Period.Filtering);
        Assert.Equal((1d, 1d), (slider.LowerValue, slider.UpperValue));
        app.Screenshot("07-range");
    }

    [AvaloniaFact]
    public void Dragging_a_thumb_follows_the_pointer_without_jumping_back()
    {
        using var app = new AppHarness();
        app.Backdate(app.Banner, 4);
        app.ScrollBladesToStart();
        var slider = Assert.Single(app.All<RangeSlider>());
        var thumb = slider.UpperThumb;
        var start = Avalonia.VisualExtensions.TranslatePoint(thumb, new Avalonia.Point(thumb.Bounds.Width / 2, thumb.Bounds.Height / 2), app.Window)!.Value;
        var track = slider.Bounds.Width - slider.ThumbSize;

        app.Window.MouseDown(start, MouseButton.Left);
        var seen = new List<double>();
        for (var dx = 0; dx <= track; dx += 3)
        {
            app.Window.MouseMove(start - new Avalonia.Point(dx, 0));
            app.Pump(2);
            seen.Add(slider.UpperValue);
        }
        app.Window.MouseUp(start - new Avalonia.Point(track, 0), MouseButton.Left);
        app.Pump();

        // Moving steadily left, the end of the range only ever moves left, and it stops at the start of the range.
        for (var i = 1; i < seen.Count; i++)
            Assert.True(seen[i] <= seen[i - 1], $"step {i}: {seen[i - 1]} → {seen[i]}");
        Assert.Equal(slider.LowerValue, slider.UpperValue);
        var span = app.Store.Period.SpanOf(app.Store.Data.U.Project)!;
        Assert.Equal((0, 0), app.Store.Period.PeriodDays(span));
    }

    [AvaloniaTheory]
    [InlineData(1000)]
    [InlineData(1500)]
    public void Dragging_the_thumbs_back_and_forth_across_the_track_keeps_the_app_working(int height)
    {
        using var app = new AppHarness(height: height);
        app.Backdate(app.Banner, 6);
        var slider = Assert.Single(app.All<RangeSlider>());
        var track = slider.Bounds.Width - slider.ThumbSize;
        foreach (var thumb in new[] { slider.UpperThumb, slider.LowerThumb, slider.UpperThumb })
        {
            var start = Avalonia.VisualExtensions.TranslatePoint(thumb, new Avalonia.Point(thumb.Bounds.Width / 2, thumb.Bounds.Height / 2), app.Window)!.Value;
            var dir = thumb == slider.UpperThumb ? -1 : 1;
            app.Window.MouseDown(start, MouseButton.Left);
            var at = start;
            for (var sweep = 0; sweep < 4; sweep++, dir = -dir)
                for (var dx = 0; dx <= track; dx += 4)
                {
                    at = new Avalonia.Point(Math.Clamp(at.X + 4 * dir, start.X - track - 20, start.X + track + 20), start.Y);
                    app.Window.MouseMove(at);
                    app.Pump(1);
                }
            app.Window.MouseUp(at, MouseButton.Left);
            app.Pump();
        }
        Assert.True(app.Window.IsVisible);
    }

    [AvaloniaFact]
    public void Diff_is_BlazorTextDiff_side_by_side_with_folded_unchanged_lines()
    {
        using var app = new AppHarness(height: 1500);   // tall enough to show the diff below "About this file"
        app.Screenshot("08-changes");
        var diff = Assert.Single(app.All<Border>(), b => b.Classes.Contains("diff-container"));
        var rows = diff.GetVisualDescendants().OfType<Grid>().Where(g => g.Classes.Contains("diff-row")).ToList();
        Assert.Contains(rows, r => r.Children.OfType<Border>().Any(c => c.Classes.Contains("modified-line") || c.Classes.Contains("inserted-line")));
        Assert.Equal(2, diff.GetVisualDescendants().OfType<ScrollViewer>().Count(s => s.Classes.Contains("diff-pane-left") || s.Classes.Contains("diff-pane-right")));
        var folded = diff.GetVisualDescendants().OfType<Button>().Count(b => b.Classes.Contains("diff-show-hidden"));
        Assert.True(folded > 0, "unchanged lines away from the changes are folded");

        app.Store.Blades.SetWholeFile(true);
        app.Pump();
        diff = Assert.Single(app.All<Border>(), b => b.Classes.Contains("diff-container"));
        Assert.DoesNotContain(diff.GetVisualDescendants().OfType<Button>(), b => b.Classes.Contains("diff-show-hidden"));
        app.Screenshot("09-whole-file");
    }

    [AvaloniaFact]
    public void Inline_switch_shows_the_diff_in_one_column_and_is_saved()
    {
        using var app = new AppHarness(height: 1500);
        app.Store.Navigation.SelectTask(app.Close.Id);   // it changes a line of index.html, so the diff has removed lines too
        app.Store.Navigation.SelectFile("index.html");
        app.Pump();
        Assert.False(app.Store.Data.U.InlineDiff);

        app.Click(app.Named("Inline"));

        Assert.True(app.Store.Data.U.InlineDiff);
        var diff = Assert.Single(app.All<Border>(), b => b.Classes.Contains("diff-container"));
        var rows = diff.GetVisualDescendants().OfType<Grid>().Where(g => g.Classes.Contains("diff-row")).ToList();
        Assert.All(rows, r => Assert.Contains("inline", r.Classes));
        Assert.Contains(rows, r => r.Children.OfType<Border>().Any(c => c.Classes.Contains("deleted-line")));
        Assert.Contains(rows, r => r.Children.OfType<Border>().Any(c => c.Classes.Contains("inserted-line")));
        Assert.DoesNotContain(diff.GetVisualDescendants().OfType<ScrollViewer>(), v => v.Classes.Contains("diff-pane-left"));
        Assert.Contains("\"inline\":true", File.ReadAllText(app.DataFile));
        app.Screenshot("11-inline");

        app.Click(app.Named("Side by side"));
        Assert.False(app.Store.Data.U.InlineDiff);
        Assert.Equal(2, app.All<ScrollViewer>().Count(v => v.Classes.Contains("diff-pane-left") || v.Classes.Contains("diff-pane-right")));
    }

    private static TreeView Tree(AppHarness app, string cls)
        => app.All<TreeView>().Single(t => t.Classes.Contains(cls) && (cls != "tree" || !t.Classes.Contains("tasks") && !t.Classes.Contains("files")));

    /// <summary>The feature tree's node for the feature with this name.</summary>
    private static TreeViewItem Node(AppHarness app, TreeView tree, string name)
        => tree.GetRealizedTreeContainers().OfType<TreeViewItem>()
            .Single(n => n.DataContext is TreeItem { Kind: "node" } item && app.Store.Tree.Node(item.Key)?.Name == name);

    private static TreeItem? Find(IEnumerable<TreeItem> items, string key)
    {
        foreach (var item in items)
        {
            if (item.Key == key) return item;
            if (Find(item.Children, key) is { } found) return found;
        }
        return null;
    }
}
