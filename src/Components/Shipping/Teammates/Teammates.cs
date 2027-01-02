using spaice.dev.App.Base;
using spaice.dev.App.Model;
using spaice.dev.Tasks;
using static spaice.dev.App.Base.Trouble;
using static spaice.dev.App.Base.Words;

namespace spaice.dev.Shipping;

/// <summary>Someone here and someone else changed the same places of these features.</summary>
public sealed class ClashException(List<Clash> clashes) : Exception("Someone else changed the same places.")
{
    public List<Clash> Clashes { get; } = clashes;
}

/// <summary>
/// Gets what others have sent to GitHub: when the user asks, before a release, when a push needs it, and by itself for the
/// project being worked in, now and then. That only ever reads from GitHub, and nothing there or here is replaced.
/// </summary>
[Part]
public sealed class Teammates(AppData data, Notices notices, Solutions solutions, Tree tree, RepositoryNotes notes) : IFollowsProjects, IFollowsUser
{
    /// <summary>How long what came last is recent enough, unless the user asks: in milliseconds.</summary>
    private const long Recent = 10 * 60 * 1000;

    /// <summary>One at a time.</summary>
    private readonly SemaphoreSlim _one = new(1, 1);

    /// <summary>When each project was last looked at, or tried.</summary>
    private readonly Dictionary<string, long> _looked = new(StringComparer.Ordinal);

    /// <summary>What is being got without having been asked for.</summary>
    public Task Looking { get; private set; } = Task.CompletedTask;

    public bool CanGet(Project p) => p.Remote is not null && notices.Busy is null && solutions.Sol(p.Id) is not null;

    /// <summary>Gets what is there, and has the app take it in: features, and the tasks and chats that come with them.</summary>
    public async Task<Got> Get(Project p, Solution s, Action<long>? progress = null)
    {
        await _one.WaitAsync();
        try
        {
            _looked[p.Id] = Environment.TickCount64;
            var got = await Task.Run(() =>
            {
                var it = s.Get(progress, trunk: !Ways.Of(p).HasFeatures);
                // Reading a large project takes a while: better here than on the window's thread.
                Safely(() => s.AllChanges().Count + s.Notes().Tasks.Count, 0);
                return it;
            });
            tree.ForgetTree();
            var had = data.D.Tasks.ToHashSet();
            if (Safely(() => notes.Opened(p, s), false)) data.Save();
            return got with { Rejected = data.D.Tasks.Where(t => t.LeftNothing && !had.Contains(t)).Select(t => t.Feature).ToList() };
        }
        finally { _one.Release(); }
    }

    /// <summary>Gets it because the user asked, and says what came.</summary>
    public async Task Ask(Project p)
    {
        if (!CanGet(p) || solutions.Sol(p.Id) is not { } s) return;
        notices.Busy = "Getting what others have sent…";
        data.Commit();
        try
        {
            var got = await Get(p, s);
            notices.Problem = Said(p, s, got) ?? new Problem($"Nothing new on {p.Remote}.", Good: true);
        }
        catch (Exception ex) when (IsTrouble(ex))
        {
            notices.Problem = new Problem("Nothing came from GitHub: " + ex.Message, "Try again", () => _ = Ask(p));
        }
        notices.Busy = null;
        data.Commit();
    }

    // ---------- without being asked ----------

    public void Starts() => Arrived();

    public void Arrived()
    {
        if (solutions.Proj(data.U.Project) is { Remote: not null } p && Looking.IsCompleted && notices.Busy is null
            && !(_looked.TryGetValue(p.Id, out var last) && Environment.TickCount64 - last < Recent)
            && solutions.Sol(p.Id) is { } s
            // Before the first push there is nothing of others here, and the user may still have to sign in.
            && Safely(() => s.HasMetGitHub, false))
            Looking = Look(p, s);
    }

    /// <summary>Says something only when there is news, and nothing else to read there. Without a connection, nothing.</summary>
    private async Task Look(Project p, Solution s)
    {
        try
        {
            var got = await Get(p, s);
            if (got.HasNews || got.Clashes.Exists(c => c.New)) notices.Problem ??= Said(p, s, got);
            data.Commit();
        }
        catch (Exception ex) when (IsTrouble(ex)) { /* the next time, or when it is asked for */ }
    }

    // ---------- what to say ----------

    /// <summary>What came, in a line; null when nothing did.</summary>
    private Problem? Said(Project p, Solution s, Got got)
    {
        static string Names(IEnumerable<string> features) => string.Join(", ", features.Select(f => "/" + f));
        var parts = new List<string>();
        if (got.Releases.Count > 0) parts.Add($"{(got.Releases.Count == 1 ? "release" : "releases")} {string.Join(", ", got.Releases)}");
        if (got.Made.Count > 0) parts.Add($"new {Names(got.Made)}");
        if (got.Changed.Count > 0) parts.Add($"more in {Names(got.Changed)}");
        if (got.Rejected.Count > 0) parts.Add($"{Plural(got.Rejected.Count, "rejected task")} in {Names(got.Rejected.Distinct())}");
        var text = parts.Count > 0 ? $"From GitHub: {string.Join("; ", parts)}." : "";
        if (got.Held.Count > 0) text += $" Not brought in yet: {string.Join(" ", got.Held)}";
        if (got.Unread is { } why) text += $" What was said about the tasks didn't come along: {why}";
        text = text.Trim();
        if (got.Clashes.Count > 0) return Settle(p, s, got.Clashes, text);
        return text.Length == 0 ? null : new Problem(text, Good: got.Held.Count == 0 && got.Unread is null);
    }

    /// <summary>Says where two people changed the same places, with a button to bring both versions together.</summary>
    /// <param name="before">What else there is to say, first.</param>
    public Problem Settle(Project p, Solution s, List<Clash> clashes, string before)
        => new($"{before} Someone else changed the same places as you in {string.Join("; ", clashes.Select(c => $"/{c.Feature} ({FilesOf(c.Files)})"))}. Both versions are kept: yours here, theirs on GitHub.".Trim(),
            "Bring both together", () => _ = TakeBoth(p, s, clashes.Select(c => c.Feature).ToList()));

    private static string FilesOf(List<string> files) => string.Join(", ", files.Take(3)) + (files.Count > 3 ? $" and {files.Count - 3} more" : "");

    private async Task TakeBoth(Project p, Solution s, List<string> features)
    {
        notices.Busy = "Bringing both versions together…";
        data.Commit();
        try
        {
            var files = await Task.Run(() => features.Select(f => (Feature: f, Files: s.TakeBoth(f))).ToList());
            tree.ForgetTree();
            if (Safely(() => notes.Opened(p, s), false)) data.Save();
            var open = files.Where(f => f.Files.Count > 0).ToList();
            notices.Problem = open.Count == 0 ? new Problem($"{string.Join(", ", features.Select(f => "/" + f))}: both versions are together now.", Good: true)
                : new Problem($"Both versions are in {string.Join("; ", open.Select(f => $"/{f.Feature} ({FilesOf(f.Files)})"))} now, one after the other between marks. Start a task there to make one of them, then push.");
        }
        catch (Exception ex) when (IsTrouble(ex)) { notices.Problem = new Problem("They couldn't be brought together: " + ex.Message, "Try again", () => _ = TakeBoth(p, s, features)); }
        notices.Busy = null;
        data.Commit();
    }
}
