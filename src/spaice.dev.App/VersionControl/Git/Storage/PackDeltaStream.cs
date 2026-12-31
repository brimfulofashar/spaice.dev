namespace VersionControl.Git;

// Feed the reconstructed bytes directly to the same length and hash verifier
// as whole objects. The caller owns both streams, including the seekable base.
internal sealed class PackDeltaStream : ReadOnlyStream
{
    private readonly Stream _basis;
    private readonly Stream _instructions;
    private readonly CancellationToken _token;
    private long _encodedRemaining;
    private long _remaining;
    private bool _copy;
    private int _pending;

    internal PackDeltaStream(Stream basis, Stream instructions, long encodedLength, CancellationToken token)
    {
        _basis = basis;
        _instructions = instructions;
        _encodedRemaining = encodedLength;
        _token = token;
        if (ReadSize() != basis.Length) throw new InvalidDataException("Incorrect delta base size.");
        Length = _remaining = ReadSize();
    }

    private int NextByte()
    {
        int value = _encodedRemaining-- > 0 ? _instructions.ReadByte() : -1;
        if (value < 0) throw new InvalidDataException("Truncated delta instruction.");
        return value;
    }

    private long ReadSize()
    {
        long size = 0;
        for (int shift = 0; shift < 63; shift += 7)
        {
            int value = NextByte();
            size |= (long)(value & 127) << shift;
            if (value < 128) return size;
        }
        throw new InvalidDataException("Overflow in delta size.");
    }

    // An omitted byte contributes zero without shifting higher bytes down.
    private long ReadMaskedBytes(int flags, int count)
    {
        long result = 0;
        for (int i = 0; i < count; i++)
            if ((flags & (1 << i)) != 0) result |= (long)NextByte() << (8 * i);
        return result;
    }

    private void StartInstruction()
    {
        int op = NextByte();
        _copy = (op & 128) != 0;
        if (_copy)
        {
            long offset = ReadMaskedBytes(op, 4);
            _pending = (int)ReadMaskedBytes(op >> 4, 3);
            if (_pending == 0) _pending = 65536;
            if (offset > _basis.Length - _pending)
                throw new InvalidDataException("Delta copy outside base object.");
            _basis.Position = offset;
        }
        else
        {
            if (op == 0 || op > _encodedRemaining) throw new InvalidDataException("Invalid delta insertion.");
            _pending = op;
            _encodedRemaining -= op;
        }
        if (_pending > _remaining) throw new InvalidDataException("Delta exceeds expected result size.");
    }

    public override int Read(Span<byte> buffer)
    {
        int total = 0;
        while (!buffer.IsEmpty && _remaining > 0)
        {
            _token.ThrowIfCancellationRequested();
            if (_pending == 0) StartInstruction();
            int count = Math.Min(_pending, buffer.Length);
            (_copy ? _basis : _instructions).ReadExactly(buffer[..count]);
            _pending -= count;
            _remaining -= count;
            buffer = buffer[count..];
            total += count;
        }
        if (_remaining == 0 && (_encodedRemaining != 0 || _instructions.ReadByte() != -1))
            throw new InvalidDataException("Trailing delta instructions.");
        return total;
    }

    public override long Length { get; }
    public override long Position { get => Length - _remaining; set => throw new NotSupportedException(); }
}
