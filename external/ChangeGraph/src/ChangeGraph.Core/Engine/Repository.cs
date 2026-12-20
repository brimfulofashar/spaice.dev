using ChangeGraph.Model;
using ChangeGraph.Storage;
using ChangeGraph.Syntax;
using ChangeGraph.Text;

namespace ChangeGraph.Engine;

/// <param name="Linked">Changes that only create units the target already has (linked, adding nothing), with what they link to.</param>
public sealed record PullPreview(List<Change> Changes, List<string> Seeds, string From, string Into, Dictionary<string, string> Linked);
public sealed record ReleaseReport(Release Release, Snapshot Snapshot);
public sealed record StatusReport(string Feature, string Base, List<Change> Pending, List<ConflictInfo> Conflicts, int UnreadNotices);

/// <summary>The public API of a ChangeGraph repository. Every command the CLI exposes lives here.</summary>
public sealed partial class Repository
{
    public RepoStore Store { get; }
    public LanguageRegistry Languages { get; }
    private readonly Materializer _materializer;
    private readonly Recorder _recorder;

    public static string DefaultAuthor =>
        Environment.GetEnvironmentVariable("CG_AUTHOR") is { Length: > 0 } a ? a : Environment.UserName;

    private Repository(RepoStore store, LanguageRegistry languages)
    {
        Store = store;
        Languages = languages;
        _materializer = new Materializer(store, languages);
        _recorder = new Recorder(store, languages);
    }

    public static Repository Open(string path, LanguageRegistry? languages = null)
    {
        var root = RepoStore.Find(path) ?? throw new CgException("Not inside a ChangeGraph repository (run 'cg init')");
        var repo = new Repository(new RepoStore(root), languages ?? LanguageRegistry.Default);
        if (!File.Exists(repo.BinariesMarker)) repo.AdoptBinaries();
        return repo;
    }

    /// <summary>Present once the repository records binary files: made so, or its earlier ones adopted.</summary>
    private string BinariesMarker => Path.Combine(Store.Dir, "binaries");

    private void MarkBinariesRecorded() =>
        File.WriteAllText(BinariesMarker, "Binary files are recorded, as text that starts with a zero byte.\n");

    /// <summary>
    /// Before ChangeGraph recorded binary files, it left them out of everything, so a repository made then has images
    /// and the like in its folder that no change holds. They are recorded once, as original files of the top feature
    /// the current one is under, so every feature and release keeps them as before, instead of the next recording
    /// claiming them for its feature.
    /// </summary>
    private void AdoptBinaries()
    {
        var head = Head;
        var top = Store.GetFeature(Ancestry(Store.GetFeature(head))[0].Name);
        var known = SnapshotOf(head).Files.Keys.ToHashSet(StringComparer.Ordinal);
        var topSnap = _materializer.Build(FullSet(top));
        var target = topSnap.RenderAll();
        var added = new List<string>();
        foreach (var (path, text) in ReadDisk())
            if (BinaryText.IsEncoded(text) && !known.Contains(path) && target.TryAdd(path, text)) added.Add(path);
        if (added.Count > 0)
            Mutate("adopt binaries", $"record {added.Count} binary file(s) kept before they were recorded, as original files of {top.Name}", () =>
            {
                var changes = _recorder.Plan(topSnap, target, "(import)", "Binary files kept before they were recorded", DefaultAuthor, DateTimeOffset.UtcNow);
                foreach (var c in changes) Store.SaveChange(c);
                top.Changes.AddRange(changes.Select(c => c.Id));
                Store.SaveFeature(top);
                // The folder already holds them as they are.
                var w = Store.GetWorkdir();
                var now = SnapshotOf(head).RenderAll();
                foreach (var p in added)
                    if (now.TryGetValue(p, out var t)) w.Files[p] = Hashing.Sha256(t);
                Store.SaveWorkdir(w);
                return 0;
            });
        MarkBinariesRecorded();
    }

    /// <summary>Creates .cg/, imports the existing files as release r0, and starts feature 'main' on it.</summary>
    public static Repository Init(string path, LanguageRegistry? languages = null, string? author = null)
    {
        var root = Path.GetFullPath(path);
        if (Directory.Exists(Path.Combine(root, RepoStore.DirName))) throw new CgException("Already a ChangeGraph repository");
        var store = new RepoStore(root);
        store.Initialise();
        var repo = new Repository(store, languages ?? LanguageRegistry.Default);
        var before = store.CaptureRefs();

        var empty = new Snapshot();
        var changes = repo._recorder.Plan(empty, repo.ReadDisk(), "(import)", "initial import", author ?? DefaultAuthor, DateTimeOffset.UtcNow);
        foreach (var c in changes) store.SaveChange(c);
        var release = repo.BuildRelease("r0", null, new Dictionary<string, List<string>> { ["(import)"] = changes.Select(c => c.Id).ToList() },
            changes.Select(c => c.Id)).Release;
        store.SaveRelease(release);
        store.SaveFeature(new Feature { Name = "main", BaseRelease = "r0", Created = DateTimeOffset.UtcNow });
        store.SetHead("main");
        repo.WriteWorkdir(repo.SnapshotOf("main"), "main");
        store.AppendOperation("init", $"import {changes.Count} changes as release r0", before, store.CaptureRefs(), author ?? DefaultAuthor);
        repo.MarkBinariesRecorded();
        return repo;
    }

