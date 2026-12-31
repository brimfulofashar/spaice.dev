using System.Text;

namespace VersionControl.Git;

internal sealed partial class RefStore
{
    private static readonly UTF8Encoding StrictUtf8 = new(false, true);

    internal void StageUpdates(MetadataTransaction transaction, GitStore repo, IReadOnlyList<GitReferenceUpdate> changes,
        GitIdentity actor, string message, CancellationToken token, bool allowRootRefs = false)
    {
        token.ThrowIfCancellationRequested();
        string logSuffix = ReflogSuffix(actor, message);
        var updates = new Dictionary<string, GitReferenceUpdate>(StringComparer.Ordinal);
        foreach (var update in changes)
        {
            token.ThrowIfCancellationRequested();
            ArgumentNullException.ThrowIfNull(update);
            if (!allowRootRefs || _common == null || update.Name != "ORIG_HEAD" &&
                !MergeTraces.Heads.Contains(update.Name))
                CheckUpdate(update);
            if (!updates.TryAdd(update.Name, update))
                throw new ArgumentException("Duplicate reference update.", nameof(changes));
        }
        if (updates.Count == 0) return;

        var common = _common?.Lock(transaction, token);
        var local = _private?.Lock(transaction, token);
        if (common == null) transaction.Reserve(_packedPath);
        var files = new Files(this, token);
        var packed = common == null ? files.Packed : Combine(common.Table.Refs, local?.Table.Refs);
        CheckHierarchy(packed.Keys, updates, token);
        // A pruned file may become a directory or vice versa. Reserve
        // and publish deletions first in both the refs and logs trees.
        bool Deleting(string name) => updates.TryGetValue(name, out var u) && u.Value == null;
        var paths = new Dictionary<string, string>(StringComparer.Ordinal);
        if (common == null)
        {
            foreach (string name in updates.Keys.OrderByDescending(Deleting).ThenBy(n => n, StringComparer.Ordinal))
            {
                token.ThrowIfCancellationRequested();
                paths.Add(name, ReserveDestination(transaction, updates, name, log: false));
            }
        }

        foreach (var update in updates.Values)
        {
            token.ThrowIfCancellationRequested();
            if (Current(update.Name) != update.Expected)
                throw new GitReferenceConflictException(update.Name);
        }
        var roots = new List<ObjectId>();
        var logs = new Dictionary<string, (ObjectId? Old, ObjectId? New)>(StringComparer.Ordinal);
        foreach (var update in updates.Values)
        {
            token.ThrowIfCancellationRequested();
            // Unchanged updates are only compare-and-swap guards.
            if (update.Expected == update.Value) continue;
            var oldId = ResolveId(update.Name, planned: false);
            var newId = ResolveId(update.Name, planned: true);
            if (newId is { } id) roots.Add(id);
            logs.Add(update.Name, (oldId, newId));
        }

        // Updating the checked-out branch also records a HEAD transition in
        // this worktree. A different worktree owns its own HEAD and log.
        if (!logs.ContainsKey("HEAD") && updates.Keys.Any(n => n.StartsWith("refs/heads/", StringComparison.Ordinal)))
        {
            if (common == null) ReserveDestination(transaction, updates, "HEAD", log: false);
            var oldHead = ResolveId("HEAD", planned: false);
            var newHead = ResolveId("HEAD", planned: true);
            if (oldHead != newHead) logs.Add("HEAD", (oldHead, newHead));
        }
        if (logs.Count == 0) return;

        var targets = repo.VisitObjects(roots, ObjectWalk.Targets, token);
        foreach (var (name, value) in logs.OrderByDescending(pair => Deleting(pair.Key)))
        {
            token.ThrowIfCancellationRequested();
            if (value.New is { } id && (name == "HEAD" || name.StartsWith("refs/heads/", StringComparison.Ordinal))
                && targets[id] != GitObjectKind.Commit)
                throw new InvalidOperationException("Branches and HEAD must point to commits.");
            bool deleting = updates.TryGetValue(name, out var update) && update.Value == null;
            if (common == null) StageLog(transaction, updates, name, value.Old, value.New, deleting, logSuffix, token);
        }

        if (common != null)
        {
            foreach (var update in updates.Values)
            {
                if (update.Expected == update.Value) continue;
                var value = update.Value;
                ObjectId? peeled = value?.Id is { } id && targets[id] == GitObjectKind.Tag ?
                    repo.Peel(id, null, token) : null;
                Owner(update.Name).Batch.Refs.Add(update.Name, value == null ? null :
                    new(update.Name, value.Id, value.SymbolicTarget, peeled));
            }
            foreach (var (name, value) in logs)
            {
                bool deleting = updates.TryGetValue(name, out var update) && update.Value == null;
                StageTableLog(Owner(name), name, value.Old, value.New, deleting, actor, message, token);
            }
            common.Stage();
            local?.Stage();
            return;

            ReftableStack.Edit Owner(string name) => local != null && new RefName(name).IsPrivate ? local : common;
        }

        bool syncReferences = _layout.MetadataFsync.References;
        // As with git update-ref, new loose values shadow packed entries.
        // On deletion, drop a packed fallback before removing the loose file.
        var drop = updates.Values.Where(e => e.Value == null && packed.ContainsKey(e.Name))
            .Select(e => e.Name).ToHashSet(StringComparer.Ordinal);
        if (drop.Count > 0) StagePackedRemoval(transaction, drop, token);

        foreach (var update in updates.Values.OrderByDescending(u => u.Value == null))
        {
            if (update.Expected == update.Value) continue;
            var path = paths[update.Name];
            if (update.Value is not { } value) transaction.Stage(path, null, token);
            else
            {
                string text = value.SymbolicTarget is { } target ? $"ref: {target}\n" : $"{value.Id}\n";
                transaction.Stage(path, stream => stream.Write(StrictUtf8.GetBytes(text)), token, syncReferences);
            }
        }
        GitReferenceValue? Current(string name)
        {
            if (common != null) return packed.GetValueOrDefault(name)?.Value;
            var key = new RefName(name);
            if (files.ReadLooseChecked(key) is { } text)
                return text.StartsWith("ref:", StringComparison.Ordinal) ?
                    new GitReferenceValue(RefName.FromStorage(text[4..].TrimStart(' ', '\t')).Value) :
                    new GitReferenceValue(ParseId(text, _layout.Format));
            return !key.IsPrivate && packed.TryGetValue(name, out var entry) ? entry.Value : null;
        }

        ObjectId? ResolveId(string name, bool planned)
        {
            for (int i = 0; i <= 32; i++)
            {
                var value = planned && updates.TryGetValue(name, out var update) ? update.Value : Current(name);
                if (value?.SymbolicTarget is not { } next) return value?.Id;
                name = next;
            }
            throw new InvalidDataException("Cyclic or excessively deep symbolic reference.");
        }
    }

