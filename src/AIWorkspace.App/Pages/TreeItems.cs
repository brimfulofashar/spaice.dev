using System.Collections.Immutable;
using System.Text;

namespace AIWorkspace.App.Pages;

/// <summary>
/// An entry of one of the blades' tree views. It only names what it shows (<see cref="Key"/>, by <see cref="Kind"/>):
/// the row template reads everything else from the store when it draws, so rows stay current without new items.
/// </summary>
public sealed class TreeItem(string kind, string key, ImmutableList<TreeItem>? children = null)
{
    public string Kind { get; } = kind;
    public string Key { get; } = key;
    public ImmutableList<TreeItem> Children { get; } = children ?? [];

    public override string ToString() => Key;
}

/// <summary>
/// The items of a tree view, rebuilt from the store on every render but replaced only when the tree's shape changes.
/// A new items list makes the TreeView throw away its rows, which would lose its scroll position and focus.
/// </summary>
public sealed class TreeItems
{
    private string? _shape;

    public ImmutableList<TreeItem> Roots { get; private set; } = [];

    public IReadOnlyDictionary<string, TreeItem> ByKey { get; private set; } = new Dictionary<string, TreeItem>();

    public void Update(ImmutableList<TreeItem> roots)
    {
        var shape = new StringBuilder();
        Describe(roots, shape);
        if (shape.ToString() == _shape)
            return;

        _shape = shape.ToString();
        Roots = roots;
        var byKey = new Dictionary<string, TreeItem>();
        Index(roots, byKey);
        ByKey = byKey;
    }

    public TreeItem? Find(string? key) => key is not null && ByKey.TryGetValue(key, out var item) ? item : null;

    private static void Describe(ImmutableList<TreeItem> items, StringBuilder into)
    {
        foreach (var item in items)
        {
            into.Append(item.Kind).Append(':').Append(item.Key).Append('(');
            Describe(item.Children, into);
            into.Append(')');
        }
    }

    private static void Index(ImmutableList<TreeItem> items, Dictionary<string, TreeItem> into)
    {
        foreach (var item in items)
        {
            into[item.Key] = item;
            Index(item.Children, into);
        }
    }
}
