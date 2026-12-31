using System.Text;
using VersionControl.Engine;
using VersionControl.Git;
using VersionControl.Model;
using VersionControl.Storage;

namespace VersionControl.Share;

/// <summary>
/// What a cg-server gives and takes, for every other place that git can push to, such as GitHub: what commits stand for,
/// so that nobody has to work it out again, and marks, which no commit says. It is stored there as files that git does not
/// understand, in commits that only the name refs/cg/data leads to. As with a server, nothing of it counts until a commit
/// has been read with it and came out right.
///
///   start        the commit that ChangeGraph's history starts at
///   marks.json   the marks (SharedMarks)
///   packs/       packs of cg (Storage/Pack), each with what the ones before it do not have
///   notes/       a file for each note (NoteParcel): tasks, descriptions, purposes of files, and conversations that were shared
/// </summary>
public sealed class HiddenData
{
    private const string PacksIn = "packs/", NotesIn = "notes/", MarksFile = "marks.json", StartFile = "start", ReadmeFile = "README.md";

    /// <summary>GitHub takes no file of more than 100 MB.</summary>
    private const long Piece = 32 << 20;

    /// <summary>More packs than this are put together.</summary>
    internal static int Many = 40;

    private const string Readme = "This is data of ChangeGraph (cg): what the commits of this repository stand for, and what people have marked.\n" +
                                  "It saves everyone from working that out again. Nothing is lost when it is deleted (git push origin :refs/cg/data), except marks that nobody has fetched.\n";

    /// <summary>What was seen there the last time.</summary>
    private sealed class State
    {
        public string? Commit { get; set; }
        public string? Start { get; set; }

        /// <summary>File → its id for git.</summary>
        public SortedDictionary<string, string> Files { get; set; } = new(StringComparer.Ordinal);
        public Dictionary<string, long> Sizes { get; set; } = new();
        public SharedMarks? Marks { get; set; }
    }

    private readonly GitRepo _git;
    private readonly string _remote, _folder;
    private readonly bool _toPush;
    private State _state;
    private Dictionary<string, byte[]>? _names;

    private HiddenData(GitRepo git, string remote, bool toPush, bool anew)
    {
        (_git, _remote, _toPush) = (git, remote, toPush);
        _folder = Path.Combine(git.Dir, "cg-shared", Hashing.Sha256(git.AddressOf(remote, toPush))[..16]);
        try { _state = !anew && File.Exists(StatePath) ? Json.Read<State>(StatePath) : new(); }
        catch (CgException) { _state = new(); }
    }

    /// <param name="toPush">Whether it is about the address that is pushed to, which may be another one.</param>
    /// <param name="anew">Forgets what was seen before: whoever starts here has nothing of it.</param>
    /// <returns>Null when the settings of the repository say that nothing is to be shared this way: [cg] share = false.</returns>
    public static HiddenData? Of(GitRepo git, string remote, bool toPush, bool anew = false)
        => git.SharesHidden ? new HiddenData(git, remote, toPush, anew) : null;

    private string StatePath => Path.Combine(_folder, "seen.json");

    /// <summary>The commit that ChangeGraph's history starts at there, or null when there is nothing.</summary>
    public string? Start => _state.Start;

    // ---- getting it -----------------------------------------------------------------------------------

    /// <summary>For a fetch: lays ready what is new there, for the commits that come along.</summary>
    public HiddenLook Look => new(_state.Commit, Take, why =>
    {
        // The next time from the beginning.
        Save(new());
        Trouble = why;
    });

    /// <summary>Why it could not be read.</summary>
    public string? Trouble { get; private set; }

    /// <summary>The same by itself.</summary>
    public void Refresh(TransferWays ways)
    {
        try { if (!_git.Look(_remote, ways, Look, _toPush)) _state = new(); }
        catch (CgException) when (_state.Commit != null)
        {
            // It is not what comes after what was seen: once more, from the beginning.
            _state = new();
            _git.Look(_remote, ways, Look, _toPush);
        }
    }

