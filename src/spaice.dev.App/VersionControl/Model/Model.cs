namespace VersionControl.Model;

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

/// <summary>How a dependency was found.</summary>
public enum DependencyBasis
{
    /// <summary>The change edits, moves or sits inside what the other one made.</summary>
    Structure,

    /// <summary>The code says exactly what it uses.</summary>
    Resolved,

    /// <summary>The code uses a name, and this is one of the things called that.</summary>
    Name,

    /// <summary>The author said so (cg record --needs).</summary>
    Declared,
}

public sealed class Dependency
{
    public string On { get; set; } = "";
    public string Reason { get; set; } = "";

    [System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingDefault)]
    public DependencyBasis Basis { get; set; }

    /// <summary>
    /// A dependency on something the code uses says which changes must travel together (pull, withdraw,
    /// release closure) but does not order how changes are applied; only structural ones do.
    /// (Changes recorded before Basis existed have only the "uses 'X'" reason.)
    /// </summary>
    [System.Text.Json.Serialization.JsonIgnore]
    public bool IsSymbolic => Basis != DependencyBasis.Structure || Reason.StartsWith("uses '", StringComparison.Ordinal);
}

/// <summary>Something the author says a change needs although its code does not show it.</summary>
public sealed class DeclaredNeed
{
    public string Unit { get; set; } = "";

    /// <summary>What it was called when declared, e.g. "table Orders".</summary>
    public string Name { get; set; } = "";
    public string Reason { get; set; } = "";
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

    /// <summary>The units those names stand for; null on changes recorded before dependencies were resolved.</summary>
    public List<string>? Uses { get; set; }

    /// <summary>What the author said this change needs.</summary>
    public List<DeclaredNeed>? Declared { get; set; }

    /// <summary>For a conflict resolution: the two changes whose conflict it resolves.</summary>
    public List<string>? Resolves { get; set; }

    /// <summary>
    /// The changes that gave the texts it edits their last touch, wherever a member was put. It goes after them where they
    /// are, whatever the clocks said, and does not need them.
    /// </summary>
    public List<string>? Follows { get; set; }

    /// <summary>Stands for the changes of other commits that it cannot do without: part of what its id is made from.</summary>
    [System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull)]
    public string? Upon { get; set; }

    /// <summary>The id of a change that was read from a commit: the same for everyone who reads it.</summary>
    /// <param name="seed">What the commit says of itself.</param>
    public string NameFrom(string seed) => Storage.Ids.Of('c', $"{seed}\n{System.Text.Json.JsonSerializer.Serialize(Ops)}" + (Upon != null ? "\n" + Upon : ""));

    [System.Text.Json.Serialization.JsonIgnore]
    public IEnumerable<string> DependencyIds => Deps.Select(d => d.On);

    /// <summary>Those without which it cannot be applied. The others are about what its code uses, and can be wrong.</summary>
    [System.Text.Json.Serialization.JsonIgnore]
    public IEnumerable<string> BuildsOn => Deps.Where(d => !d.IsSymbolic).Select(d => d.On);
}

public sealed class PullRecord
{
    public string From { get; set; } = "";
    public string? Symbol { get; set; }
    public List<string> Changes { get; set; } = new();
    public DateTimeOffset Time { get; set; }
}

/// <summary>
/// A feature this one cannot do without. Its code stays where it is: a release takes the other feature's branch along.
/// </summary>
public sealed class FeatureNeed
{
    public string On { get; set; } = "";

    /// <summary>Somebody said so (cg feature depend): it holds although no link shows it.</summary>
    public bool Declared { get; set; }
    public List<FeatureLink> Links { get; set; } = new();

    /// <summary>Nothing but tests of this feature uses the other one: it can do without.</summary>
    [System.Text.Json.Serialization.JsonIgnore]
    public bool OnlyTests => !Declared && Links.Count > 0 && Links.TrueForAll(l => l.Test);
}

