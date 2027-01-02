using System.Buffers;
using System.Text;
using VersionControl.Storage;

namespace VersionControl.Git;

internal enum DiskKind { Missing, File, Directory, Link }

// Keep filesystem rules out of the byte-oriented tree and index readers.
internal sealed class WorktreePaths
{
    internal static readonly UTF8Encoding Utf8 = new(false, true);
    internal string Root { get; }
    internal bool IgnoreCase { get; }
    internal bool FileMode { get; }
    internal bool Symlinks { get; }
    internal StringComparer Comparer => IgnoreCase ? StringComparer.OrdinalIgnoreCase : StringComparer.Ordinal;

    internal WorktreePaths(GitStore repo)
    {
        Root = repo.WorkingDirectory ?? throw new InvalidOperationException("A working tree is required.");
        if (!Directory.Exists(Root) || new DirectoryInfo(Root).Attributes.HasFlag(FileAttributes.ReparsePoint))
            throw new NotSupportedException("A regular working directory is required.");
        var metadata = Path.Combine(Root, ".git");
        var attributes = new FileInfo(metadata).Attributes;
        if (attributes == (FileAttributes)(-1) || (attributes & FileAttributes.ReparsePoint) != 0 ||
            !string.Equals((attributes & FileAttributes.Directory) != 0 ? metadata : RepositoryLayout.ReadGitFile(metadata),
                repo.GitDirectory, OperatingSystem.IsWindows() ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal))
            throw new NotSupportedException("The working directory must belong to this repository.");
        GitConfigEntry? Core(string key) =>
            repo.Configuration.LastOrDefault(e => e.Section == "core" && e.Subsection == null && e.Name == key);
        bool Enabled(string key, bool fallback = false) =>
            Core(key) is { } e ? RepositoryLayout.Boolean(e.Value) : fallback;
        if (Enabled("sparsecheckout")) throw new NotSupportedException("Sparse worktrees are unsupported.");
        IgnoreCase = OperatingSystem.IsWindows() || Enabled("ignorecase") || File.Exists(Path.Combine(repo.GitDirectory, "head"));
        FileMode = !OperatingSystem.IsWindows() && Enabled("filemode", true);
        Symlinks = Enabled("symlinks", !OperatingSystem.IsWindows());
    }

    internal string Full(string path) => Path.Combine(Root, path.Replace('/', Path.DirectorySeparatorChar));

    internal DiskKind Kind(string name)
    {
        // Most probes for a nested .git or HEAD are expected misses.
        var attributes = new FileInfo(Full(name)).Attributes;
        if (attributes == (FileAttributes)(-1)) return DiskKind.Missing;
        if ((attributes & FileAttributes.ReparsePoint) != 0) return DiskKind.Link;
        return (attributes & FileAttributes.Directory) != 0 ? DiskKind.Directory : DiskKind.File;
    }

    // A project can track a bare repository as data. Only inspection of
    // indexed content and its attributes may cross that boundary, and only
    // if the enclosing index owns HEAD. Always protect nested worktrees.
    internal bool Nested(string directory, Dictionary<string, GitTreeEntry>? readIndex = null) =>
        Kind(directory + "/.git") != DiskKind.Missing ||
        Kind(directory + "/HEAD") == DiskKind.File && Kind(directory + "/objects") == DiskKind.Directory &&
        Kind(directory + "/refs") == DiskKind.Directory && readIndex?.ContainsKey(directory + "/HEAD") != true;

