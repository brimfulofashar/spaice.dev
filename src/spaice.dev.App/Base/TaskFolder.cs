using VersionControl.Git;
using VersionControl.Storage;

namespace spaice.dev.App.Base;

/// <summary>A folder that work is done in: the edits in it that aren't recorded yet.</summary>
public interface IWorkFolder
{
    string Folder { get; }

    /// <summary>The files whose content differs from what is recorded.</summary>
    List<string> DirtyFiles();

    /// <summary>What the edits do to each file: A (new), M (edited) or D (deleted).</summary>
    Dictionary<string, string> PendingActs();

    /// <summary>A file as it is in the folder, or null when it isn't there.</summary>
    string? DiskText(string path);

    /// <summary>The file before the edits, or null when it wasn't there.</summary>
    string? BaseText(string path);

    /// <summary>Forgets what was read and looks at the folder again.</summary>
    void LookAgain();
}

/// <summary>The edits in a folder at one moment.</summary>
public sealed class FolderEdits(GitFiles files, List<string> paths, GitFiles before)
{
    public IReadOnlyList<string> Paths => paths;

    /// <summary>A file with the edits, or null when it isn't there.</summary>
    public string? Now(string path) => files.ContainsKey(path) ? files[path] : null;

    /// <summary>The file before them, or null when it wasn't there.</summary>
    public string? Before(string path) => before.ContainsKey(path) ? before[path] : null;
}

/// <summary>
/// The folder one task works in: a copy of its feature's files, beside the app's own data, so that tasks don't get in
/// each other's way or the user's. For git it is a linked worktree of the project's repository (as "git worktree add"
/// makes), which shares its history and is on no branch: it holds a commit of the feature and the task's edits.
/// <para>
/// ChangeGraph itself must not be opened in it: it would take the folder's commit for the project's. What is done here is
/// recorded through the project's <see cref="Solution"/>.
/// </para>
/// </summary>
public sealed class TaskFolder : IWorkFolder
{
    /// <summary>The marks around two versions of the same lines, as ChangeGraph writes them (see Repository.RecordElsewhere).</summary>
    private const string FirstMark = "<<<<<<< ", LastMark = ">>>>>>> ";

    private readonly object _gate = new();
    private readonly string _link;
    private (GitFiles Files, List<string> Edited, GitFiles Base)? _look;

    private TaskFolder(string folder, string link, string commit) => (Folder, _link, Commit) = (folder, link, commit);

    public string Folder { get; }

    /// <summary>The commit of the feature that the edits are made on.</summary>
    public string Commit { get; private set; }

    // ---------- making and removing it ----------

    /// <summary>Where the project's repository keeps what it knows of this folder.</summary>
    private static string LinkOf(string gitDir, string folder) => Path.Combine(gitDir, "worktrees", "spaice-" + Path.GetFileName(folder));

    private static string GitFile(string folder) => Path.Combine(folder, ".git");

    /// <summary>The folder as it was left, or null when it isn't there (any more).</summary>
    public static TaskFolder? Open(string folder, string gitDir, string commit)
        => File.Exists(GitFile(folder)) && Directory.Exists(LinkOf(gitDir, folder)) ? new(folder, LinkOf(gitDir, folder), commit) : null;

    /// <summary>A folder that nothing is kept of elsewhere, as it was left: at the commit the repository has for it. Null when it isn't there.</summary>
    public static TaskFolder? Reopen(string folder, string gitDir)
        => Path.Combine(LinkOf(gitDir, folder), "HEAD") is var head && File.Exists(head) && File.ReadAllText(head).Trim() is { Length: >= 40 } commit && commit.All(char.IsAsciiHexDigit)
            ? Open(folder, gitDir, commit) : null;

    /// <summary>Makes the folder with the files of a commit.</summary>
    public static TaskFolder Make(string folder, string gitDir, string commit)
    {
        if (Directory.Exists(folder)) Remove(folder);
        if (Directory.Exists(folder)) throw new CgException($"The task's folder {folder} is still there from before and can't be removed: a program may be using it. Close it and try again.");
        var link = LinkOf(gitDir, folder);
        try
        {
            Directory.CreateDirectory(folder);
            Directory.CreateDirectory(link);
            File.WriteAllText(Path.Combine(link, "HEAD"), commit + "\n");
            File.WriteAllText(Path.Combine(link, "commondir"), "../..\n");
            File.WriteAllText(Path.Combine(link, "gitdir"), GitFile(folder).Replace('\\', '/') + "\n");
            File.WriteAllText(GitFile(folder), "gitdir: " + link.Replace('\\', '/') + "\n");
            GitRepo.Open(folder).Show(null, null, commit, careful: false);
            return new(folder, link, commit);
        }
        catch
        {
            try { Remove(folder); } catch (Exception e) when (e is IOException or UnauthorizedAccessException) { /* what went wrong first is told */ }
            throw;
        }
    }

