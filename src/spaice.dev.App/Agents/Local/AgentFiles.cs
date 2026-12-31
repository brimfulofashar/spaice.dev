using System.Diagnostics;
using System.Text;
using System.Text.RegularExpressions;
using Microsoft.Agents.AI;
using Microsoft.Extensions.FileSystemGlobbing;

namespace spaice.dev.App.Agents;

/// <summary>
/// The files a local model works on: those of the task's folder and, under a name each, the other folders it is told of.
/// It can reach nothing else: no path leads out of them, no link is followed, and what git and ChangeGraph keep isn't there.
/// </summary>
public sealed partial class AgentFiles : AgentFileStore
{
    /// <summary>The names the other folders go by: the one to read, the one that has features as they were built together, and the one to make a change asked for elsewhere in.</summary>
    public const string Reading = "reference", Together = "together", Changing = "asked-change";

    /// <summary>Bigger than this, a file is no source code.</summary>
    private const int TooBig = 4 << 20;

    private const int MostFound = 200, MostFilesMatching = 60;
    private static readonly TimeSpan SearchTime = TimeSpan.FromSeconds(10);

    private static readonly StringComparison How = OperatingSystem.IsWindows() ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal;
    private static readonly UTF8Encoding Utf8 = new(encoderShouldEmitUTF8Identifier: false, throwOnInvalidBytes: true);

    /// <summary>What tools make or fetch: looked into when asked for, but not searched.</summary>
    private static readonly HashSet<string> Made = new(StringComparer.OrdinalIgnoreCase) { "bin", "obj", "node_modules", "dist", ".vs", ".idea", ".gradle", ".venv", "venv", "__pycache__" };

    /// <param name="Name">What its paths start with; empty for the task's own folder.</param>
    private sealed record Place(string Name, string Root, bool Changes);

    private readonly List<Place> _places;

    public AgentFiles(AgentRequest request)
    {
        var edits = request.Mode == AgentMode.Edit;
        _places = [new("", Root(request.Folder), edits)];
        if (request.Read is { Length: > 0 } read) _places.Add(new(Free(Reading), Root(read), false));
        if (request.Beside is { Length: > 0 } beside) _places.Add(new(Free(Together), Root(beside), false));
        if (edits && request.Also is { Length: > 0 } also) _places.Add(new(Free(Changing), Root(also), true));
    }

    private static string Root(string folder) => Path.TrimEndingDirectorySeparator(Path.GetFullPath(folder));

    /// <summary>A name that nothing in the task's folder has.</summary>
    private string Free(string name)
        => Enumerable.Range(1, 99).Select(n => n == 1 ? name : $"{name}-{n}").First(x => !Path.Exists(Path.Combine(_places[0].Root, x)));

    /// <summary>The names of the other folders, each with whether files may be changed there.</summary>
    public IEnumerable<(string Name, bool Changes)> Others => _places.Skip(1).Select(x => (x.Name, x.Changes));

    // ---------- names for paths ----------

    /// <summary>A text with the folders' full paths as the model knows them: the task's own is where it is, the others go by their names.</summary>
    public string Named(string text)
    {
        foreach (var place in _places.OrderByDescending(x => x.Root.Length))
            foreach (var root in new[] { place.Root, place.Root.Replace('\\', '/') }.Distinct())
                text = Regex.Replace(text, Regex.Escape(root) + @"(?:([\\/])|(?![\w-]))",
                    m => m.Groups[1].Success ? place.Name.Length > 0 ? place.Name + "/" : "" : place.Name.Length > 0 ? place.Name : "the folder you work in",
                    How == StringComparison.Ordinal ? RegexOptions.None : RegexOptions.IgnoreCase);
        return text;
    }

    /// <summary>A path as a model may write it ("./src\a.cs", or a full one), as the tools take it.</summary>
    public string Tidy(string path)
    {
        path = path.Trim().Replace('\\', '/');
        foreach (var place in _places.OrderByDescending(x => x.Root.Length))
            if (place.Root.Replace('\\', '/') is var root && path.StartsWith(root, How) && (path.Length == root.Length || path[root.Length] == '/'))
            {
                path = place.Name + path[root.Length..];
                if (place.Name.Length == 0) path = path.TrimStart('/');
                break;
            }
        while (path.StartsWith("./", StringComparison.Ordinal)) path = path[2..];
        return path == "." ? "" : path;
    }

