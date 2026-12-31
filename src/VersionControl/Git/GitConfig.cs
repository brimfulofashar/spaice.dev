using System.Text;

namespace VersionControl.Git;

/// <summary>One line of a file with git's settings.</summary>
/// <param name="Within">The part in quotes: the address in [url "https://example.org/"].</param>
internal readonly record struct GitSetting(string Section, string? Within, string Name, string Value)
{
    /// <summary>Reads a file as git does, without the files that it includes.</summary>
    public static List<GitSetting> In(IReadOnlyList<string> lines)
    {
        var found = new List<GitSetting>();
        var (section, within) = ("", (string?)null);
        for (var i = 0; i < lines.Count; i++)
        {
            var line = lines[i].Trim();
            if (line.StartsWith('['))
            {
                var quote = line.IndexOf('"');
                var close = line.IndexOf(']', quote >= 0 && line.LastIndexOf('"') is var last && last > quote ? last : 0);
                if (close < 0) continue;
                var head = line[1..close];
                quote = head.IndexOf('"');
                (section, within) = (quote < 0 ? head : head[..quote], quote < 0 ? null : Plain(head[quote..]));
                section = section.Trim().ToLowerInvariant();
                line = line[(close + 1)..].Trim();
            }
            if (line.Length == 0 || line[0] is '#' or ';') continue;
            while (line.EndsWith('\\') && !line.EndsWith("\\\\", StringComparison.Ordinal) && i + 1 < lines.Count) line = line[..^1] + lines[++i];
            var at = line.IndexOf('=');
            found.Add(new(section, within, (at < 0 ? line : line[..at]).Trim().ToLowerInvariant(), at < 0 ? "true" : Plain(line[(at + 1)..].Trim())));
        }
        return found;
    }

    /// <summary>Without quotes, and up to a remark.</summary>
    private static string Plain(string text)
    {
        var (plain, quoted, keep) = (new StringBuilder(), false, 0);
        for (var i = 0; i < text.Length; i++)
        {
            var c = text[i];
            if (c == '"') { quoted = !quoted; keep = plain.Length; continue; }
            if (!quoted && c is '#' or ';') break;
            if (c == '\\' && i + 1 < text.Length) c = text[++i] switch { 'n' => '\n', 't' => '\t', var x => x };
            plain.Append(c);
            if (quoted || !char.IsWhiteSpace(c)) keep = plain.Length;
        }
        return plain.ToString(0, keep);
    }
}
