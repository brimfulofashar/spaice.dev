using Avalonia.Controls;
using Avalonia.Controls.Documents;
using Avalonia.Headless.XUnit;
using Avalonia.Threading;
using Avalonia.VisualTree;
using Blazonia.Controls;
using Xunit;

namespace BlazorTextDiff.Blazonia.Tests;

public class TextDiffTests
{
    [AvaloniaFact]
    public async Task Shows_both_texts_side_by_side_with_line_numbers_and_the_header()
    {
        var (window, root) = await ShowAsync();

        var rows = Rows(root);
        Assert.Equal(11, rows.Length);
        Assert.Equal(["5", "line 5", "5", "line five"], Cells(rows[4]));
        Assert.Equal(["", "", "11", "line 11"], Cells(rows[10]));
        Assert.Equal("+1 ~1 -0", Texts(root).Single(t => t.Classes.Contains("stats")).Text);
        window.Close();
    }

    [AvaloniaFact]
    public async Task Changed_lines_carry_the_classes_the_theme_colours()
    {
        var (window, root) = await ShowAsync();
        var row = Rows(root)[4];
        var cells = row.Children.OfType<Border>().ToArray();

        Assert.Contains("modified-line", cells[1].Classes);
        Assert.Contains("modified-line", cells[3].Classes);
        Assert.Contains("inserted-line", Rows(root)[10].Children.OfType<Border>().ElementAt(3).Classes);

        // Only the changed characters are highlighted: "5" became "five".
        var text = (TextBlock)cells[3].Child!;
        var highlighted = text.Inlines!.SelectMany(Flatten).OfType<Run>().Where(r => r.Classes.Any(c => c.EndsWith("-character")));
        Assert.Equal("five", string.Concat(highlighted.Select(r => r.Text)));
        window.Close();
    }

    [AvaloniaFact]
    public async Task Hidden_unchanged_lines_fold_into_a_button_that_shows_them()
    {
        var (window, root) = await ShowAsync();
        await DiffHost.Current.UpdateAsync(() => DiffHost.Current.Hide = true);
        await PumpAsync();

        // Lines 4-6 and 10-11 stay (one line of context); 1-3 and 7-9 fold.
        Assert.Equal(5, Rows(root).Length);
        var buttons = Buttons(root);
        Assert.Equal(["⋯  Show 3 unchanged lines", "⋯  Show 3 unchanged lines"], buttons.Select(b => b.Content as string ?? "").ToArray());

        buttons[0].RaiseEvent(new Avalonia.Interactivity.RoutedEventArgs(Button.ClickEvent));
        await PumpAsync();
        Assert.Equal(8, Rows(root).Length);
        Assert.Single(Buttons(root));
        window.Close();
    }

    [AvaloniaFact]
    public async Task Without_wrapping_each_side_scrolls_in_its_own_pane_and_the_other_follows()
    {
        var (window, root) = await ShowAsync();
        await DiffHost.Current.UpdateAsync(() =>
        {
            DiffHost.Current.Wrap = false;
            DiffHost.Current.New += "\n" + new string('x', 300);
        });
        await PumpAsync(() => Panes(root).Length == 2);

        var (left, right) = (Panes(root)[0], Panes(root)[1]);
        var leftRows = RowsIn(left);
        var rightRows = RowsIn(right);
        Assert.Equal(12, leftRows.Length);
        Assert.Equal(12, rightRows.Length);
        Assert.Equal(["5", "line five"], Cells(rightRows[4]));
        // Rows line up across the panes, and the long line makes every right-hand row as wide.
        Assert.Equal(leftRows.Select(r => r.Bounds.Y), rightRows.Select(r => r.Bounds.Y));
        Assert.Single(rightRows.Select(r => r.Bounds.Width).Distinct());
        Assert.True(right.Extent.Width > 1000, $"the right pane is {right.Extent.Width} wide");
        Assert.Equal(Avalonia.Media.TextWrapping.NoWrap, ((TextBlock)leftRows[0].Children.OfType<Border>().ElementAt(1).Child!).TextWrapping);

        right.Offset = right.Offset.WithX(200);
        await PumpAsync();
        Assert.Equal(right.Offset.X, left.Offset.X == 0 ? right.Offset.X : left.Offset.X);
        Assert.Equal(Math.Min(200, left.Extent.Width - left.Viewport.Width), left.Offset.X);
        window.Close();
    }

    private static ScrollViewer[] Panes(Control root)
        => root.GetVisualDescendants().OfType<ScrollViewer>().Where(s => s.Classes.Contains("diff-pane-left") || s.Classes.Contains("diff-pane-right")).ToArray();

    private static Grid[] RowsIn(Control pane)
        => pane.GetVisualDescendants().OfType<Grid>().Where(g => g.Classes.Contains("diff-row")).ToArray();

    [AvaloniaFact]
    public async Task Virtualized_rows_are_items_of_a_list()
    {
        var (window, root) = await ShowAsync();
        await DiffHost.Current.UpdateAsync(() => DiffHost.Current.Virtual = true);
        await PumpAsync(() => root.GetVisualDescendants().OfType<ListBox>().Any() && Rows(root).Length > 0);

        var list = root.GetVisualDescendants().OfType<ListBox>().Single();
        Assert.Equal(11, list.ItemCount);
        Assert.Equal(200, list.Height);
        Assert.Contains(Rows(root), r => Cells(r).SequenceEqual(["5", "line 5", "5", "line five"]));
        window.Close();
    }