    /// <summary>Where a path is on the disk; what may not be reached is refused, with the reason.</summary>
    private string Full(string path, bool changes = false)
    {
        var parts = path.Split('/', StringSplitOptions.RemoveEmptyEntries);
        var place = _places[0];
        if (parts.Length > 0 && _places.Skip(1).FirstOrDefault(x => x.Name.Equals(parts[0], How)) is { } other) (place, parts) = (other, parts[1..]);
        if (changes && !place.Changes) throw new UnauthorizedAccessException(place.Name.Length > 0 ? $"{place.Name}/ is only there to be read." : "Nothing may be changed: only read.");
        var at = place.Root;
        foreach (var part in parts)
        {
            if (part.IndexOfAny(Path.GetInvalidFileNameChars()) >= 0 || part.AsSpan().IndexOfAny(":\\*?\"<>|") >= 0 || part.TrimEnd('.', ' ') != part || Device().IsMatch(part))
                throw new ArgumentException($"“{path}” can't be a path here.");
            if (IsKept(part)) throw new UnauthorizedAccessException($"{part} isn't for you to read or change: spaice records the work.");
            at = Path.Combine(at, part);
            if (new FileInfo(at).LinkTarget is not null) throw new UnauthorizedAccessException($"“{path}” goes through a link, which may lead anywhere: not followed.");
        }
        return at;
    }

    /// <summary>What git and ChangeGraph keep, also by the short names Windows has for them.</summary>
    private static bool IsKept(string name)
        => name.Equals(".git", StringComparison.OrdinalIgnoreCase) || name.Equals(".changegraph", StringComparison.OrdinalIgnoreCase) || ShortName().IsMatch(name);

    [GeneratedRegex(@"^(git|change)\w*~\d+$", RegexOptions.IgnoreCase)]
    private static partial Regex ShortName();

    /// <summary>Names that are devices on Windows, whatever they end with.</summary>
    [GeneratedRegex(@"^(con|prn|aux|nul|com\d|lpt\d)(\.|$)", RegexOptions.IgnoreCase)]
    private static partial Regex Device();

    // ---------- reading and writing ----------

    /// <summary>A file's text, with \n at the end of its lines when all of them end with \r\n: a model writes no \r. Null when there is none.</summary>
    public override async Task<string?> ReadAsync(string path, CancellationToken cancellationToken = default)
    {
        var full = Full(path);
        if (!File.Exists(full)) return null;
        var text = await Load(full, path, cancellationToken);
        return HasReturns(text) ? text.Replace("\r\n", "\n") : text.TrimStart(Mark);
    }

    private const char Mark = '\uFEFF';

    /// <summary>The text with the mark it may start with.</summary>
    private static async Task<string> Load(string full, string path, CancellationToken cancel)
    {
        if (new FileInfo(full).Length > TooBig) throw new InvalidDataException($"{path} is too big to be read here.");
        var bytes = await File.ReadAllBytesAsync(full, cancel);
        try
        {
            if (!bytes.Contains((byte)0)) return Utf8.GetString(bytes);
        }
        catch (DecoderFallbackException) { }
        throw new InvalidDataException($"{path} is no text in UTF-8: it can't be read or changed here.");
    }

    /// <summary>Whether every line of a text ends with \r\n.</summary>
    private static bool HasReturns(string text) => text.Contains("\r\n") && !LoneEnd().IsMatch(text);

    [GeneratedRegex(@"(?<!\r)\n|\r(?!\n)")]
    private static partial Regex LoneEnd();

    /// <summary>Writes a file. One that is there keeps how its lines end, and the mark it starts with.</summary>
    public override async Task WriteAsync(string path, string content, CancellationToken cancellationToken = default)
    {
        var full = Full(path, changes: true);
        if (Directory.Exists(full)) throw new ArgumentException($"{path} is a folder.");
        content = content.TrimStart(Mark);
        if (File.Exists(full))
        {
            var was = await Load(full, path, cancellationToken);
            if (HasReturns(was)) content = content.Replace("\r\n", "\n").Replace("\n", "\r\n");
            else if (!was.Contains('\r')) content = content.Replace("\r\n", "\n");
            if (was.StartsWith(Mark)) content = Mark + content;
        }
        else Directory.CreateDirectory(Path.GetDirectoryName(full)!);
        await File.WriteAllBytesAsync(full, Utf8.GetBytes(content), cancellationToken);
    }

    public override Task<bool> DeleteAsync(string path, CancellationToken cancellationToken = default)
    {
        var full = Full(path, changes: true);
        if (Directory.Exists(full)) throw new ArgumentException($"{path} is a folder: delete its files one by one.");
        var there = File.Exists(full);
        if (there) File.Delete(full);
        return Task.FromResult(there);
    }

    public override Task<bool> FileExistsAsync(string path, CancellationToken cancellationToken = default) => Task.FromResult(File.Exists(Full(path)));

    public override Task CreateDirectoryAsync(string path, CancellationToken cancellationToken = default)
    {
        Directory.CreateDirectory(Full(path, changes: true));
        return Task.CompletedTask;
    }

    // ---------- finding ----------