    // Only the bytes can establish a match. Hard reset compares checkout
    // bytes, while staging, status and diffs compare canonical content.
    internal bool MatchesIndex(string name, GitTreeEntry entry, Dictionary<GitTreeEntry, IndexStat>? stats,
        WorktreeAttributes attributes, ref string? checkedParent, CancellationToken token,
        bool exact, Dictionary<string, GitTreeEntry>? readIndex = null)
    {
        if (entry.Mode is not (GitFileMode.Regular or GitFileMode.Executable)) return false;
        var cached = stats?.GetValueOrDefault(entry) ?? default;
        // A reset also fills in missing index metadata.
        if (exact && stats != null && cached.Size == 0) return false;
        int slash = name.LastIndexOf('/');
        if (slash >= 0 && !name.AsSpan(0, slash).SequenceEqual(checkedParent))
        {
            if (!ParentsPresent(name, readIndex)) return false;
            checkedParent = name[..slash];
        }
        var file = new FileInfo(Full(name));
        if (!file.Exists || (file.Attributes & FileAttributes.ReparsePoint) != 0 ||
            file.Length > Scratch.MemoryLimit || cached.Size != 0 &&
                (file.Length != cached.Size || file.LastWriteTimeUtc != cached.Modified) ||
            FileMode && !OperatingSystem.IsWindows() &&
                file.UnixFileMode.HasFlag(UnixFileMode.UserExecute) != (entry.Mode == GitFileMode.Executable))
            return false;

        int length = (int)file.Length;
        Microsoft.Win32.SafeHandles.SafeFileHandle? opened = null;
        Files.Again(() => opened = File.OpenHandle(file.FullName, System.IO.FileMode.Open, FileAccess.Read, FileShare.Read), 640);
        using var handle = opened!;
        byte[]? rented = null;
        Span<byte> data = length <= GitObject.BufferedLimit ? stackalloc byte[length + 1] :
            (rented = ArrayPool<byte>.Shared.Rent(length + 1)).AsSpan(0, length + 1);
        try
        {
            if (RandomAccess.Read(handle, data, 0) != length) return false;
            data = data[..length];
            // On a canonical comparison with no CRLF, conversion cannot
            // change any bytes. Hard reset always honors the current rules.
            bool crlf = !exact && data.IndexOf("\r\n"u8) >= 0;
            if (exact || crlf || cached.Size is not (> 0 and <= GitObject.BufferedLimit))
            {
                var conversion = attributes.For(name, token);
                if (exact ? conversion.Crlf : crlf && conversion.Text)
                {
                    int clean = conversion.CleanInPlace(data, exact, token);
                    if (clean < 0) return false;
                    data = data[..clean];
                }
            }
            return GitObject.HashPayload(entry.Id.Format, GitObjectKind.Blob, data) == entry.Id;
        }
        finally
        {
            if (rented != null) ArrayPool<byte>.Shared.Return(rented);
        }
    }

    // A symlink or file replacing a directory hides the old indexed
    // children. Never follow it to discover what replaced them.
    internal DiskKind Inspect(string name, Dictionary<string, GitTreeEntry>? readIndex = null) =>
        ParentsPresent(name, readIndex) ? Kind(name) : DiskKind.Missing;

    private bool ParentsPresent(string name, Dictionary<string, GitTreeEntry>? readIndex)
    {
        for (int end = name.IndexOf('/'); end > 0; end = name.IndexOf('/', end + 1))
        {
            string parent = name[..end];
            if (Kind(parent) != DiskKind.Directory) return false;
            if (Nested(parent, readIndex)) throw new GitWorktreeConflictException(parent);
        }
        return true;
    }

    internal void CheckParents(string name)
    {
        for (int end = name.IndexOf('/'); end > 0; end = name.IndexOf('/', end + 1))
        {
            string parent = name[..end];
            if (Kind(parent) != DiskKind.Directory || Nested(parent))
                throw new IOException("Unsafe or missing working directory.");
        }
    }

    internal void RemoveTracked(string name, DiskKind kind, List<GitPath> changed)
    {
        CheckParents(name);
        if (Kind(name) != kind) throw new GitWorktreeConflictException(name);
        Delete(name, kind);
        changed.Add(new GitPath(name));
    }

    internal void Delete(string name, DiskKind kind)
    {
        string path = Full(name);
        if (kind == DiskKind.Directory || kind == DiskKind.Link && OperatingSystem.IsWindows() &&
            (File.GetAttributes(path) & FileAttributes.Directory) != 0)
            Files.Again(() => Directory.Delete(path));
        else Files.Again(() => File.Delete(path));
    }