/// <summary>How it is known that code uses code of another feature.</summary>
public enum LinkBasis
{
    /// <summary>The code says exactly what it uses.</summary>
    Resolved,

    /// <summary>Somebody said so (cg deps require).</summary>
    Declared,
}

/// <summary>One piece of a feature's code uses one that another feature made. It is about the code, not about one version of it.</summary>
public sealed class FeatureLink
{
    /// <summary>The unit that uses something, and the unit used.</summary>
    public string From { get; set; } = "";
    public string To { get; set; } = "";

    /// <summary>What they were called, for people.</summary>
    public string FromName { get; set; } = "";
    public string ToName { get; set; } = "";
    public LinkBasis Basis { get; set; }

    /// <summary>The last change to the unit used when the code that uses it was written.</summary>
    public string? Seen { get; set; }

    /// <summary>A test uses it: the feature works without, so a release of it does not take the other one along for that.</summary>
    [System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingDefault)]
    public bool Test { get; set; }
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
/// A feature is a git branch seen as a set of changes. A top-level feature builds on a base release; a nested
/// feature ("Parent/Child") builds on its parent, live. Features never close.
/// </summary>
public sealed class Feature
{
    public string Name { get; set; } = "";

    /// <summary>The feature it is nested in ("A" for "A/B"), or null for a top-level feature. A '/' alone says nothing: a branch may be called "fix/login".</summary>
    public string? Parent { get; set; }

    /// <summary>The git branch it is.</summary>
    public string Branch { get; set; } = "";

    /// <summary>The branch is known from another repository only ("origin/main"), as of the last fetch.</summary>
    [System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingDefault)]
    public bool Remote { get; set; }

    /// <summary>The commit its branch was at when cg last looked, or last wrote one.</summary>
    public string? Tip { get; set; }

    [System.Text.Json.Serialization.JsonIgnore]
    public int Depth => Name.Count(c => c == '/');

    [System.Text.Json.Serialization.JsonIgnore]
    public string ShortName => Parent != null ? Name[(Parent.Length + 1)..] : Name;
    public string? BaseRelease { get; set; }
    public List<string> Changes { get; set; } = new();
    public List<PullRecord> Pulls { get; set; } = new();

    /// <summary>The features it cannot do without. None of their code is in Changes.</summary>
    public List<FeatureNeed> Needs { get; set; } = new();
    public List<Notice> Notices { get; set; } = new();

    /// <summary>The task that recordings are for, until somebody says otherwise. Everyone's own business.</summary>
    [System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull)]
    public string? Task { get; set; }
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

/// <summary>A feature in a release, as it was at the time.</summary>
public sealed class ReleasedFeature
{
    public string Commit { get; set; } = "";

    /// <summary>Somebody chose it; otherwise it came along because others need it.</summary>
    public bool Selected { get; set; }
    public List<string>? NeededBy { get; set; }

    /// <summary>The recording it was to stop at, by its group; the commit is of that one. Null for all it had.</summary>
    public string? UpTo { get; set; }

    /// <summary>Only these of its changes were taken; null for all it had.</summary>
    public List<string>? Changes { get; set; }
}

/// <summary>Releases used to say which changes each feature had; the commit says that as well.</summary>
internal sealed class ReleasedFeatures : System.Text.Json.Serialization.JsonConverter<Dictionary<string, ReleasedFeature>>
{
    public override Dictionary<string, ReleasedFeature> Read(ref System.Text.Json.Utf8JsonReader reader, Type type, System.Text.Json.JsonSerializerOptions options)
    {
        var all = new Dictionary<string, ReleasedFeature>();
        using var json = System.Text.Json.JsonDocument.ParseValue(ref reader);
        foreach (var p in json.RootElement.EnumerateObject())
            if (p.Value.ValueKind != System.Text.Json.JsonValueKind.Array) all[p.Name] = System.Text.Json.JsonSerializer.Deserialize<ReleasedFeature>(p.Value, options)!;
            else if (p.Name != "(import)") all[p.Name] = new ReleasedFeature { Selected = true };
        return all;
    }