    // ---- sets and snapshots --------------------------------------------------

    public string Head => Store.Head;

    /// <summary>
    /// Everything a feature sees: its base release (top level) or its parent's full set (nested),
    /// plus its own changes. Parents are followed live, so a sub-feature never needs rebasing.
    /// </summary>
    public HashSet<string> FullSet(Feature f)
    {
        HashSet<string> set;
        if (f.Parent != null) set = FullSet(Store.GetFeature(f.Parent));
        else set = f.BaseRelease != null ? Store.GetRelease(f.BaseRelease).ChangeSet.ToHashSet() : new HashSet<string>();
        set.UnionWith(f.Changes);
        return set;
    }

    /// <summary>The feature and its ancestors, root first.</summary>
    public List<Feature> Ancestry(Feature f)
    {
        var chain = new List<Feature> { f };
        while (chain[0].Parent != null) chain.Insert(0, Store.GetFeature(chain[0].Parent!));
        return chain;
    }

    /// <summary>Nested features under <paramref name="name"/>, shallowest first.</summary>
    public List<Feature> Descendants(string name)
        => Store.AllFeatures().Where(f => f.Name.StartsWith(name + "/", StringComparison.Ordinal))
            .OrderBy(f => f.Depth).ThenBy(f => f.Name, StringComparer.Ordinal).ToList();

    /// <summary>True when changing <paramref name="feature"/> changes what the current feature sees.</summary>
    public bool AffectsHead(string feature)
        => Head == feature || Head.StartsWith(feature + "/", StringComparison.Ordinal);

    /// <summary>"base r0" for a top-level feature, "on FeatureA" for a nested one.</summary>
    public string BaseLabel(Feature f) => f.Parent != null ? $"on {f.Parent}" : $"base {f.BaseRelease}";

    /// <summary>
    /// Resolves a feature path like a directory path: "Sub1" and "./Sub1" are children of the
    /// current feature, ".." is its parent, "/FeatureB" is top level, "/" is the root above all
    /// top-level features (returned as ""). When <paramref name="mustExist"/> is set, a path
    /// that does not start with '/', '.' or '..' is looked up under the current feature first and
    /// then from the top level, so "feature switch main" and "feature switch Feature2/Feature2.1" work from anywhere.
    /// </summary>
    public string ResolveFeaturePath(string input, bool mustExist = true)
    {
        input = input.Trim();
        if (input.Length == 0) throw new CgException("Empty feature path");
        var absolute = input.StartsWith('/');
        var explicitRelative = input is "." or ".." || input.StartsWith("./", StringComparison.Ordinal)
                               || input.StartsWith("../", StringComparison.Ordinal);
        var resolved = NormalisePath(absolute ? "" : Head, input);
        if (!mustExist || absolute || explicitRelative || resolved.Length == 0 || Store.HasFeature(resolved)) return resolved;
        var topLevel = NormalisePath("", input);
        return Store.HasFeature(topLevel) ? topLevel : resolved;
    }

    private static string NormalisePath(string basePath, string relative)
    {
        var segments = basePath.Split('/', StringSplitOptions.RemoveEmptyEntries).ToList();
        foreach (var seg in relative.Split('/'))
        {
            if (seg is "" or ".") continue;
            if (seg == "..")
            {
                if (segments.Count == 0) throw new CgException("'..' goes above the top level");
                segments.RemoveAt(segments.Count - 1);
            }
            else segments.Add(seg);
        }
        return string.Join('/', segments);
    }

    /// <summary>Direct children of a feature path; "" lists the top-level features.</summary>
    public List<Feature> Children(string path)
        => Store.AllFeatures().Where(f => path.Length == 0 ? f.Parent == null : f.Parent == path)
            .OrderBy(f => f.Name, StringComparer.Ordinal).ToList();

    private string Existing(string input)
    {
        var path = ResolveFeaturePath(input);
        if (path.Length == 0) throw new CgException("'/' is the root of the feature tree, not a feature");
        if (Store.HasFeature(path)) return path;
        var t = input.Trim();
        var explicitPath = t.StartsWith('/') || t is "." or ".." || t.StartsWith("./", StringComparison.Ordinal) || t.StartsWith("../", StringComparison.Ordinal);
        if (explicitPath || Head.Length == 0) throw new CgException($"Unknown feature '/{path}'");
        throw new CgException($"Unknown feature '{t}': neither '/{path}' (under the current feature) nor '/{NormalisePath("", t)}' exists");
    }

    public Snapshot SnapshotOf(string feature) => _materializer.Build(FullSet(Store.GetFeature(feature)));

    public Snapshot Build(IEnumerable<string> changeIds) => _materializer.Build(changeIds);

    /// <summary>All dependencies of <paramref name="seeds"/>, stopping at changes already in <paramref name="have"/>.</summary>
    public HashSet<string> Closure(IEnumerable<string> seeds, ISet<string> have)
    {
        var result = new HashSet<string>();
        var stack = new Stack<string>(seeds.Where(s => !have.Contains(s)));
        while (stack.Count > 0)
        {
            var id = stack.Pop();
            if (!result.Add(id)) continue;
            foreach (var d in Store.GetChange(id).DependencyIds)
                if (!have.Contains(d) && !result.Contains(d)) stack.Push(d);
        }
        return result;
    }

