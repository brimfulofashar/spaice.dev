using System.Text;
using VersionControl.Model;
using VersionControl.Storage;
using VersionControl.Syntax;

namespace VersionControl.Engine;

/// <param name="Problems">What is wrong (still, after a repair).</param>
/// <param name="Repaired">What was put right.</param>
/// <param name="Remarks">What is worth knowing and nothing to worry about.</param>
public sealed record VerifyReport(string Checked, List<string> Problems, List<string> Repaired, List<string> Remarks);

/// <summary>
/// cg verify: whether everything in .git/cg is what was written, fits together and says the same as git's commits,
/// worked out from the stored changes and without the cache. With a repair, what is damaged or missing is taken from
/// other packs or read again from the git commits, which give the same changes every time.
/// </summary>
public sealed partial class Repository
{
    public static VerifyReport Verify(string path, bool repair = false, LanguageRegistry? languages = null)
    {
        var repo = Open(path, languages, asItIs: true);
        using var busy = repo.Store.Lock("verify");
        repo._lockDepth++; // recovery is part of what is looked at
        var checks = new Checks(repo);
        var found = checks.Run();
        var repaired = new List<string>();
        // Everything anew after each round: a change that is back may name texts that are not. It ends when nothing more is found.
        for (var round = 0; repair && round < 5 && (found.Problems.Count > 0 || checks.Leftovers.Count > 0); round++)
        {
            var done = checks.Repair().Except(repaired).ToList();
            repaired.AddRange(done);
            var again = Open(path, languages, asItIs: true);
            again._lockDepth++;
            repo.Store.Close();
            repo = again;
            checks = new Checks(again);
            found = checks.Run();
            if (done.Count == 0) break;
        }
        repo.Store.Close();
        return found with { Repaired = repaired };
    }

    private sealed class Checks(Repository repo)
    {
        private readonly RepoStore _store = repo.Store;
        private readonly List<string> _problems = new(), _remarks = new();
        private readonly List<string> _done = new();

        /// <summary>Texts and changes that are damaged or missing, with what needs them.</summary>
        private readonly SortedDictionary<string, List<string>> _lost = new(StringComparer.Ordinal);
        private readonly HashSet<string> _damaged = new(StringComparer.Ordinal);
        private readonly HashSet<Pack> _bad = new();
        private readonly Dictionary<string, string?> _badRefs = new(StringComparer.Ordinal);

        /// <summary>Refs that are not what the last operation left: no command did that.</summary>
        private readonly Dictionary<string, string> _unlogged = new(StringComparer.Ordinal);
        private bool _logHead, _cache, _format;
        public List<string> Leftovers { get; } = new();

        private static string Name(string id) => id.Length == 40 ? "what commit " + id[..9] + " stands for" : (id.Length == 64 ? "text " : id.StartsWith('d') ? "decision " : "change ") + Ids.Short(id);

        private void Lost(string id, string neededBy)
        {
            if (!_lost.TryGetValue(id, out var by)) _lost[id] = by = new List<string>();
            if (!by.Contains(neededBy)) by.Add(neededBy);
        }

        private T? Try<T>(string what, Func<T> read) where T : class
        {
            try { return read(); }
            catch (Exception e) when (e is CgException or IOException or InvalidDataException or System.Text.Json.JsonException) { _problems.Add($"{what}: {e.Message.Split('\n')[0]}"); return null; }
        }

        public VerifyReport Run()
        {
            Packs();
            Unfinished();
            var (features, releases) = Refs();
            var operations = Log();
            var whole = Contents(features, releases);
            if (whole) Snapshots(features, releases);
            CollectLeftovers();
            foreach (var (id, by) in _lost)
                _problems.Add($"{Name(id)} is {(_damaged.Contains(id) ? "damaged" : "missing")}" + (by.Count > 0 ? $"; needed by {string.Join(", ", by.Take(4))}{(by.Count > 4 ? $" and {by.Count - 4} more" : "")}" : ""));
            var packs = _store.Packs.Packs;
            return new VerifyReport($"{packs.Sum(p => p.Count):N0} texts and changes in {packs.Count} pack(s), {features.Count} feature(s), {releases.Count} release(s), {operations} operation(s)", _problems, new(), _remarks);
        }

