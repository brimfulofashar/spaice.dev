using System.Buffers;

namespace VersionControl.Git;

internal enum MergeDriver { Text, Binary, Union }

// Resolve built-in attributes from the working tree or index, in directory
// order. Never invoke filters or interpreters named by repository data.
internal sealed class WorktreeAttributes
{
    private enum Text { Default, On, Off, Auto }
    private enum Eol { Default, Lf, Crlf }
    private readonly record struct Driver(MergeDriver? BuiltIn, string? Name = null);

    // Null leaves an earlier rule in force. An explicit !attribute
    // restores its default even when a parent directory set it.
    private sealed class Rule(string line, WorktreePattern pattern)
    {
        internal readonly string Line = line;
        internal readonly WorktreePattern Pattern = pattern;
        internal Text? Content;
        internal Eol? Ending;
        internal Driver? Merge;
        internal bool? Filter, Encoding, Ident;
        internal string? Unsupported;

        internal void Set(string attr)
        {
            switch (attr)
            {
                case "text" or "crlf": Content = Text.On; return;
                case "text=auto": Content = Text.Auto; return;
                case "-text" or "-crlf": Content = Text.Off; return;
                case "!text" or "!crlf": Content = Text.Default; return;
                case "crlf=input": Content = Text.On; Ending = Eol.Lf; return;
                case "eol=lf": Ending = Eol.Lf; return;
                case "eol=crlf": Ending = Eol.Crlf; return;
                case "-eol" or "!eol": Ending = Eol.Default; return;
                case "binary": Content = Text.Off; Merge = new(MergeDriver.Binary); return;
                case "merge": Merge = new(MergeDriver.Text); return;
                case "-merge": Merge = new(MergeDriver.Binary); return;
                case "!merge": Merge = new(null); return;
            }

            bool set = attr[0] is not ('-' or '!');
            var key = attr.AsSpan(set ? 0 : 1);
            int separator = key.IndexOf('=');
            if (separator >= 0) key = key[..separator];
            switch (key)
            {
                case "merge" when set: Merge = new(null, attr[(separator + 1)..]); break;
                case "text" or "crlf" or "merge" or "eol": Unsupported = attr; break;
                case "filter": Filter = set; break;
                case "working-tree-encoding": Encoding = set; break;
                case "ident": Ident = set; break;
            }
        }
    }

    private struct Settings
    {
        internal Text Content;
        internal Eol Ending;
        internal Driver Merge;
        internal bool Filter, Encoding, Ident;
    }

    private readonly Dictionary<string, List<Rule>?> _rules;
    private readonly List<Rule> _info = [];
    private readonly bool _auto;
    private readonly bool _crlf;
    private readonly bool _ignoreCase;
    private readonly GitStore _repo;
    private readonly WorktreePaths _paths;
    private readonly Dictionary<string, GitTreeEntry> _index;
    private readonly bool _preferWorking;
    private const int Limit = 4 << 20;
    private int _budget = Limit;

    internal WorktreeAttributes(GitStore repo, WorktreePaths paths, Dictionary<string, GitTreeEntry> entries,
        CancellationToken token, bool preferWorking = false)
    {
        _ignoreCase = paths.IgnoreCase;
        _rules = new(paths.Comparer);
        _repo = repo;
        _paths = paths;
        _index = entries;
        _preferWorking = preferWorking;
        GitConfigEntry? Core(string key) =>
            repo.Configuration.LastOrDefault(e => e.Section == "core" && e.Subsection == null && e.Name == key);
        if (Core("attributesfile") != null) throw new NotSupportedException("External attributes are unsupported.");
        var autocrlf = Core("autocrlf");
        if (preferWorking && Core("safecrlf") is { } safe && safe.Value != "warn" && RepositoryLayout.Boolean(safe.Value))
            throw new NotSupportedException("Strict core.safecrlf checks are unsupported.");
        bool input = autocrlf?.Value?.ToLowerInvariant() == "input";
        _auto = input || autocrlf != null && RepositoryLayout.Boolean(autocrlf.Value);
        _crlf = _auto ? !input : Core("eol")?.Value?.ToLowerInvariant() switch
        {
            "lf" => false,
            "crlf" => true,
            "native" or null => OperatingSystem.IsWindows(),
            _ => throw new InvalidDataException("Invalid core.eol.")
        };
        var file = Path.Combine(repo.CommonDirectory, "info", "attributes");
        if (File.Exists(file))
        {
            if (new FileInfo(file).LinkTarget != null) throw new NotSupportedException("Linked attributes are unsupported.");
            using var stream = File.OpenRead(file);
            _info = Load(stream, file, token);
        }
    }

