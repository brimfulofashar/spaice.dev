namespace VersionControl.Git;

/// <summary>A direct ID or the first target of a symbolic reference, without dereferencing it.</summary>
internal sealed record GitReferenceValue
{
    /// <summary>The direct ID when the reference is not symbolic.</summary>
    public ObjectId? Id { get; }

    /// <summary>Full symbolic target name, if any.</summary>
    public string? SymbolicTarget { get; }

    /// <summary>Constructs a direct value.</summary>
    public GitReferenceValue(ObjectId id)
    {
        if (id.Format is not (GitObjectFormat.Sha1 or GitObjectFormat.Sha256))
            throw new ArgumentException("Expected a complete object ID.", nameof(id));
        Id = id;
    }

    /// <summary>Constructs a symbolic value from a full ref name.</summary>
    public GitReferenceValue(string symbolicTarget)
    {
        ArgumentException.ThrowIfNullOrEmpty(symbolicTarget);
        if (!symbolicTarget.StartsWith("refs/", StringComparison.Ordinal) || !RefName.IsValid(symbolicTarget))
            throw new ArgumentException("Invalid symbolic target.", nameof(symbolicTarget));
        SymbolicTarget = symbolicTarget;
    }
}

/// <summary>One conditional change. A symbolic name is updated directly, without dereferencing it.</summary>
/// <param name="Name">Full ref name or HEAD.</param>
/// <param name="Expected">The current value, or null to require absence.</param>
/// <param name="Value">The replacement, or null to delete the reference.</param>
internal sealed record GitReferenceUpdate(string Name, GitReferenceValue? Expected, GitReferenceValue? Value);

/// <summary>A conditional reference update found an unexpected value.</summary>
internal sealed class GitReferenceConflictException : InvalidOperationException
{
    internal GitReferenceConflictException(string name) : base("A reference no longer has the expected value.") =>
        Name = name;

    /// <summary>The name that failed its precondition.</summary>
    public string Name { get; }
}
