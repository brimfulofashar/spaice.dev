// Hand-written partial: hierarchical data for TreeView<T>.
// Not generated - edits here are permanent.

using Avalonia.Controls.Templates;
using Avalonia.Data;
using Avalonia.Data.Converters;
using Avalonia.Interactivity;
using Avalonia.Styling;

using System.Collections;
using AC = Avalonia.Controls;

#pragma warning disable CA2252

namespace Blazonia.Components
{
    /// <summary>The item whose node was expanded or collapsed, and its new state.</summary>
    public sealed class TreeViewItemExpandedEventArgs<T>(T item, bool isExpanded) : EventArgs
    {
        public T Item { get; } = item;
        public bool IsExpanded { get; } = isExpanded;
    }

    /// <summary>
    /// Shows hierarchical data, the way Avalonia's <c>TreeDataTemplate</c> does in XAML:
    /// <see cref="ItemChildren"/> gives each item's children, and <c>ItemTemplate</c> draws every item at every level.
    /// </summary>
    /// <example>
    /// <code>
    /// &lt;TreeView T="Folder" ItemsSource="@roots" ItemChildren="f =&gt; f.Children"
    ///           IsItemExpanded="f =&gt; open.Contains(f)" OnItemExpandedChanged="e =&gt; Toggle(e.Item, e.IsExpanded)"&gt;
    ///     &lt;ItemTemplate&gt;&lt;TextBlock Text="@context.Name" /&gt;&lt;/ItemTemplate&gt;
    /// &lt;/TreeView&gt;
    /// </code>
    /// </example>
    public partial class TreeView<T>
    {
        private Func<T, IEnumerable<T>> _itemChildren;
        private Func<T, bool> _isItemExpanded;
        private bool _hooked;
        private bool _syncQueued;

        /// <summary>
        /// The children of an item: null or empty for a leaf. With an <c>ItemTemplate</c>, this makes the template
        /// a tree template, so every level uses it.
        /// </summary>
        [Parameter] public Func<T, IEnumerable<T>> ItemChildren { get; set; }

        /// <summary>
        /// Whether an item's node is open. It is applied when the node is created and again on every render,
        /// so the tree follows state kept outside it.
        /// </summary>
        [Parameter] public Func<T, bool> IsItemExpanded { get; set; }

        /// <summary>A node was opened or closed by the user (by its chevron, a double-click or the keyboard).</summary>
        [Parameter] public EventCallback<TreeViewItemExpandedEventArgs<T>> OnItemExpandedChanged { get; set; }

        protected override bool HandleAdditionalParameter(string name, object value)
        {
            switch (name)
            {
                case nameof(ItemChildren):
                    ItemChildren = (Func<T, IEnumerable<T>>)value;
                    _itemChildren = ItemChildren;
                    Hook();
                    return true;

                case nameof(IsItemExpanded):
                    IsItemExpanded = (Func<T, bool>)value;
                    _isItemExpanded = IsItemExpanded;
                    Hook();
                    QueueExpansionSync();
                    return true;

                case nameof(OnItemExpandedChanged):
                    OnItemExpandedChanged = (EventCallback<TreeViewItemExpandedEventArgs<T>>)value;
                    Hook();
                    return true;

                default:
                    return base.HandleAdditionalParameter(name, value);
            }
        }

        private void Hook()
        {
            if (_hooked)
                return;
            _hooked = true;

            var tree = NativeControl;

            // The item template comes from the base ItemsControl. Wrap it in a tree template once it arrives.
            WrapItemTemplate(tree);
            tree.PropertyChanged += (_, e) =>
            {
                if (e.Property == AC.ItemsControl.ItemTemplateProperty)
                    WrapItemTemplate(tree);
            };

            // A new node takes its state from IsItemExpanded through a style, which a user's toggle then overrides.
            var style = new Style(x => x.OfType<AC.TreeViewItem>());
            style.Setters.Add(new Setter(AC.TreeViewItem.IsExpandedProperty, new ReflectionBinding(".")
            {
                Mode = BindingMode.OneWay,
                Converter = new FuncValueConverter<object, bool>(item => item is T t && _isItemExpanded?.Invoke(t) == true),
            }));
            tree.Styles.Add(style);

            tree.AddHandler(AC.TreeViewItem.ExpandedEvent, (_, e) => Expansion(e, true));
            tree.AddHandler(AC.TreeViewItem.CollapsedEvent, (_, e) => Expansion(e, false));
        }

        private void WrapItemTemplate(AC.TreeView tree)
        {
            if (_itemChildren is null || tree.ItemTemplate is null or ITreeDataTemplate)
                return;

            var inner = tree.ItemTemplate;
            tree.ItemTemplate = new FuncTreeDataTemplate(
                item => item is T,
                (item, _) => inner.Build(item),
                item => item is T t ? _itemChildren?.Invoke(t) as IEnumerable ?? Array.Empty<T>() : null);
        }

        private void Expansion(RoutedEventArgs e, bool isExpanded)
        {
            if (e.Source is not AC.TreeViewItem { DataContext: T item } || _isItemExpanded?.Invoke(item) == isExpanded)
                return;
            InvokeEventCallback(OnItemExpandedChanged, new TreeViewItemExpandedEventArgs<T>(item, isExpanded));
        }

        // After a render, nodes that exist already are brought in line with IsItemExpanded.
        private void QueueExpansionSync()
        {
            if (_syncQueued)
                return;
            _syncQueued = true;
            Avalonia.Threading.Dispatcher.UIThread.Post(() =>
            {
                _syncQueued = false;
                if (_isItemExpanded is null)
                    return;
                foreach (var container in NativeControl.GetRealizedTreeContainers())
                {
                    if (container is AC.TreeViewItem { DataContext: T item } node && node.IsExpanded != _isItemExpanded(item))
                        node.SetCurrentValue(AC.TreeViewItem.IsExpandedProperty, _isItemExpanded(item));
                }
            }, Avalonia.Threading.DispatcherPriority.Background);
        }
    }
}