    private void Take(string commit, IReadOnlyDictionary<string, string> files, Func<string, Stream?> open)
    {
        var next = new State { Commit = commit, Files = new(files.ToDictionary(), StringComparer.Ordinal) };
        // The packs are the same ones.
        foreach (var kind in new[] { PacksIn, NotesIn })
            if (files.TryGetValue(kind[..^1], out var folder) && folder == _state.Files.GetValueOrDefault(kind[..^1]))
                foreach (var (name, id) in _state.Files.Where(f => f.Key.StartsWith(kind, StringComparison.Ordinal))) next.Files[name] = id;
        byte[]? Read(string name)
        {
            if (!files.TryGetValue(name, out var id)) return null;
            using var from = open(id);
            if (from == null || from.Length > 256 << 20) return null;
            var bytes = new byte[from.Length];
            from.ReadExactly(bytes);
            return bytes;
        }
        bool Same(string name) => files.GetValueOrDefault(name) is { } id && _state.Files.GetValueOrDefault(name) == id;
        next.Start = Same(StartFile) ? _state.Start : Read(StartFile) is { } s && Encoding.ASCII.GetString(s).Trim() is { Length: 40 } c && c.All(char.IsAsciiHexDigitLower) ? c : null;
        try { next.Marks = Same(MarksFile) ? _state.Marks : Read(MarksFile) is { } m ? Repository.ReadMarks(m) : null; }
        catch (CgException) { next.Marks = null; } // of another version, or no marks at all
        Directory.CreateDirectory(_folder);
        foreach (var (name, id) in next.Files.Where(f => f.Key.StartsWith(PacksIn, StringComparison.Ordinal)).ToList())
        {
            if (File.Exists(NamesPath(id))) { next.Sizes[name] = _state.Sizes.GetValueOrDefault(name); continue; }
            using var from = open(id);
            if (from == null) { next.Files.Remove(name); continue; } // then it is as if it were not there, and is sent again
            next.Sizes[name] = from.Length;
            var file = Repository.FileForOffer(_git.Dir);
            try
            {
                using (var to = File.Create(file)) from.CopyTo(to);
                WriteNames(id, file);
                Repository.Offer(_git.Dir, file);
            }
            catch (InvalidDataException) { Files.Write(NamesPath(id), ""); } // no pack: nobody can use it
            finally { File.Delete(file); }
        }
        // They are kept, like those sent from here: after an undo, or when they are lost, they can be learned once more.
        foreach (var name in next.Files.Keys.Where(f => f.StartsWith(NotesIn, StringComparison.Ordinal) && !File.Exists(NotePath(f))).ToList())
        {
            if (!IsNoteName(name)) continue;
            if (Repository.ReadNote(Read(name)) is { } note && note.Note!.Id == name[NotesIn.Length..^5]) Files.Write(NotePath(name), Json.Pack(note));
        }
        Save(next);
    }

    private static bool IsNoteName(string file) => file.EndsWith(".json", StringComparison.Ordinal) && file[NotesIn.Length..^5] is { Length: > 1 and < 32 } id && id.All(char.IsAsciiLetterOrDigit);
    private string NotePath(string file) => Path.Combine(_folder, "notes", file[NotesIn.Length..]);

    /// <summary>Takes over the notes there that are not known here.</summary>
    private List<string> TakeNotes(Repository repo)
    {
        var known = repo.KnownNotes();
        return repo.LearnNotes(_state.Files.Keys.Where(f => f.StartsWith(NotesIn, StringComparison.Ordinal) && IsNoteName(f) && !known.Contains(f[NotesIn.Length..^5]) && File.Exists(NotePath(f)))
            .Select(f => Repository.ReadNote(File.ReadAllBytes(NotePath(f)))).OfType<NoteParcel>());
    }

    /// <summary>Takes over the marks there. Nothing is sent: those of this repository go along with the next push.</summary>
    /// <returns>What is new here.</returns>
    public List<string> TakeMarks(Repository repo) => _state.Marks == null || Start != repo.Start ? new() : repo.Together("sync", () =>
    {
        var theirs = Theirs(repo);
        var news = repo.SetMarks(repo.MergeMarks(_remote, theirs), _remote);
        repo.MarksAreShared(_remote, theirs);
        news.AddRange(TakeNotes(repo));
        return news;
    });