    /// <summary>Changes in <paramref name="pool"/> that depend (transitively) on any of <paramref name="ids"/>.</summary>
    public HashSet<string> Dependents(IEnumerable<string> ids, IEnumerable<string> pool)
    {
        var poolList = pool.ToList();
        var hit = ids.ToHashSet();
        var result = new HashSet<string>();
        bool grew;
        do
        {
            grew = false;
            foreach (var p in poolList)
            {
                if (hit.Contains(p)) continue;
                if (Store.GetChange(p).DependencyIds.Any(hit.Contains))
                {
                    hit.Add(p);
                    result.Add(p);
                    grew = true;
                }
            }
        } while (grew);
        return result;
    }

    // ---- working directory -----------------------------------------------------

    private static readonly string[] DefaultIgnores = { ".cg/", ".git/", "bin/", "obj/", "node_modules/", ".vs/", ".idea/" };

    private List<string> IgnorePatterns()
    {
        var patterns = DefaultIgnores.ToList();
        var file = Path.Combine(Store.Root, ".cgignore");
        if (File.Exists(file))
            patterns.AddRange(File.ReadAllLines(file).Select(l => l.Trim()).Where(l => l.Length > 0 && !l.StartsWith('#')));
        return patterns;
    }

    private static bool Ignored(string rel, List<string> patterns)
    {
        var segments = rel.Split('/');
        foreach (var p in patterns)
        {
            if (p.EndsWith('/'))
            {
                var dir = p.TrimEnd('/');
                if (segments.Take(segments.Length - 1).Contains(dir) || rel.StartsWith(dir + "/", StringComparison.Ordinal)) return true;
            }
            else if (p.StartsWith("*.", StringComparison.Ordinal))
            {
                if (rel.EndsWith(p[1..], StringComparison.OrdinalIgnoreCase)) return true;
            }
            else if (rel == p || segments[^1] == p) return true;
        }
        return false;
    }

    public SortedDictionary<string, string> ReadDisk()
    {
        var result = new SortedDictionary<string, string>(StringComparer.Ordinal);
        var patterns = IgnorePatterns();
        foreach (var file in Directory.EnumerateFiles(Store.Root, "*", SearchOption.AllDirectories))
        {
            var rel = Path.GetRelativePath(Store.Root, file).Replace('\\', '/');
            if (Ignored(rel, patterns)) continue;
            result[rel] = BinaryText.FromBytes(File.ReadAllBytes(file));
        }
        return result;
    }

    /// <summary>Files whose content differs from the current feature's snapshot.</summary>
    public List<string> DirtyFiles(Snapshot? snap = null)
    {
        snap ??= SnapshotOf(Head);
        var rendered = snap.RenderAll();
        var disk = ReadDisk();
        return rendered.Keys.Union(disk.Keys)
            .Where(p => rendered.GetValueOrDefault(p) != disk.GetValueOrDefault(p))
            .OrderBy(p => p, StringComparer.Ordinal).ToList();
    }

    public void EnsureClean()
    {
        var dirty = DirtyFiles();
        if (dirty.Count > 0)
            throw new CgException("The working directory has unrecorded edits in: " + string.Join(", ", dirty.Take(10)) +
                                  ". Record them (cg record) or discard them (cg discard) first.");
    }

    public void WriteWorkdir(Snapshot snap, string feature)
    {
        var state = Store.GetWorkdir();
        var files = snap.RenderAll();
        foreach (var old in state.Files.Keys)
            if (!files.ContainsKey(old))
            {
                var p = Path.Combine(Store.Root, old);
                if (File.Exists(p)) File.Delete(p);
            }
        var hashes = new Dictionary<string, string>();
        foreach (var (rel, text) in files)
        {
            var p = Path.Combine(Store.Root, rel);
            Directory.CreateDirectory(Path.GetDirectoryName(p)!);
            BinaryText.WriteIfChanged(p, text);
            hashes[rel] = Hashing.Sha256(text);
        }
        Store.SaveWorkdir(new WorkdirState { Feature = feature, Files = hashes, Conflicts = snap.Conflicts });
    }

    public void Discard() => WriteWorkdir(SnapshotOf(Head), Head);

    // ---- operation wrapper -------------------------------------------------------

    private T Mutate<T>(string command, string description, Func<T> action)
    {
        var before = Store.CaptureRefs();
        var result = action();
        var after = Store.CaptureRefs();
        if (!before.OrderBy(k => k.Key).SequenceEqual(after.OrderBy(k => k.Key)))
            Store.AppendOperation(command, description, before, after, DefaultAuthor);
        return result;
    }

    private void Notify(string feature, string kind, string message, string? change)
    {
        if (!Store.HasFeature(feature)) return;
        var f = Store.GetFeature(feature);
        f.Notices.Add(new Notice { Id = Ids.New('n'), Time = DateTimeOffset.UtcNow, Kind = kind, Message = message, Change = change });
        Store.SaveFeature(f);
    }

    // ---- status / record -----------------------------------------------------------

