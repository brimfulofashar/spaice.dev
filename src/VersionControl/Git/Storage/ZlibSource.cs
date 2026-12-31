namespace VersionControl.Git;

/// <summary>Require one complete zlib stream within an exact byte range. The caller owns the input.</summary>
internal sealed class ZlibSource(Stream input, long length) : ReadOnlyStream
{
    private long _remaining = length;

    public override int Read(Span<byte> buffer)
    {
        if (buffer.IsEmpty) return 0;
        // ZLibStream can accept a short checksum if its input reports EOF. It can also
        // read ahead, so deliver the very last byte separately to expose trailing data.
        if (_remaining <= 0) throw new InvalidDataException("Incomplete zlib stream.");
        int count = (int)Math.Min(buffer.Length, _remaining > 1 ? _remaining - 1 : 1);
        int read = input.Read(buffer[..count]);
        if (read == 0) throw new InvalidDataException("Truncated compressed data.");
        _remaining -= read;
        return read;
    }

    internal void EnsureConsumed()
    {
        if (_remaining != 0) throw new InvalidDataException("Trailing data after zlib stream.");
    }
}

// Read a single member whose compressed extent is not known in advance.
// Limit reads to one byte when the caller needs the exact end position.
internal sealed class ZlibMemberInput(Stream input, long end, int limit = 8192) : ReadOnlyStream
{
    internal long LastRead { get; private set; }

    public override bool CanSeek => input.CanSeek;
    public override long Length => end;
    public override long Position { get => input.Position; set => input.Position = value; }

    public override int Read(Span<byte> buffer)
    {
        if (buffer.IsEmpty) return 0;
        LastRead = input.Position;
        int count = (int)Math.Min(end - LastRead, Math.Min(limit, buffer.Length));
        if (count <= 0) throw new EndOfStreamException();
        int n = input.Read(buffer[..count]);
        return n > 0 ? n : throw new EndOfStreamException();
    }
}
