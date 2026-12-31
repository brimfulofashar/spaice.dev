using VersionControl.Model;
using VersionControl.Storage;

namespace VersionControl.Engine;

/// <summary>
/// Changes that are marked as wrong or replaced, what features depend on, and what was told to them: none of it is in
/// a commit. It is shared by comparing three states of it: what both sides had the last time, what is here now and
/// what is there now. Nothing in it can conflict.
/// </summary>
public sealed partial class Repository
{
    /// <summary>Everyone who reads the other branch finds these out alone.</summary>
    private const string FoundByReading = "changed-under-you";

    /// <summary>Does several things without another command coming in between.</summary>
    public T Together<T>(string command, Func<T> work)
    {
        using var _ = Lock(command);
        return work();
    }

    public SharedMarks Marks()
    {
        var marks = new SharedMarks();
        foreach (var (id, s) in Store.GetStatus().Changes) marks.Changes[id] = s;
        foreach (var d in AllDecisions()) marks.Decisions[d.Id] = d;
        foreach (var f in Store.AllFeatures())
            marks.Features[f.Name] = new FeatureMarks
            {
                Needs = f.Needs, Pulls = f.Pulls.OrderBy(p => p.Time).ToList(),
                Notices = f.Notices.Where(n => n.Kind != FoundByReading).OrderBy(n => n.Time).Select(n => new Notice { Id = n.Id, Time = n.Time, Kind = n.Kind, Message = n.Message, Change = n.Change }).ToList(),
            };
        return marks;
    }

    /// <summary>Makes the marks what somebody has put together from these and their own. Features that are not here are left out.</summary>
    /// <returns>What is new, for people.</returns>
    public List<string> SetMarks(SharedMarks marks, string with)
    {
        var news = new List<string>();
        return Mutate("sync", () => $"marks shared with {with}" + (news.Count > 0 ? ": " + string.Join("; ", news.Take(4)) : ""), () =>
        {
            var had = Store.GetStatus();
            var fresh = marks.Changes.Where(m => m.Value.State != ChangeState.Active && had.Changes.GetValueOrDefault(m.Key)?.State != m.Value.State).ToList();
            foreach (var (id, _) in had.Changes.Where(h => h.Value.State != ChangeState.Active && (marks.Changes.GetValueOrDefault(h.Key)?.State ?? ChangeState.Active) == ChangeState.Active)) news.Add($"{Named(id)} is no longer marked");
            if (Json.Serialize(had.Changes.OrderBy(c => c.Key, StringComparer.Ordinal)) != Json.Serialize(marks.Changes.AsEnumerable())) Store.SaveStatus(new StatusTable { Changes = marks.Changes.ToDictionary() });
            foreach (var (id, s) in fresh) news.Add(s.State == ChangeState.Revoked ? $"{Named(id)} was revoked: {s.Reason}" : $"{Named(id)} was superseded by {Ids.Short(s.SupersededBy ?? "")}: {s.Reason}");

            news.AddRange(Learn(marks.Decisions.Values).Select(News));

            foreach (var (name, m) in marks.Features)
            {
                if (!Store.HasFeature(name)) continue;
                var f = Store.GetFeature(name);
                var before = Json.Serialize(f);
                foreach (var n in m.Needs.Where(n => f.Needs.All(x => x.On != n.On))) news.Add($"/{name} depends on /{n.On}");
                foreach (var n in f.Needs.Where(n => m.Needs.All(x => x.On != n.On))) news.Add($"/{name} no longer depends on /{n.On}");
                f.Needs = m.Needs;
                f.Pulls = m.Pulls;
                f.Notices.RemoveAll(n => IsOver(n, marks));
                foreach (var n in m.Notices.Where(n => f.Notices.All(x => !Same(x, n)))) f.Notices.Add(new Notice { Id = n.Id, Time = n.Time, Kind = n.Kind, Message = n.Message, Change = n.Change });
                // Whoever marked it did not know who else has it.
                if (Git.WorkDir != null)
                    foreach (var (id, s) in fresh.Where(x => f.Changes.Contains(x.Key) && !(x.Value.SupersededBy is { } by && f.Changes.Contains(by))))
                    {
                        var n = new Notice { Id = Ids.New('n'), Time = DateTimeOffset.UtcNow, Kind = s.State == ChangeState.Revoked ? "revoked" : "superseded", Change = id };
                        n.Message = s.State == ChangeState.Revoked ? RevokedText(id, s.Reason) : SupersededText(id, s.SupersededBy ?? "", s.Reason);
                        if (f.Notices.All(x => x.Kind != n.Kind || x.Change != n.Change)) f.Notices.Add(n);
                    }
                if (Json.Serialize(f) != before) Store.SaveFeature(f);
            }
            return news;
        });

        string Named(string id) => Store.HasChange(id) ? $"{Ids.Short(id)} ({Store.GetChange(id).Summary})" : Ids.Short(id);
    }