    public override void Write(System.Text.Json.Utf8JsonWriter writer, Dictionary<string, ReleasedFeature> value, System.Text.Json.JsonSerializerOptions options)
    {
        writer.WriteStartObject();
        foreach (var (name, f) in value.OrderBy(f => f.Key, StringComparer.Ordinal))
        {
            writer.WritePropertyName(name);
            System.Text.Json.JsonSerializer.Serialize(writer, f, options);
        }
        writer.WriteEndObject();
    }
}

/// <summary>A release is an immutable, tested-as-a-whole composition of features, on top of the release that was named for it.</summary>
public sealed class Release
{
    public string Name { get; set; } = "";

    /// <summary>The release it builds on; null for the one that history starts with.</summary>
    public string? On { get; set; }

    [System.Text.Json.Serialization.JsonInclude, System.Text.Json.Serialization.JsonPropertyName("baseRelease")]
    internal string? OnceOn { get => null; set => On ??= value; }

    /// <summary>Releases beside the line whose own work was taken in, such as a hotfix for an older one.</summary>
    public List<string>? With { get; set; }

    /// <summary>It is the latest one because somebody said so, although it does not build on the one that was.</summary>
    [System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingDefault)]
    public bool Latest { get; set; }

    [System.Text.Json.Serialization.JsonConverter(typeof(ReleasedFeatures))]
    public Dictionary<string, ReleasedFeature> Features { get; set; } = new();
    public List<string> ChangeSet { get; set; } = new();

    /// <summary>Its commit, which holds the files, and the git tag that names it.</summary>
    public string Commit { get; set; } = "";
    public string Tag { get; set; } = "";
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
}

public enum DecisionKind
{
    /// <summary>The one needs the other, although its code does not show it.</summary>
    Needs,

    /// <summary>The one does not need the other: cg took something for a use that is none.</summary>
    DoesNotNeed,

    /// <summary>What cg calls a break between them is none.</summary>
    NotABreak,

    /// <summary>The decisions it replaces no longer hold, and nothing takes their place.</summary>
    TakenBack,
}

/// <summary>
/// What a person knows better than the analysis. It is about code, not about changes, and never touches those: they are
/// what everyone reads from the same commits. It is named by what it says and never edited; another decision replaces it.
/// </summary>
public sealed class Decision
{
    public string Id { get; set; } = "";
    public DecisionKind Kind { get; set; }
    public DateTimeOffset Time { get; set; }
    public string Author { get; set; } = "";
    public string Reason { get; set; } = "";

    /// <summary>The unit that uses something, and the unit used; all that is inside them is meant as well.</summary>
    public string From { get; set; } = "";
    public string To { get; set; } = "";

    /// <summary>What they were called, for people.</summary>
    public string FromName { get; set; } = "";
    public string ToName { get; set; } = "";

    /// <summary>For a break: what is said to be wrong.</summary>
    public string? Problem { get; set; }

    /// <summary>
    /// What a "no" was based on: the names by which the one could mean the other, the lines that say one of them (shortened
    /// hashes), and how the other one looked from outside. When that changes, the question is open again.
    /// </summary>
    public List<string>? Names { get; set; }
    public List<string>? Lines { get; set; }
    public string? Face { get; set; }

    /// <summary>The decisions that no longer hold because of this one.</summary>
    public List<string>? Replaces { get; set; }
}

/// <summary>The decisions that are known here. Lives with the refs so that the operation log covers it.</summary>
public sealed class DecisionTable
{
    public List<string> Known { get; set; } = new();

    /// <summary>Those that others can know of: a server has them, or a commit says them.</summary>
    public List<string> Told { get; set; } = new();
}

public enum NoteKind
{
    /// <summary>Something to do, that recordings are for.</summary>
    Task,

    /// <summary>What was said with a language model about a task.</summary>
    Conversation,

    /// <summary>Which task a recording is for, and what it does for that.</summary>
    Description,

    /// <summary>What a file is for.</summary>
    Purpose,
}