    /// <summary>The marks there, about the features that are there now.</summary>
    private SharedMarks Theirs(Repository repo)
    {
        var marks = _state.Marks ?? new();
        var theirs = new SharedMarks { Changes = marks.Changes, Decisions = marks.Decisions };
        foreach (var name in repo.FeaturesOf(_remote)) theirs.Features[name] = marks.Features.GetValueOrDefault(name) ?? new();
        return theirs;
    }

    // ---- sending it -----------------------------------------------------------------------------------

    /// <param name="Commits">How many were sent.</param>
    /// <param name="Marks">Whether marks were.</param>
    /// <param name="Notes">How many notes about tasks and files were.</param>
    /// <param name="No">Why nothing could be sent.</param>
    public sealed record Sent(int Commits, long Bytes, List<string> News, string? No = null, bool Marks = false, int Notes = 0);

    /// <summary>Sends what these commits stand for and the marks, as far as they are not there.</summary>
    /// <param name="there">The commit that holds the data there, as seen a moment ago.</param>
    public Sent Send(Repository repo, IEnumerable<string> tips, TransferWays ways, string? there) => repo.Together("sync", () =>
    {
        for (var tries = 0; ; tries++)
        {
            if (there == null) _state = new();
            else if (there != _state.Commit) Refresh(ways);
            if (Start != null && Start != repo.Start) return new Sent(0, 0, new(), $"its history starts at another commit there ({Start[..9]}, here {repo.Start[..9]})");
            var theirs = Theirs(repo);
            var both = repo.MergeMarks(_remote, theirs);
            var ids = repo.WhatIsLacking(tips, Lacks);
            var notes = repo.NotesToShare().Where(n => !_state.Files.ContainsKey(NotesIn + n + ".json")).ToList();
            if (ids.Count == 0 && notes.Count == 0 && Start != null && Json.Serialize(both) == Json.Serialize(theirs)) return Done(0, 0);

            var folder = Path.Combine(repo.Store.CacheDir, "send");
            var gone = Small(repo);
            var packs = repo.PackUp(ids.Concat(gone.SelectMany(g => NamesOf(_state.Files[g]))).ToList(), folder, Piece).ToList();
            try
            {
                var files = _state.Files.Where(f => f.Key.StartsWith(PacksIn, StringComparison.Ordinal) && !gone.Contains(f.Key)).Select(f => new HiddenFile(f.Key, f.Value)).ToList();
                files.AddRange(packs.Select(p => new HiddenFile(PacksIn + Path.GetFileName(p), null, File: p)));
                files.AddRange(_state.Files.Where(f => f.Key.StartsWith(NotesIn, StringComparison.Ordinal)).Select(f => new HiddenFile(f.Key, f.Value)));
                files.AddRange(notes.Select(n => new HiddenFile(NotesIn + n + ".json", null, Bytes: repo.NoteToSend(n))));
                files.Add(new(MarksFile, null, Bytes: Json.Pack(both)));
                files.Add(new(StartFile, null, Bytes: Encoding.ASCII.GetBytes(repo.Start + "\n")));
                files.Add(new(ReadmeFile, null, Bytes: Encoding.UTF8.GetBytes(Readme)));
                var (commit, named, no) = _git.PutHidden(_remote, ways, _state.Commit, files);
                if (commit == null)
                {
                    if (tries == 8) return new Sent(0, 0, new(), no ?? "others are pushing all the time");
                    if (tries > 0) Thread.Sleep(Random.Shared.Next(50, 400));
                    // Somebody else was faster, or it is not allowed: that shows in whether it is another one now.
                    var before = _state.Commit;
                    Refresh(ways);
                    there = _state.Commit;
                    if (no != null && there == before) return new Sent(0, 0, new(), no);
                    continue;
                }
                Directory.CreateDirectory(_folder);
                foreach (var n in notes) if (repo.NoteToSend(n) is { } sent) Files.Write(NotePath(NotesIn + n + ".json"), sent);
                var next = new State { Commit = commit, Start = repo.Start, Marks = both, Files = new(named, StringComparer.Ordinal), Sizes = _state.Sizes.Where(s => named.ContainsKey(s.Key)).ToDictionary() };
                foreach (var p in packs)
                {
                    WriteNames(named[PacksIn + Path.GetFileName(p)], p);
                    next.Sizes[PacksIn + Path.GetFileName(p)] = new FileInfo(p).Length;
                }
                Save(next);
                return Done(ids.Count(i => i.Length == 40), packs.Sum(p => new FileInfo(p).Length), Json.Serialize(both) != Json.Serialize(theirs), notes.Count);
            }
            finally { foreach (var p in packs) File.Delete(p); }

            Sent Done(int commits, long bytes, bool marks = false, int said = 0)
            {
                var news = repo.SetMarks(both, _remote);
                repo.MarksAreShared(_remote, both);
                news.AddRange(TakeNotes(repo));
                return new(commits, bytes, news, Marks: marks, Notes: said);
            }
        }
    });