    private List<Rule>? RulesFor(ReadOnlySpan<char> directory, CancellationToken token)
    {
        if (_rules.GetAlternateLookup<ReadOnlySpan<char>>().TryGetValue(directory, out var rules)) return rules;
        string prefix = directory.ToString();
        string name = prefix + ".gitattributes";
        var kind = _preferWorking ? _paths.Inspect(name, _index) : DiskKind.Missing;
        if (kind == DiskKind.Link) throw new NotSupportedException("Linked attributes are unsupported.");
        if (kind == DiskKind.File)
        {
            using var stream = File.OpenRead(_paths.Full(name));
            rules = Load(stream, name, token);
        }
        else if (_index.TryGetValue(name, out var entry) && entry.Mode != GitFileMode.GitLink)
        {
            using var blob = _repo.OpenBlob(entry.Id, token);
            rules = Load(blob, name, token);
        }
        _rules.Add(prefix, rules);
        return rules;
    }

    // Only paths matching an edited rule can change conversion. Resolve
    // both complete rule stacks there, including deeper overrides.
    internal void InvalidateStats(WorktreeAttributes before, string[] edits,
        Dictionary<GitTreeEntry, IndexStat> stats, bool hard, CancellationToken token)
    {
        var changed = new Dictionary<string, List<WorktreePattern>>(_paths.Comparer);
        foreach (var name in edits)
        {
            string prefix = name[..^".gitattributes".Length];
            var old = before.RulesFor(prefix, token) ?? [];
            var current = RulesFor(prefix, token) ?? [];
            var patterns = new List<WorktreePattern>();
            for (int i = 0; i < Math.Max(old.Count, current.Count); i++)
            {
                if (i < old.Count && i < current.Count && old[i].Line == current[i].Line) continue;
                if (i < old.Count) patterns.Add(old[i].Pattern);
                if (i < current.Count) patterns.Add(current[i].Pattern);
            }
            if (patterns.Count != 0) changed.Add(prefix, patterns);
        }
        if (changed.Count == 0) return;
        // A direct reset across a rule change rechecks the bytes on disk.
        if (hard)
        {
            stats.Clear();
            return;
        }

        foreach (var (path, file) in _index)
        {
            token.ThrowIfCancellationRequested();
            if (Affected(path) && stats.ContainsKey(file) && before.For(path, token) != For(path, token))
                stats.Remove(file);
        }

        bool Affected(string path)
        {
            var lookup = changed.GetAlternateLookup<ReadOnlySpan<char>>();
            for (int start = 0; start < path.Length;)
            {
                if (lookup.TryGetValue(path.AsSpan(0, start), out var patterns))
                    foreach (var pattern in patterns)
                        if (pattern.Matches(path.AsSpan(start), false, token)) return true;
                int slash = path.IndexOf('/', start);
                if (slash < 0) break;
                start = slash + 1;
            }
            return false;
        }
    }

    private static IEnumerable<string> Lines(Stream stream, string file, CancellationToken token)
    {
        var data = new byte[stream.Length];
        stream.ReadExactly(data);
        foreach (var raw in WorktreePaths.RuleLines(data, file))
        {
            token.ThrowIfCancellationRequested();
            var line = raw.TrimStart(' ', '\t');
            if (line.Length > 0 && line[0] != '#') yield return line;
        }
    }

    private List<Rule> Load(Stream stream, string file, CancellationToken token)
    {
        var rules = new List<Rule>();
        if (stream.Length > _budget) throw new NotSupportedException("Attributes exceed 4 MiB.");
        _budget -= (int)stream.Length;
        foreach (var line in Lines(stream, file, token))
        {
            if (line[0] is '"' or '!' || line.StartsWith("[attr]", StringComparison.Ordinal) || line.Contains('\0'))
                throw new NotSupportedException("Unsupported attributes pattern or macro.");
            string[] fields = line.Split([' ', '\t'], StringSplitOptions.RemoveEmptyEntries);
            if (fields.Length < 2) continue;
            var rule = new Rule(line, new WorktreePattern(fields[0], _ignoreCase));
            for (int i = 1; i < fields.Length; i++) rule.Set(fields[i]);
            rules.Add(rule);
        }
        return rules;
    }

    internal static bool IsAttributes(GitPath path) =>
        System.Text.Ascii.EqualsIgnoreCase(path.FileName.Bytes, ".gitattributes"u8);