    public override Task<IReadOnlyList<FileStoreEntry>> ListChildrenAsync(string directory, CancellationToken cancellationToken = default)
    {
        directory = Tidy(directory);
        if (directory.Split('/').Contains("..")) throw new ArgumentException("There is nothing above the folder you work in.");
        var full = Full(directory);
        if (!Directory.Exists(full)) throw new DirectoryNotFoundException($"There is no folder {directory}.");
        var entries = Entries(full).Select(e => new FileStoreEntry(e.Name, e is DirectoryInfo ? FileStoreEntry.Directory : FileStoreEntry.File));
        if (directory.Length == 0) entries = _places.Skip(1).Select(x => new FileStoreEntry(x.Name, FileStoreEntry.Directory)).Concat(entries);
        return Task.FromResult<IReadOnlyList<FileStoreEntry>>(entries.OrderBy(e => e.Type).ThenBy(e => e.Name, StringComparer.OrdinalIgnoreCase).ToList());
    }

    /// <summary>What is in a folder, without links and what git and ChangeGraph keep.</summary>
    private static IEnumerable<FileSystemInfo> Entries(string full)
        => new DirectoryInfo(full).EnumerateFileSystemInfos().Where(e => !IsKept(e.Name) && e.LinkTarget is null);

    /// <summary>The files under a folder that its author wrote, by their paths from there. The other folders are only looked through when they are asked for.</summary>
    private IEnumerable<(string Path, string Full)> Under(string directory, CancellationToken cancel)
    {
        var top = Full(directory);
        if (!Directory.Exists(top)) throw new DirectoryNotFoundException($"There is no folder {directory}.");
        var folders = new Stack<(string Path, string Full)>([("", top)]);
        while (folders.TryPop(out var at))
        {
            cancel.ThrowIfCancellationRequested();
            List<FileSystemInfo> entries;
            try { entries = [.. Entries(at.Full).OrderBy(e => e.Name, StringComparer.OrdinalIgnoreCase)]; }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException) { continue; }
            foreach (var file in entries.OfType<FileInfo>()) yield return (at.Path + file.Name, file.FullName);
            foreach (var folder in entries.OfType<DirectoryInfo>().Where(d => !Made.Contains(d.Name)).Reverse()) folders.Push(($"{at.Path}{folder.Name}/", folder.FullName));
        }
    }

    /// <summary>The files whose path fits a pattern such as "**/*.cs"; one without a / fits at any depth.</summary>
    public string Find(string pattern, string? directory, CancellationToken cancel)
    {
        directory = Tidy(directory ?? "").Trim('/');
        pattern = Tidy(pattern);
        if (pattern.Length == 0) throw new ArgumentException("Say what to find, such as *.cs.");
        // A pattern that starts with another folder's name means the files there.
        if (directory.Length == 0 && _places.Skip(1).FirstOrDefault(x => pattern.StartsWith(x.Name + "/", How)) is { } other)
            (directory, pattern) = (other.Name, pattern[(other.Name.Length + 1)..]);
        var fits = Matching(pattern.Contains('/') ? pattern : "**/" + pattern);
        var prefix = directory.Length > 0 ? directory + "/" : "";
        var found = Under(directory, cancel).Where(f => fits.Match(f.Path).HasMatches).Select(f => prefix + f.Path).Take(MostFound + 1).ToList();
        return found.Count == 0 ? "No file fits." : string.Join('\n', found.Take(MostFound)) + (found.Count > MostFound ? "\n… and more: look for something narrower." : "");
    }

    private static Matcher Matching(string pattern) => new Matcher(StringComparison.OrdinalIgnoreCase).AddInclude(pattern);

    public override async Task<IReadOnlyList<FileSearchResult>> SearchAsync(string directory, string regexPattern, string? globPattern = null, bool recursive = false, CancellationToken cancellationToken = default)
    {
        var regex = new Regex(regexPattern, RegexOptions.IgnoreCase | RegexOptions.CultureInvariant, TimeSpan.FromSeconds(2));
        var fits = globPattern is null ? null : Matching(globPattern.Contains('/') ? globPattern : "**/" + globPattern);
        var (found, clock) = (new List<FileSearchResult>(), Stopwatch.StartNew());
        foreach (var (path, full) in Under(directory, cancellationToken))
        {
            if (!recursive && path.Contains('/') || fits?.Match(path).HasMatches == false) continue;
            if (clock.Elapsed > SearchTime) throw new TimeoutException("There is too much to search: name a folder, or the files to look in.");
            string text;
            try { text = await Load(full, path, cancellationToken); }
            catch (Exception e) when (e is IOException or InvalidDataException or UnauthorizedAccessException) { continue; }
            if (ScanContent(path, text, regex, cancellationToken) is { } result) found.Add(result);
            if (found.Count == MostFilesMatching) break;
        }
        return found;
    }
}
