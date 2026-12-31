using System.Text;

namespace VersionControl.Git;

internal static class GitConfigReader
{
    internal const int Limit = 4 * 1024 * 1024;

    /// <summary>The settings in a file of a repository; none when it is not there. Files that it includes are not read.</summary>
    internal static List<GitConfigEntry> Read(string path)
    {
        var entries = new List<GitConfigEntry>();
        if (MetadataFile.Read(path, Limit) is { } text) Parse(text, entries);
        return entries;
    }

    private sealed class Lines : StringReader
    {
        private readonly string _text;
        internal Lines(string text) : base(text) => _text = text;

        internal int Position { get; private set; }

        public override string? ReadLine()
        {
            string? line = base.ReadLine();
            if (line == null) return null;
            int end = Position + line.Length;
            if (end < _text.Length && _text[end] == '\r') end++;
            if (end < _text.Length && _text[end] == '\n') end++;
            Position = end;
            return line;
        }
    }

    /// <summary>Adds the settings in a text to a list, which after an error holds those before it.</summary>
    /// <param name="assignments">Gets where the complete assignments are, including continuation lines.</param>
    /// <param name="sections">Gets where the section headers are, without a first setting on the same line.</param>
    internal static void Parse(string text, List<GitConfigEntry> entries, List<Range>? assignments = null, List<Range>? sections = null)
    {
        var trimmed = text.TrimStart('\uFEFF');
        int bom = text.Length - trimmed.Length;
        var lines = assignments == null ? null : new Lines(trimmed);
        using var reader = lines ?? new StringReader(trimmed);
        string? section = null, subsection = null;
        while (true)
        {
            int start = bom + (lines?.Position ?? 0);
            if (reader.ReadLine() is not { } line) break;
            var rest = TrimIndent(line.AsSpan());
            if (rest.StartsWith("["))
            {
                rest = TrimIndent(ReadSection(rest[1..], out section, out subsection));
                sections?.Add(start..(start + line.Length - rest.Length));
                start += line.Length - rest.Length;
            }
            if (rest.IsEmpty || rest[0] is '#' or ';')
                continue;
            if (section is null || !char.IsAsciiLetter(rest[0]))
                throw new InvalidDataException("Expected a Git configuration setting.");

            var length = 1;
            while (length < rest.Length && IsNameCharacter(rest[length]))
                length++;
            var name = rest[..length].ToString().ToLowerInvariant();
            rest = TrimIndent(rest[length..]);
            string? value = null;
            if (!rest.IsEmpty && rest[0] is not ('#' or ';'))
            {
                if (rest[0] != '=')
                    throw new InvalidDataException("Expected an equals sign in configuration.");
                value = ReadValue(TrimIndent(rest[1..]), reader);
            }

            entries.Add(new GitConfigEntry(section, subsection, name, value));
            assignments?.Add(start..(bom + lines!.Position));
        }
    }

    private static bool IsNameCharacter(char c) => char.IsAsciiLetterOrDigit(c) || c == '-';

    private static ReadOnlySpan<char> TrimIndent(ReadOnlySpan<char> text) => text.TrimStart(" \t");

    private static ReadOnlySpan<char> ReadSection(
        ReadOnlySpan<char> text, out string section, out string? subsection)
    {
        var i = 0;
        while (i < text.Length && (IsNameCharacter(text[i]) || text[i] == '.'))
            i++;
        if (i == 0)
            throw new InvalidDataException("Missing configuration section name.");
        section = text[..i].ToString().ToLowerInvariant();
        subsection = null;
        if (i < text.Length && text[i] is ' ' or '\t')
        {
            text = TrimIndent(text[i..]);
            if (text.IsEmpty || text[0] != '"')
                throw new InvalidDataException("Expected a quoted configuration subsection.");
            var name = new StringBuilder();
            i = 1;
            while (i < text.Length && text[i] != '"')
            {
                if (text[i] == '\\' && ++i == text.Length)
                    throw new InvalidDataException("Invalid escape in configuration subsection.");
                name.Append(text[i++]);
            }
            i++;
            subsection = name.ToString();
        }
        else if (section.IndexOf('.') is var dot && dot >= 0)
        {
            // The deprecated [section.subsection] form folds both names to lower case.
            subsection = section[(dot + 1)..];
            section = section[..dot];
        }
        if (i >= text.Length || text[i] != ']')
            throw new InvalidDataException("Unterminated configuration section.");
        return text[(i + 1)..];
    }

    private static string ReadValue(ReadOnlySpan<char> line, StringReader reader)
    {
        var result = new StringBuilder();
        var quoted = false;
        var length = 0;
        for (var i = 0; i < line.Length; i++)
        {
            var c = line[i];
            if (c == '"')
            {
                quoted = !quoted;
                length = result.Length;
                continue;
            }
            if (!quoted && c is '#' or ';')
                break;
            if (c == '\\')
            {
                if (++i == line.Length)
                {
                    line = reader.ReadLine().AsSpan();
                    i = -1;
                    continue;
                }
                c = line[i] switch
                {
                    'n' => '\n',
                    't' => '\t',
                    'b' => '\b',
                    '\\' => '\\',
                    '"' => '"',
                    _ => throw new InvalidDataException("Invalid configuration escape.")
                };
            }
            else if (!quoted && c is ' ' or '\t')
            {
                result.Append(c);
                continue;
            }
            result.Append(c);
            length = result.Length;
        }
        if (quoted)
            throw new InvalidDataException("Unterminated quoted configuration value.");
        return result.ToString(0, length);
    }
}