        // ---- the packs --------------------------------------------------------------------------------

        private void Packs()
        {
            foreach (var (path, why) in _store.Packs.Damaged) _problems.Add($"packs/{Path.GetFileName(path)} cannot be read ({why})");
            foreach (var p in _store.Packs.Packs)
            {
                if (!p.IndexIsWhole) { _problems.Add($"the index of packs/{Path.GetFileName(p.Path)} is damaged"); _bad.Add(p); }
                foreach (var i in Enumerable.Range(0, p.Count).AsParallel().Where(i => !p.IsWhole(i) || p.Kind(i) == PackKind.Object && !p.Sum(i).SequenceEqual(p.Name(i))).ToList())
                {
                    _bad.Add(p);
                    var id = p.Kind(i) == PackKind.Object ? Convert.ToHexStringLower(p.Name(i)) : Pack.IdOf(p.Name(i));
                    if (Whole(id) == null) { _damaged.Add(id); if (!_lost.ContainsKey(id)) _lost[id] = new List<string>(); }
                    else _problems.Add($"a copy of {Name(id)} is damaged; there is a good one in another pack");
                }
            }
        }

        /// <summary>A good copy of an entry in one of the packs, if there is one.</summary>
        private Pack.Entry? Whole(string id)
        {
            byte[] name;
            try { name = Pack.NameOf(id); } catch (CgException) { return null; }
            foreach (var p in _store.Packs.Packs)
                if (p.Find(name) is >= 0 and var at && p.IsWhole(at) && (p.Kind(at) != PackKind.Object || p.Sum(at).SequenceEqual(name)))
                    return new Pack.Entry(name, p.Kind(at), p.Raw(at), p.Plain(at), p.Sum(at).ToArray());
            return null;
        }

        private void Unfinished()
        {
            if (!_store.WasCutOff) return;
            try
            {
                _store.TakeBackUnfinished();
                repo.FinishWorkdir();
            }
            catch (Exception e) when (e is CgException or IOException) { _problems.Add($"the last command was cut off and cannot be taken back: {e.Message.Split('\n')[0]}"); }
            _remarks.AddRange(_store.Notes);
            _store.Notes.Clear();
        }

        // ---- features, releases and the log --------------------------------------------------------------

