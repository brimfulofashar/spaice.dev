namespace VersionControl.Git;

/// <summary>A resolved reference at the time of a lookup.</summary>
internal sealed record GitReference
{
    internal GitReference(string name, ObjectId? id, string? symbolicTarget = null, ObjectId? peeledId = null)
    {
        if (symbolicTarget == null && id == null) throw new InvalidDataException("Missing direct reference ID.");
        Name = name;
        Id = id;
        SymbolicTarget = symbolicTarget;
        PeeledId = peeledId;
    }

    /// <summary>Full reference name, or HEAD.</summary>
    public string Name { get; }

    /// <summary>Resolved object ID, or null for a dangling symbolic reference such as unborn HEAD.</summary>
    public ObjectId? Id { get; }

    /// <summary>First symbolic target name, if any.</summary>
    public string? SymbolicTarget { get; }

    /// <summary>Peeled ID recorded in reference storage, when present.</summary>
    public ObjectId? PeeledId { get; }

    /// <summary>The stored value for use as a conditional update's expected value.</summary>
    public GitReferenceValue Value => SymbolicTarget is { } target ? new(target) : new(Id!.Value);
}

internal readonly record struct RefName(string Value)
{
    internal bool IsPrivate => !Value.Contains('/') ||
        Value.StartsWith("refs/", StringComparison.Ordinal) && IsPrivateNamespace(Value.AsSpan(5));

    private static bool IsPrivateNamespace(ReadOnlySpan<char> tail) =>
        tail.StartsWith("worktree/", StringComparison.Ordinal) ||
        tail.StartsWith("bisect/", StringComparison.Ordinal) ||
        tail.StartsWith("rewritten/", StringComparison.Ordinal);

    internal static RefName FromStorage(string name)
    {
        if (!name.StartsWith("refs/", StringComparison.Ordinal) || !IsValid(name))
            throw new InvalidDataException("Invalid stored reference name.");
        return new RefName(name);
    }

    internal static bool IsValid(string name)
    {
        if (name.Length is 0 or > 4096 || name == "@" || name.EndsWith('.') ||
            name.Contains("..", StringComparison.Ordinal) || name.Contains("@{", StringComparison.Ordinal))
            return false;
        foreach (var c in name)
            if (c <= ' ' || c == '\u007f' || "~^:?*[\\".Contains(c))
                return false;
        foreach (var part in name.AsSpan().Split('/'))
        {
            var component = name.AsSpan()[part];
            if (component.IsEmpty || component[0] == '.' || component.EndsWith(".lock", StringComparison.Ordinal))
                return false;
        }
        return true;
    }
}