    /// <summary>The same thing told twice, on two computers.</summary>
    private static bool Same(Notice a, Notice b) => a.Id == b.Id || a.Kind == b.Kind && a.Change == b.Change && a.Message == b.Message;

    /// <summary>It says that a change is wrong or replaced, and that has been taken back.</summary>
    private static bool IsOver(Notice n, SharedMarks marks)
        => n.Kind is "revoked" or "superseded" && n.Change != null && (marks.Changes.GetValueOrDefault(n.Change)?.State ?? ChangeState.Active) == ChangeState.Active;

    /// <summary>What a release should not hold without somebody knowing.</summary>
    private IEnumerable<string> Marked(IEnumerable<string> changes)
    {
        var status = Store.GetStatus();
        var set = changes.ToHashSet();
        foreach (var id in set.Order(StringComparer.Ordinal))
        {
            if (status.Changes.GetValueOrDefault(id) is not { State: not ChangeState.Active } s || s.SupersededBy is { } by && set.Contains(by)) continue;
            var c = Store.GetChange(id);
            yield return $"{Ids.Short(id)} ({c.Summary}) of '/{s.Owner ?? c.Origin}' was {(s.State == ChangeState.Revoked ? "revoked" : "superseded by " + Ids.Short(s.SupersededBy ?? ""))}{(string.IsNullOrEmpty(s.Reason) ? "" : ": " + s.Reason)}";
        }
    }

    /// <summary>Marks that came from elsewhere, if that is what they are.</summary>
    public static SharedMarks ReadMarks(byte[] json)
    {
        var marks = Unpacked<SharedMarks>(json);
        if (marks is not { Changes: not null, Features: not null, Decisions: not null }
            || !marks.Changes.All(c => IsId(c.Key) && c.Value != null && Enum.IsDefined(c.Value.State) && (c.Value.SupersededBy == null || IsId(c.Value.SupersededBy)))
            || !marks.Features.Values.All(f => f is { Needs: not null, Pulls: not null, Notices: not null } && f.Needs.All(n => n is { On: not null, Links: not null } && n.Links.All(l => l is { From: not null, To: not null, FromName: not null, ToName: not null } && Enum.IsDefined(l.Basis) && (l.Seen == null || IsId(l.Seen))))
                                                 && f.Pulls.All(p => p is { From: not null, Changes: not null }) && f.Notices.All(n => n is { Id: not null, Kind: not null, Message: not null } && (n.Change == null || IsId(n.Change))))
            || !marks.Decisions.All(d => IsWhole(d.Value) && d.Key == d.Value.Id))
            throw new CgException("These are not marks that this version of cg understands");
        return marks;
    }

    // ---- three ways -------------------------------------------------------------------------------------

    /// <summary>What both sides had the last time, with the moment each feature began to exist here: one that was deleted and is there again has nothing yet.</summary>
    private sealed class LastShared
    {
        public SharedMarks Marks { get; set; } = new();
        public Dictionary<string, DateTimeOffset> Created { get; set; } = new();
    }

    private string SharedFolder => Path.Combine(Store.Dir, "sync");
    private string SharedPath(string remote) => Path.Combine(SharedFolder, Hashing.Sha256(remote)[..16] + ".json");

    /// <summary>
    /// After an operation that brought marks from elsewhere is undone, what is missing here was not taken back for
    /// everyone: nothing is known about the last time, and both sides are added up.
    /// </summary>
    private void ForgetShared(IEnumerable<Operation> undone)
    {
        if (Directory.Exists(SharedFolder) && undone.Any(o => o.Command is "sync" or "undo" or "op restore"))
            foreach (var file in Directory.GetFiles(SharedFolder)) Files.Delete(file);
    }