    public StatusReport Status()
    {
        var f = Store.GetFeature(Head);
        var snap = SnapshotOf(Head);
        var pending = _recorder.Plan(snap, ReadDisk(), Head, "(pending)", DefaultAuthor, DateTimeOffset.UtcNow);
        return new StatusReport(Head, BaseLabel(f), pending, snap.Conflicts, f.Notices.Count(n => !n.Read));
    }

    public sealed record RecordResult(List<Change> Changes, List<string> Notified, List<string> Drift);

    public RecordResult Record(string intent, string? author = null)
    {
        var head = Head;
        return Mutate("record", intent, () =>
        {
            var f = Store.GetFeature(head);
            var snap = _materializer.Build(FullSet(f));
            var disk = ReadDisk();
            var changes = _recorder.Plan(snap, disk, head, intent, author ?? DefaultAuthor, DateTimeOffset.UtcNow);
            if (changes.Count == 0) return new RecordResult(changes, new(), new());
            foreach (var c in changes) Store.SaveChange(c);
            f.Changes.AddRange(changes.Select(c => c.Id));
            Store.SaveFeature(f);

            var notified = NotifyChangedUnderYou(head, snap, changes);

            var after = SnapshotOf(head);
            var rendered = after.RenderAll();
            var drift = rendered.Keys.Union(disk.Keys).Where(p => rendered.GetValueOrDefault(p) != disk.GetValueOrDefault(p)).ToList();
            Store.SaveWorkdir(new WorkdirState
            {
                Feature = head,
                Files = rendered.ToDictionary(kv => kv.Key, kv => Hashing.Sha256(kv.Value)),
                Conflicts = after.Conflicts,
            });
            return new RecordResult(changes, notified, drift);
        });
    }

    /// <summary>Tells other features when a symbol they use or carry was edited, renamed or removed here.</summary>
    private List<string> NotifyChangedUnderYou(string head, Snapshot before, List<Change> changes)
    {
        var notified = new List<string>();
        var others = Store.AllFeatures().Where(f => f.Name != head).ToList();
        foreach (var c in changes)
        foreach (var unitId in c.Touches)
        {
            if (!before.Units.TryGetValue(unitId, out var unit) || unit.Kind == "file") continue;
            foreach (var other in others)
            {
                var carries = other.Changes.Any(id => Store.GetChange(id).Touches.Contains(unitId));
                var uses = other.Changes.Any(id => Store.GetChange(id).References.Contains(unit.Name));
                if (!carries && !uses) continue;
                Notify(other.Name, "changed-under-you",
                    $"{unit.Kind} '{unit.Name}' was changed in '{head}' by {Ids.Short(c.Id)} ({c.Summary}): {c.Intent}. " +
                    (carries ? "You carry changes to it." : "Your changes use it."), c.Id);
                notified.Add($"{other.Name}: {unit.Kind} {unit.Name}");
            }
        }
        return notified.Distinct().ToList();
    }

    // ---- features -----------------------------------------------------------------------

    public string LatestRelease() =>
        Store.AllReleases().LastOrDefault()?.Name ?? throw new CgException("No releases");

    /// <summary>
    /// Creates a feature. "A/B" creates B nested under existing feature A; "./B" nests under the
    /// current feature. Nested features build on their parent instead of a release.
    /// </summary>
    public Feature FeatureNew(string name, string? baseRelease = null)
    {
        name = ResolveFeaturePath(name, mustExist: false);
        if (name.Length == 0) throw new CgException("'/' is the root of the feature tree, not a feature");
        if (Store.HasFeature(name)) throw new CgException($"Feature '/{name}' already exists");
        foreach (var segment in name.Split('/'))
            if (segment.Length == 0 || segment is "." or ".." ||
                segment.Any(ch => !char.IsLetterOrDigit(ch) && ch is not ('-' or '_' or '.')))
                throw new CgException("Feature names are segments of letters, digits, '-', '_' and '.', separated by '/'");

        var parent = name.Contains('/') ? name[..name.LastIndexOf('/')] : null;
        string? b = null;
        if (parent != null)
        {
            if (!Store.HasFeature(parent)) throw new CgException($"Parent feature '/{parent}' does not exist; create it first");
            if (baseRelease != null) throw new CgException("A nested feature builds on its parent; --base does not apply");
        }
        else
        {
            b = baseRelease ?? LatestRelease();
            Store.GetRelease(b);
        }
        return Mutate("feature new", $"create feature {name} " + (parent != null ? $"under {parent}" : $"on {b}"), () =>
        {
            var f = new Feature { Name = name, BaseRelease = b, Created = DateTimeOffset.UtcNow };
            Store.SaveFeature(f);
            return f;
        });
    }

    /// <summary>
    /// Moves a nested feature's changes up into its parent. The sub-feature stays (features never
    /// close) and keeps seeing them through the parent, so its own snapshot does not change.
    /// </summary>
    public List<string> Land(string? name = null)
    {
        var f = Store.GetFeature(name != null ? Existing(name) : Head);
        var parent = f.Parent ?? throw new CgException($"'{f.Name}' is top-level; land works on nested features (use a release for top-level ones)");
        if (f.Changes.Count == 0) return new List<string>();
        if (AffectsHead(parent)) EnsureClean();
        var moved = Mutate("land", $"land {f.Changes.Count} change(s) from {f.Name} into {parent}", () =>
        {
            var p = Store.GetFeature(parent);
            var ids = f.Changes.Where(c => !p.Changes.Contains(c)).ToList();
            p.Changes.AddRange(ids);
            f.Changes.Clear();
            Store.SaveFeature(p);
            Store.SaveFeature(f);
            return ids;
        });
        if (AffectsHead(parent)) WriteWorkdir(SnapshotOf(Head), Head);
        return moved;
    }

