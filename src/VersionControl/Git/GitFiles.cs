using System.Collections;
using System.Security.Cryptography;
using System.Text;
using VersionControl.Storage;

namespace VersionControl.Git;

/// <param name="Id">The hash of its contents.</param>
/// <param name="Mode">What git says it is: a file (0x81A4), one that can be run (0x81ED), a link (0xA000) or another repository (0xE000).</param>
/// <param name="Read">Reads its contents; null for another repository.</param>
public sealed record GitFile(string Id, int Mode, Func<byte[]>? Read);

/// <summary>
/// The files of a commit, or of the working folder as git would store them, with their text: path → text. A file is
/// read when its text is asked for. One that is no text (an image, a link, another repository) has a line in place of
/// a text that says which contents it has, so that it can be versioned and merged as a whole.
/// </summary>
public sealed class GitFiles : IReadOnlyDictionary<string, string>
{
    public const int Plain = 0x81A4, Runnable = 0x81ED, Link = 0xA000, Repository = 0xE000;

    private readonly SortedDictionary<string, GitFile> _files = new(StringComparer.Ordinal);
    private readonly System.Collections.Concurrent.ConcurrentDictionary<string, string> _texts = new(StringComparer.Ordinal);

    public IReadOnlyCollection<KeyValuePair<string, GitFile>> Entries => _files;
    public GitFile? Get(string path) => _files.GetValueOrDefault(path);
    public string? IdOf(string path) => _files.TryGetValue(path, out var f) ? f.Id : null;
    public int? ModeOf(string path) => _files.TryGetValue(path, out var f) ? f.Mode : null;
    public void Set(string path, GitFile file) { _files[path] = file; _texts.TryRemove(path, out _); }

    /// <summary>Takes over a file of others, with its text if that has been read.</summary>
    public void Take(string path, IReadOnlyDictionary<string, string> from)
    {
        if (from is GitFiles files)
        {
            _files[path] = files._files[path];
            if (files._texts.TryGetValue(path, out var known)) _texts[path] = known;
        }
        else
        {
            var bytes = Encoding.UTF8.GetBytes(from[path]);
            Set(path, new GitFile(GitHash.Of(from[path]), Plain, () => bytes));
        }
    }

    public GitFiles Copy()
    {
        var copy = new GitFiles();
        foreach (var (path, file) in _files) copy._files[path] = file;
        foreach (var (path, text) in _texts) copy._texts[path] = text;
        return copy;
    }

    public void Remove(string path) { _files.Remove(path); _texts.TryRemove(path, out _); }

    /// <summary>Bigger than this, a file is taken as a whole: nobody writes so much by hand.</summary>
    private const int TooBig = 4 << 20;

    private static string TextOf(GitFile f)
    {
        if (f.Mode is not (Plain or Runnable) || f.Read == null) return Whole.Line(f);
        var bytes = f.Read();
        return bytes.Length > TooBig || bytes.AsSpan(0, Math.Min(bytes.Length, 8000)).IndexOf((byte)0) >= 0 || !System.Text.Unicode.Utf8.IsValid(bytes) ? Whole.Line(f) : Encoding.UTF8.GetString(bytes);
    }

    public string this[string path] => _texts.GetOrAdd(path, p => TextOf(_files[p]));
    public IEnumerable<string> Keys => _files.Keys;
    public IEnumerable<string> Values => _files.Keys.Select(k => this[k]);
    public int Count => _files.Count;
    public bool ContainsKey(string path) => _files.ContainsKey(path);

    /// <summary>Reads what has not been read yet, several files at a time.</summary>
    public void ReadAll() => Parallel.ForEach(_files.Keys.Where(k => !_texts.ContainsKey(k)).ToList(), k => { _ = this[k]; });

    public bool TryGetValue(string path, [System.Diagnostics.CodeAnalysis.MaybeNullWhen(false)] out string text)
    {
        text = _files.ContainsKey(path) ? this[path] : null;
        return text != null;
    }

    public IEnumerator<KeyValuePair<string, string>> GetEnumerator() => _files.Keys.Select(k => KeyValuePair.Create(k, this[k])).GetEnumerator();
    IEnumerator IEnumerable.GetEnumerator() => GetEnumerator();
}

/// <summary>The line that stands for a file that is no text.</summary>
public static class Whole
{
    private const string Mark = "\u0002git ";

    public static string Line(GitFile f) => $"{Mark}{f.Mode:x4} {f.Id}\n";

    public static bool Is(string text) => text.StartsWith(Mark, StringComparison.Ordinal);

    /// <summary>The contents a text stands for, or null for a text that is one. When two were changed at once, it is the first one.</summary>
    public static GitFile? Read(string text)
    {
        var at = text.IndexOf(Mark, StringComparison.Ordinal);
        if (at < 0 || at > 0 && !text.StartsWith("<<<<<<<", StringComparison.Ordinal)) return null;
        var line = text[(at + Mark.Length)..].Split('\n')[0].Split(' ');
        return line.Length == 2 && line[1].Length == 40 && int.TryParse(line[0], System.Globalization.NumberStyles.HexNumber, null, out var mode) ? new GitFile(line[1], mode, null) : null;
    }
}

/// <summary>The names git gives to contents.</summary>
public static class GitHash
{
    /// <summary>What git would call a file with this text.</summary>
    public static string Of(string text)
    {
        if (Whole.Read(text) is { } whole) return whole.Id;
        var size = Encoding.UTF8.GetByteCount(text);
        var head = Encoding.ASCII.GetBytes($"blob {size}\0");
        var all = new byte[head.Length + size];
        head.CopyTo(all, 0);
        Encoding.UTF8.GetBytes(text, all.AsSpan(head.Length));
        return Convert.ToHexStringLower(SHA1.HashData(all));
    }
}