    internal Dictionary<string, GitTreeEntry> Validate(IEnumerable<GitTreeEntry> files, CancellationToken token)
    {
        files.TryGetNonEnumeratedCount(out int count);
        var entries = new Dictionary<string, GitTreeEntry>(count, Comparer);
        var names = entries.GetAlternateLookup<ReadOnlySpan<char>>();
        var directories = new HashSet<string>(Comparer).GetAlternateLookup<ReadOnlySpan<char>>();
        foreach (var file in files)
        {
            token.ThrowIfCancellationRequested();
            string path = Name(file.Path);
            if (directories.Contains(path) || !entries.TryAdd(path, file))
                throw new InvalidDataException("Colliding checkout paths.");
            for (int end = path.LastIndexOf('/'); end > 0; end = path.LastIndexOf('/', end - 1))
            {
                var parent = path.AsSpan(0, end);
                if (directories.TryGetValue(parent, out var existing))
                {
                    if (!parent.SequenceEqual(existing)) throw new InvalidDataException("Colliding checkout directories.");
                    break;
                }
                if (names.ContainsKey(parent)) throw new InvalidDataException("A file blocks a checkout directory.");
                directories.Add(parent);
            }
            if (file.Mode == GitFileMode.SymbolicLink && Path.GetFileName(path).ToLowerInvariant() is
                ".gitmodules" or ".gitattributes" or ".gitignore")
                throw new InvalidDataException("A Git control file cannot be a symbolic link.");
        }
        return entries;
    }

    // Git splits rules at LF. A CR inside a line is part of the pattern.
    internal static IEnumerable<string> RuleLines(byte[] bytes, string file)
    {
        string text;
        try { text = Utf8.GetString(bytes); }
        catch (DecoderFallbackException e) { throw new InvalidDataException($"Invalid UTF-8 in '{file}'.", e); }
        int start = text.StartsWith('\ufeff') ? 1 : 0;
        while (start < text.Length)
        {
            int end = text.IndexOf('\n', start);
            if (end < 0) end = text.Length;
            yield return text[start..(end > start && text[end - 1] == '\r' ? end - 1 : end)];
            start = end + 1;
        }
    }

    internal static string Name(GitPath raw)
    {
        if (raw.Bytes.Length is 0 or > 32767) throw new InvalidDataException("Unsupported checkout path length.");
        string path;
        try { path = Utf8.GetString(raw.Bytes); }
        catch (DecoderFallbackException e) { throw new NotSupportedException("Checkout paths require UTF-8.", e); }
        var span = path.AsSpan();
        foreach (var component in span.Split('/')) ValidateComponent(span[component], OperatingSystem.IsWindows());
        return path;
    }

    internal static void ValidateComponent(ReadOnlySpan<char> part, bool windows)
    {
        var name = part.TrimEnd(". ");
        if (part is "" or "." or ".." || part.ContainsAny('\\', ':', '\0') ||
            name.Equals(".git", StringComparison.OrdinalIgnoreCase) || name.Equals("git~1", StringComparison.OrdinalIgnoreCase))
            throw new InvalidDataException("Unsafe checkout path component.");
        if (!windows) return;
        int dot = part.IndexOf('.');
        string stem = (dot < 0 ? part : part[..dot]).TrimEnd(' ').ToString().ToUpperInvariant();
        if (part.EndsWith(' ') || part.EndsWith('.') || part.IndexOfAny(Path.GetInvalidFileNameChars()) >= 0 ||
            stem is "CON" or "PRN" or "AUX" or "NUL" or "CONIN$" or "CONOUT$" ||
            stem.Length == 4 && stem[..3] is "COM" or "LPT" && "123456789¹²³".Contains(stem[3]))
            throw new InvalidDataException("Reserved Windows checkout path.");
    }

    internal static string LinkTarget(Stream stream, string name)
    {
        if (stream.Length is 0 or > 4096) throw new InvalidDataException("Invalid symbolic link length.");
        byte[] bytes = new byte[stream.Length];
        stream.ReadExactly(bytes);
        string target;
        try { target = Utf8.GetString(bytes); }
        catch (DecoderFallbackException e)
        {
            throw new NotSupportedException($"Symbolic link target for '{name}' requires UTF-8.", e);
        }
        int depth = name.Count(c => c == '/');
        bool descending = false;
        foreach (var part in target.Split('/'))
        {
            if (part == ".") continue;
            if (part == "..")
            {
                if (--depth < 0 || descending) throw new InvalidDataException("Unsafe symbolic link traversal.");
                continue;
            }
            ValidateComponent(part, OperatingSystem.IsWindows());
            descending = true;
        }
        return target;
    }
}
