namespace ChangeGraph.Model;

public enum OpKind
{
    FileAdd,
    FileRemove,
    UnitAdd,
    UnitRemove,
    Edit,
    Rename,
    Move,
}

/// <summary>One operation inside a change. Texts are stored as blob hashes.</summary>
public sealed class Op
{
    public OpKind Kind { get; set; }
    public string Unit { get; set; } = "";
    public string? Parent { get; set; }
    public string? Path { get; set; }
    public string? Language { get; set; }
    public string? UnitKind { get; set; }
    public string? Name { get; set; }
    public string? OldName { get; set; }
    public string? Before { get; set; }
    public string? After { get; set; }

    /// <summary>Edit only inserts or removes a child marker in the parent (positions a member).</summary>
    public bool Placement { get; set; }

    /// <summary>
    /// On UnitAdd: the author's file already had a sibling of the same kind and name, so this is
    /// deliberately a separate unit and must never be linked to a same-named twin.
    /// </summary>
    [System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingDefault)]
    public bool Distinct { get; set; }
}

public sealed class Dependency
{
    public string On { get; set; } = "";
    public string Reason { get; set; } = "";

    /// <summary>
    /// A symbol dependency ("uses 'X'") says which changes must travel together (pull, withdraw,
    /// release closure) but does not order how changes are applied; only structural ones do.
    /// </summary>
    [System.Text.Json.Serialization.JsonIgnore]
    public bool IsSymbolic => Reason.StartsWith("uses '", StringComparison.Ordinal);
}

/// <summary>
/// An immutable change: the unit of history. It keeps its id no matter which features,
/// releases or orders it ends up in.
/// </summary>
public sealed class Change
{
    public string Id { get; set; } = "";
    public string Group { get; set; } = "";
    public string Intent { get; set; } = "";
    public string Summary { get; set; } = "";
    public string Author { get; set; } = "";
    public DateTimeOffset Time { get; set; }
    public string Origin { get; set; } = "";
    public List<Op> Ops { get; set; } = new();
    public List<Dependency> Deps { get; set; } = new();

    /// <summary>Units this change creates, edits, renames, moves or removes (not placement-only).</summary>
    public List<string> Touches { get; set; } = new();

    /// <summary>Names of symbols this change introduces (adds or renames to).</summary>
    public List<string> Defines { get; set; } = new();

    /// <summary>Identifier names used by the code this change writes.</summary>
    public List<string> References { get; set; } = new();

    /// <summary>For a conflict resolution: the two changes whose conflict it resolves.</summary>
    public List<string>? Resolves { get; set; }

    public IEnumerable<string> DependencyIds => Deps.Select(d => d.On);
}

public sealed class PullRecord
{
    public string From { get; set; } = "";
    public string? Symbol { get; set; }
    public List<string> Changes { get; set; } = new();
    public DateTimeOffset Time { get; set; }
}

public sealed class Notice
{
    public string Id { get; set; } = "";
    public DateTimeOffset Time { get; set; }
    public string Kind { get; set; } = "";
    public string Message { get; set; } = "";
    public string? Change { get; set; }
    public bool Read { get; set; }
}

/// <summary>
/// A feature is a named set of changes. A top-level feature builds on a base release; a nested
/// feature ("Parent/Child") builds on its parent, live. Features never close.
/// </summary>
public sealed class Feature
{
    public string Name { get; set; } = "";

    /// <summary>The parent feature for nested names ("A/B" → "A"), or null for a top-level feature.</summary>
    [System.Text.Json.Serialization.JsonIgnore]
    public string? Parent => Name.Contains('/') ? Name[..Name.LastIndexOf('/')] : null;

    [System.Text.Json.Serialization.JsonIgnore]
    public int Depth => Name.Count(c => c == '/');

    [System.Text.Json.Serialization.JsonIgnore]
    public string ShortName => Name.Contains('/') ? Name[(Name.LastIndexOf('/') + 1)..] : Name;
    public string? BaseRelease { get; set; }
    public List<string> Changes { get; set; } = new();
    public List<PullRecord> Pulls { get; set; } = new();
    public List<Notice> Notices { get; set; } = new();
    public DateTimeOffset Created { get; set; }
}

