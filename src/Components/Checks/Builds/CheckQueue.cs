using System.Text.RegularExpressions;
using spaice.dev.App.Base;
using spaice.dev.App.Model;
using static spaice.dev.App.Base.Trouble;
using static spaice.dev.App.Base.Words;

namespace spaice.dev.Checks;

/// <summary>How a feature stands with its check.</summary>
public enum CheckState
{
    /// <summary>It wasn't checked as it is now.</summary>
    None,
    /// <summary>Its turn comes after another check.</summary>
    Waiting,
    Running,
    Passed,
    Failed,
}

/// <summary>A check that is going on, or that waits for its turn: of a feature, or of several together before a release.</summary>
public sealed class CheckRun
{
    public required string Project { get; init; }
    /// <summary>The feature whose recorded work is checked; null when it is of a task that isn't recorded yet, or of several features together.</summary>
    public string? Feature { get; init; }
    /// <summary>The task whose work is tested before it is recorded (see TaskChecks).</summary>
    public string? Task { get; init; }
    public bool IsTogether => Feature is null && Task is null;
    /// <summary>What is checked, for the user.</summary>
    public required string Name { get; init; }
    /// <summary>Does it. Returns why it couldn't be done, if so.</summary>
    public required Func<CheckRun, Project, Solution, Task<string?>> Work { get; init; }
    /// <summary>The command that is running.</summary>
    public string? Command { get; set; }
    public CancellationTokenSource Cancel { get; } = new();
    /// <summary>Done when it has ended, and nothing of it runs any more; says why it couldn't be done, if so.</summary>
    public TaskCompletionSource<string?> Ended { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
}

/// <summary>Runs a project's build and test commands, for whoever asks: on a feature, on a task's work, or on several features together. Each in a folder of its own, one after the other.</summary>
[Part]
public sealed partial class CheckQueue(AppData data, Tidier tidier, Solutions solutions) : IFollowsProjects, IStops
{
    /// <summary>The checks, the one that is going on first: one at a time, since a build takes the computer's time.</summary>
    private readonly List<CheckRun> _checks = [];

    /// <summary>The checks under way: done when none is.</summary>
    public Task Checking { get; private set; } = Task.CompletedTask;

    /// <summary>How many lines of what a failing command said the chat shows, and how many its agent gets.</summary>
    private const int CheckShown = 12;
    public const int CheckTold = 60;

    /// <summary>How long a feature's folder for checks is kept unused: the next check there has less to do.</summary>
    private const int CheckFolderDays = 14;

    // ---------- the folders ----------

    private string ChecksOf(string projectId) => Path.Combine(data.DataFolder, "checks", projectId.Replace(':', '-'));

    /// <summary>Where a feature is checked: each has a folder, so that what one feature's build leaves there isn't taken for another's.</summary>
    public string CheckFolder(string projectId, string feature) => Path.Combine(ChecksOf(projectId), "check-" + feature.Replace('/', '+'));

    /// <summary>Where ticked features are put together before a release (see Shipping/Together.cs).</summary>
    public string TogetherFolder(string projectId) => Path.Combine(ChecksOf(projectId), "together");

    /// <summary>Where a feature that uses others is put together with them, on the way there.</summary>
    private static string PartsFolder(string checkFolder) => checkFolder + ".parts";

    private void RemoveCheckFolder(string folder, IEnumerable<CheckRun> after)
        => tidier.Tidies(() =>
        {
            TaskFolder.Remove(PartsFolder(folder));
            TaskFolder.Remove(folder);
        }, after.Select(c => c.Ended.Task));

    /// <summary>When the app starts: removes the folders of features that weren't checked for a while, or are no more.</summary>
    public void Starts()
    {
        var root = Path.Combine(data.DataFolder, "checks");
        if (!Directory.Exists(root)) return;
        var since = DateTime.UtcNow.AddDays(-CheckFolderDays);
        var kept = data.D.Projects.Where(p => BuildsWith.Commands(p).Count > 0)
            .SelectMany(p => (solutions.Sol(p.Id)?.WorkFeatures() ?? []).Select(f => CheckFolder(p.Id, f.Name)).Where(f => Directory.GetLastWriteTimeUtc(f) > since)
                .Concat(p.Together?.Time > Now - CheckFolderDays * Day ? [TogetherFolder(p.Id)] : [])).ToHashSet(StringComparer.OrdinalIgnoreCase);
        foreach (var folder in Directory.EnumerateDirectories(root).SelectMany(Directory.EnumerateDirectories).Where(f => !kept.Contains(f) && !kept.Any(k => PartsFolder(k).Equals(f, StringComparison.OrdinalIgnoreCase))).ToList())
            RemoveCheckFolder(folder, []);
    }

