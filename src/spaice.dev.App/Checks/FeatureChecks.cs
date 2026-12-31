using System.Diagnostics;
using System.Text.RegularExpressions;
using spaice.dev.App.Agents;
using spaice.dev.App.Base;
using spaice.dev.App.Frame;
using spaice.dev.App.Model;
using spaice.dev.App.Tasks;
using static spaice.dev.App.Base.Trouble;
using static spaice.dev.App.Base.Words;

namespace spaice.dev.App.Checks;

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

/// <summary>Two tasks' work can be put together without a clash and still not work together. So the user can have the project's build and test commands run on a feature, in a folder of their own: the feature's recorded files, with those of the features it uses.</summary>
[Part]
public sealed partial class FeatureChecks(AppData data, Tidier tidier, Notices notices, Solutions solutions, Tree tree, TaskBook book, Places places,
    Workers workers, Navigation go, Reopening reopening, Prompts prompts) : IFollowsProjects, IFollowsTasks
{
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

    // ---------- how a feature stands ----------

    public CheckState CheckOf(Project p, string feature)
    {
        var i = _checks.FindIndex(c => c.Project == p.Id && c.Feature == feature);
        if (i >= 0) return i == 0 ? CheckState.Running : CheckState.Waiting;
        if (!p.Checked.TryGetValue(feature, out var last) || last.Commit is null || last.With != string.Join('\n', BuildsWith.All(p))) return CheckState.None;
        // One that failed stays so until it is checked again, whatever was recorded since.
        return last.Failed is not null ? CheckState.Failed : IsAsChecked(p, feature) ? CheckState.Passed : CheckState.None;
    }

    /// <summary>Whether nothing was recorded in a feature since it was checked.</summary>
    private bool IsAsChecked(Project p, string feature) => solutions.Sol(p.Id)?.Feature(feature)?.Tip == p.Checked.GetValueOrDefault(feature)?.Commit;

    /// <summary>Whether a feature fails its check as it is now, for a reason that can be in its code.</summary>
    public bool CanFix(Project p, string feature) => CheckOf(p, feature) == CheckState.Failed && p.Checked[feature].Code is not null && IsAsChecked(p, feature);

    /// <summary>How a feature stands with its check, in a line; null when there is nothing to say.</summary>
    public string? CheckText(Project p, string feature)
        => CheckOf(p, feature) switch
        {
            CheckState.Running => $"Checking /{feature}" + (_checks[0].Command is { } now ? $": {now}…" : "…"),
            CheckState.Waiting => $"/{feature} is checked after {_checks[0].Name}.",
            CheckState.Passed => $"/{feature} passes its check ({string.Join(", ", BuildsWith.Commands(p))}; {When(p.Checked[feature].Time)}).",
            CheckState.Failed => $"{HowItFailed(p.Checked[feature])} in /{feature} ({When(p.Checked[feature].Time)}).{(IsAsChecked(p, feature) ? "" : " Something was recorded since, so check it again.")}",
            _ => null,
        };

    /// <summary>“dotnet test” doesn't pass.</summary>
    public static string HowItFailed(FeatureCheck c) => $"“{c.Failed}” {(c.Code is null ? "can't be run" : "doesn't pass")}";

    /// <summary>The end of what the failing command said, as the chat shows it.</summary>
    public static string SaidLast(FeatureCheck c, int lines = CheckShown)
        => c.Said is not { Length: > 0 } said ? "" : said.Split('\n') is var all && all.Length <= lines ? said : "…\n" + string.Join('\n', all.TakeLast(lines));

    /// <summary>The feature the chat is in, when it doesn't pass its check and none of its tasks is open there.</summary>
    public (Project Project, string Feature, FeatureCheck Check)? FailingHere()
        => places.Here is { } n && book.Task(data.U.Task) is null or { Done: true } && solutions.Proj(n.Project) is { } p && CheckOf(p, n.Feature) == CheckState.Failed ? (p, n.Feature, p.Checked[n.Feature]) : null;

    /// <summary>What the check of the feature the chat is in does now; null when none is going on.</summary>
    public string? CheckingHere()
        => places.Here is { } n && solutions.Proj(n.Project) is { } p && CheckOf(p, n.Feature) is CheckState.Running or CheckState.Waiting ? CheckText(p, n.Feature) : null;

    // ---------- checking ----------

    /// <summary>Notes what was recorded since a feature last passed: whoever is to fix it gets to know.</summary>
    public Task Completed(WorkTask t, Recording? made)
    {
        if (made is null || solutions.Proj(t.Project) is not { } p || BuildsWith.Commands(p).Count == 0) return Task.CompletedTask;
        if (!p.Checked.TryGetValue(t.Feature, out var last)) p.Checked[t.Feature] = last = new FeatureCheck();
        last.Tasks.Remove(t.Id);
        last.Tasks.Add(t.Id);
        data.Commit();
        return Task.CompletedTask;
    }

    /// <summary>Checks a feature when its turn comes. One that is going on has what was recorded when it began: another follows it.</summary>
    public CheckRun CheckSoon(Project p, string feature)
    {
        if (_checks.Skip(1).FirstOrDefault(c => c.Project == p.Id && c.Feature == feature) is { } waits) return waits;
        return Queue(new CheckRun { Project = p.Id, Feature = feature, Name = "/" + feature, Work = Check });
    }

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

    /// <summary>Checks a feature: puts it in its folder and runs the commands there, up to the first that doesn't pass. Returns why it couldn't be, if so.</summary>
    private async Task<string?> Check(CheckRun run, Project p, Solution s)
    {
        var (feature, cancel) = (run.Feature!, run.Cancel.Token);
        if (!p.Checked.TryGetValue(feature, out var last)) p.Checked[feature] = last = new FeatureCheck();
        // Those recorded from here on may not be in it.
        var tasks = last.Tasks.ToList();
        await tidier.Tidying;
        if (cancel.IsCancellationRequested) return null;
        var (tip, clashes) = await Task.Run(() => Put(p, s, feature));
        if (clashes.Count > 0) return $"it and a feature it uses both changed {string.Join("; ", clashes.Take(5))}.";
        if (!await Try(run, CheckFolder(p.Id, feature), BuildsWith.All(p), last)) return null;
        last.Commit = tip;
        if (last.Failed is null) last.Tasks.RemoveAll(tasks.Contains);
        return null;
    }

    /// <summary>Puts what is recorded in a feature in its folder, with a task's work that isn't yet, if one is given.</summary>
    private (string Tip, List<string> Clashes) Put(Project p, Solution s, string feature, TaskFolder? work = null)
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

    // ---------- having it fixed ----------

    /// <summary>The task whose agent is asked to make a feature pass: the last one recorded since it did, which knows what it changed.</summary>
    public WorkTask? FixerOf(Project p, string feature)
        => p.Checked.GetValueOrDefault(feature)?.Tasks.Select(book.Task).OfType<WorkTask>().LastOrDefault(t => t.Feature == feature && t.Project == p.Id && !book.IsQuestion(t));

    /// <summary>
    /// Has the agent make a feature pass its check: in the last task recorded since it did, which is opened again, or in a
    /// new task when there is none.
    /// </summary>
    public async Task FixCheck(string projectId, string feature)
    {
        if (solutions.Proj(projectId) is not { } p || tree.Node(Tree.NodeId(projectId, feature)) is not { } n) return;
        if (!CanFix(p, feature) || p.Checked[feature] is not { Code: { } code, Failed: { } command } last)
        {
            notices.Fail(CheckOf(p, feature) == CheckState.Failed ? CheckText(p, feature) + (p.Checked[feature].Code is not null ? "" : " That isn't for an agent to fix: look at the command in the project's settings.")
                : CheckText(p, feature) is { } now ? now + " There is nothing to fix now." : $"/{feature} has no check that failed.");
            return;
        }
        var t = FixerOf(p, feature);
        var since = last.Tasks.Select(book.Task).OfType<WorkTask>().Select(x => $"- {x.Title}").ToList();
        var text = $"""
            Make “{command}” pass again

            It was run on everything recorded in this feature{(t is null ? "" : ", this task's work included")}, together with the features it uses, and ended with code {code}. Work that was put together without a clash can still not fit together.
            {(since.Count > 1 ? "\nRecorded since it last passed, oldest first:\n" + string.Join('\n', since) + "\n" : "")}
            The end of what it said:

            {last.Said}

            Find out why and fix it, so that it passes and all this work still does what it was made for. Change nothing else. Don't run it yourself: the user has spaice run it again when you have finished. If the cause isn't in the code, a missing program or setting for example, change nothing and say what the user should do.
            """;
        if (t is { Done: true })
        {
            await reopening.ToggleDone(t.Id);
            if (t.Done) return;   // the reason shows as the problem
        }
        if (t is not null) go.GoTo(t);
        else
        {
            if (data.U.Node != n.Id) go.SelectNode(n.Id);
            go.ClearTask();
        }
        if (prompts.Start(text, note: t is null ? null : $"{workers.AgentOf(t).Name} is asked to make “{command}” pass. Look at the result, test it if you like, and mark the task as done again.") is { } work) await work;
    }

    // ---------- stopping and forgetting ----------

    /// <summary>Stops the checks of a project (or all), those that wait included; returns whether there were any.</summary>
    public bool StopChecks(string? projectId = null) => StopChecks(c => projectId is null || c.Project == projectId).Count > 0;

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

    /// <summary>Forgets how a project's features were checked, and removes the folders for it.</summary>
    public void DropChecks(Project p)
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