public sealed class ConflictInfo
{
    public string Unit { get; set; } = "";
    public string Path { get; set; } = "";
    public string Name { get; set; } = "";
    public string ChangeA { get; set; } = "";
    public string ChangeB { get; set; } = "";
}

/// <summary>A release is an immutable, tested-as-a-whole composition of features.</summary>
public sealed class Release
{
    public string Name { get; set; } = "";
    public string? BaseRelease { get; set; }
    public Dictionary<string, List<string>> Features { get; set; } = new();
    public List<string> ChangeSet { get; set; } = new();
    public string SnapshotHash { get; set; } = "";
    public Dictionary<string, string> Files { get; set; } = new();
    public List<ConflictInfo> Conflicts { get; set; } = new();
    public List<string> Adaptations { get; set; } = new();
    public DateTimeOffset Created { get; set; }
}

public enum ChangeState
{
    Active,
    Revoked,
    Superseded,
}

public sealed class ChangeStatus
{
    public ChangeState State { get; set; }
    public string? Reason { get; set; }
    public string? SupersededBy { get; set; }
    public string? Owner { get; set; }
}

/// <summary>Mutable per-change metadata. Lives with the refs so the operation log covers it.</summary>
public sealed class StatusTable
{
    public Dictionary<string, ChangeStatus> Changes { get; set; } = new();

    /// <summary>Git commits turned into changes by 'cg remote import': commit → the changes made from it.</summary>
    public Dictionary<string, List<string>> Imported { get; set; } = new();
}

/// <summary>
/// A remote: a git repository whose cg-data branch holds the shared changes, features, releases and
/// change status. Lives with the refs, so undo covers what was last synced.
/// </summary>
public sealed class RemoteInfo
{
    public string Name { get; set; } = "";
    public string Url { get; set; } = "";

    /// <summary>The data commit last merged or pushed: the common base for the next merge.</summary>
    public string? Synced { get; set; }

    /// <summary>Features this user publishes as cg/... branches; push keeps them up to date.</summary>
    public List<string> Published { get; set; } = new();

    /// <summary>Branch names chosen with 'feature publish --branch', by feature; the rest use cg/&lt;feature path&gt;.</summary>
    public Dictionary<string, string> Branches { get; set; } = new();

    /// <summary>Branches a renamed feature was published as: replaced by its new branch at the next publish.</summary>
    public Dictionary<string, List<string>> Previous { get; set; } = new();

    /// <summary>Branches of deleted features, removed from the remote at the next push.</summary>
    public List<string> Retired { get; set; } = new();
}

/// <summary>One entry of the operation log: every ref file before and after the operation.</summary>
public sealed class Operation
{
    public string Id { get; set; } = "";
    public string? Parent { get; set; }
    public DateTimeOffset Time { get; set; }
    public string? Author { get; set; }
    public string Command { get; set; } = "";
    public string Description { get; set; } = "";
    public Dictionary<string, string> Before { get; set; } = new();
    public Dictionary<string, string> After { get; set; } = new();
}

/// <summary>
/// An operation that changed shared state (features, releases, change status), as kept on the
/// remote so a team can see what everyone did and nobody loses their history with their computer.
/// Switching features, fetching and pushing are not included.
/// </summary>
public sealed class SharedOperation
{
    public string Id { get; set; } = "";
    public DateTimeOffset Time { get; set; }
    public string Author { get; set; } = "";
    public string Command { get; set; } = "";
    public string Description { get; set; } = "";

    /// <summary>What it changed: "feature main/Feature1", "release r1", "change status".</summary>
    public List<string> Changed { get; set; } = new();
}

/// <summary>What the working directory currently holds.</summary>
public sealed class WorkdirState
{
    public string Feature { get; set; } = "";
    public Dictionary<string, string> Files { get; set; } = new();
    public List<ConflictInfo> Conflicts { get; set; } = new();
}
