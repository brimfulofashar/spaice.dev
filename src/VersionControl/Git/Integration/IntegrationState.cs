using System.Text;

namespace VersionControl.Git;

internal enum IntegrationKind { Merge, CherryPick, Revert, Rebase }

// Preserve the checked-out branch and tip until the complete sequence
// succeeds. In a stopped rebase, Current is the rewritten parent to use
// after resolution. Onto is the target before any commits were replayed.
internal sealed record IntegrationState(IntegrationKind Kind, ObjectId Original, string? Branch,
    ObjectId Current, ObjectId Source, ObjectId[] Remaining, ObjectId? Onto = null)
{
    private const string OntoPrefix = "onto ";
    internal const string FileName = "lokad-integration";
    internal const string MessageFile = "MERGE_MSG";
    internal static readonly string[] Markers = ["MERGE_HEAD", "CHERRY_PICK_HEAD", "REVERT_HEAD", "REBASE_HEAD"];
    internal string Marker => Markers[(int)Kind];

    internal void Write(Stream stream, CancellationToken token)
    {
        using var writer = new StreamWriter(stream, new UTF8Encoding(false, true), leaveOpen: true) { NewLine = "\n" };
        writer.WriteLine(Kind);
        writer.WriteLine(Original);
        writer.WriteLine(Branch ?? "-");
        writer.WriteLine(Current);
        writer.WriteLine(Source);
        if (Onto.HasValue) writer.WriteLine(OntoPrefix + Onto.Value);
        foreach (var id in Remaining)
        {
            token.ThrowIfCancellationRequested();
            writer.WriteLine(id);
        }
        writer.Flush();
        if (stream.Length > 4 << 20) throw new NotSupportedException("Replay state exceeds 4 MiB.");
    }

    internal static IntegrationState Read(GitStore repo, GitReference head)
    {
        string path = Path.Combine(repo.GitDirectory, FileName);
        var text = MetadataFile.Read(path, 4 << 20) ?? throw new InvalidOperationException("No integration to resume.");
        string[] lines = text.TrimEnd('\n').Split('\n');
        if (lines.Length < 5 || !Enum.TryParse<IntegrationKind>(lines[0], out var kind) || !Enum.IsDefined(kind) ||
            (kind == IntegrationKind.Rebase
                ? lines.Length < 6 || !lines[5].StartsWith(OntoPrefix, StringComparison.Ordinal)
                : lines.Length != 5))
            throw new InvalidDataException("Invalid integration state.");
        var state = new IntegrationState(kind, Id(lines[1]), lines[2] == "-" ? null : lines[2],
            Id(lines[3]), Id(lines[4]), lines.Skip(6).Select(Id).ToArray(),
            kind == IntegrationKind.Rebase ? Id(lines[5][OntoPrefix.Length..]) : null);
        if (state.Original != head.Id || state.Branch != head.SymbolicTarget)
            throw new GitReferenceConflictException("HEAD");
        if (repo.ReadMarker(state.Marker) != state.Source.ToString() ||
            state.Kind != IntegrationKind.Rebase && state.Original != state.Current)
            throw new InvalidDataException("Integration state does not match the repository.");
        return state;

        ObjectId Id(string value) => ObjectId.TryParse(value, out var id) && id.Format == repo.Format
            ? id : throw new InvalidDataException("Invalid integration object ID.");
    }
}
