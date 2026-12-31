using System.Text.RegularExpressions;
using VersionControl.Model;
using VersionControl.Storage;
using VersionControl.Text;

namespace VersionControl.Engine;

/// <summary>A rename that references written elsewhere may still have to follow.</summary>
/// <param name="Unit">What was renamed.</param>
/// <param name="Change">The change that renamed it.</param>
internal sealed record PendingRename(string Unit, string Old, string New, string Change)
{
    /// <summary>The old name, and what is renamed to it by an earlier rename in turn.</summary>
    public HashSet<string> Names { get; init; } = new(StringComparer.Ordinal);

    /// <summary>The changes that wrote one of these names while neither side knew of the other.</summary>
    public List<string> Suspects { get; init; } = new();
}

/// <summary>
/// What a set of changes gives before renames are replayed. Changes can be added to it as long as they come later than
/// those in it, which is what makes a snapshot of a big project cheap: the release under a feature is worked out once.
/// </summary>
internal sealed partial class Stage
{
    public Snapshot Snap { get; init; } = new();
    public List<PendingRename> Renames { get; init; } = new();

    /// <summary>When, where and with what each applied change was recorded, in the order of Snap.Applied.</summary>
    public List<(long Ticks, string Origin, string Group)> Made { get; init; } = new();

    /// <summary>The latest change in it.</summary>
    public (long Ticks, string Id) Last { get; set; } = (long.MinValue, "");

    public Stage Copy() => new()
    {
        Snap = Snap.Copy(), Made = Made.ToList(), Last = Last,
        Renames = Renames.Select(r => r with { Suspects = r.Suspects.ToList() }).ToList(),
    };

    /// <summary>Notes an applied change and the renames in it.</summary>
    public void Add(Change change, List<(string Unit, string Old, string New)> renames, RepoStore store)
    {
        Made.Add((change.Time.UtcTicks, change.Origin, change.Group));
        if ((change.Time.UtcTicks, change.Id).CompareTo(Last) > 0) Last = (change.Time.UtcTicks, change.Id);

        // Did it write a name that was renamed elsewhere?
        if (Renames.Count > 0)
        {
            Words? words = null;
            foreach (var r in Renames)
                if ((words ??= Words.Of(change, store)).HasAny(r.Names) && NeverMet(change, store.GetChange(r.Change), store)) r.Suspects.Add(change.Id);
        }
        foreach (var (unit, old, name) in renames)
        {
            var names = new HashSet<string>(StringComparer.Ordinal) { old };
            foreach (var r in Renames.Where(r => r.New == old)) names.UnionWith(r.Names);
            var rename = new PendingRename(unit, old, name, change.Id) { Names = names };
            for (var i = 0; i < Made.Count; i++)
            {
                if (Knew(change.Time.UtcTicks, change.Origin, change.Group, Made[i]) || Knew(Made[i].Ticks, Made[i].Origin, Made[i].Group, (change.Time.UtcTicks, change.Origin, change.Group))) continue;
                var other = store.GetChange(Snap.Applied[i]);
                if (Words.Of(other, store).HasAny(names) && NeverMet(other, change, store)) rename.Suspects.Add(other.Id);
            }
            Renames.Add(rename);
        }
    }

    /// <summary>The later one was recorded where the earlier one was at hand, as far as time and place tell.</summary>
    private static bool Knew(long ticks, string origin, string group, (long Ticks, string Origin, string Group) earlier)
        => group.Length > 0 && group == earlier.Group
           || earlier.Ticks <= ticks && (earlier.Origin == origin || earlier.Origin.StartsWith('(') || origin.StartsWith(earlier.Origin + "/", StringComparison.Ordinal));

    /// <summary>Neither was made with the other one at hand, by all that can never change any more.</summary>
    private static bool NeverMet(Change a, Change b, RepoStore store)
    {
        static bool At(Change later, Change earlier) => Knew(later.Time.UtcTicks, later.Origin, later.Group, (earlier.Time.UtcTicks, earlier.Origin, earlier.Group));
        return !At(a, b) && !At(b, a) && !Needs(a, b.Id, store) && !Needs(b, a.Id, store);
    }

    /// <summary>Whether a change depends on another one, directly or through others.</summary>
    private static bool Needs(Change change, string other, RepoStore store)
    {
        var seen = new HashSet<string>();
        var next = new Stack<string>(change.DependencyIds);
        while (next.Count > 0)
        {
            var id = next.Pop();
            if (id == other) return true;
            if (!seen.Add(id) || !store.HasChange(id)) continue;
            foreach (var d in store.GetChange(id).DependencyIds) next.Push(d);
        }
        return false;
    }

    /// <summary>The lines an edit wrote, without the spaces around them.</summary>
    public static List<string> LinesWritten(Op op, RepoStore store)
    {
        if (op.Kind != OpKind.Edit || op.Placement || op.After == null) return new List<string>();
        var before = Lines.Split(op.Before != null ? store.Objects.Get(op.Before) : "").Select(l => l.Trim()).ToHashSet(StringComparer.Ordinal);
        return Lines.Split(store.Objects.Get(op.After)).Select(l => l.Trim()).Where(l => l.Length > 0 && !before.Contains(l)).ToList();
    }

    /// <summary>The words in the lines a change wrote.</summary>
    private sealed partial class Words
    {
        private static readonly System.Runtime.CompilerServices.ConditionalWeakTable<Change, Words> Known = new();
        private readonly HashSet<string> _words = new(StringComparer.Ordinal);
        private readonly string _text;

        private Words(string text)
        {
            _text = text;
            foreach (var m in Word().EnumerateMatches(text)) _words.Add(text.Substring(m.Index, m.Length));
        }

        public static Words Of(Change change, RepoStore store)
            => Known.GetValue(change, c => new Words(string.Join('\n', c.Ops.SelectMany(o => LinesWritten(o, store)))));

        /// <summary>Names of letters and digits as a whole word; others ($total, my-function) anywhere.</summary>
        public bool HasAny(HashSet<string> names)
            => names.Any(n => Word().Match(n) is { Success: true } m && m.Length == n.Length ? _words.Contains(n) : _text.Contains(n, StringComparison.Ordinal));

        [GeneratedRegex(@"\w+")]
        private static partial Regex Word();
    }
}
