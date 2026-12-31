using System.Text;

namespace VersionControl.Git;

/// <summary>A relative, slash-separated path of exact Git tree bytes, independent of the host filesystem.</summary>
internal readonly struct GitPath : IEquatable<GitPath>, IComparable<GitPath>
{
    internal const int Limit = 1024 * 1024;
    private static readonly UTF8Encoding Utf8 = new(false, true);
    private readonly ReadOnlyMemory<byte> _bytes;

    /// <summary>The raw bytes. These need not be valid UTF-8.</summary>
    public ReadOnlySpan<byte> Bytes => _bytes.Span;

    /// <summary>Encodes a relative Git path as UTF-8.</summary>
    public GitPath(string path) : this(Utf8.GetBytes(path).AsMemory()) { }

    /// <summary>Copies the supplied path bytes.</summary>
    public GitPath(ReadOnlySpan<byte> path) : this(path.ToArray().AsMemory()) { }

    private GitPath(ReadOnlyMemory<byte> path, bool validated = false)
    {
        CheckLength(path.Length);
        if (!validated)
        {
            foreach (var range in path.Span.Split((byte)'/'))
                if (!ValidName(path.Span[range]))
                    throw new ArgumentException("Expected a relative Git path without empty, dot or dot-dot components.", nameof(path));
        }
        _bytes = path;
    }

    private static bool ValidName(ReadOnlySpan<byte> name) => !name.IsEmpty &&
        !name.ContainsAny((byte)0, (byte)'/') && !name.SequenceEqual("."u8) && !name.SequenceEqual(".."u8);

    internal static GitPath EntryName(ReadOnlyMemory<byte> name) =>
        ValidName(name.Span) ? new GitPath(name, validated: true) : throw new InvalidDataException("Invalid Git tree entry name.");

    internal static GitPath FromPrefix(ReadOnlySpan<byte> prefix, GitPath name)
    {
        // Detach the returned path from the tree buffer and the mutable traversal prefix.
        byte[] path = [.. prefix, .. name.Bytes];
        return new GitPath(path.AsMemory(), validated: true);
    }

    internal GitPath FileName => new(_bytes[(Bytes.LastIndexOf((byte)'/') + 1)..], validated: true);

    internal static void CheckLength(int length)
    {
        if (length > Limit) throw new NotSupportedException("Repository path exceeds 1 MiB.");
    }

    /// <summary>Decodes the path as UTF-8, replacing invalid sequences for display.</summary>
    public override string ToString() => Encoding.UTF8.GetString(Bytes);
    /// <inheritdoc />
    public int CompareTo(GitPath other) => Bytes.SequenceCompareTo(other.Bytes);
    /// <inheritdoc />
    public bool Equals(GitPath other) => Bytes.SequenceEqual(other.Bytes);
    /// <inheritdoc />
    public override bool Equals(object? obj) => obj is GitPath path && Equals(path);
    /// <inheritdoc />
    public override int GetHashCode()
    {
        var hash = new HashCode();
        hash.AddBytes(Bytes);
        return hash.ToHashCode();
    }
    /// <summary>Compares raw path bytes.</summary>
    public static bool operator ==(GitPath left, GitPath right) => left.Equals(right);
    /// <summary>Compares raw path bytes.</summary>
    public static bool operator !=(GitPath left, GitPath right) => !left.Equals(right);
}