    /// <summary>What there should be on both sides now.</summary>
    public SharedMarks MergeMarks(string remote, SharedMarks theirs)
    {
        LastShared last;
        try { last = File.Exists(SharedPath(remote)) ? Json.Read<LastShared>(SharedPath(remote)) : new(); }
        catch (CgException) { last = new(); }
        var ours = Marks();
        var merged = new SharedMarks();
        foreach (var id in ours.Changes.Keys.Union(theirs.Changes.Keys))
        {
            var (b, l, r) = (last.Marks.Changes.GetValueOrDefault(id), ours.Changes.GetValueOrDefault(id), theirs.Changes.GetValueOrDefault(id));
            static string J(ChangeStatus? s) => s == null ? "" : Json.Serialize(s);
            // Marked on both sides: what says more counts (superseded, revoked, active).
            var pick = J(l) == J(b) ? r : J(r) == J(b) || J(r) == J(l) ? l : (l?.State ?? 0) >= (r?.State ?? 0) ? l ?? r : r;
            if (pick != null) merged.Changes[id] = pick;
        }
        // Nothing is ever edited or removed: both have all of them.
        foreach (var (id, d) in ours.Decisions.Concat(theirs.Decisions)) merged.Decisions[id] = d;
        foreach (var (name, r) in theirs.Features)
        {
            if (!ours.Features.TryGetValue(name, out var l)) { merged.Features[name] = r; continue; }
            var b = last.Created.TryGetValue(name, out var created) && created == Store.GetFeature(name).Created ? last.Marks.Features.GetValueOrDefault(name) ?? new() : new();
            var m = merged.Features[name] = new FeatureMarks { Pulls = l.Pulls.Concat(r.Pulls).DistinctBy(p => (p.From, p.Symbol, p.Time)).OrderBy(p => p.Time).ToList() };
            foreach (var n in l.Notices.Concat(r.Notices)) if (m.Notices.All(x => !Same(x, n))) m.Notices.Add(n);
            m.Notices.RemoveAll(n => IsOver(n, merged));
            m.Notices = m.Notices.OrderBy(n => n.Time).ToList();
            foreach (var on in l.Needs.Concat(r.Needs).Select(n => n.On).Distinct())
            {
                var (nb, nl, nr) = (b.Needs.FirstOrDefault(n => n.On == on), l.Needs.FirstOrDefault(n => n.On == on), r.Needs.FirstOrDefault(n => n.On == on));
                if (nl == null || nr == null) { if (nb == null) m.Needs.Add((nl ?? nr)!); continue; } // new on one side, or removed there
                m.Needs.Add(new FeatureNeed { On = on, Declared = nl.Declared == nr.Declared ? nl.Declared : nb == null || !nb.Declared, Links = Three(nb?.Links ?? [], nl.Links, nr.Links) });
            }
        }
        return merged;

        static List<FeatureLink> Three(List<FeatureLink> b, List<FeatureLink> l, List<FeatureLink> r)
        {
            static FeatureLink? In(List<FeatureLink> all, FeatureLink x) => all.FirstOrDefault(o => o.From == x.From && o.To == x.To);
            // On both sides, or new on one. Of two that say different things, the one that is new.
            return l.Concat(r).DistinctBy(x => (x.From, x.To)).Where(x => In(l, x) != null && In(r, x) != null || In(b, x) == null)
                .Select(x => In(l, x) is { } mine && In(r, x) is { } theirs && Json.Serialize(mine) == Json.Serialize(In(b, x)) ? theirs : In(l, x) ?? x)
                .OrderBy(x => x.FromName, StringComparer.Ordinal).ThenBy(x => x.ToName, StringComparer.Ordinal).ThenBy(x => x.To, StringComparer.Ordinal).ToList();
        }
    }

    /// <summary>Takes note of what both sides have now.</summary>
    public void MarksAreShared(string remote, SharedMarks now)
        => Json.Write(SharedPath(remote), new LastShared { Marks = now, Created = now.Features.Keys.Where(Store.HasFeature).ToDictionary(n => n, n => Store.GetFeature(n).Created) });
}