/// <summary>Why code is as it is. Named by what it says and never edited; the last one about the same thing counts.</summary>
public sealed class Note
{
    public string Id { get; set; } = "";
    public NoteKind Kind { get; set; }
    public DateTimeOffset Time { get; set; }
    public string Author { get; set; } = "";

    /// <summary>The language model that wrote it, or that was talked to; null when a person wrote it, or nobody said.</summary>
    public string? By { get; set; }

    /// <summary>Of a task or a conversation: what it is called. Of a purpose: what the file was called.</summary>
    public string Title { get; set; } = "";

    /// <summary>What it says; the text of a conversation is in Body.</summary>
    public string Text { get; set; } = "";

    /// <summary>Of a task: its address elsewhere, or its key there.</summary>
    public string? Link { get; set; }

    /// <summary>Of a task: the first note about it, whose id is the task's, if this is not the first.</summary>
    public string? Edits { get; set; }

    /// <summary>Of a task that was turned down, with nothing recorded for it: the feature it was in.</summary>
    public string? RejectedIn { get; set; }

    /// <summary>Of a conversation or a description: the task.</summary>
    public string? Task { get; set; }

    /// <summary>Of a description: the recording.</summary>
    public string? Group { get; set; }

    /// <summary>Of a purpose: the file.</summary>
    public string? Unit { get; set; }

    /// <summary>Of a purpose: the commit that the file was in when it was said.</summary>
    public string? Commit { get; set; }

    /// <summary>Of a conversation: the SHA-256 of its text, and how many bytes that has.</summary>
    public string? Body { get; set; }
    public long? Size { get; set; }
}

/// <summary>The notes that are known here. Lives with the refs so that the operation log covers it.</summary>
public sealed class NoteTable
{
    public List<string> Known { get; set; } = new();

    /// <summary>Conversations that go to others.</summary>
    public List<string> Shared { get; set; } = new();

    /// <summary>Tasks that stay here until something is recorded for them, they are rejected, or a conversation about them is shared.</summary>
    public List<string> Held { get; set; } = new();
}

/// <summary>A note on its way to another computer.</summary>
public sealed class NoteParcel
{
    public Note? Note { get; set; }
    public string? Text { get; set; }
}

/// <summary>
/// What people say about changes and features, which no commit does: shared through a server. Whether a notice has been
/// read is everyone's own business.
/// </summary>
public sealed class SharedMarks
{
    public SortedDictionary<string, ChangeStatus> Changes { get; set; } = new(StringComparer.Ordinal);

    /// <summary>Every feature that is there, also those about which nothing is said.</summary>
    public SortedDictionary<string, FeatureMarks> Features { get; set; } = new(StringComparer.Ordinal);

    public SortedDictionary<string, Decision> Decisions { get; set; } = new(StringComparer.Ordinal);
}

public sealed class FeatureMarks
{
    public List<FeatureNeed> Needs { get; set; } = new();
    public List<PullRecord> Pulls { get; set; } = new();
    public List<Notice> Notices { get; set; } = new();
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

/// <summary>What is being put into the working directory. It is there only while that goes on, or when it was cut off.</summary>
public sealed class WorkdirState
{
    public string Feature { get; set; } = "";

    /// <summary>The commit whose files it had before.</summary>
    public string? Commit { get; set; }

    /// <summary>The branches and tags there were before and are to be after: those that no feature or release has go.</summary>
    public List<string> Branches { get; set; } = new();
    public List<string> Tags { get; set; } = new();
}

/// <summary>
/// What a commit of a feature stands for: a release and the changes on top of it. It is worked out once from what the
/// commit changed; commits that cg writes come with it.
/// </summary>
public sealed class KnownCommit
{
    public string Base { get; set; } = "";

    /// <summary>The commit whose changes it has too, except those removed; none when Added is all there is.</summary>
    public string? From { get; set; }
    public List<string> Added { get; set; } = new();
    public List<string> Removed { get; set; } = new();
}