    // ---------- the turns ----------

    /// <summary>Has a check done when its turn comes.</summary>
    public CheckRun Queue(CheckRun run)
    {
        _checks.Add(run);
        if (_checks.Count == 1) Checking = RunChecks();
        return run;
    }

    /// <summary>The check of several features together that is going on in a project, or waits, with the one it waits for; null when there is none.</summary>
    public (CheckRun Run, CheckRun? After)? TogetherIn(string projectId)
        => _checks.Find(c => c.Project == projectId && c.IsTogether) is { } run ? (run, run == _checks[0] ? null : _checks[0]) : null;

    /// <summary>The check that is going on, if any.</summary>
    public CheckRun? First => _checks.FirstOrDefault();

    /// <summary>The first of those going on or waiting that fits.</summary>
    public CheckRun? Find(Predicate<CheckRun> which) => _checks.Find(which);

    /// <summary>What a check waits for; null when it is going on.</summary>
    public CheckRun? Before(CheckRun run) => _checks.FirstOrDefault() is { } first && first != run ? first : null;

    private async Task RunChecks()
    {
        while (_checks.Count > 0)
        {
            var run = _checks[0];
            string? why = null;
            try
            {
                if (!run.Cancel.IsCancellationRequested && solutions.Proj(run.Project) is { } p && BuildsWith.Commands(p).Count > 0 && solutions.Sol(p.Id) is { } s) why = await run.Work(run, p, s);
            }
            catch (Exception e) when (IsTrouble(e)) { why = e.Message; }
            _checks.Remove(run);
            run.Ended.TrySetResult(why);
            data.Commit();
        }
    }

    // ---------- running ----------

    /// <summary>Puts what is recorded in a feature in its folder, with a task's work that isn't yet, if one is given.</summary>
    public (string Tip, List<string> Clashes) Put(Project p, Solution s, string feature, TaskFolder? work = null)
    {
        var folder = CheckFolder(p.Id, feature);
        var made = s.PutRecorded(folder, feature, FeatureMap.AllUses(s, feature).Count > 0 ? PartsFolder(folder) : null, work);
        if (made.Clashes.Count > 0) return made;
        TaskFolder.Copy(p.Folder, folder, p.Copies);
        Directory.SetLastWriteTimeUtc(folder, DateTime.UtcNow);   // it is in use: see Starts
        return made;
    }

    /// <summary>Tests a task's work before it is recorded, on what its feature has by now. Returns why it couldn't be, if so.</summary>
    public async Task<string?> TryWork(CheckRun run, Project p, Solution s, string feature, TaskFolder work, FeatureCheck result)
    {
        await tidier.Tidying;
        if (run.Cancel.IsCancellationRequested) return null;
        var (_, clashes) = await Task.Run(() => Put(p, s, feature, work));
        if (clashes.Count > 0) return $"others changed the same places in {string.Join(", ", clashes.Take(5))} meanwhile.";
        await Try(run, CheckFolder(p.Id, feature), BuildsWith.All(p), result);
        return null;
    }

    /// <summary>How long something took: “42 s”, “3 min”.</summary>
    public static string Lasted(TimeSpan time) => time.TotalSeconds < 100 ? $"{Math.Max(1, Math.Round(time.TotalSeconds))} s" : $"{Math.Round(time.TotalMinutes)} min";