        private (List<Feature>, List<Release>) Refs()
        {
            if (!_store.FormatIsWhole) { _problems.Add("cg/format, which says how cg's data is laid out, is damaged or missing"); _format = true; }
            var last = LastOperation();
            var features = new List<Feature>();
            var releases = new List<Release>();
            var here = Directory.EnumerateFiles(_store.RefsFolder, "*", SearchOption.AllDirectories).Where(f => !Files.IsPartial(f) && !f.EndsWith(".tmp", StringComparison.Ordinal))
                .Select(f => Path.GetRelativePath(_store.RefsFolder, f).Replace('\\', '/')).ToHashSet(StringComparer.Ordinal);
            foreach (var (name, hash) in last?.After ?? new())
                if (!here.Contains(name)) { _problems.Add($"refs/{name} is missing"); _badRefs[name] = hash; }
            foreach (var name in here.Order(StringComparer.Ordinal))
            {
                try
                {
                    var bytes = Files.Read(Path.Combine(_store.RefsFolder, name));
                    if (last?.After.GetValueOrDefault(name) is { } logged && Hashing.Sha256(Files.ReadText(Path.Combine(_store.RefsFolder, name))) != logged) _unlogged[name] = logged;
                    void Named(string inside, string folder) { if (folder + inside + ".json" != name) throw new CgException($"it says it is '{inside}'"); }
                    if (name.StartsWith("features/", StringComparison.Ordinal)) { var f = Json.Unpack<Feature>(bytes); Named(f.Name, "features/"); features.Add(f); }
                    else if (name.StartsWith("releases/", StringComparison.Ordinal)) { var r = Json.Unpack<Release>(bytes); Named(r.Name, "releases/"); releases.Add(r); }
                    else if (name == "status.json") Json.Unpack<StatusTable>(bytes);
                    else if (name == "notes.json") foreach (var id in Json.Unpack<NoteTable>(bytes).Known) _notes.Add(id);
                    else if (name == "decisions.json") foreach (var id in Json.Unpack<DecisionTable>(bytes).Known) _decisions.Add(id);
                }
                catch (Exception e) when (e is System.Text.Json.JsonException or CgException or NullReferenceException)
                {
                    _problems.Add($"refs/{name} is damaged ({e.Message.Split('\n')[0]})");
                    _badRefs[name] = last?.After.GetValueOrDefault(name);
                }
            }
            foreach (var f in features)
            {
                if (f.Parent != null && features.All(p => p.Name != f.Parent)) _problems.Add($"/{f.Name} is in /{f.Parent}, which is not there");
                if (f.Parent == null && f.BaseRelease != null && releases.All(r => r.Name != f.BaseRelease)) _problems.Add($"/{f.Name} builds on release {f.BaseRelease}, which is not there");
            }
            if (!_badRefs.ContainsKey("head"))
            {
                if (!_store.HasHead) { if (repo.Git.WorkDir == null) return (features, releases); _problems.Add("refs/head is missing"); _badRefs["head"] = last?.After.GetValueOrDefault("head"); }
                else if (features.All(f => f.Name != _store.Head) && !_badRefs.ContainsKey($"features/{_store.Head}.json")) { _problems.Add($"the current feature, '/{_store.Head}', is not there"); _badRefs["head"] = last?.After.GetValueOrDefault("head"); }
            }
            return (features, releases);
        }

        private readonly HashSet<string> _notes = new(StringComparer.Ordinal);
        private readonly HashSet<string> _decisions = new(StringComparer.Ordinal);

        private Operation? ReadOperation(string id)
        {
            var file = Path.Combine(_store.OplogFolder, id + ".json");
            try { return id.Length > 0 && File.Exists(file) && Json.Unpack<Operation>(Files.Read(file)) is { } op && op.Id == id ? op : null; }
            catch (System.Text.Json.JsonException) { return null; }
        }

        /// <summary>The operation the log ends with; the latest one that can be read when that is not known.</summary>
        private Operation? LastOperation() => _store.OplogHead is { } head && ReadOperation(head) is { } op ? op : Newest();

        private Operation? Newest()
            => Directory.EnumerateFiles(_store.OplogFolder, "o*.json").Select(f => ReadOperation(Path.GetFileNameWithoutExtension(f))).OfType<Operation>().MaxBy(o => o.Time);

        private int Log()
        {
            var head = _store.OplogHead;
            if (head == null || ReadOperation(head) == null)
            {
                if (Newest() == null && head == null) { _problems.Add("the operation log is empty"); return 0; }
                _problems.Add(head == null ? "the operation log does not say where it ends" : $"operation {Ids.Short(head)}, the last one, is {(File.Exists(Path.Combine(_store.OplogFolder, head + ".json")) ? "damaged" : "missing")}");
                _logHead = true;
            }
            var count = 0;
            var gone = 0;
            var had = new HashSet<string>(StringComparer.Ordinal);
            for (var op = LastOperation(); op != null; )
            {
                count++;
                foreach (var h in op.Before.Values.Concat(op.After.Values).Distinct())
                    if (!had.Contains(h) && (_damaged.Contains(h) || !_store.Objects.Has(h))) { Lost(h, $"operation {Ids.Short(op.Id)} of the log"); gone++; }
                    else had.Add(h);
                if (op.Parent == null) break;
                var before = ReadOperation(op.Parent);
                if (before == null) _remarks.Add($"the operation log goes back to {Ids.Short(op.Id)} ({op.Time.ToLocalTime():yyyy-MM-dd HH:mm}); the one before that cannot be read");
                op = before;
            }
            return count;
        }