    private void CheckUpdate(GitReferenceUpdate update)
    {
        string name = update.Name;
        ArgumentException.ThrowIfNullOrEmpty(name);
        if (name != "HEAD" && (!name.StartsWith("refs/", StringComparison.Ordinal) || !RefName.IsValid(name)))
            throw new ArgumentException("Expected a full reference name or HEAD.");
        if (name.StartsWith("refs/replace/", StringComparison.Ordinal))
            throw new NotSupportedException("Replacement objects are unsupported.");
        if (name == "HEAD" && (update.Value == null || update.Value.SymbolicTarget is { } head &&
            !head.StartsWith("refs/heads/", StringComparison.Ordinal)))
            throw new ArgumentException("HEAD requires a commit ID or local branch target.");
        if (update.Value?.Id is { } id && id.Format != _layout.Format ||
            update.Expected?.Id is { } expected && expected.Format != _layout.Format)
            throw new ArgumentException("Reference ID has the wrong object format.");
        _ = StrictUtf8.GetByteCount(name);
    }

    private static void CheckHierarchy(IEnumerable<string> packed, Dictionary<string, GitReferenceUpdate> changes,
        CancellationToken token)
    {
        var names = new HashSet<string>(OperatingSystem.IsWindows() ? StringComparer.OrdinalIgnoreCase : StringComparer.Ordinal);
        foreach (var name in packed)
        {
            token.ThrowIfCancellationRequested();
            if (!changes.TryGetValue(name, out var update) || update.Value != null) names.Add(name);
        }
        foreach (var update in changes.Values)
            if (update.Value != null) names.Add(update.Name);
        foreach (var name in names)
        {
            token.ThrowIfCancellationRequested();
            if (!name.StartsWith("refs/", StringComparison.Ordinal)) continue;
            for (int i = name.IndexOf('/', 5); i > 0; i = name.IndexOf('/', i + 1))
                if (names.Contains(name[..i])) throw new InvalidOperationException("Conflicting reference names.");
        }
    }

