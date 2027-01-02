using VersionControl.Git;
using VersionControl.Model;
using VersionControl.Storage;

namespace VersionControl.Engine;

/// <param name="Along">The features whose code is there as well.</param>
/// <param name="Written">Files that were written or removed; the others were there like this already.</param>
/// <param name="Edits">Files with edits that are not recorded yet.</param>
/// <param name="Open">Files whose unrecorded edits are not in it, because another feature changed them, too.</param>
public sealed record FeatureExport(string Feature, IReadOnlyList<AlongFeature> Along, int Files, int Written, IReadOnlyList<string> Edits, IReadOnlyList<string> Open, IReadOnlyList<ConflictInfo> Conflicts, IReadOnlyList<string> Notes);

/// <summary>
/// A feature's branch does not have the code of others that it uses, so it does not build by itself. This puts all of it
/// into a folder of its own, to build and try it.
/// </summary>
public sealed partial class Repository
{
    private const string ExportList = ".cg-export";

    /// <summary>Writes a feature and those it needs into a folder; the same folder can be written again and again.</summary>
    public FeatureExport ExportFeature(string folder, string? feature = null)
    {
        using var _ = Lock("feature export");
        folder = Path.TrimEndingDirectorySeparator(Path.GetFullPath(folder));
        var name = feature != null ? Existing(feature) : Head;
        static bool Inside(string path, string of) => (path + Path.DirectorySeparatorChar).StartsWith(of + Path.DirectorySeparatorChar, OperatingSystem.IsWindows() ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal);
        if (Inside(folder, Store.Root) || Inside(Store.Root, folder)) throw new CgException($"{folder} is part of the project's own folder, or has it inside; choose another place");
        var list = Path.Combine(folder, ExportList);
        List<string> before = [];
        if (File.Exists(list)) before = File.ReadAllLines(list).Where(l => l.Length > 0 && !IsUnsafe(l)).ToList();
        else if (Directory.Exists(folder) && Directory.EnumerateFileSystemEntries(folder).Any()) throw new CgException($"{folder} is not empty, and what is in it is not from 'cg feature export'; choose another place");

        var f = Store.GetFeature(name);
        var with = new Along(this, FullSet(f), [name], tests: true);
        var snap = _materializer.Combine(with.Set);
        var files = FilesOf(snap, with.Features.Select(a => Store.GetFeature(a.Name).Tip).Prepend(f.Tip).OfType<string>().ToList());

        // What is being written at the moment counts as well.
        var (edits, open) = (new List<string>(), new List<string>());
        if (name == Head && Git.WorkDir != null && Edited().Count > 0)
        {
            var disk = Git.FilesOnDisk(out var edited);
            var tip = Git.FilesOf(f.Tip!);
            foreach (var path in edited.Order(StringComparer.Ordinal))
            {
                if (files.IdOf(path) != tip.IdOf(path)) { open.Add(path); continue; }
                if (disk.Get(path) is { } now) files.Set(path, now); else files.Remove(path);
                edits.Add(path);
            }
        }

        var written = 0;
        Directory.CreateDirectory(folder);
        // The list first: whatever happens, all that is here is known to be from cg.
        Storage.Files.Write(list, string.Concat(before.Union(files.Keys).Order(StringComparer.Ordinal).Select(p => p + "\n")));
        foreach (var path in before.Where(p => !files.ContainsKey(p)))
        {
            var at = Path.Combine(folder, path);
            if (!File.Exists(at)) continue;
            File.Delete(at);
            written++;
            for (var dir = Path.GetDirectoryName(at)!; Inside(dir, folder) && dir != folder && Directory.Exists(dir) && !Directory.EnumerateFileSystemEntries(dir).Any(); dir = Path.GetDirectoryName(dir)!) Directory.Delete(dir);
        }
        foreach (var (path, file) in files.Entries)
        {
            if (file.Read == null) continue;
            var (at, bytes) = (Path.Combine(folder, path), file.Read());
            // A file that is written again looks new to every build.
            if (File.Exists(at) && new FileInfo(at) is { LinkTarget: null } there && there.Length == bytes.Length && File.ReadAllBytes(at).AsSpan().SequenceEqual(bytes)) continue;
            GitRepo.Put(folder, path, file, bytes);
            written++;
        }
        Storage.Files.Write(list, string.Concat(files.Keys.Order(StringComparer.Ordinal).Select(p => p + "\n")));
        return new FeatureExport(name, with.Features, files.Count, written, edits, open, snap.Conflicts, [.. with.Notes, .. with.Doubts]);
    }

    /// <summary>Paths come from other people's changes, too: none leads out of the project or into .git.</summary>
    private static bool IsUnsafe(string path)
        => path.Length == 0 || Path.IsPathRooted(path) || path.Split('/', '\\').Any(p => p is "" or "." or ".." || p.TrimEnd('.', ' ').Equals(".git", StringComparison.OrdinalIgnoreCase) || OperatingSystem.IsWindows() && p.Contains(':'));
}