        // ---- changes and texts ------------------------------------------------------------------------------

        /// <summary>Whether everything features and releases need is there. Looks into every change, used or not.</summary>
        private bool Contents(List<Feature> features, List<Release> releases)
        {
            var holders = new Dictionary<string, List<string>>(StringComparer.Ordinal);
            void Holds(string id, string who) { if (!holders.TryGetValue(id, out var by)) holders[id] = by = new List<string>(1); if (by.Count < 5) by.Add(who); }
            foreach (var f in features) foreach (var id in f.Changes) Holds(id, "/" + f.Name);
            foreach (var r in releases)
            {
                foreach (var id in r.ChangeSet) Holds(id, "release " + r.Name);
                if (!repo.Git.Has(r.Commit)) _problems.Add($"the commit of release {r.Name}, {r.Commit[..Math.Min(9, r.Commit.Length)]}, is not in the git repository");
            }
            foreach (var (commit, who) in features.Select(f => (f.Tip, "/" + f.Name)).Concat(releases.Select(r => ((string?)r.Commit, "release " + r.Name))))
                if (commit is { Length: 40 } && (_damaged.Contains(commit) || !_store.KnowsCommit(commit))) Lost(commit, who);
            foreach (var id in _notes)
                if (_damaged.Contains(id) || _store.GetNote(id) is not { } n) Lost(id, "what was said about tasks and files");
                else if (!IsWhole(n)) _problems.Add($"note {Ids.Short(id)} does not say what it is called after");
                else if (n.Body != null && (_damaged.Contains(n.Body) || !_store.Objects.Has(n.Body))) Lost(n.Body, $"the conversation {Ids.Short(id)}");
            foreach (var id in _decisions)
                if (_damaged.Contains(id) || _store.GetDecision(id) is not { } d) Lost(id, "what people have decided");
                else if (!IsWhole(d)) _problems.Add($"decision {Ids.Short(id)} does not say what it is called after");
            foreach (var id in holders.Keys) if (_damaged.Contains(id) || !_store.HasChange(id)) foreach (var by in holders[id]) Lost(id, by);
            foreach (var id in _store.AllChangeIds())
            {
                if (_damaged.Contains(id)) continue;
                var c = Try(Name(id), () => _store.GetChange(id));
                if (c == null) continue;
                var who = $"\"{c.Summary}\"" + (holders.TryGetValue(id, out var by) ? $" in {string.Join(", ", by)}" : "");
                if (c.Id != id) _problems.Add($"{Name(id)} says it is {Ids.Short(c.Id)}");
                foreach (var h in c.Ops.SelectMany(o => new[] { o.Before, o.After }).OfType<string>().Distinct())
                    if (_damaged.Contains(h) || !_store.Objects.Has(h)) Lost(h, who);
                foreach (var d in c.BuildsOn) if (_damaged.Contains(d) || !_store.HasChange(d)) Lost(d, who);
            }
            return _lost.Count == 0 && _problems.Count == 0;
        }

