using System.Text;

namespace VersionControl.Git;

// Ordinary stars stop at a separator. A whole component of two or more stars can consume
// any number of directories and trailing /** requires a descendant.
internal sealed class WorktreePattern
{
    private readonly byte[][] _parts;
    private readonly bool _basename;
    private readonly bool _directory;
    private readonly bool _ignoreCase;

    internal WorktreePattern(string pattern, bool ignoreCase)
    {
        _ignoreCase = ignoreCase;
        _directory = pattern.EndsWith('/');
        if (_directory) pattern = pattern[..^1];
        _basename = !pattern.Contains('/');
        if (pattern.StartsWith('/')) pattern = pattern[1..];
        _parts = _basename ? [Encoding.UTF8.GetBytes(pattern)] : ByteGlob.PathComponents(pattern);
    }

    internal bool Matches(ReadOnlySpan<char> path, bool directory, CancellationToken token)
    {
        if (_directory && !directory) return false;
        if (_basename) path = path[(path.LastIndexOf('/') + 1)..];
        int length = Encoding.UTF8.GetByteCount(path);
        Span<byte> bytes = length <= 256 ? stackalloc byte[length] : new byte[length];
        Encoding.UTF8.GetBytes(path, bytes);
        if (_basename) return ByteGlob.Matches(bytes, _parts[0], token, _ignoreCase);

        int p = 0, n = 0, star = -1, restart = 0;
        while (n < bytes.Length)
        {
            token.ThrowIfCancellationRequested();
            if (p < _parts.Length && _parts[p].AsSpan().SequenceEqual("**"u8))
            {
                if (++p == _parts.Length) return true;
                star = p;
                restart = n;
                continue;
            }
            int end = End(bytes, n);
            if (p < _parts.Length && ByteGlob.Matches(bytes[n..end], _parts[p], token, _ignoreCase))
            {
                n = end + 1;
                p++;
            }
            else if (star >= 0)
            {
                p = star;
                n = restart = End(bytes, restart) + 1;
            }
            else return false;
        }
        return p == _parts.Length;

        static int End(ReadOnlySpan<byte> path, int start)
        {
            int slash = path[start..].IndexOf((byte)'/');
            return slash < 0 ? path.Length : start + slash;
        }
    }
}
