using AIWorkspace.App.Pages;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Threading;
using Avalonia.VisualTree;

namespace AIWorkspace.App.Controls;

/// <summary>
/// Lets the rows of a tree view be dragged onto or between each other with the mouse, and moved with Alt and the arrow
/// keys. It only finds out what goes where: whether that is allowed, and what it does, is up to whoever attaches it.
/// While a row is dragged, the place it would go to is marked with a class on that row (drop-under, drop-before, drop-after).
/// </summary>
public sealed class RowDrag
{
    /// <summary>How far the mouse has to go before it is a drag and not a click.</summary>
    private const double Slack = 6;

    private readonly TreeView _tree;
    private readonly Func<string, string, string, bool> _can;
    private readonly Action<string, string, string> _drop;
    private readonly Action<string, string> _nudge;

    private Point _from;
    private TreeItem? _item;
    private bool _dragging;
    private (TreeViewItem Row, string Where)? _over;

    /// <param name="tree">The tree view, of <see cref="TreeItem"/>s.</param>
    /// <param name="can">Whether a row (by its key) may go "under", "before" or "after" another one.</param>
    /// <param name="drop">Puts it there.</param>
    /// <param name="nudge">Moves the picked row "up", "down", "in" or "out": Alt with an arrow key.</param>
    public static void Attach(TreeView tree, Func<string, string, string, bool> can, Action<string, string, string> drop, Action<string, string> nudge)
        => _ = new RowDrag(tree, can, drop, nudge);

    private RowDrag(TreeView tree, Func<string, string, string, bool> can, Action<string, string, string> drop, Action<string, string> nudge)
    {
        (_tree, _can, _drop, _nudge) = (tree, can, drop, nudge);
        // The rows take the press themselves, to pick one, so it is listened to on the way there.
        tree.AddHandler(InputElement.PointerPressedEvent, Pressed, RoutingStrategies.Tunnel);
        tree.AddHandler(InputElement.PointerMovedEvent, Moved, RoutingStrategies.Tunnel | RoutingStrategies.Bubble, handledEventsToo: true);
        tree.AddHandler(InputElement.PointerReleasedEvent, Released, RoutingStrategies.Tunnel);
        tree.AddHandler(InputElement.PointerCaptureLostEvent, (_, _) => { if (_dragging) End(); });
        tree.AddHandler(InputElement.KeyDownEvent, KeyDown, RoutingStrategies.Tunnel);
    }

    private void Pressed(object? sender, PointerPressedEventArgs e)
    {
        End();
        if (!e.GetCurrentPoint(_tree).Properties.IsLeftButtonPressed || e.Source is not Visual at) return;
        // A tick box, the arrow that folds a row, or a name being typed.
        if (at.GetSelfAndVisualAncestors().TakeWhile(v => v is not TreeViewItem).Any(v => v is Button or TextBox)) return;
        if (at.FindAncestorOfType<TreeViewItem>(includeSelf: true) is not { DataContext: TreeItem item }) return;
        (_from, _item) = (e.GetPosition(_tree), item);
    }

    private void Moved(object? sender, PointerEventArgs e)
    {
        if (_item is not { } item) return;
        var at = e.GetPosition(_tree);
        if (!e.GetCurrentPoint(_tree).Properties.IsLeftButtonPressed) { End(); return; }
        if (!_dragging)
        {
            if (Math.Abs(at.X - _from.X) + Math.Abs(at.Y - _from.Y) < Slack) return;
            _dragging = true;
            e.Pointer.Capture(_tree);
            _tree.Cursor = new Cursor(StandardCursorType.DragMove);
        }
        e.Handled = true;
        Mark(Find(item, at));
        // Near an edge, the rows beyond it come into view.
        if (_tree.GetVisualDescendants().OfType<ScrollViewer>().FirstOrDefault() is { } scroll)
        {
            var y = e.GetPosition(scroll).Y;
            if (y < 16) scroll.LineUp();
            else if (y > scroll.Bounds.Height - 16) scroll.LineDown();
        }
    }

    private void Released(object? sender, PointerReleasedEventArgs e)
    {
        if (!_dragging || _item is not { } item) { End(); return; }
        var over = _over;
        e.Pointer.Capture(null);
        End();
        e.Handled = true;
        // Once the event is over: what it does may replace the rows.
        if (over is ({ DataContext: TreeItem target }, var where)) Dispatcher.UIThread.Post(() => { _drop(item.Key, where, target.Key); Refocus(); });
    }

    /// <summary>Rows in another order are new rows: the picked one gets the keyboard back, so that the next key goes on from there.</summary>
    private void Refocus()
        => Dispatcher.UIThread.Post(() =>
        {
            if (_tree.SelectedItem is { } picked && _tree.TreeContainerFromItem(picked) is { } row) row.Focus();
            else _tree.Focus();
        }, DispatcherPriority.Background);

    /// <summary>The row under the mouse and the side of it: the middle is into it, the edges are between it and the next.</summary>
    private (TreeViewItem, string)? Find(TreeItem item, Point at)
    {
        foreach (var row in _tree.GetVisualDescendants().OfType<TreeViewItem>())
        {
            if (row.DataContext is not TreeItem target || Head(row) is not { } head || head.TranslatePoint(default, _tree) is not { } top) continue;
            var y = (at.Y - top.Y) / Math.Max(1, head.Bounds.Height);
            if (y is < 0 or >= 1) continue;
            string[] ways = y < 0.3 ? ["before", "under"] : y > 0.7 ? ["after", "under"] : ["under", y < 0.5 ? "before" : "after"];
            return ways.FirstOrDefault(w => _can(item.Key, w, target.Key)) is { } where ? (row, where) : null;
        }
        return null;
    }

    /// <summary>A row without the rows under it, which are part of the same control.</summary>
    private static Control? Head(TreeViewItem row)
        => row.GetVisualDescendants().OfType<Border>().FirstOrDefault(b => b.Name == "PART_LayoutRoot");

    private void Mark((TreeViewItem Row, string Where)? over)
    {
        if (_over == over) return;
        _over?.Row.Classes.Remove("drop-" + _over.Value.Where);
        _over = over;
        over?.Row.Classes.Add("drop-" + over.Value.Where);
    }

    private void End()
    {
        Mark(null);
        if (_dragging) _tree.Cursor = null;
        (_item, _dragging) = (null, false);
    }

    private void KeyDown(object? sender, KeyEventArgs e)
    {
        if (_dragging && e.Key == Key.Escape)
        {
            End();
            e.Handled = true;
            return;
        }
        if (e.KeyModifiers != KeyModifiers.Alt || e.Source is TextBox || _tree.SelectedItem is not TreeItem item) return;
        if (e.Key switch { Key.Up => "up", Key.Down => "down", Key.Right => "in", Key.Left => "out", _ => null } is not { } way) return;
        e.Handled = true;
        _nudge(item.Key, way);
        Refocus();
    }
}