    public void Switch(string name)
    {
        name = Existing(name);
        EnsureClean();
        Mutate("switch", $"switch to {name}", () =>
        {
            Store.SetHead(name);
            return 0;
        });
        WriteWorkdir(SnapshotOf(name), name);
    }

    public void Rebase(string feature, string onto)
    {
        feature = Existing(feature);
        Store.GetRelease(onto);
        if (Store.GetFeature(feature).Parent != null)
            throw new CgException("Nested features follow their parent; rebase the top-level feature instead");
        if (AffectsHead(feature)) EnsureClean();
        Mutate("rebase", $"rebase {feature} onto {onto}", () =>
        {
            var f = Store.GetFeature(feature);
            f.BaseRelease = onto;
            f.Changes.RemoveAll(Store.GetRelease(onto).ChangeSet.Contains);
            _materializer.Build(FullSet(f));
            Store.SaveFeature(f);
            return 0;
        });
        if (AffectsHead(feature)) WriteWorkdir(SnapshotOf(Head), Head);
    }

    // ---- partial pull ---------------------------------------------------------------------

    /// <summary>
    /// Brings part of one feature into another: the changes behind a symbol (or explicit
    /// changes) plus whatever they depend on. Ids are kept, so nothing is duplicated.
    /// </summary>
    public PullPreview Pull(string from, string? symbol, IReadOnlyList<string>? changeIds, string? into = null, bool dryRun = false)
    {
        into = into != null ? Existing(into) : Head;
        from = Existing(from);
        if (from == into) throw new CgException("Cannot pull a feature into itself");
        // Every feature under a feature builds on it, so work pulled up into it would reach all of them.
        if (from.StartsWith(into + "/", StringComparison.Ordinal))
            throw new CgException($"Cannot pull /{from} into /{into}, a feature above it: every feature under /{into} would get its work. " +
                                  "Pull it into the feature that needs it.");
        var src = Store.GetFeature(from);
        var target = Store.GetFeature(into);
        var srcSet = FullSet(src);
        var targetSet = FullSet(target);

        var seeds = new List<string>();
        if (symbol != null)
        {
            var snap = _materializer.Build(srcSet);
            var units = snap.Units.Values.Where(u => u.Kind != "file" && (u.Name == symbol || u.Id == symbol)).ToList();
            if (units.Count == 0) throw new CgException($"No symbol '{symbol}' in feature '{from}'");
            var unitIds = units.SelectMany(u => snap.SelfAndDescendants(u.Id)).Select(u => u.Id).ToHashSet();
            seeds.AddRange(srcSet.Where(id => !targetSet.Contains(id) && Store.GetChange(id).Touches.Any(unitIds.Contains)));
            if (seeds.Count == 0) throw new CgException($"'{into}' already has every change behind '{symbol}'");
        }
        foreach (var c in changeIds ?? Array.Empty<string>())
            seeds.AddRange(Store.ResolveChanges(c));
        if (seeds.Count == 0) throw new CgException("Nothing to pull: give --symbol or --change");

        var closure = Closure(seeds, targetSet);
        var changes = closure.Select(Store.GetChange).OrderBy(c => c.Time).ThenBy(c => c.Id).ToList();

        // Compose to see which incoming changes merely recreate symbols the target already has.
        var linked = new Dictionary<string, string>();
        if (changes.Count > 0)
        {
            var result = _materializer.Build(targetSet.Union(closure));
            foreach (var c in changes)
            {
                var created = c.Ops.Count(o => o.Kind is OpKind.FileAdd or OpKind.UnitAdd);
                var writesMore = c.Ops.Any(o => o.Kind is OpKind.Rename or OpKind.Move or OpKind.UnitRemove or OpKind.FileRemove);
                if (created == 0 || writesMore) continue;
                var twins = result.TwinsOf(c, targetSet);
                if (twins.Count != created) continue;
                linked[c.Id] = string.Join(", ", twins.Values.Select(u => result.Units.TryGetValue(u, out var st)
                    ? (st.Kind == "file" ? st.Name : $"{st.Kind} {st.Name}") : u));
            }
        }
        var preview = new PullPreview(changes, seeds, from, into, linked);
        if (dryRun || changes.Count == 0) return preview;

        if (AffectsHead(into)) EnsureClean();
        Mutate("pull", $"pull {(symbol != null ? $"'{symbol}'" : string.Join(",", changeIds!))} from {from} into {into}", () =>
        {
            var t = Store.GetFeature(into);
            t.Changes.AddRange(changes.Select(c => c.Id));
            t.Pulls.Add(new PullRecord { From = from, Symbol = symbol, Changes = changes.Select(c => c.Id).ToList(), Time = DateTimeOffset.UtcNow });
            _materializer.Build(FullSet(t));
            Store.SaveFeature(t);
            return 0;
        });
        if (AffectsHead(into)) WriteWorkdir(SnapshotOf(Head), Head);
        return preview;
    }