    internal MergeDriver MergeFor(string name, CancellationToken token)
    {
        var merge = Resolve(name, token).Merge;
        if (merge.BuiltIn.HasValue) return merge.BuiltIn.Value;
        string? driver = merge.Name ?? _repo.Configuration.LastOrDefault(e =>
            e.Section == "merge" && e.Subsection == null && e.Name == "default")?.Value;
        if (driver == null) return MergeDriver.Text;
        if (_repo.Configuration.Any(e => e.Section == "merge" && e.Subsection == driver && e.Name == "driver"))
            throw new NotSupportedException("External merge drivers are unsupported.");
        return driver switch
        {
            "text" => MergeDriver.Text,
            "binary" => MergeDriver.Binary,
            "union" => MergeDriver.Union,
            _ => throw new NotSupportedException($"Unsupported merge driver '{driver}'.")
        };
    }

    internal TextConversion For(string name, CancellationToken token)
    {
        var settings = Resolve(name, token);
        bool unspecified = settings.Content == Text.Default && settings.Ending == Eol.Default;
        if (settings.Content == Text.Off || unspecified && !_auto) return default;
        return new(settings.Content == Text.Auto || unspecified,
            settings.Ending == Eol.Crlf || settings.Ending == Eol.Default && _crlf, true);
    }

    private Settings Resolve(string name, CancellationToken token)
    {
        Settings settings = default;
        for (int start = 0; start < name.Length;)
        {
            if (RulesFor(name.AsSpan(0, start), token) is { } local) Apply(local, name.AsSpan(start));
            int slash = name.IndexOf('/', start);
            if (slash < 0) break;
            start = slash + 1;
        }
        Apply(_info, name);
        if (settings.Filter || settings.Encoding || settings.Ident)
            throw new NotSupportedException("Checkout would require a filter, working-tree encoding or ident expansion.");
        return settings;

        void Apply(List<Rule> rules, ReadOnlySpan<char> relative)
        {
            foreach (var rule in rules)
            {
                if (!rule.Pattern.Matches(relative, false, token)) continue;
                if (rule.Unsupported != null)
                    throw new NotSupportedException($"Unsupported attribute '{rule.Unsupported}'.");
                settings.Content = rule.Content ?? settings.Content;
                settings.Ending = rule.Ending ?? settings.Ending;
                settings.Merge = rule.Merge ?? settings.Merge;
                settings.Filter = rule.Filter ?? settings.Filter;
                settings.Encoding = rule.Encoding ?? settings.Encoding;
                settings.Ident = rule.Ident ?? settings.Ident;
            }
        }
    }
}