    private string ReserveDestination(MetadataTransaction transaction,
        Dictionary<string, GitReferenceUpdate> updates, string name, bool log)
    {
        string root = new RefName(name).IsPrivate ? _layout.GitDirectory : _layout.CommonDirectory;
        string path = root;
        if (log)
        {
            path = Path.Combine(root, "logs");
            GitStore.EnsureDirectory(path);
        }
        string? blocker = null;
        foreach (var part in name.AsSpan().Split('/'))
        {
            var component = name.AsSpan()[part];
            if (OperatingSystem.IsWindows() && component.EndsWith(".", StringComparison.Ordinal))
                throw new NotSupportedException("Unsupported Windows reference name.");
            path = Path.Join(path, component);
            if (part.End.Value == name.Length || blocker != null) continue;
            if (File.Exists(path) && updates.TryGetValue(name[..part.End], out var parent) && parent.Value == null)
                blocker = path;
            else GitStore.EnsureDirectory(path);
        }
        if (name.StartsWith("refs/", StringComparison.Ordinal)) transaction.ReserveRef(path, blocker);
        else transaction.Reserve(path);
        return path;
    }

    private void StagePackedRemoval(MetadataTransaction transaction, HashSet<string> drop, CancellationToken token)
    {
        string table = MetadataFile.Read(_packedPath, MaxTableBytes)
            ?? throw new IOException("Packed refs disappeared during the transaction.");
        transaction.Stage(_packedPath, output =>
        {
            bool omitPeeled = false;
            using var writer = new StreamWriter(output, StrictUtf8, leaveOpen: true) { NewLine = "\n" };
            foreach (var range in table.AsSpan().Split('\n'))
            {
                token.ThrowIfCancellationRequested();
                var line = table.AsSpan()[range].TrimEnd('\r');
                if (line.IsEmpty) continue;
                if (line[0] == '^' && omitPeeled) continue;
                omitPeeled = line[0] is not ('#' or '^') && drop.Contains(line[(line.IndexOf(' ') + 1)..].ToString());
                if (!omitPeeled) writer.WriteLine(line);
            }
        }, token, _layout.MetadataFsync.References);
    }

    private static string ReflogSuffix(GitIdentity actor, string message)
    {
        if (message.AsSpan().ContainsAny('\0', '\n', '\r')) throw new ArgumentException("Invalid reflog message.");
        return $"{actor.Format()}\t{message}\n";
    }

    private bool CreateLog(string name)
    {
        var setting = _layout.Configuration.LastOrDefault(e =>
            e is { Section: "core", Subsection: null, Name: "logallrefupdates" });
        bool always = string.Equals(setting?.Value, "always", StringComparison.OrdinalIgnoreCase);
        bool auto = always || (setting == null ? !_layout.IsBare : RepositoryLayout.Boolean(setting.Value));
        return always || auto && (name == "HEAD" || name.StartsWith("refs/heads/", StringComparison.Ordinal)
            || name.StartsWith("refs/remotes/", StringComparison.Ordinal) || name.StartsWith("refs/notes/", StringComparison.Ordinal));
    }

    private void StageTableLog(ReftableStack.Edit edit, string name, ObjectId? old, ObjectId? next,
        bool deleting, GitIdentity actor, string message, CancellationToken token)
    {
        var table = edit.Table;
        var logs = edit.Batch.Logs;
        bool create = CreateLog(name);
        if (deleting || !create)
        {
            foreach (var key in table.Logs.Keys)
            {
                token.ThrowIfCancellationRequested();
                if (key.Name != name) continue;
                create = true;
                if (!deleting) break;
                logs[key] = null;
            }
        }
        if (!deleting && create && (old != null || next != null))
            logs[new(name, checked(table.Max + 1))] = Reftable.Entry(old, next, actor, message);
    }

    private void StageLog(MetadataTransaction transaction, Dictionary<string, GitReferenceUpdate> updates,
        string name, ObjectId? oldId, ObjectId? newId,
        bool deleting, string suffix, CancellationToken token)
    {
        bool create = CreateLog(name);
        var root = new RefName(name).IsPrivate ? _layout.GitDirectory : _layout.CommonDirectory;
        if ((!create || deleting) && !File.Exists(Path.Combine(root, "logs", name))) return;
        var path = ReserveDestination(transaction, updates, name, log: true);
        if (deleting)
        {
            transaction.Stage(path, null, token);
            return;
        }
        if (oldId == null && newId == null) return;
        string zero = new('0', _layout.Format.ByteLength() * 2);
        var line = StrictUtf8.GetBytes($"{oldId?.ToString() ?? zero} {newId?.ToString() ?? zero} {suffix}");
        transaction.Stage(path, stream =>
        {
            if (File.Exists(path)) MetadataTransaction.Copy(path, stream, token);
            stream.Write(line);
        }, token, durable: false);
    }
}
