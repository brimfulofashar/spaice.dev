namespace VersionControl.Git;

internal sealed partial class GitStore
{
    /// <summary>Creates a lightweight tag at an existing object.</summary>
    public void CreateTag(string name, ObjectId target, GitIdentity actor, CancellationToken cancellationToken = default)
    {
        CheckSigning("tag");
        UpdateReferences([new(ShortRef(TagPrefix, name), null, new(target))], actor, $"tag: {name}", cancellationToken);
    }

    /// <summary>Creates an annotated tag and returns the tag object's ID. Preserves exact annotation bytes.</summary>
    public ObjectId CreateAnnotatedTag(string name, ObjectId target, GitIdentity tagger, ReadOnlySpan<byte> message,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(tagger);
        CheckSigning("tag");
        CheckSigning("tag", "forcesignannotated");
        string full = ShortRef(TagPrefix, name);
        using var obj = ReadObject(target, cancellationToken);
        string type = obj.Kind.ToString().ToLowerInvariant();
        string header = $"object {target}\ntype {type}\ntag {name}\ntagger {tagger.Format()}\n\n";
        var id = WriteMessage(GitObjectKind.Tag, header, message, cancellationToken);
        UpdateReferences([new(full, null, new(id))], tagger, $"tag: {name}", cancellationToken);
        return id;
    }

    /// <summary>Follows a named tag through annotations to its final target, which need not be a commit.</summary>
    public ObjectId PeelTag(string name, CancellationToken cancellationToken = default)
    {
        string full = ShortRef(TagPrefix, name);
        var id = FindReference(full, cancellationToken)?.Id ?? throw new KeyNotFoundException("Missing tag.");
        return Peel(id, null, cancellationToken);
    }

    /// <summary>Deletes a tag only if it still points at the expected direct object.</summary>
    public void DeleteTag(string name, ObjectId expected, GitIdentity actor, CancellationToken cancellationToken = default) =>
        UpdateReferences([new(ShortRef(TagPrefix, name), new(expected), null)], actor, $"tag: deleted {name}", cancellationToken);
}