internal readonly record struct TextConversion(bool Automatic, bool Crlf, bool Text)
{
    // Explicit text conversion removes one CR per CRLF. For checkout
    // equality the transform must be reversible. A bare LF or CR-CR-LF
    // needs the normal comparison against the expanded blob.
    internal int CleanInPlace(Span<byte> data, bool exact, CancellationToken token)
    {
        // The caller accepts the normalized bytes only if their ID matches
        // the index. In that case the stored blob cannot contain CRLF.
        if (Automatic)
        {
            TextStats stats = default;
            if (!stats.Scan(data) || stats.Kind == Content.Binary) return data.Length;
        }
        int written = 0;
        for (int i = 0; i < data.Length; i++)
        {
            if ((i & 65535) == 0) token.ThrowIfCancellationRequested();
            byte b = data[i];
            if (b == '\n')
            {
                if (written > 0 && data[written - 1] == '\r')
                {
                    written--;
                    if (exact && written > 0 && data[written - 1] == '\r') return -1;
                }
                else if (exact) return -1;
            }
            data[written++] = b;
        }
        return written;
    }

    // Return a private, rewound snapshot only when normalization changes bytes.
    internal Stream? Clean(Stream input, GitStore repo, GitTreeEntry? previous, CancellationToken token,
        out ObjectId? rawId)
    {
        rawId = null;
        if (!Text) return null;
        byte[] buffer = ArrayPool<byte>.Shared.Rent(65536);
        Stream? clean = null;
        try
        {
            bool cr = false;
            while (true)
            {
                token.ThrowIfCancellationRequested();
                int count = input.Read(buffer);
                if (count == 0) break;
                var block = buffer.AsSpan(0, count);
                // A NUL rules out automatic conversion. Hash the first block
                // with the remaining bytes before returning the pooled buffer.
                if (Automatic && block.Contains((byte)0))
                {
                    if (input.Position == count)
                        rawId = WorktreeReader.HashBlob(input, repo.Format, token, buffer.AsMemory(0, count));
                    return null;
                }
                if (clean == null)
                {
                    if ((!cr || buffer[0] != 10) && block.IndexOf("\r\n"u8) < 0)
                    {
                        cr = buffer[count - 1] == 13;
                        continue;
                    }
                    clean = input.Length <= Scratch.MemoryLimit ? new MemoryStream((int)input.Length) : Scratch.CreateFile();
                    // A late first CRLF needs the unchanged prefix as well.
                    if (input.Position != count)
                    {
                        input.Position = 0;
                        cr = false;
                        continue;
                    }
                }
                int offset = 0;
                if (cr && buffer[0] != 10) clean.WriteByte(13);
                for (int i = 1; i < count; i++)
                {
                    if (buffer[i] == 10 && buffer[i - 1] == 13)
                    {
                        clean.Write(buffer, offset, i - 1 - offset);
                        offset = i;
                    }
                }
                cr = buffer[count - 1] == 13;
                clean.Write(buffer, offset, count - offset - (cr ? 1 : 0));
            }
            if (clean == null) return null;
            if (cr) clean.WriteByte(13);
            if (clean.Length == input.Length) return null;
            clean.Position = 0;
            if (Automatic)
            {
                if (Classify(clean, buffer, token) != Content.LfText) return null;
                if (previous is { Mode: GitFileMode.Regular or GitFileMode.Executable } old)
                {
                    using var blob = repo.OpenBlob(old.Id, token);
                    if (Classify(blob, buffer, token) == Content.CrlfText) return null;
                }
            }
            var result = clean;
            clean = null;
            return result;
        }
        finally
        {
            clean?.Dispose();
            ArrayPool<byte>.Shared.Return(buffer);
            input.Position = 0;
        }
    }

    internal void Checkout(Stream input, Stream output, CancellationToken token)
    {
        byte[] buffer = ArrayPool<byte>.Shared.Rent(65536);
        byte[]? expanded = null;
        try
        {
            if (Crlf && (!Automatic || Classify(input, buffer, token) == Content.LfText))
                expanded = ArrayPool<byte>.Shared.Rent(buffer.Length * 2);
            bool afterCr = false;
            while (true)
            {
                token.ThrowIfCancellationRequested();
                int read = input.Read(buffer);
                if (read == 0) return;
                if (expanded == null)
                {
                    output.Write(buffer, 0, read);
                    continue;
                }

                // Both file creation and comparison use unbuffered streams.
                // Emit a block even when every input byte is a newline.
                int count = 0;
                foreach (byte value in buffer.AsSpan(0, read))
                {
                    if (value == 10 && !afterCr) expanded[count++] = 13;
                    expanded[count++] = value;
                    afterCr = value == 13;
                }
                output.Write(expanded, 0, count);
            }
        }
        finally
        {
            if (expanded != null) ArrayPool<byte>.Shared.Return(expanded);
            ArrayPool<byte>.Shared.Return(buffer);
        }
    }

    // Only existing CRLF *text* suppresses normalization on add. A binary
    // blob can contain CRLF before the byte that identifies it as binary.
    private enum Content { Binary, LfText, CrlfText }

    private struct TextStats
    {
        private long _printable, _control;
        private bool _crlf;
        private byte _previous;

        internal bool Scan(ReadOnlySpan<byte> bytes)
        {
            foreach (byte value in bytes)
            {
                if (_previous == 13)
                {
                    if (value != 10) return false;
                    _crlf = true;
                }
                _previous = value;
                if (value == 0) return false;
                if (value is 10 or 13) continue;
                if (value == 127 || value < 32 && value is not (8 or 9 or 12 or 27)) _control++;
                else _printable++;
            }
            return true;
        }

        internal readonly Content Kind =>
            _previous == 13 || _control - (_previous == 26 ? 1 : 0) > (_printable >> 7)
                ? Content.Binary : _crlf ? Content.CrlfText : Content.LfText;
    }

    private static Content Classify(Stream input, byte[] buffer, CancellationToken token)
    {
        TextStats stats = default;
        try
        {
            while (true)
            {
                token.ThrowIfCancellationRequested();
                int read = input.Read(buffer);
                if (read == 0) return stats.Kind;
                if (!stats.Scan(buffer.AsSpan(0, read))) return Content.Binary;
            }
        }
        finally { input.Position = 0; }
    }
}