    /// <summary>Which packs to put together: many small ones, as long as all that they hold is here.</summary>
    private List<string> Small(Repository repo)
    {
        var packs = _state.Files.Keys.Where(f => f.StartsWith(PacksIn, StringComparison.Ordinal)).OrderBy(f => _state.Sizes.GetValueOrDefault(f)).ToList();
        if (packs.Count < Many) return new();
        // Big ones stay as they are: what is replaced stays in the history there.
        while (packs.Count > 1 && _state.Sizes.GetValueOrDefault(packs[^1]) > packs.SkipLast(1).Sum(p => _state.Sizes.GetValueOrDefault(p))) packs.RemoveAt(packs.Count - 1);
        return packs.Where(p => repo.Lacks(NamesOf(_state.Files[p]).Where(n => n != repo.Start)).Count == 0).ToList();
    }

    // ---- what is in the packs there -------------------------------------------------------------------

    private string NamesPath(string id) => Path.Combine(_folder, id + ".names");

    private void WriteNames(string id, string pack)
    {
        using var p = new Pack(pack);
        if (!p.IndexIsWhole) throw new InvalidDataException("its index is damaged");
        var names = new byte[p.Count * 32];
        for (var i = 0; i < p.Count; i++) p.Name(i).CopyTo(names.AsSpan(i * 32));
        var part = NamesPath(id) + ".part";
        File.WriteAllBytes(part, names);
        File.Move(part, NamesPath(id), overwrite: true);
    }

    private Dictionary<string, byte[]> Names
        => _names ??= _state.Files.Where(f => f.Key.StartsWith(PacksIn, StringComparison.Ordinal)).Select(f => f.Value).Distinct().ToDictionary(id => id, id => File.Exists(NamesPath(id)) ? File.ReadAllBytes(NamesPath(id)) : []);

    private List<string> NamesOf(string id) => Names[id].Chunk(32).Select(n => Pack.Spelled(n)).ToList();

    /// <summary>Which of these are in none of the packs there.</summary>
    private List<string> Lacks(List<string> ids)
    {
        return ids.Where(id => Pack.NameOf(id) is var name && !Names.Values.Any(n => Find(n, name))).ToList();

        static bool Find(byte[] names, ReadOnlySpan<byte> name)
        {
            for (int lo = 0, hi = names.Length / 32 - 1; lo <= hi;)
            {
                var mid = (lo + hi) >>> 1;
                var c = names.AsSpan(mid * 32, 32).SequenceCompareTo(name);
                if (c == 0) return true;
                if (c < 0) lo = mid + 1; else hi = mid - 1;
            }
            return false;
        }
    }

    private void Save(State next)
    {
        (_state, _names) = (next, null);
        Directory.CreateDirectory(_folder);
        Json.Write(StatePath, next);
        var used = next.Files.Values.Select(id => id + ".names").Append("seen.json").ToHashSet(StringComparer.Ordinal);
        foreach (var old in Directory.GetFiles(_folder).Where(f => !used.Contains(Path.GetFileName(f)))) Files.Delete(old);
    }
}