        /// <summary>Works out every release and feature from its changes, and compares that with the cache.</summary>
        private void Snapshots(List<Feature> features, List<Release> releases)
        {
            var afresh = new Materializer(_store, repo.Languages) { OnDisk = false };
            var alone = new Materializer(_store, repo.Languages) { UseCache = false };
            bool Same(Snapshot a, Snapshot b) => a.Hashes().SequenceEqual(b.Hashes());
            void Same_(Snapshot snap, string commit, string who)
            {
                var other = Different(snap, repo.Git.FilesOf(commit));
                if (other.Count > 0) _problems.Add($"{who} does not have the text its commit {commit[..9]} has for {string.Join(", ", other.Take(5))}{(other.Count > 5 ? $" and {other.Count - 5} more" : "")}");
            }
            foreach (var r in releases)
            {
                if (Try($"release {r.Name}", () => afresh.Build(r.ChangeSet)) is not { } snap) continue;
                if (repo.Git.Has(r.Commit)) Same_(snap, r.Commit, $"release {r.Name}");
            }
            foreach (var f in features)
            {
                HashSet<string>? set = Try($"/{f.Name}", () => repo.FullSet(f));
                if (set == null || Try($"/{f.Name}", () => afresh.Build(set)) is not { } snap) continue;
                if (f.Tip != null && _store.KnowsCommit(f.Tip) && Try($"/{f.Name}", () => afresh.Build(repo.Whole(repo.StandsFor(f.Tip)))) is { } tip) Same_(tip, f.Tip, $"/{f.Name}");
                var checks = _store.HasHead && f.Name == _store.Head ? new[] { repo._materializer, alone } : new[] { repo._materializer };
                if (checks.Any(m => Try($"/{f.Name}", () => m.Build(set)) is { } kept && !Same(snap, kept))) { _problems.Add($"the cache is wrong for /{f.Name}"); _cache = true; }
            }
        }

        private void CollectLeftovers()
        {
            foreach (var f in Directory.EnumerateFiles(_store.Dir, "*", SearchOption.AllDirectories))
                if ((Files.IsPartial(f) || f.EndsWith(".tmp", StringComparison.Ordinal))) Leftovers.Add(f);
            if (Leftovers.Count > 0) _remarks.Add($"{Leftovers.Count} half-written file(s) of commands that were cut off are lying around ('cg verify --repair' removes them)");
        }

        // ---- putting it right ----------------------------------------------------------------------------------

        public List<string> Repair()
        {
            // They can be read, but name something that never was.
            if (_lost.Count > 0) foreach (var (name, hash) in _unlogged) _badRefs.TryAdd(name, hash);
            RestoreRefs(); // a feature or release that is back can help to find the rest
            Recover();
            RestoreRefs();
            if (_format)
            {
                _store.WriteFormat();
                _done.Add("cg/format was written again");
            }
            if (_logHead && Newest() is { } last)
            {
                _store.SetOplogHead(last.Id);
                _done.Add($"the operation log ends with {Ids.Short(last.Id)} ({last.Command}: {last.Description})");
            }
            if (_cache && Directory.Exists(_store.CacheDir))
            {
                Directory.Delete(_store.CacheDir, recursive: true);
                _done.Add("the cache was removed and will be made again");
            }
            // Earlier states of features and releases are in no commit.
            if (repo.Store.AllOperations().Any(op => op.Before.Values.Concat(op.After.Values).Any(h => !_store.Objects.Has(h))) && _badRefs.Count == 0)
            {
                var old = Path.Combine(_store.Dir, "damaged", "oplog-" + DateTime.Now.ToString("yyyyMMdd-HHmmss"));
                Directory.CreateDirectory(old);
                foreach (var f in Directory.GetFiles(_store.OplogFolder)) Files.Move(f, Path.Combine(old, Path.GetFileName(f)));
                _store.AppendOperation("verify --repair", "the log starts anew", new(), _store.CaptureRefs(), repo.DefaultAuthor);
                _done.Add("the operation log starts anew: states it goes back to are lost");
            }
            foreach (var f in Leftovers) Files.Delete(f);
            if (Leftovers.Count > 0) _done.Add($"{Leftovers.Count} half-written file(s) were removed");
            return _done;
        }

        private void RestoreRefs()
        {
            foreach (var (name, hash) in _badRefs.OrderBy(r => r.Key == "head").ToList())
            {
                string? text = null;
                if (hash != null) try { text = _store.Objects.Get(hash); } catch (CgException) { /* lost as well, so far */ }
                if (name == "head")
                {
                    if (Try("features", () => _store.AllFeatures().ToList()) is not { Count: > 0 } all) continue;
                    // What the log says, else the branch that is checked out.
                    var files = repo.Git.HeadBranch is { } on ? all.FirstOrDefault(f => f.Branch == on)?.Name : null;
                    var to = new[] { text?.Trim(), files, "main", all[0].Name }.First(n => all.Any(f => f.Name == n))!;
                    _store.SetHead(to);
                    _done.Add($"/{to} is the current feature");
                }
                else if (text != null)
                {
                    _store.RestoreRef(name, hash!);
                    _done.Add($"refs/{name}: as it was after the last operation");
                }
                else continue;
                _badRefs.Remove(name);
            }
        }

