namespace VersionControl.Git;

internal sealed partial class GitStore
{
    /// <summary>Writes an uncompressed object payload. Returns its full ID.
    /// If supplied, the expected ID must match before publication.</summary>
    public ObjectId WriteObject(GitObjectKind kind, ReadOnlySpan<byte> content, ObjectId? expectedId = null,
        CancellationToken cancellationToken = default) =>
        _loose.Write(kind, content, null, content.Length, expectedId, cancellationToken);

    /// <summary>Reads exactly length bytes from the current stream position and writes a canonical loose object.
    /// The caller retains the stream. Cancellation is checked until publication.</summary>
    public ObjectId WriteObject(GitObjectKind kind, Stream content, long length, ObjectId? expectedId = null,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(content);
        if (!content.CanRead) throw new ArgumentException("Expected a readable stream.", nameof(content));
        ArgumentOutOfRangeException.ThrowIfNegative(length);
        return _loose.Write(kind, default, content, length, expectedId, cancellationToken);
    }
}