    /// <summary>Runs commands in a folder, up to the first that doesn't pass, and notes how it went. Returns false, with nothing noted, when it was stopped.</summary>
    public async Task<bool> Try(CheckRun run, string folder, List<string> commands, FeatureCheck result)
    {
        var cancel = run.Cancel.Token;
        (string Command, int? Code, string Said)? failed = null;
        foreach (var command in commands)
        {
            if (cancel.IsCancellationRequested) return false;
            run.Command = command;
            data.Commit();
            var (code, said) = await PlainCommand.Run(folder, command, cancel, unattended: true);
            if (cancel.IsCancellationRequested) return false;
            if (code == 0) continue;
            failed = (command, code, Plain(said, folder));
            break;
        }
        (result.Time, result.With) = (Now, string.Join('\n', commands));
        (result.Failed, result.Code, result.Said) = (failed?.Command, failed?.Code, failed?.Said);
        return true;
    }

    /// <summary>The colours that programs write with, which the chat doesn't show.</summary>
    [GeneratedRegex(@"\x1B\[[0-?]*[ -/]*[@-~]")]
    private static partial Regex Colours();

    /// <summary>
    /// The end of what a command said, as plain text. Files are named as in the project, not where they were checked: an
    /// agent works on them in another folder.
    /// </summary>
    private static string Plain(IReadOnlyCollection<string> said, string folder)
    {
        var text = string.Join('\n', said.TakeLast(CheckTold).Select(l => Colours().Replace(l, "").TrimEnd())).Trim('\n')
            .Replace(folder + Path.DirectorySeparatorChar, "", StringComparison.OrdinalIgnoreCase).Replace(folder.Replace('\\', '/') + "/", "", StringComparison.OrdinalIgnoreCase);
        return text.Length > 6000 ? "…" + text[^6000..] : text;
    }

    // ---------- how it went, for the user ----------

    /// <summary>“dotnet test” doesn't pass.</summary>
    public static string HowItFailed(FeatureCheck c) => $"“{c.Failed}” {(c.Code is null ? "can't be run" : "doesn't pass")}";

    /// <summary>The end of what the failing command said, as the chat shows it.</summary>
    public static string SaidLast(FeatureCheck c, int lines = CheckShown)
        => c.Said is not { Length: > 0 } said ? "" : said.Split('\n') is var all && all.Length <= lines ? said : "…\n" + string.Join('\n', all.TakeLast(lines));

    // ---------- stopping and forgetting ----------

    public string? Stop(string? project) => StopChecks(c => project is null || c.Project == project).Count > 0 ? "The check is stopped." : null;

    /// <summary>Stops checks, those that wait included; returns which.</summary>
    public List<CheckRun> StopChecks(Func<CheckRun, bool> which)
    {
        var stopped = _checks.Where(which).ToList();
        foreach (var c in stopped) c.Cancel.Cancel();
        // The one going on goes when its programs have ended; the others now.
        foreach (var c in stopped.Where(c => c != _checks[0]).ToList())
        {
            _checks.Remove(c);
            c.Ended.TrySetResult(null);
        }
        return stopped;
    }

    /// <summary>Takes other commands to check with. How it went with the ones before doesn't count any more.</summary>
    public void SetChecks(Project p, List<string> checks)
    {
        if (checks.SequenceEqual(p.Checks)) return;
        p.Checks = checks;
        if (BuildsWith.Commands(p).Count == 0) DropChecks(p);
    }

    public void Removed(Project p) => DropChecks(p);

    /// <summary>Forgets how a project's features were checked, and removes the folders for it.</summary>
    private void DropChecks(Project p)
    {
        var stopped = StopChecks(c => c.Project == p.Id);
        p.Checked = [];
        p.Together = null;
        if (!Directory.Exists(ChecksOf(p.Id))) return;
        foreach (var folder in Directory.EnumerateDirectories(ChecksOf(p.Id)).ToList()) RemoveCheckFolder(folder, stopped);
    }

    /// <summary>Features were renamed or deleted (<paramref name="map"/> gives the new name, or null): how they were checked goes with them.</summary>
    public void Moved(Project p, Func<string, string?> map)
    {
        var stopped = StopChecks(c => c.Project == p.Id && c.Feature is { } f && map(f) != f);
        foreach (var feature in p.Checked.Keys.Where(f => map(f) != f)) RemoveCheckFolder(CheckFolder(p.Id, feature), stopped);
        p.Checked = p.Checked.Where(x => map(x.Key) is not null).ToDictionary(x => map(x.Key)!, x => x.Value);
    }
}
