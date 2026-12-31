using System.Text;

namespace VersionControl.Git;

internal sealed class GitConfigEdit
{
    private readonly string _text;
    private readonly List<Range> _assignments = [];
    private readonly List<Range> _sections = [];
    private readonly HashSet<GitConfigEntry> _removed = [];
    private readonly List<GitConfigEntry> _added = [];
    private readonly List<GitConfigEntry> _entries = [];
    internal IReadOnlyList<GitConfigEntry> Entries => _entries;

    internal GitConfigEdit(string path)
    {
        _text = MetadataFile.Read(path, GitConfigReader.Limit) ?? "";
        GitConfigReader.Parse(_text, _entries, _assignments, _sections);
    }

    internal void Remove(Func<GitConfigEntry, bool> matches)
    {
        foreach (var entry in Entries)
            if (matches(entry)) _removed.Add(entry);
    }

    internal void Add(GitConfigEntry entry) => _added.Add(entry);

    internal static void ValidateKey(string section, string? subsection, string name)
    {
        static bool Valid(char c) => char.IsAsciiLetterOrDigit(c) || c == '-';
        if (string.IsNullOrEmpty(section) || !section.All(Valid) || string.IsNullOrEmpty(name) ||
            !char.IsAsciiLetter(name[0]) || !name.All(Valid) || subsection.AsSpan().ContainsAny('\n', '\r', '\0'))
            throw new ArgumentException("Invalid Git configuration key.");
    }

    internal byte[] Encode()
    {
        var result = new StringBuilder(_text.Length);
        result.Append(_text.AsSpan(0, _sections.Count == 0 ? _text.Length : _sections[0].Start.Value));
        int i = 0;
        for (int section = 0; section < _sections.Count; section++)
        {
            var header = _sections[section];
            int start = header.Start.Value, original = result.Length;
            int end = section + 1 == _sections.Count ? _text.Length : _sections[section + 1].Start.Value;
            bool edited = false;
            for (; i < Entries.Count && _assignments[i].Start.Value < end; i++)
            {
                if (!_removed.Contains(Entries[i])) continue;
                var range = _assignments[i];
                result.Append(_text.AsSpan(start, range.Start.Value - start));
                if (result[^1] is not ('\n' or '\r')) result.Append('\n');
                start = range.End.Value;
                edited = true;
            }
            result.Append(_text.AsSpan(start, end - start));
            // Avoid accumulating empty sections on repeated replacements.
            int body = original + header.End.Value - header.Start.Value;
            if (edited && string.IsNullOrWhiteSpace(result.ToString(body, result.Length - body)))
                result.Length = original;
        }

        GitConfigEntry? previous = null;
        foreach (var entry in _added)
        {
            ValidateKey(entry.Section, entry.Subsection, entry.Name);
            if (entry.Section != previous?.Section || entry.Subsection != previous.Subsection)
            {
                if (result.Length > 0 && result[^1] != '\n') result.Append('\n');
                result.Append('[').Append(entry.Section);
                if (entry.Subsection != null) Quote(entry.Subsection, subsection: true);
                result.Append("]\n");
            }
            result.Append('\t').Append(entry.Name);
            if (entry.Value != null)
            {
                result.Append(" =");
                Quote(entry.Value, subsection: false);
            }
            result.Append('\n');
            if (result.Length > GitConfigReader.Limit) throw TooLarge();
            previous = entry;
        }

        string text = result.ToString();
        var utf8 = new UTF8Encoding(false, true);
        if (utf8.GetByteCount(text) > GitConfigReader.Limit) throw TooLarge();
        // In particular, a trailing line continuation in the old file must
        // never absorb a new setting or alter an unrelated value.
        var written = new List<GitConfigEntry>();
        GitConfigReader.Parse(text, written);
        if (!written.SequenceEqual(Entries.Where(e => !_removed.Contains(e)).Concat(_added)))
            throw new InvalidDataException("Configuration changes did not round-trip.");
        return utf8.GetBytes(text);

        void Quote(string value, bool subsection)
        {
            if (value.Length > GitConfigReader.Limit) throw TooLarge();
            result.Append(" \"");
            foreach (char c in value)
            {
                switch (c)
                {
                    case '"': case '\\': result.Append('\\').Append(c); break;
                    case '\n' when !subsection: result.Append("\\n"); break;
                    case '\t' when !subsection: result.Append("\\t"); break;
                    case '\b' when !subsection: result.Append("\\b"); break;
                    case '\0': case '\r': case '\n': throw new ArgumentException("Invalid configuration text.");
                    default: result.Append(c); break;
                }
            }
            result.Append('"');
        }

        static InvalidDataException TooLarge() => new("Configuration exceeds the supported size.");
    }
}
