using System.Buffers.Text;
using System.Runtime.CompilerServices;
using System.Text;

namespace VersionControl.Git;

/// <summary>A Git identity and the time recorded with it, including its original UTC offset.</summary>
internal sealed record GitIdentity(string Name, string Email, DateTimeOffset When)
{
    internal string Format()
    {
        if (string.IsNullOrWhiteSpace(Name) || string.IsNullOrWhiteSpace(Email) ||
            Name.AsSpan().ContainsAny("<>\0\n\r\t") || Email.AsSpan().ContainsAny("<>\0\n\r\t") ||
            Name != Name.Trim() || Email != Email.Trim() || When.ToUnixTimeSeconds() < 0)
            throw new ArgumentException("Invalid Git identity.");
        int minutes = (int)When.Offset.TotalMinutes;
        string zone = FormattableString.Invariant($"{(minutes < 0 ? '-' : '+')}{Math.Abs(minutes) / 60:D2}{Math.Abs(minutes) % 60:D2}");
        return FormattableString.Invariant($"{Name} <{Email}> {When.ToUnixTimeSeconds()} {zone}");
    }

    internal static GitIdentity Parse(ReadOnlySpan<byte> value)
    {
        var time = ReadTime(value, out int open, out int close);
        long seconds = ParseTime(time, out int offset);
        var when = Timestamp(seconds, offset);
        return new GitIdentity(Encoding.UTF8.GetString(value[..open].TrimEnd((byte)' ')),
            Encoding.UTF8.GetString(value[(open + 1)..close]), when);
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static ReadOnlySpan<byte> ReadTime(ReadOnlySpan<byte> value, out int open, out int close)
    {
        open = value.IndexOf((byte)'<');
        close = value.IndexOf((byte)'>');
        if (open < 0 || close <= open || !value[(close + 1)..].StartsWith(" "u8))
            throw new InvalidDataException("Malformed Git identity.");

        return value[(close + 2)..];
    }

    private static long ParseTime(ReadOnlySpan<byte> time, out int offset)
    {
        if (!Utf8Parser.TryParse(time, out long seconds, out int end) ||
            time.Length - end != 6 || time[end] != ' ' || time[end + 1] is not ((byte)'+' or (byte)'-') ||
            time[(end + 2)..].IndexOfAnyExceptInRange((byte)'0', (byte)'9') >= 0)
            throw new InvalidDataException("Malformed Git timestamp.");
        int hours = (time[^4] - '0') * 10 + time[^3] - '0';
        int minutes = (time[^2] - '0') * 10 + time[^1] - '0';
        if (minutes > 59 || hours * 60 + minutes > 14 * 60)
            throw new InvalidDataException("Invalid Git time zone.");
        offset = (time[end + 1] == '-' ? -1 : 1) * (hours * 60 + minutes);
        return seconds;
    }

    private static DateTimeOffset Timestamp(long seconds, int offset)
    {
        try
        {
            return DateTimeOffset.FromUnixTimeSeconds(seconds).ToOffset(TimeSpan.FromMinutes(offset));
        }
        catch (ArgumentOutOfRangeException e)
        {
            throw new InvalidDataException("Git timestamp outside supported range.", e);
        }
    }
}

/// <summary>Commit metadata. Parent IDs remain in their original order, even at a shallow boundary.</summary>
internal sealed class GitCommit
{
    /// <summary>The commit object ID.</summary>
    public ObjectId Id { get; }
    /// <summary>The root tree ID.</summary>
    public ObjectId TreeId { get; }
    /// <summary>The ordered parent IDs.</summary>
    public IReadOnlyList<ObjectId> Parents { get; }
    private readonly ObjectId[] _parents;

    // Include original bytes, decoded identities and the parent list.
    internal int CacheCost { get; }

    /// <summary>The original author.</summary>
    public GitIdentity Author { get; }
    /// <summary>The committer.</summary>
    public GitIdentity Committer { get; }

    internal GitCommit(ObjectId id, byte[] bytes)
    {
        Id = id;
        CacheCost = 512 + 3 * bytes.Length;
        var header = new GitHeaders(bytes);
        TreeId = ObjectId.FromHeader(header.TakeId("tree "u8, id.Format.ByteLength() * 2), id.Format);
        _parents = ReadParents(ref header, id.Format);
        Parents = Array.AsReadOnly(_parents);
        var author = header.Require("author "u8);
        var committer = header.Require("committer "u8);
        Author = GitIdentity.Parse(author);
        Committer = committer.SequenceEqual(author) ? Author : GitIdentity.Parse(committer);
        while (!header.AtMessage)
            header.SkipExtra();
    }

