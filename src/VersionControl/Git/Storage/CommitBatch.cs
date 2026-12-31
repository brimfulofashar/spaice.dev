using System.Buffers;
using System.Runtime.CompilerServices;
using System.Runtime.Intrinsics.X86;

namespace VersionControl.Git;

// Check small excluded commits sixteen at a time on the calling thread.
internal ref struct CommitBatch
{
    private const int Width = Sha1Batch.Width;
    private const int TinyStride = 5 * 64;
    private const int ShortStride = 8 * 64;
    private const int MediumStride = 16 * 64;
    private const int LongStride = 36 * 64;

    [InlineArray(Width * TinyStride)]
    private struct Buffer { private byte _first; }

    // One long message extends every lane. Keep up to five blocks
    // on the stack and rent a single buffer for longer batches only
    // when a commit needs it. Each group has a fixed slice of its own.
    private Buffer _buffer;
    private byte[]? _large;
    private Sha1Batch _tiny, _short, _medium, _long;

    private Span<byte> ShortBuffer => _large.AsSpan(0, Width * ShortStride);
    private Span<byte> MediumBuffer => _large.AsSpan(Width * ShortStride, Width * MediumStride);
    private Span<byte> LongBuffer => _large.AsSpan(Width * (ShortStride + MediumStride), Width * LongStride);

    internal void Add(ObjectId id, scoped ReadOnlySpan<byte> payload)
    {
        // Reserve 9 bytes for padding and 11 or 12 bytes for the header.
        if (!Avx2.IsSupported || !Ssse3.IsSupported || id.Format != GitObjectFormat.Sha1 || payload.Length > LongStride - 21)
            GitObject.VerifyPayload(id, GitObjectKind.Commit, payload);
        else if (payload.Length <= TinyStride - 20)
            _tiny.Add(id, payload, _buffer);
        else
            AddLarge(id, payload);
    }

    private void AddLarge(ObjectId id, scoped ReadOnlySpan<byte> payload)
    {
        _large ??= ArrayPool<byte>.Shared.Rent(Width * (ShortStride + MediumStride + LongStride));
        if (payload.Length <= ShortStride - 20)
            _short.Add(id, payload, ShortBuffer);
        else if (payload.Length <= MediumStride - 21)
            _medium.Add(id, payload, MediumBuffer);
        else
            _long.Add(id, payload, LongBuffer);
    }

    internal void Flush()
    {
        _tiny.Flush(_buffer);
        if (_large is not null)
        {
            _short.Flush(ShortBuffer);
            _medium.Flush(MediumBuffer);
            _long.Flush(LongBuffer);
        }
    }

    public void Dispose()
    {
        if (_large is not null) ArrayPool<byte>.Shared.Return(_large);
        _large = null;
    }
}