    /// <summary>
    /// Deletes the folder with all in it, and what the repository knows of it. Its .git file goes last, so that a folder
    /// that could only be deleted in part is known for one (see <see cref="IsLeftOver"/>).
    /// </summary>
    public static void Remove(string folder)
    {
        if (!Directory.Exists(folder)) return;
        if (LinkIn(folder) is { } link && Directory.Exists(link)) Delete(link);
        foreach (var entry in new DirectoryInfo(folder).EnumerateFileSystemInfos().Where(e => e.Name != ".git").ToList())
            if (entry is DirectoryInfo dir) Delete(dir.FullName);
            else { entry.Attributes = FileAttributes.Normal; entry.Delete(); }
        Delete(folder);
    }

    /// <summary>Where the folder's .git file says the repository keeps what it knows of it: only a place as this class makes one.</summary>
    private static string? LinkIn(string folder)
        => File.Exists(GitFile(folder)) && File.ReadAllText(GitFile(folder)).Trim() is var text && text.StartsWith("gitdir: ", StringComparison.Ordinal)
           && text["gitdir: ".Length..] is var link && Path.GetFileName(link) == "spaice-" + Path.GetFileName(folder) ? link : null;

    /// <summary>Whether the repository, which is there, knows nothing of the folder: it was being removed, and some of it couldn't be.</summary>
    public static bool IsLeftOver(string folder)
    {
        if (!File.Exists(GitFile(folder))) return true;
        return LinkIn(folder) is { } link && !Directory.Exists(link) && Path.GetDirectoryName(Path.GetDirectoryName(link)) is { } git && File.Exists(Path.Combine(git, "HEAD"));
    }

    /// <summary>Deletes a folder, read-only files included; links in it are deleted, not what they lead to.</summary>
    private static void Delete(string dir)
    {
        var top = new DirectoryInfo(dir);
        if (!top.Exists) return;
        if (top.LinkTarget is null)
            foreach (var file in top.EnumerateFiles("*", new EnumerationOptions { RecurseSubdirectories = true, AttributesToSkip = FileAttributes.ReparsePoint, IgnoreInaccessible = true }))
                if (file.IsReadOnly) file.IsReadOnly = false;
        top.Delete(recursive: top.LinkTarget is null);
    }

    // ---------- what is in it ----------

    /// <summary>
    /// Says again that the folder is at its commit, on no branch: an agent that commits or switches there would hide its
    /// edits otherwise.
    /// </summary>
    private void HoldHead()
    {
        var head = Path.Combine(_link, "HEAD");
        if (File.ReadAllText(head).Trim() != Commit) File.WriteAllText(head, Commit + "\n");
    }

    private (GitFiles Files, List<string> Edited, GitFiles Base) Look()
    {
        lock (_gate)
        {
            if (_look is { } had) return had;
            if (!Directory.Exists(Folder)) throw new CgException($"The task's folder {Folder} is not there any more.");
            HoldHead();
            var git = GitRepo.Open(Folder);
            var files = git.FilesOnDisk(out var edited);
            var look = (files, edited, git.FilesOf(Commit));
            _look = look;
            return look;
        }
    }

    /// <summary>The edits as they were read last.</summary>
    public FolderEdits Edits()
    {
        var (files, edited, before) = Look();
        return new(files, edited, before);
    }

    /// <summary>
    /// The edits as they are now, while an agent goes on making them: nothing is kept of it, and nobody waits for it. What
    /// an agent commits there isn't seen until the folder is looked at again after its run.
    /// </summary>
    public FolderEdits Peek()
    {
        var git = GitRepo.Open(Folder);
        var files = git.FilesOnDisk(out var edited);
        return new(files, edited, git.FilesOf(Commit));
    }