    // ---- scoped undo: withdraw / revoke / supersede -------------------------------------------

    public sealed record WithdrawResult(List<string> Removed, List<string> NewOwners, List<string> StillCarriedBy, List<string> AdoptedBy);

    /// <summary>
    /// Removes changes from one feature only. Other features that pulled them keep them,
    /// and ownership passes to one of them.
    /// </summary>
    public WithdrawResult Withdraw(string idOrGroup, string? from = null, string? reason = null, bool withDependents = false)
    {
        from = from != null ? Existing(from) : Head;
        var f = Store.GetFeature(from);
        var ids = Store.ResolveChanges(idOrGroup).Where(f.Changes.Contains).ToList();
        if (ids.Count == 0) throw new CgException($"'{idOrGroup}' is not in feature '{from}'");
        var dependents = Dependents(ids, f.Changes);
        if (dependents.Count > 0 && !withDependents)
            throw new CgException($"{dependents.Count} other change(s) in '{from}' depend on it: " +
                                  string.Join(", ", dependents.Select(d => $"{Ids.Short(d)} ({Store.GetChange(d).Summary})")) +
                                  ". Use --with-dependents to withdraw them too.");
        var removed = ids.Concat(dependents).ToList();
        if (AffectsHead(from)) EnsureClean();

        var result = Mutate("withdraw", $"withdraw {removed.Count} change(s) from {from}" + (reason != null ? $": {reason}" : ""), () =>
        {
            var feature = Store.GetFeature(from);
            feature.Changes.RemoveAll(removed.Contains);
            _materializer.Build(FullSet(feature));
            Store.SaveFeature(feature);

            // Forward undo through nesting: a sub-feature whose own work needs a withdrawn
            // change keeps it (it becomes the sub-feature's own change) instead of breaking.
            var adopted = new List<string>();
            foreach (var child in Descendants(from))
            {
                var set = FullSet(child);
                var missing = set.SelectMany(id => Store.GetChange(id).DependencyIds).Where(d => !set.Contains(d)).Distinct().ToList();
                if (missing.Count == 0) continue;
                var keep = Closure(missing, set);
                child.Changes.InsertRange(0, keep.Select(Store.GetChange).OrderBy(c => c.Time).Select(c => c.Id));
                Store.SaveFeature(child);
                adopted.Add($"{child.Name} kept {keep.Count}");
                Notify(child.Name, "adopted",
                    $"'{from}' withdrew {keep.Count} change(s) your work depends on; they are now part of '{child.Name}'" +
                    (reason != null ? $" ({reason})" : "."), null);
            }

            var status = Store.GetStatus();
            var newOwners = new List<string>();
            var carriers = new List<string>();
            foreach (var id in removed)
            {
                var change = Store.GetChange(id);
                var st = status.Changes.GetValueOrDefault(id) ?? new ChangeStatus();
                var owner = st.Owner ?? change.Origin;
                var holders = Store.AllFeatures().Where(x => x.Name != from && x.Changes.Contains(id)).Select(x => x.Name).ToList();
                carriers.AddRange(holders);
                if (owner == from && holders.Count > 0)
                {
                    st.Owner = holders[0];
                    status.Changes[id] = st;
                    newOwners.Add($"{Ids.Short(id)} -> {holders[0]}");
                    Notify(holders[0], "ownership",
                        $"You now own {Ids.Short(id)} ({change.Summary}); '{from}' withdrew it" + (reason != null ? $": {reason}" : "."), id);
                }
            }
            Store.SaveStatus(status);
            return new WithdrawResult(removed, newOwners, carriers.Distinct().ToList(), adopted);
        });
        if (AffectsHead(from)) WriteWorkdir(SnapshotOf(Head), Head);
        return result;
    }

    public sealed record RevokeResult(List<string> Notified, List<string> InReleases);

    /// <summary>Marks a change as wrong. Holders keep it but are told why; nothing is removed silently.</summary>
    public RevokeResult Revoke(string id, string reason)
    {
        var cid = Store.ResolveChanges(id).Single();
        var change = Store.GetChange(cid);
        return Mutate("revoke", $"revoke {Ids.Short(cid)}: {reason}", () =>
        {
            var status = Store.GetStatus();
            var st = status.Changes.GetValueOrDefault(cid) ?? new ChangeStatus();
            st.State = ChangeState.Revoked;
            st.Reason = reason;
            status.Changes[cid] = st;
            Store.SaveStatus(status);

            var notified = new List<string>();
            foreach (var f in Store.AllFeatures().Where(f => f.Changes.Contains(cid)))
            {
                Notify(f.Name, "revoked",
                    $"{Ids.Short(cid)} ({change.Summary}) was revoked: {reason}. You still have it; " +
                    $"'cg withdraw {Ids.Short(cid)}' drops it.", cid);
                notified.Add(f.Name);
            }
            var releases = Store.AllReleases().Where(r => r.ChangeSet.Contains(cid)).Select(r => r.Name).ToList();
            return new RevokeResult(notified, releases);
        });
    }

