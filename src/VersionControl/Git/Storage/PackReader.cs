using System.Buffers;
using Microsoft.Win32.SafeHandles;

namespace VersionControl.Git;

// One cursor's view of a pack. Offsets and size are stable for the lifetime
// of the open file, including when a repack unlinks its name.
internal sealed class PackReader : ReadOnlyStream
{
    internal const int SnapshotLimit = 64 * 1024;
    private const int DefaultWindow = 16 * 1024;
    private const int WalkWindow = 128 * 1024;
    private readonly SafeFileHandle? _file;
    private byte[] _buffer;
    private long _start;
    private int _count;
    private ushort _distantReads;
    private byte _nearbyReads;
    private bool _returned;

    internal PackReader(byte[] snapshot) : this(snapshot, 0, snapshot.Length) { }

    internal PackReader(byte[] snapshot, long start, long packLength)
    {
        _buffer = snapshot;
        _start = start;
        _count = snapshot.Length;
        Length = packLength;
    }

    // The caller owns the handle. Reads of nearby entries (including backwards
    // history walks) share a window without relying on FileStream seek behavior.
    internal PackReader(SafeFileHandle file, long length)
    {
        _file = file;
        Length = length;
        _buffer = ArrayPool<byte>.Shared.Rent(DefaultWindow);
    }

    internal ReadOnlySpan<byte> Peek(int count, bool grow = false)
    {
        if (count > _buffer.Length && !grow) return default;
        if (Position < _start || Position - _start > _count - count)
            Fill(count);
        return _buffer.AsSpan((int)(Position - _start), count);
    }

    internal bool Matches(long start, ReadOnlySpan<byte> bytes, CancellationToken token)
    {
        Position = start;
        while (!bytes.IsEmpty)
        {
            token.ThrowIfCancellationRequested();
            int n = Math.Min(bytes.Length, _buffer.Length);
            if (!Peek(n).SequenceEqual(bytes[..n])) return false;
            Position += n;
            bytes = bytes[n..];
        }
        return true;
    }

    // Independent reads do not need a window of neighboring objects.
    // Walkers still benefit from reading ahead in both directions.
    internal void PrefetchEntry(long length)
    {
        if (length > 0 && length <= _buffer.Length && Length > _buffer.Length)
            Fill((int)length, exact: true);
    }

    private bool Nearby(long position) =>
        position >= _start - 4096 && position - _start <= _count + 4096;

    // Valid only until the next refill. Leave the stream position alone.
    internal ReadOnlySpan<byte> BufferedEntry(long start, long end)
    {
        if (start < _start || end <= start || end - _start > _count) return default;
        return _buffer.AsSpan((int)(start - _start), (int)(end - start));
    }

    // The ancestry walk knows the full extent of the entry. Fetch the
    // header and compressed bytes in one read when they fit the window.
    internal void SeekCommit(long start, long end)
    {
        Position = start;
        if (_file != null && end > start && end - start <= _buffer.Length &&
            (start < _start || end - _start > _count))
            Fill((int)(end - start), ancestry: true);
    }

    private void Fill(int count, bool exact = false, bool ancestry = false)
    {
        if (_file is null || Position < 0 || count > Length - Position)
            throw new EndOfStreamException();
        // Header and trailer checks always precede a seek. Avoid pulling
        // in a full window at either edge just to validate the pack.
        exact |= Length > _buffer.Length && (Position == 0 || count == Length - Position);
        int window = Math.Max(DefaultWindow, count);
        int behind = (window - count) / 2;
        if (ancestry && Nearby(Position))
        {
            // Read further ahead only after a sustained walk in this window.
            // Leave up to 2 KiB on the other side for short branches.
            _distantReads = 0;
            if (_nearbyReads < 8) _nearbyReads++;
            if (_nearbyReads == 8 && Length > WalkWindow) window = WalkWindow;
            int room = window - count;
            int margin = Math.Min(room / 8, 2048);
            behind = Position < _start ? room - margin : margin;
        }
        else
        {
            _nearbyReads = 0;
            // Scattered commits can cost one system call apiece. For a
            // small pack, read the whole file after 32 distant refills
            // plus one per 32 KiB of pack.
            if (ancestry && Length <= 4 * 1024 * 1024 && ++_distantReads == 32 + Length / 32768)
            {
                window = (int)Length;
                behind = (int)Position;
            }
            else if (ancestry) exact = true;
        }
        if (window > _buffer.Length) Grow(window);
        _start = exact ? Position : Math.Max(0, Position - behind);
        int size = exact ? count : (int)Math.Min(Length - _start, window);
        _count = 0;
        _file.ReadExactly(_buffer.AsSpan(0, size), _start);
        _count = size;
    }

    private void Grow(int length)
    {
        var next = ArrayPool<byte>.Shared.Rent(length);
        ArrayPool<byte>.Shared.Return(_buffer);
        _buffer = next;
    }

    public override int ReadByte()
    {
        if (Position >= Length) return -1;
        int value = Peek(1)[0];
        Position++;
        return value;
    }

    public override int Read(Span<byte> buffer)
    {
        if (Position >= Length) return 0;
        int count = (int)Math.Min(Length - Position, Math.Min(_buffer.Length, buffer.Length));
        Peek(count).CopyTo(buffer);
        Position += count;
        return count;
    }

    protected override void Dispose(bool disposing)
    {
        if (disposing && !_returned && _file is not null)
        {
            ArrayPool<byte>.Shared.Return(_buffer);
            _returned = true;
        }
        base.Dispose(disposing);
    }

    public override long Length { get; }
    public override long Position { get; set; }
    public override bool CanSeek => true;
}
