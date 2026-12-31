using System.Text;
using VersionControl.Git.Transfer;
using VersionControl.Storage;

namespace VersionControl.Git;

/// <summary>Looks into the data that cg keeps in another repository, if it is not what was seen there the last time.</summary>
/// <param name="Seen">The commit that held it then.</param>
/// <param name="Take">
/// Gets the commit, its files with the ids of what is in them, and a way to read those that are new. A folder is among
/// them, under its name; when it is as it was in the commit that was seen, that is all there is about it.
/// </param>
/// <param name="Failed">Is told when it cannot be read. A fetch goes on without it.</param>
public sealed record HiddenLook(string? Seen, Action<string, IReadOnlyDictionary<string, string>, Func<string, Stream?>> Take, Action<string> Failed);

/// <summary>A file of the data that cg keeps in another repository: one that is there already goes by its id.</summary>
public sealed record HiddenFile(string Path, string? Id, string? File = null, byte[]? Bytes = null);

// What cg itself keeps in a repository that can only store git's own objects: files, in commits that no branch or tag leads
// to. Nobody gets them who does not ask, and here they are not kept: cg has it all in a better form.
public sealed partial class GitRepo
{
    public const string HiddenRef = "refs/cg/data";

    /// <summary>Whether cg may keep data of its own in other repositories: [cg] share = false says no.</summary>
    public bool SharesHidden => Setting("cg", "share")?.ToLowerInvariant() is not ("false" or "no" or "off" or "0");

    private static bool Differs(Offered there, HiddenLook look) => there.Refs.TryGetValue(HiddenRef, out var id) && id.ToString() != look.Seen;

    /// <returns>Whether there is such data.</returns>
    public bool Look(string remote, TransferWays ways, HiddenLook look, bool toPush = false)
    {
        using var there = Connect(AddressOf(remote, toPush), GitService.Upload, ways);
        Look(there, look);
        there.To.End();
        return there.Offered.Refs.ContainsKey(HiddenRef);
    }

    private static void Look(Connected there, HiddenLook look)
    {
        if (!Differs(there.Offered, look)) return;
        var id = there.Offered.Refs[HiddenRef];
        there.Client.Look(id, look.Seen is { } s ? ObjectId.Parse(s) : null, find =>
        {
            byte[] Read(ObjectId x, GitObjectKind kind)
            {
                using var o = find(x) ?? throw new InvalidDataException($"{x} did not come");
                return o.Kind == kind && o.Length <= 16 << 20 ? o.Bytes() : throw new InvalidDataException($"{x} is not what it should be");
            }
            var files = new Dictionary<string, string>(StringComparer.Ordinal);
            void Folder(ObjectId tree, string at, int depth)
            {
                foreach (var item in ObjectReader.TreeOf(Read(tree, GitObjectKind.Tree)))
                {
                    files[at + item.Name] = item.Id.ToString();
                    if (!item.IsTree || depth == 3) continue;
                    using (var there = find(item.Id)) if (there == null) continue;
                    Folder(item.Id, at + item.Name + "/", depth + 1);
                }
            }
            Folder(ObjectReader.CommitOf(Read(id, GitObjectKind.Commit)).Tree, "", 0);
            look.Take(id.ToString(), files, x =>
            {
                var o = find(ObjectId.Parse(x));
                if (o == null) return null;
                o.Content.Position = 0;
                return o.Content;
            });
        });
    }

    /// <summary>Replaces the data in another repository, if it is still what was seen there.</summary>
    /// <returns>The commit it is now and the ids of the files; or null when somebody else was faster; or why it is refused.</returns>
    public (string? Commit, Dictionary<string, string> Files, string? No) PutHidden(string remote, TransferWays ways, string? seen, IReadOnlyList<HiddenFile> files)
    {
        var objects = new List<(ObjectId Id, GitObjectKind Kind, Func<Stream> Open)>();
        ObjectId Plain(GitObjectKind kind, byte[] bytes)
        {
            var id = GitObject.HashPayload(_repo.Format, kind, bytes);
            objects.Add((id, kind, () => new MemoryStream(bytes)));
            return id;
        }
        var ids = new Dictionary<string, string>(StringComparer.Ordinal);
        foreach (var f in files)
        {
            if (f.File != null)
            {
                using var from = File.OpenRead(f.File);
                var id = WorktreeReader.HashBlob(from, _repo.Format, default);
                objects.Add((id, GitObjectKind.Blob, () => File.OpenRead(f.File)));
                ids[f.Path] = id.ToString();
            }
            else ids[f.Path] = f.Bytes != null ? Plain(GitObjectKind.Blob, f.Bytes).ToString() : f.Id!;
        }

        var entries = ids.Select(f => new GitTreeEntry(new GitPath(f.Key), GitFileMode.Regular, ObjectId.Parse(f.Value))).OrderBy(e => e.Path).ToArray();
        var tree = _repo.BuildTree(entries, default, (folder, bytes) =>
        {
            var id = Plain(GitObjectKind.Tree, bytes.ToArray());
            if (folder.Length > 0) ids[Encoding.UTF8.GetString(folder[..^1])] = id.ToString();
            return id;
        });
        var time = DateTimeOffset.UtcNow.ToUnixTimeSeconds();
        var commit = Plain(GitObjectKind.Commit, Encoding.UTF8.GetBytes($"tree {tree}\n{(seen != null ? $"parent {seen}\n" : "")}author ChangeGraph <changegraph@localhost> {time} +0000\ncommitter ChangeGraph <changegraph@localhost> {time} +0000\n\nChangeGraph data\n"));

        using var there = Connect(AddressOf(remote, toPush: true), GitService.Receive, ways);
        if ((there.Offered.Refs.TryGetValue(HiddenRef, out var now) ? now.ToString() : null) != seen) { there.To.End(); return (null, ids, null); }
        var no = there.Client.Put([(HiddenRef, seen != null ? ObjectId.Parse(seen) : null, commit)], file =>
        {
            using var writer = new PackWriter(file, _repo.Format, leaveOpen: true);
            foreach (var (id, kind, open) in objects.DistinctBy(o => o.Id))
            {
                using var o = new GitObject(id, kind, open());
                writer.Add(o, default);
            }
            writer.Finish(default);
        });
        there.To.End();
        return no.TryGetValue(HiddenRef, out var why) ? (null, ids, why) : (commit.ToString(), ids, null);
    }
}
