namespace VersionControl.Git;

// Keep refspec and pruning decisions independent of the object transport.
internal sealed class FetchSelection
{
    internal sealed record Target(string Source, ObjectId Id, bool Forced);
    internal Dictionary<string, Target> Destinations { get; } = new(StringComparer.Ordinal);
    internal Dictionary<string, ObjectId> Wants { get; } = new(StringComparer.Ordinal);
    internal HashSet<string> MergeSources { get; } = new(StringComparer.Ordinal);
    private readonly FetchRefSpec[] _specs;
    private readonly Dictionary<string, ObjectId> _advertised;
    private readonly GitFetchOptions _options;

    // Clone installs its own branch and tag layout after the transfer.
    internal FetchSelection(Dictionary<string, ObjectId> refs, ObjectId? tip, GitFetchOptions options)
    {
        _advertised = refs;
        _options = options;
        _specs = [];
        foreach (var entry in refs) Wants.Add(entry.Key, entry.Value);
        if (tip.HasValue) Wants.Add("HEAD", tip.Value);
    }

    internal FetchSelection(GitStore repo, GitRemote remote, GitFetchOptions options, Dictionary<string, ObjectId> advertised,
        ObjectId? head, CancellationToken token)
    {
        _advertised = advertised;
        _options = options;
        if (options.ExactCommit is { } exact)
        {
            string source = exact.ToString();
            Wants.Add(source, exact);
            MergeSources.Add(source);
            _specs = [];
            return;
        }
        _specs = (options.RefSpecs ?? remote.FetchRefSpecs).Select(FetchRefSpec.Parse).ToArray();
        var (trackedRemote, merges) = options.RefSpecs == null ? repo.FetchTracking() : (null, []);
        bool tracking = merges.Count > 0 && trackedRemote == remote.Name;
        if (_specs.Length == 0 && !tracking)
        {
            _specs = [FetchRefSpec.Parse("HEAD")];
            MergeSources.Add("HEAD");
        }
        if (_specs.Length != 0 && !_specs.Any(s => !s.Negative)) throw new ArgumentException("Expected a positive fetch refspec.");
        foreach (var spec in _specs)
        {
            token.ThrowIfCancellationRequested();
            if (spec.Negative) continue;
            if (spec.Source == "HEAD")
            {
                if (head.HasValue) Select("HEAD", head.Value, spec);
                else if (spec.Destination != null) throw new GitFetchRejectedException("The remote HEAD is unborn.");
            }
            else if (!spec.Source.Contains('*'))
            {
                if (!advertised.TryGetValue(spec.Source, out var id))
                    throw new GitFetchRejectedException("A requested ref is absent from the source.");
                Select(spec.Source, id, spec);
            }
            else
            {
                foreach (var (name, id) in advertised)
                {
                    token.ThrowIfCancellationRequested();
                    if (spec.Matches(name)) Select(name, id, spec);
                }
            }
        }
        // Merge eligibility belongs to the source name, even when aliases and
        // tags point at the same commit. Auto-followed tags are added later.
        if (options.RefSpecs != null) MergeSources.UnionWith(Wants.Keys);
        else if (tracking)
        {
            foreach (string source in merges)
            {
                if (Excluded(source) || !advertised.TryGetValue(source, out var id)) continue;
                // The upstream may fall outside the configured ref mappings.
                Wants.TryAdd(source, id);
                MergeSources.Add(source);
            }
        }
        else if (merges.Count == 0 && !_specs[0].Source.Contains('*'))
            MergeSources.Add(_specs[0].Source);

        if (options.Tags == GitFetchTags.All)
            foreach (var (name, id) in advertised)
                if (name.StartsWith("refs/tags/", StringComparison.Ordinal)) AddTag(name, id);
    }

    internal readonly record struct AutoTag(string Name, ObjectId Id, ObjectId Target);
    internal List<AutoTag> PendingTags { get; } = [];

    internal void FindTags(Dictionary<string, GitReference> local, Func<string, ObjectId, ObjectId> peel,
        CancellationToken token)
    {
        if (_options.Tags != GitFetchTags.Auto || _options.ExactCommit.HasValue) return;
        foreach (var (name, id) in _advertised)
        {
            token.ThrowIfCancellationRequested();
            if (name.StartsWith("refs/tags/", StringComparison.Ordinal) && !local.ContainsKey(name) &&
                !Wants.ContainsKey(name) && !Excluded(name))
                PendingTags.Add(new(name, id, peel(name, id)));
        }
    }

    // Git follows tags on locally present objects even after a branch
    // rewind. Shallow fetches stay within their selected history.
    internal IEnumerable<ObjectId> FollowTags(Dictionary<ObjectId, GitObjectKind> reachable, Func<ObjectId, bool>? present)
    {
        foreach (var tag in PendingTags)
        {
            if (!reachable.ContainsKey(tag.Target) && present?.Invoke(tag.Target) != true &&
                !Wants.ContainsValue(tag.Target)) continue;
            AddTag(tag.Name, tag.Id);
            yield return tag.Id;
        }
    }

    internal bool ChangesDepth => _options.Depth != null || _options.Deepen != null || _options.Unshallow;

    internal bool Excluded(string name) => _specs.Any(s => s.Negative && s.Matches(name));

    internal bool Stale(string destination)
    {
        if (!_options.Prune || Destinations.ContainsKey(destination)) return false;
        foreach (var spec in _specs)
        {
            string? source = spec.Unmap(destination);
            if (source != null && source != "HEAD" && !Excluded(source) && !_advertised.ContainsKey(source))
                return true;
        }
        return false;
    }

    private void AddTag(string name, ObjectId id) => Select(name, id, new(name, name, false, false));

    private void Select(string name, ObjectId id, FetchRefSpec spec)
    {
        if (Excluded(name)) return;
        Wants[name] = id;
        if (spec.Map(name) is not { } target) return;
        if (!target.StartsWith("refs/", StringComparison.Ordinal) || !RefName.IsValid(target) ||
            new RefName(target).IsPrivate || target.StartsWith("refs/replace/", StringComparison.Ordinal))
            throw new InvalidDataException("Invalid or unsupported fetch destination.");
        if (Destinations.TryGetValue(target, out var prior) && prior.Source != name)
            throw new GitFetchRejectedException("Two source refs map to the same destination.");
        Destinations[target] = new(name, id, _options.Force || spec.Force || prior?.Forced == true);
    }
}