        private static bool IsDecision(string id) => id.Length < 40 && id.StartsWith('d');

        /// <summary>No commit says it.</summary>
        private static bool IsNote(string id) => id.Length < 40 && id[0] is 't' or 'k' or 'e' or 'p';

        /// <summary>Looks for good copies of what is damaged or missing, and writes the damaged packs again without it.</summary>
        private void Recover()
        {
            var wanted = _lost.Keys.ToHashSet(StringComparer.Ordinal);
            // What was in a pack that cannot be read may be named by nothing else: take all there is.
            var all = _store.Packs.Damaged.Count > 0;
            void Found(string id, byte[] plain, string where)
            {
                if (!wanted.Contains(id) && (!all || _store.Packs.Has(id))) return;
                if (IsDecision(id) || IsNote(id)) return;
                if (id.Length == 40 || id.Length == 64 ? id.Length == 40 || Hashing.Sha256(plain) != id : Json.Unpack<Change>(plain).Id != id) return;
                _store.Packs.Replace(id, id.Length == 64 ? PackKind.Object : RepoStore.KindOf(Json.Unpack<Change>(plain)), plain);
                _store.ForgetChange(id);
                if (wanted.Remove(id)) _done.Add($"{Name(id)}: found {where}");
            }

            if (wanted.Any(w => w.Length == 64))
                // The log names features and releases as they were after each operation: also as they are now.
                foreach (var file in Directory.EnumerateFiles(_store.RefsFolder, "*", SearchOption.AllDirectories))
                    if (Files.ReadText(file) is var text && Hashing.Sha256(text) is var hash && wanted.Contains(hash)) Found(hash, Encoding.UTF8.GetBytes(text), $"in refs/{Path.GetRelativePath(_store.RefsFolder, file).Replace('\\', '/')}");
            _store.Packs.Flush();

            // Damaged packs: their good entries go into a new one, and they are kept aside.
            var aside = Path.Combine(_store.Dir, "damaged");
            void Aside(string path)
            {
                Directory.CreateDirectory(aside);
                Files.Move(path, Path.Combine(aside, Path.GetFileName(path)));
                _done.Add($"packs/{Path.GetFileName(path)} was put into .git/cg/damaged, which can be deleted");
            }
            foreach (var p in _bad)
            {
                var good = new List<Pack.Entry>();
                for (var i = 0; i < p.Count; i++)
                    if (p.IsWhole(i) && (p.Kind(i) != PackKind.Object || p.Sum(i).SequenceEqual(p.Name(i)))) good.Add(new Pack.Entry(p.Name(i).ToArray(), p.Kind(i), p.Raw(i), p.Plain(i), p.Sum(i).ToArray()));
                if (good.Count > 0) Pack.Write(_store.Packs.Folder, good);
                var path = p.Path;
                p.Dispose();
                Aside(path);
            }
            foreach (var (path, _) in _store.Packs.Damaged.ToList()) Aside(path);
            _store.Packs.Reload();
            if (wanted.Any(w => !IsDecision(w) && !IsNote(w)) || all) FromCommits(wanted);
            var silent = _notes.Where(id => !_store.Packs.Has(id) || _store.GetNote(id) is { Body: { } body } && !_store.Objects.Has(body)).ToHashSet();
            if (silent.Count > 0)
            {
                foreach (var body in silent.Where(_store.Packs.Has).Select(id => _store.GetNote(id)!.Body!)) wanted.Remove(body);
                var notes = _store.GetNotes();
                notes.Known.RemoveAll(silent.Contains);
                notes.Shared.RemoveAll(silent.Contains);
                _store.SaveNotes(notes);
                _done.Add($"{silent.Count} note(s) about tasks and files are lost; 'cg fetch' gets those that were shared");
            }
            // A decision is in a commit's message if at all.
            var lost = wanted.Where(w => IsDecision(w) && !_store.Packs.Has(w)).ToList();
            if (lost.Count == 0) return;
            foreach (var id in _store.AllFeatures().Select(f => f.Tip).OfType<string>().Where(repo.Git.Has).SelectMany(repo.Git.History).Distinct()) if (repo.Git.Commit(id) is var c) repo.Hear(c.Message, c.Author);
            foreach (var id in lost.Where(repo._heard.ContainsKey)) _store.SaveDecision(repo._heard[id]);
            repo._heard.Clear();
            _store.Packs.Flush();
            var gone = lost.Where(id => !_store.Packs.Has(id)).ToList();
            if (gone.Count < lost.Count) _done.Add($"{lost.Count - gone.Count} decision(s) were read again from the git commits");
            if (gone.Count == 0) return;
            var table = _store.GetDecisions();
            table.Known.RemoveAll(gone.Contains);
            table.Told.RemoveAll(gone.Contains);
            _store.SaveDecisions(table);
            _done.Add($"{gone.Count} decision(s) are lost; 'cg fetch' gets those that were shared");
        }