    public List<string> Supersede(string oldId, string byId, string reason)
    {
        var o = Store.ResolveChanges(oldId).Single();
        var n = Store.ResolveChanges(byId).Single();
        var replacement = Store.GetChange(n);
        return Mutate("supersede", $"supersede {Ids.Short(o)} by {Ids.Short(n)}: {reason}", () =>
        {
            var status = Store.GetStatus();
            var st = status.Changes.GetValueOrDefault(o) ?? new ChangeStatus();
            st.State = ChangeState.Superseded;
            st.SupersededBy = n;
            st.Reason = reason;
            status.Changes[o] = st;
            Store.SaveStatus(status);
            var source = Store.AllFeatures().FirstOrDefault(f => f.Changes.Contains(n))?.Name ?? replacement.Origin;
            var notified = new List<string>();
            foreach (var f in Store.AllFeatures().Where(f => f.Changes.Contains(o) && !f.Changes.Contains(n)))
            {
                Notify(f.Name, "superseded",
                    $"{Ids.Short(o)} was superseded by {Ids.Short(n)} ({replacement.Summary}): {reason}. " +
                    $"Adopt it with 'cg pull {source} --change {Ids.Short(n)}'.", o);
                notified.Add(f.Name);
            }
            return notified;
        });
    }

    // ---- releases -----------------------------------------------------------------------------

    private ReleaseReport BuildRelease(string name, string? baseRelease, Dictionary<string, List<string>> features, IEnumerable<string> changeSet)
    {
        var snap = _materializer.Build(changeSet);
        var blobs = new Dictionary<string, string>();
        foreach (var (path, text) in snap.RenderAll()) blobs[path] = Store.Objects.Put(text);
        var release = new Release
        {
            Name = name,
            BaseRelease = baseRelease,
            Features = features,
            ChangeSet = snap.ChangeSet.OrderBy(x => x, StringComparer.Ordinal).ToList(),
            Files = blobs,
            SnapshotHash = Snapshot.HashFiles(blobs),
            Conflicts = snap.Conflicts,
            Adaptations = snap.Adaptations,
            Created = DateTimeOffset.UtcNow,
        };
        return new ReleaseReport(release, snap);
    }

    /// <summary>Composes base release + features without saving anything.</summary>
    public ReleaseReport TrialRelease(IReadOnlyList<string> features, string? baseRelease = null)
    {
        var b = baseRelease ?? LatestRelease();
        var set = Store.GetRelease(b).ChangeSet.ToHashSet();
        var map = new Dictionary<string, List<string>>();
        foreach (var input in features)
        {
            var name = Existing(input);
            var f = Store.GetFeature(name);
            foreach (var level in Ancestry(f)) set.UnionWith(level.Changes); // a sub-feature brings its parents
            map[name] = f.Changes.ToList();
        }
        return BuildRelease("(trial)", b, map, set);
    }

    public ReleaseReport ReleaseCreate(string name, IReadOnlyList<string> features, string? baseRelease = null, bool allowConflicts = false)
    {
        if (Store.HasRelease(name)) throw new CgException($"Release '{name}' already exists");
        var report = TrialRelease(features, baseRelease);
        if (report.Release.Conflicts.Count > 0 && !allowConflicts)
            throw new CgException($"Release would contain {report.Release.Conflicts.Count} conflict(s): " +
                                  string.Join("; ", report.Release.Conflicts.Select(c => $"{c.Path} {c.Name} ({Ids.Short(c.ChangeA)} vs {Ids.Short(c.ChangeB)})")) +
                                  ". Resolve them in a feature that has both sides (pull one into the other, edit, record).");
        report.Release.Name = name;
        Mutate("release create", $"release {name} = {report.Release.BaseRelease} + {string.Join(", ", features)}", () =>
        {
            Store.SaveRelease(report.Release);
            return 0;
        });
        return report;
    }

    public void Export(string release, string directory)
    {
        var r = Store.GetRelease(release);
        foreach (var (path, blob) in r.Files)
        {
            var p = Path.Combine(directory, path);
            Directory.CreateDirectory(Path.GetDirectoryName(p)!);
            File.WriteAllBytes(p, BinaryText.ToBytes(Store.Objects.Get(blob)));
        }
    }

    // ---- notices --------------------------------------------------------------------------------

    public List<Notice> Notices(string? feature = null, bool acknowledge = false)
    {
        var name = feature != null ? Existing(feature) : Head;
        var f = Store.GetFeature(name);
        var list = f.Notices.Where(n => !n.Read).ToList();
        if (acknowledge && list.Count > 0)
            Mutate("notices ack", $"acknowledge {list.Count} notice(s) in {name}", () =>
            {
                foreach (var n in f.Notices) n.Read = true;
                Store.SaveFeature(f);
                return 0;
            });
        return list;
    }

    // ---- operation log ----------------------------------------------------------------------------

