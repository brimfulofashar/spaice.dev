using System.Buffers.Text;
using System.IO.Compression;

namespace VersionControl.Git;

internal sealed partial class LooseStore(string objectsDirectory, GitObjectFormat format)
{
    // A hint only. In loose runs, open directly. After a miss, use a
    // metadata probe to avoid repeated exceptions for packed objects.
    private volatile bool _probe = true;

    private string ObjectPath(ObjectId id)
    {
        string hex = id.ToString();
        return Path.Combine(objectsDirectory, hex[..2], hex[2..]);
    }

    internal bool Contains(ObjectId id) => File.Exists(ObjectPath(id));

    internal GitObject? TryRead(ObjectId id, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        FileStream file;
        try
        {
            var path = ObjectPath(id);
            if (_probe && new FileInfo(path).Attributes == (FileAttributes)(-1)) return null;
            file = new FileStream(RepositoryFile.OpenRead(path), FileAccess.Read);
            _probe = false;
        }
        catch (Exception ex) when (ex is FileNotFoundException or DirectoryNotFoundException)
        {
            _probe = true;
            return null;
        }

        using (file)
        using (var source = new ZlibSource(file, file.Length))
        using (var zlib = new ZLibStream(source, CompressionMode.Decompress))
        {
            var (kind, length) = ReadHeader(zlib);
            var result = GitObject.ReadVerified(id, kind, length, zlib, cancellationToken);
            try
            {
                source.EnsureConsumed();
                return result;
            }
            catch
            {
                result.Dispose();
                throw;
            }
        }
    }

    // Only the first fan-out directory can match a validated prefix of four or more hex digits.
    internal IEnumerable<ObjectId> Find(string prefix, CancellationToken cancellationToken)
    {
        string fanout = prefix[..2];
        string directory = Path.Combine(objectsDirectory, fanout);
        IEnumerable<string> names;
        try
        {
            names = Directory.EnumerateFiles(directory);
        }
        catch (DirectoryNotFoundException)
        {
            yield break;
        }

        foreach (string file in names)
        {
            cancellationToken.ThrowIfCancellationRequested();
            string name = Path.GetFileName(file);
            if (name.Length + 2 == format.ByteLength() * 2 &&
                name.AsSpan().StartsWith(prefix.AsSpan(2), StringComparison.Ordinal) &&
                ObjectId.TryParse(fanout + name, out var id))
                yield return id;
        }
    }

    private static (GitObjectKind Kind, long Length) ReadHeader(Stream zlib)
    {
        Span<byte> header = stackalloc byte[27]; // "commit ", at most 19 digits and NUL
        for (int i = 0; i < header.Length; i++)
        {
            int value = zlib.ReadByte();
            if (value < 0) break;
            if (value == 0)
            {
                int space = header[..i].IndexOf((byte)' ');
                if (space <= 0) break;
                ReadOnlySpan<byte> size = header[(space + 1)..i];
                if (size.IsEmpty || size[0] is < (byte)'0' or > (byte)'9' ||
                    size.Length > 1 && size[0] == '0' ||
                    !Utf8Parser.TryParse(size, out long length, out int consumed) || consumed != size.Length)
                    break;
                return (GitObject.ParseKind(header[..space]), length);
            }
            header[i] = (byte)value;
        }
        throw new InvalidDataException("Invalid loose object header.");
    }
}