    [AvaloniaFact]
    public async Task Inline_view_lists_a_change_as_its_old_lines_then_its_new_ones()
    {
        var (window, root) = await ShowAsync();
        await DiffHost.Current.UpdateAsync(() => DiffHost.Current.View = DiffView.Inline);
        await PumpAsync(() => Rows(root).Any(r => r.Classes.Contains("inline")));

        // Columns: old number, new number, sign, text.
        var rows = Rows(root);
        Assert.Equal(12, rows.Length);
        Assert.Equal(["4", "4", "", "line 4"], Cells(rows[3]));
        Assert.Equal(["5", "", "−", "line 5"], Cells(rows[4]));
        Assert.Equal(["", "5", "+", "line five"], Cells(rows[5]));
        Assert.Equal(["10", "10", "", "line 10"], Cells(rows[10]));
        Assert.Equal(["", "11", "+", "line 11"], Cells(rows[11]));
        Assert.Contains("deleted-line", rows[4].Children.OfType<Border>().ElementAt(3).Classes);
        Assert.Contains("inserted-line", rows[5].Children.OfType<Border>().ElementAt(3).Classes);
        Assert.Contains("unchanged-line", rows[3].Children.OfType<Border>().ElementAt(3).Classes);

        // The changed characters keep their highlight, in their side's colour.
        Assert.Equal("5", Highlighted(rows[4], "deleted-character"));
        Assert.Equal("five", Highlighted(rows[5], "inserted-character"));

        await DiffHost.Current.UpdateAsync(() =>
        {
            DiffHost.Current.Old = "a\nb\nc\nd";
            DiffHost.Current.New = "a\nB\nC\nd";
        });
        await PumpAsync(() => Rows(root).Length == 6);
        Assert.Equal(["a", "b", "c", "B", "C", "d"], Rows(root).Select(r => Cells(r)[3]).ToArray());
        Assert.Equal(["", "−", "−", "+", "+", ""], Rows(root).Select(r => Cells(r)[2]).ToArray());
        window.Close();
    }

    [AvaloniaFact]
    public async Task Inline_view_folds_unchanged_lines_and_can_be_virtualized()
    {
        var (window, root) = await ShowAsync();
        await DiffHost.Current.UpdateAsync(() =>
        {
            DiffHost.Current.View = DiffView.Inline;
            DiffHost.Current.Hide = true;
        });
        await PumpAsync(() => Rows(root).Any(r => r.Classes.Contains("inline")));

        Assert.Equal(["line 4", "line 5", "line five", "line 6", "line 10", "line 11"], Rows(root).Select(r => Cells(r)[3]).ToArray());
        var buttons = Buttons(root);
        Assert.Equal(2, buttons.Length);
        buttons[1].RaiseEvent(new Avalonia.Interactivity.RoutedEventArgs(Button.ClickEvent));
        await PumpAsync(() => Rows(root).Length == 9);
        Assert.Single(Buttons(root));

        await DiffHost.Current.UpdateAsync(() =>
        {
            DiffHost.Current.Hide = false;
            DiffHost.Current.Virtual = true;
        });
        await PumpAsync(() => root.GetVisualDescendants().OfType<ListBox>().Any() && Rows(root).Length > 0);
        Assert.Equal(12, root.GetVisualDescendants().OfType<ListBox>().Single().ItemCount);
        Assert.Contains(Rows(root), r => Cells(r).SequenceEqual(["", "5", "+", "line five"]));
        window.Close();
    }

    private static string Highlighted(Grid row, string cls)
    {
        var text = (TextBlock)row.Children.OfType<Border>().ElementAt(3).Child!;
        return string.Concat((text.Inlines ?? []).SelectMany(Flatten).OfType<Run>().Where(r => r.Classes.Contains(cls)).Select(r => r.Text));
    }

    private static IEnumerable<Inline> Flatten(Inline inline)
        => inline is Span span ? span.Inlines.SelectMany(Flatten) : [inline];

    private static Grid[] Rows(Control root)
        => root.GetVisualDescendants().OfType<Grid>().Where(g => g.Classes.Contains("diff-row") && g.IsEffectivelyVisible).ToArray();

    private static string[] Cells(Grid row)
        => row.Children.OfType<Border>().Select(b => b.Child is TextBlock t ? t.Inlines is { Count: > 0 } i ? string.Concat(i.SelectMany(Flatten).OfType<Run>().Select(r => r.Text)) : t.Text ?? "" : "").ToArray();

    private static TextBlock[] Texts(Control root) => root.GetVisualDescendants().OfType<TextBlock>().ToArray();

    private static Button[] Buttons(Control root)
        => root.GetVisualDescendants().OfType<Button>().Where(b => b.Classes.Contains("diff-show-hidden")).ToArray();

    private static async Task<(Window, Control)> ShowAsync()
    {
        var host = new BlazoniaControl<DiffHost>();
        var window = new Window { Width = 900, Height = 700, Content = host };
        window.Show();
        await PumpAsync(() => Rows(host).Length > 0);
        return (window, host);
    }

    private static async Task PumpAsync(Func<bool>? until = null)
    {
        for (var i = 0; i < 300; i++)
        {
            Dispatcher.UIThread.RunJobs();
            await Task.Delay(5);
            Dispatcher.UIThread.RunJobs();
            if (until is null ? i > 10 : until())
                return;
        }
        throw new TimeoutException("The diff never rendered.");
    }
}