    /// <summary>Restores every ref (features, releases, status, head) to how it was after an operation.</summary>
    /// <summary>
    /// Puts features, releases, status and the current feature back as they were right after an
    /// operation: one from this computer's log, or one from the remote (anyone's, including yours
    /// from another computer). For one from the remote, this computer's remotes and what was last
    /// synced with them stay as they are, so a later push shares the result like any other edit.
    /// </summary>
    public void OpRestore(string opId)
    {
        var op = Store.GetOperation(opId, out var local);
        EnsureClean();
        var target = new Dictionary<string, string>(op.After);
        if (!local)
        {
            foreach (var key in target.Keys.Where(k => k.StartsWith("remotes/", StringComparison.Ordinal)).ToList()) target.Remove(key);
            foreach (var (key, hash) in Store.CaptureRefs().Where(r => r.Key.StartsWith("remotes/", StringComparison.Ordinal))) target[key] = hash;
            var missing = target.Values.Where(h => !Store.Objects.Has(h)).ToList();
            if (missing.Count > 0) throw new CgException($"Operation {op.Id} refers to states this repository does not have; run 'cg remote fetch' first");
        }
        if (!target.ContainsKey("head")) target["head"] = Store.CaptureRefs()["head"];
        Mutate("op restore", $"restore to after {op.Id} ({op.Command}{(local ? "" : $", by {op.Author ?? "unknown"} from the remote")})", () =>
        {
            Store.RestoreRefs(target);
            return 0;
        });
        WriteWorkdir(SnapshotOf(Head), Head);
    }

    /// <summary>Undoes the most recent operation (which is itself recorded, so it can be undone).</summary>
    public Operation Undo()
    {
        var op = Store.Operations().FirstOrDefault() ?? throw new CgException("Nothing to undo");
        if (op.Command == "init") throw new CgException("Nothing to undo");
        EnsureClean();
        Mutate("undo", $"undo {op.Id} ({op.Command}: {op.Description})", () =>
        {
            Store.RestoreRefs(op.Before);
            return 0;
        });
        WriteWorkdir(SnapshotOf(Head), Head);
        return op;
    }

    /// <summary>
    /// Reverses one earlier operation while keeping everything done after it: each feature's
    /// change set gets the inverse of that operation's set difference.
    /// </summary>
    public List<string> OpRevert(string opId)
    {
        var op = Store.GetOperation(opId, out _); // this computer's log, or the remote's
        EnsureClean();
        var notes = new List<string>();
        Mutate("op revert", $"revert {op.Id} ({op.Command}: {op.Description})", () =>
        {
            Feature? Load(Dictionary<string, string> refs, string name)
                => refs.TryGetValue($"features/{name}.json", out var h) ? Json.Deserialize<Feature>(Store.Objects.Get(h)) : null;

            var names = op.Before.Keys.Concat(op.After.Keys)
                .Where(k => k.StartsWith("features/", StringComparison.Ordinal))
                .Select(k => k["features/".Length..^".json".Length]).Distinct().ToList();
            var touched = new List<Feature>();
            foreach (var name in names)
            {
                var b = Load(op.Before, name);
                var a = Load(op.After, name);
                var cur = Store.HasFeature(name) ? Store.GetFeature(name) : null;
                if (b == null && a != null && cur != null)
                {
                    if (name == Head) throw new CgException($"Cannot revert the creation of the current feature '{name}'");
                    Store.DeleteFeatureFile(name);
                    notes.Add($"deleted feature {name}");
                    continue;
                }
                if (b != null && a == null && cur == null)
                {
                    Store.SaveFeature(b);
                    notes.Add($"restored feature {name}");
                    continue;
                }
                if (b == null || a == null || cur == null) continue;
                var added = a.Changes.Except(b.Changes).ToHashSet();
                var removed = b.Changes.Except(a.Changes).ToList();
                var next = cur.Changes.Where(c => !added.Contains(c)).ToList();
                next.AddRange(removed.Where(r => !next.Contains(r)));
                if (a.BaseRelease != b.BaseRelease && cur.BaseRelease == a.BaseRelease) cur.BaseRelease = b.BaseRelease;
                var addedPulls = a.Pulls.Select(p => p.Time).Except(b.Pulls.Select(p => p.Time)).ToHashSet();
                cur.Pulls.RemoveAll(p => addedPulls.Contains(p.Time));
                if (added.Count + removed.Count > 0)
                    notes.Add($"{name}: -{added.Count} +{removed.Count} change(s)");
                cur.Changes = next;
                touched.Add(cur);
            }

            foreach (var f in touched)
            {
                var set = FullSet(f);
                var broken = set.SelectMany(id => Store.GetChange(id).Deps.Where(d => !set.Contains(d.On))
                    .Select(d => $"{Ids.Short(id)} ({Store.GetChange(id).Summary}) needs {Ids.Short(d.On)}")).ToList();
                if (broken.Count > 0)
                    throw new CgException($"Reverting would break '{f.Name}': later changes depend on it: " + string.Join("; ", broken.Distinct()));
            }
            foreach (var f in touched) Store.SaveFeature(f);

            foreach (var key in op.After.Keys.Where(k => k.StartsWith("releases/", StringComparison.Ordinal) && !op.Before.ContainsKey(k)))
            {
                var path = Path.Combine(Store.Dir, "refs", key);
                if (File.Exists(path)) { File.Delete(path); notes.Add($"deleted {key}"); }
            }
            if (op.Before.TryGetValue("head", out var hb) && op.After.TryGetValue("head", out var ha) && hb != ha
                && Store.Head == Store.Objects.Get(ha).Trim())
                Store.SetHead(Store.Objects.Get(hb).Trim());
            return 0;
        });
        WriteWorkdir(SnapshotOf(Head), Head);
        return notes;
    }
}