    private static ObjectId[] ReadParents(ref GitHeaders header, GitObjectFormat format)
    {
        int width = format.ByteLength() * 2;
        var parent = header.TakeId("parent "u8, width);
        if (parent.IsEmpty) return [];
        var first = ObjectId.FromHeader(parent, format);
        parent = header.TakeId("parent "u8, width);
        if (parent.IsEmpty) return [first];
        var second = ObjectId.FromHeader(parent, format);
        parent = header.TakeId("parent "u8, width);
        if (parent.IsEmpty) return [first, second];
        var parents = new List<ObjectId> { first, second };
        do
        {
            parents.Add(ObjectId.FromHeader(parent, format));
            parent = header.TakeId("parent "u8, width);
        } while (!parent.IsEmpty);
        return parents.ToArray();
    }
}

/// <summary>An annotated tag. Lightweight tags are ordinary refs.</summary>
internal sealed class GitTag
{
    /// <summary>The tag object ID.</summary>
    public ObjectId Id { get; }
    /// <summary>The immediate target, which may be another tag.</summary>
    public ObjectId TargetId { get; }
    /// <summary>The target's declared type.</summary>
    public GitObjectKind TargetKind { get; }
    /// <summary>The name recorded inside the tag object.</summary>
    public string Name { get; }
    /// <summary>The tagger, when present.</summary>
    public GitIdentity? Tagger { get; }

    internal GitTag(ObjectId id, byte[] bytes)
    {
        Id = id;
        var header = new GitHeaders(bytes);
        TargetId = ObjectId.FromHeader(header.Require("object "u8), id.Format);
        TargetKind = GitObject.ParseKind(header.Require("type "u8));
        Name = Encoding.UTF8.GetString(header.Require("tag "u8));
        if (Name.Length == 0) throw new InvalidDataException("Missing annotated tag name.");
        if (header.Take("tagger "u8, out var tagger))
            Tagger = GitIdentity.Parse(tagger);
        while (!header.AtMessage)
            header.SkipExtra();
    }
}

internal ref struct GitHeaders(ReadOnlySpan<byte> bytes)
{
    private int _offset;
    private readonly ReadOnlySpan<byte> _bytes = bytes;
    private readonly ReadOnlySpan<byte> Remaining => _bytes[_offset..];
    internal readonly bool AtMessage => Remaining.StartsWith("\n"u8);

    // ID headers have a fixed width. The caller checks every hex
    // digit, which also rejects embedded NULs and line breaks.
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    internal ReadOnlySpan<byte> TakeId(ReadOnlySpan<byte> prefix, int width)
    {
        var line = Remaining;
        if (!line.StartsWith(prefix)) return default;
        int end = prefix.Length + width;
        if (line.Length <= end || line[end] != (byte)'\n')
            throw new InvalidDataException("Invalid object ID header.");
        _offset += end + 1;
        return line[prefix.Length..end];
    }

    internal ReadOnlySpan<byte> Require(ReadOnlySpan<byte> prefix) =>
        Take(prefix, out var value) ? value : throw new InvalidDataException("Missing required Git header.");

    internal bool Take(ReadOnlySpan<byte> prefix, out ReadOnlySpan<byte> value)
    {
        if (Remaining.StartsWith(prefix))
        {
            value = Line()[prefix.Length..];
            return true;
        }

        value = default;
        return false;
    }

    internal void SkipExtra()
    {
        var line = Line();
        if (line.IndexOf((byte)' ') <= 0 ||
            line.StartsWith("tree "u8) || line.StartsWith("parent "u8) ||
            line.StartsWith("author "u8) || line.StartsWith("committer "u8) ||
            line.StartsWith("object "u8) || line.StartsWith("type "u8) ||
            line.StartsWith("tag "u8) || line.StartsWith("tagger "u8))
            throw new InvalidDataException("Malformed or duplicate Git header.");
        while (Remaining.StartsWith(" "u8)) Line();
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private ReadOnlySpan<byte> Line()
    {
        var rest = Remaining;
        int length = rest.IndexOfAny((byte)'\n', (byte)0);
        if (length < 0 || rest[length] == 0)
            throw new InvalidDataException("Invalid or unterminated Git header.");
        _offset += length + 1;
        return rest[..length];
    }
}