    /// <summary>
    /// Reads the edits anew while an agent goes on making them, and nobody waits for it: what was read before is there until
    /// then. Returns whether they are different now. An agent that commits there hides its edits until its run ends (see
    /// <see cref="HoldHead"/>), so what was read before it did stays.
    /// </summary>
    public bool Glance()
    {
        var git = GitRepo.Open(Folder);
        if (git.HeadCommit != Commit) return false;
        var look = (Files: git.FilesOnDisk(out var edited), Edited: edited, Base: git.FilesOf(Commit));
        lock (_gate)
        {
            var same = _look is { } had && had.Edited.ToHashSet(StringComparer.Ordinal).SetEquals(edited) && edited.TrueForAll(p => had.Files.IdOf(p) == look.Files.IdOf(p));
            _look = look;
            return !same;
        }
    }

    public void LookAgain()
    {
        lock (_gate)
        {
            _look = null;
            Look();
        }
    }

    public List<string> DirtyFiles() => Look().Edited;

    public bool IsDirty => DirtyFiles().Count > 0;

    /// <summary>What tells these edits from any others: the same ones on the same commit have the same.</summary>
    public string EditsId => Look() is var (files, edited, _) ? string.Join('\n', edited.Order(StringComparer.Ordinal).Select(p => $"{p} {files.IdOf(p)}").Prepend(Commit)) : "";

    public string? DiskText(string path) => Look().Files is var files && files.ContainsKey(path) ? files[path] : null;

    public string? BaseText(string path) => Look().Base is var files && files.ContainsKey(path) ? files[path] : null;

    public Dictionary<string, string> PendingActs()
    {
        var (files, edited, was) = Look();
        return edited.ToDictionary(p => p, p => !was.ContainsKey(p) ? "A" : !files.ContainsKey(p) ? "D" : "M");
    }

    /// <summary>The edited files that still have two versions of the same lines marked in them.</summary>
    public List<string> Marked() => DirtyFiles().Where(IsMarked).ToList();

    private bool IsMarked(string path)
        => DiskText(path) is { } text && !Solution.IsBinary(text) && text.Contains(FirstMark, StringComparison.Ordinal)
           && text.Split('\n') is var lines && lines.Any(l => l.StartsWith(FirstMark, StringComparison.Ordinal)) && lines.Any(l => l.StartsWith(LastMark, StringComparison.Ordinal))
           && !(BaseText(path) is { } was && was.Contains("\n" + LastMark, StringComparison.Ordinal));

    // ---------- changing it ----------

    /// <summary>Puts the feature's newest files in the folder, which has no edits.</summary>
    public void MoveTo(string commit)
    {
        lock (_gate)
        {
            if (commit == Commit) return;
            HoldHead();
            GitRepo.Open(Folder).Show(null, Commit, commit, careful: true);
            (Commit, _look) = (commit, null);
        }
    }

    /// <summary>All files as they are in the folder, as a tree in the project's repository.</summary>
    public string Stage()
    {
        lock (_gate)
        {
            HoldHead();
            return GitRepo.Open(Folder).StageAll();
        }
    }

    /// <summary>Goes on from another commit of the feature, with the files the task's edits and that commit give together.</summary>
    /// <param name="made">A commit of the folder as it is.</param>
    /// <param name="together">A commit with the files of both.</param>
    public void Combine(string made, string together, string on)
    {
        lock (_gate)
        {
            GitRepo.Open(Folder).Show(null, made, together, careful: true);
            (Commit, _look) = (on, null);
            HoldHead();
        }
    }

    /// <summary>Throws away the edits: the files go back to the commit's.</summary>
    public void Discard()
    {
        lock (_gate)
        {
            HoldHead();
            GitRepo.Open(Folder).Discard(Commit);
            _look = null;
        }
    }

    /// <summary>Takes over the edits of the solution folder, which holds the same commit: they are in this one afterwards.</summary>
    public void Take(Solution from, IReadOnlyCollection<string> files)
    {
        lock (_gate)
        {
            foreach (var path in files)
            {
                var (there, here) = (Path.Combine(from.Folder, path), Path.Combine(Folder, path));
                if (File.Exists(there))
                {
                    Directory.CreateDirectory(Path.GetDirectoryName(here)!);
                    File.Copy(there, here, overwrite: true);
                }
                else File.Delete(here);
            }
            _look = null;
            // Only what has arrived may go there.
            foreach (var path in files)
                if (DiskText(path) != from.DiskText(path)) throw new CgException($"{path} couldn't be moved to the task's folder.");
        }
    }

