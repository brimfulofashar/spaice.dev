using spaice.dev.App.Base;
using spaice.dev.App.Model;

namespace spaice.dev.App.Frame;

/// <summary>The blades, left to right. Each is in the context of the one to its left.</summary>
/// <summary>The blades, left to right; Alt+1 to Alt+5 in this order. The chat is pinned at the left, outside the scrolling row.</summary>
public enum Blade { Chat, Projects, Features, Tasks, Changes }

/// <summary>How the blades are laid out: which are folded, how wide they are, and what they show.</summary>
[Part]
public sealed class Blades(AppData data, Layout layout)
{
    /// <summary>Asks the page to scroll a blade into view.</summary>
    public event Action<Blade>? Reveal;

    public void Show(Blade blade) => Reveal?.Invoke(blade);

    private readonly Dictionary<string, Avalonia.Controls.Control?> _at = [];

    /// <summary>A blade says where it is in the window, so that nobody has to know the blade itself to go to it.</summary>
    public void IsAt(string blade, Avalonia.Controls.Control? control) => _at[blade] = control;

    public Avalonia.Controls.Control? Find(Blade blade) => _at.GetValueOrDefault(blade.ToString());

    /// <summary>Whether the layout leaves a blade out.</summary>
    private bool IsLeftOut(Blade blade) => layout.IsLeftOut(blade.ToString().ToLowerInvariant());

    public void ToggleDir(string key, bool isOpen)
    {
        data.U.DirOpen[key] = !isOpen;
        data.Commit();
    }

    public void SetFilesView(string view)
    {
        data.U.FilesView = view;
        data.Commit();
    }

    public void SetWholeFile(bool whole)
    {
        data.U.WholeFile = whole;
        data.Commit();
    }

    /// <summary>Remembers the width the user gave a blade.</summary>
    public void SetBladeWidth(string blade, double width)
    {
        if (data.U.Widths.TryGetValue(blade, out var old) && Math.Abs(old - width) < 0.5) return;
        data.U.Widths[blade] = width;
        data.Commit();
    }

    /// <summary>The blades beside the chat, in the scrolling row.</summary>
    static readonly Blade[] RowBlades = [Blade.Projects, Blade.Features, Blade.Tasks, Blade.Changes];

    /// <summary>The name in <see cref="UiState.Collapsed"/> of the chat under the tasks, which folds down to its heading.</summary>
    public const string TaskChat = "TaskChat";

    public bool IsCollapsed(string blade) => data.U.Collapsed.Contains(blade);

    /// <summary>The blade that fills what the others leave of the window: the last one that isn't folded; null when all are.</summary>
    public Blade? FillingBlade => RowBlades.Where(b => !IsLeftOut(b) && !IsCollapsed(b.ToString())).Cast<Blade?>().LastOrDefault();

    /// <summary>Whether the chat goes across the window: it does when every blade beside it is folded to a strip.</summary>
    public bool ChatFull => FillingBlade is null && !IsCollapsed("Chat");

    /// <summary>
    /// Folds a blade to a strip (the task chat: down to its heading), or opens it again. Folding a chat that goes across
    /// the window also opens the blades it had folded, so the window isn't left empty.
    /// </summary>
    public void SetCollapsed(string blade, bool collapsed)
    {
        if (blade == "Chat" && collapsed && ChatFull) OpenRow();
        var (some, before) = (FillingBlade is not null, data.U.Collapsed.ToList());
        data.U.Collapsed.Remove(blade);
        if (collapsed) data.U.Collapsed.Add(blade);
        if (some && FillingBlade is null) data.U.CollapsedBefore = before;
        data.Commit();
    }

    /// <summary>
    /// Gives the chat the whole width, folding the blades beside it to strips; or puts it back beside them, opening those
    /// that were open before.
    /// </summary>
    public void SetChatFull(bool full)
    {
        data.U.Collapsed.Remove("Chat");
        if (!full) OpenRow();
        else if (FillingBlade is not null)
        {
            data.U.CollapsedBefore = data.U.Collapsed.ToList();
            data.U.Collapsed = data.U.Collapsed.Union(RowBlades.Select(b => b.ToString())).ToList();
        }
        data.Commit();
    }

    /// <summary>Whether the window shows its dark colours now, chosen or as the system has it: the window says so.</summary>
    public bool ShowsDark
    {
        get;
        set
        {
            if (field == value) return;
            field = value;
            data.Refresh();
        }
    }

    /// <summary>Gives the window its "light" or "dark" colours, or those of the system (null).</summary>
    public void SetTheme(string? theme)
    {
        data.U.Theme = theme;
        data.Commit();
    }

    /// <summary>With every blade beside the chat folded, opens those that were open before the last was folded.</summary>
    void OpenRow()
    {
        if (FillingBlade is not null) return;
        data.U.Collapsed.RemoveAll(c => RowBlades.Any(b => b.ToString() == c) && !data.U.CollapsedBefore.Contains(c));
        // Nothing remembered to open (an edited file): open them all.
        if (FillingBlade is null) data.U.Collapsed.RemoveAll(c => RowBlades.Any(b => b.ToString() == c));
    }

    public void SetInlineDiff(bool inline)
    {
        data.U.InlineDiff = inline;
        data.Commit();
    }

    public void SetContextShut(string key, bool shut)
    {
        if (data.U.ContextShut.TryGetValue(key, out var was) && was == shut) return;
        data.U.ContextShut[key] = shut;
        data.Save();
    }

    /// <summary>Brings a blade into sight, opening it if it is folded: scrolled to, or for the chat, its prompt focused.</summary>
    public void ShowBlade(Blade blade)
    {
        if (IsCollapsed(blade.ToString())) SetCollapsed(blade.ToString(), false);
        Show(blade);
    }
}