        /// <summary>Reads the commits again, the oldest first: a commit gives the same changes and texts every time.</summary>
        private void FromCommits(HashSet<string> wanted)
        {
            var before = wanted.Where(w => _store.Packs.Has(w)).ToHashSet();
            try
            {
                var start = _store.AllReleases().First(r => r.On == null);
                foreach (var id in wanted.Where(w => w.Length < 40)) _store.ForgetChange(id);
                foreach (var c in repo.StartingChanges(start.Commit)) if (!_store.HasChange(c.Id)) _store.SaveChange(c);
                // Releases and features say what they consist of; only the commits between have to be worked out.
                repo._stands.Clear();
                foreach (var r in _store.AllReleases()) if (!_store.KnowsCommit(r.Commit)) _store.SaveCommit(r.Commit, new KnownCommit { Base = r.Name });
                foreach (var f in _store.AllFeatures()) if (f.Tip != null && !_store.KnowsCommit(f.Tip) && repo.OnRelease(f) is var on) repo.Remember(f.Tip, on.Base, on.Changes, null);
                var tips = _store.AllFeatures().Select(f => f.Tip).Concat(_store.AllReleases().Select(r => r.Commit)).OfType<string>().Where(repo.Git.Has).Distinct().ToList();
                var seen = new HashSet<string>(StringComparer.Ordinal) { start.Commit };
                foreach (var tip in tips)
                foreach (var id in Enumerable.Reverse(repo.Git.History(tip)))
                {
                    if (!seen.Add(id) || !repo.IsSinceRoot(id)) continue;
                    var parents = repo.Git.Commit(id).Parents.Where(repo.IsSinceRoot).ToList();
                    if (parents.Any(p => !_store.KnowsCommit(p))) continue;
                    try
                    {
                        var at = parents.Select(repo.StandsFor).Aggregate(repo.Combine);
                        var (_, set) = repo.Derive(at, repo.Git.FilesOf(id), repo.Git.Commit(id), "(again)");
                        if (!_store.KnowsCommit(id)) repo.Remember(id, at.Base, set, parents[0]);
                    }
                    catch (CgException) { /* it needs something that is lost for good */ }
                }
            }
            catch (Exception e) when (e is CgException or InvalidOperationException) { _done.Add($"the commits could not all be read again: {e.Message.Split('\n')[0]}"); }
            _store.Packs.Flush();
            var back = wanted.Count(w => !before.Contains(w) && _store.Packs.Has(w));
            if (back > 0) _done.Add($"{back} text(s) and change(s) were read again from the git commits");
        }
    }
}
