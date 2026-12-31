namespace VersionControl.Git;

internal sealed partial class RefStore
{
    // SHA-256 names use 24 extra hex digits per object. Give both formats
    // the same allowance for ref names, with an absolute 11 MiB ceiling.
    internal static bool CacheableTable(GitObjectFormat format, int bytes, int entries) =>
        entries <= 131072 && bytes <= 8 * 1024 * 1024 + (format == GitObjectFormat.Sha256 ? 24 * entries : 0);

    private sealed partial class PackedTable
    {
        private static readonly System.Buffers.SearchValues<byte> SimpleName =
            System.Buffers.SearchValues.Create("abcdefghijklmnopqrstuvwxyzABCDEFGHIJKLMNOPQRSTUVWXYZ0123456789-_/"u8);

        // Only defer decoding when every record can be searched in byte order.
        // The general parser handles comments, unsorted files, replacements
        // and names too long for the binary search key.
        private static bool ValidateSorted(ReadOnlySpan<byte> table, int start, GitObjectFormat format, out int count)
        {
            count = 0;
            if (!System.Text.Ascii.IsValid(table[..start]) || table[..start].Contains((byte)0)) return false;
            int width = 2 * format.ByteLength();
            ReadOnlySpan<byte> previous = default;
            var remaining = table[start..];
            while (!remaining.IsEmpty)
            {
                int end = remaining.IndexOf((byte)'\n');
                if (end < 0) return false;
                var line = remaining[..end].TrimEnd((byte)'\r');
                remaining = remaining[(end + 1)..];
                if (line.Length <= width || line[0] == '#' || line[width] != ' ') return false;
                ObjectId.ValidateHeader(line[..width], format);
                var name = line[(width + 1)..];
                if (name.Length > 512 || name.SequenceCompareTo(previous) <= 0) return false;
                if (name.StartsWith("refs/replace/"u8)) return false;
                bool common = name.StartsWith("refs/remotes/"u8) || name.StartsWith("refs/heads/"u8) ||
                    name.StartsWith("refs/tags/"u8);
                if (common && !name.ContainsAnyExcept(SimpleName))
                {
                    if (name[^1] == '/' || name.IndexOf("//"u8) >= 0) return false;
                }
                else if (RefName.FromStorage(MetadataFile.Decode(name)).IsPrivate) return false;
                previous = name;
                count++;
                if (!remaining.IsEmpty && remaining[0] == '^')
                {
                    end = remaining.IndexOf((byte)'\n');
                    if (end < 1) return false;
                    ObjectId.ValidateHeader(remaining[1..end].TrimEnd((byte)'\r'), format);
                    remaining = remaining[(end + 1)..];
                }
            }
            return CacheableTable(format, table.Length, count);
        }
    }
}