    /// <summary>Hands edits over to another task's folder, where the files are as they were here before: they are in that one afterwards, and no longer in this.</summary>
    public void Give(TaskFolder to, IReadOnlyCollection<string> files)
    {
        lock (to._gate)
        {
            foreach (var path in files) Put(Path.Combine(Folder, path), Path.Combine(to.Folder, path));
            to._look = null;
            // Only what has arrived may go here.
            foreach (var path in files)
                if (to.DiskText(path) != DiskText(path)) throw new CgException($"{path} couldn't be moved to the other task's folder.");
        }
        lock (_gate)
        {
            var was = Look().Base;
            foreach (var path in files)
                if (was.Get(path)?.Read is { } read) File.WriteAllBytes(Path.Combine(Folder, path), read());
                else File.Delete(Path.Combine(Folder, path));
            _look = null;
        }

        static void Put(string from, string at)
        {
            if (!File.Exists(from)) { File.Delete(at); return; }
            Directory.CreateDirectory(Path.GetDirectoryName(at)!);
            File.Copy(from, at, overwrite: true);
        }
    }

    /// <summary>Copies the edited files elsewhere, as they were before the edits and as they are now.</summary>
    public void CopyEdits(string was, string now)
    {
        lock (_gate)
        {
            var look = Look();
            Directory.CreateDirectory(was);
            Directory.CreateDirectory(now);
            foreach (var path in look.Edited)
            {
                if (look.Base.Get(path)?.Read is { } read)
                {
                    Directory.CreateDirectory(Path.GetDirectoryName(Path.Combine(was, path))!);
                    File.WriteAllBytes(Path.Combine(was, path), read());
                }
                if (File.Exists(Path.Combine(Folder, path))) CopyFile(Path.Combine(Folder, path), Path.Combine(now, path));
            }
        }
    }

    /// <summary>Puts edited files in the folder; those that aren't among them there are deleted.</summary>
    public void PutEdits(string now, IEnumerable<string> paths)
    {
        lock (_gate)
        {
            foreach (var path in paths)
                if (File.Exists(Path.Combine(now, path))) CopyFile(Path.Combine(now, path), Path.Combine(Folder, path));
                else File.Delete(Path.Combine(Folder, path));
            _look = null;
        }
    }

    private static void CopyFile(string file, string to)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(to)!);
        File.Copy(file, to, overwrite: true);
    }

    /// <summary>
    /// Copies files and folders that git ignores, such as .env, from the solution folder: they are in no commit. Returns
    /// those that couldn't be copied, with why.
    /// </summary>
    public List<string> Copy(string from, IEnumerable<string> what)
    {
        var problems = Copy(from, Folder, what);
        lock (_gate) _look = null;
        return problems;
    }

    /// <summary>A file's or folder's path from <paramref name="folder"/>, or null when it isn't in there, or is git's.</summary>
    public static string? Inside(string folder, string name)
    {
        var inside = Path.GetRelativePath(folder, Path.GetFullPath(Path.Combine(folder, name)));
        return Path.IsPathRooted(inside) || inside is "." or ".." || inside.StartsWith(".." + Path.DirectorySeparatorChar, StringComparison.Ordinal)
            || inside.Split(Path.DirectorySeparatorChar)[0].Equals(".git", StringComparison.OrdinalIgnoreCase) ? null : inside;
    }

    /// <summary>Deletes files and folders in one of the app's own folders, such as what an earlier build made there.</summary>
    public static void Clear(string folder, IEnumerable<string> what)
    {
        foreach (var path in what.Select(name => Inside(folder, name)).OfType<string>().Select(inside => Path.Combine(folder, inside)))
            if (Directory.Exists(path)) Delete(path);
            else if (File.Exists(path)) { File.SetAttributes(path, FileAttributes.Normal); File.Delete(path); }
    }

    /// <summary>Copies files and folders that git ignores from the solution folder into another; returns those that couldn't be, with why.</summary>
    public static List<string> Copy(string from, string into, IEnumerable<string> what)
    {
        var problems = new List<string>();
        foreach (var name in what)
        {
            if (Inside(from, name) is not { } inside) { problems.Add($"{name} (not in the solution folder)"); continue; }
            var path = Path.Combine(from, inside);
            try
            {
                if (File.Exists(path)) CopyFile(path, Path.Combine(into, inside));
                else if (Directory.Exists(path))
                    foreach (var file in Directory.EnumerateFiles(path, "*", new EnumerationOptions { RecurseSubdirectories = true, AttributesToSkip = FileAttributes.ReparsePoint }))
                        CopyFile(file, Path.Combine(into, Path.GetRelativePath(from, file)));
                else problems.Add($"{name} (not there)");
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException) { problems.Add($"{name} ({e.Message})"); }
        }
        return problems;
    }
}
