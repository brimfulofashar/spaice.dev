using System.Globalization;
using System.Text;

namespace VersionControl.Git.Transfer;

internal enum Packet { Line, Flush, Delimiter, End }

/// <summary>Git's way of putting lines and data on a wire: four hex digits with the length, then that many bytes.</summary>
internal sealed class PacketReader(Stream from)
{
    public const int Limit = 65520;
    private readonly byte[] _buffer = new byte[Limit];
    private int _length;

    /// <summary>What the last packet held.</summary>
    public ReadOnlySpan<byte> Data => _buffer.AsSpan(0, _length);

    /// <summary>The same as a line of text.</summary>
    public string Text => Encoding.UTF8.GetString(Data).TrimEnd('\n');

    /// <returns>End when there is nothing more to read.</returns>
    public Packet Next()
    {
        _length = 0;
        var n = from.ReadAtLeast(_buffer.AsSpan(0, 4), 4, throwOnEndOfStream: false);
        if (n == 0) return Packet.End;
        if (n < 4 || !int.TryParse(Encoding.ASCII.GetString(_buffer, 0, 4), NumberStyles.AllowHexSpecifier, CultureInfo.InvariantCulture, out var size) || size is 3 or > Limit)
            throw new InvalidDataException("This is not an answer of a git server");
        if (size < 4) return size switch { 0 => Packet.Flush, 1 => Packet.Delimiter, _ => Packet.End };
        from.ReadExactly(_buffer.AsSpan(0, size - 4));
        _length = size - 4;
        return Packet.Line;
    }
}

internal sealed class PacketWriter(Stream to)
{
    public void Line(string text) => Data(Encoding.UTF8.GetBytes(text + "\n"));

    public void Data(ReadOnlySpan<byte> data, int band = 0)
    {
        Span<byte> head = stackalloc byte[5];
        Encoding.ASCII.GetBytes((data.Length + (band > 0 ? 5 : 4)).ToString("x4", CultureInfo.InvariantCulture), head);
        head[4] = (byte)band;
        to.Write(head[..(band > 0 ? 5 : 4)]);
        to.Write(data);
    }

    public void Flush() => to.Write("0000"u8);
    public void Delimiter() => to.Write("0001"u8);
}
