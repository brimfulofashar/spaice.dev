using System.Diagnostics;
using System.Text.RegularExpressions;
using AIWorkspace.App.Model;

namespace AIWorkspace.App.Services;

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

// Two tasks' work can be put together without a clash and still not work together. So the project's build or test
// commands run on a feature after each task that is recorded in it, in a folder of their own: the feature's recorded
// files, with those of the features it uses.
public sealed partial class WorkspaceStore
{
    /// <summary>A check of a feature that is going on, or that waits for its turn.</summary>
    private sealed class CheckRun
    {
        public required string Project { get; init; }
        public required string Feature { get; init; }
        /// <summary>The tasks it is told in: those recorded since it was asked for.</summary>
        public List<string> Tell { get; } = [];
        /// <summary>The command that is running.</summary>
        public string? Command { get; set; }
        public CancellationTokenSource Cancel { get; } = new();
        /// <summary>Done when it has ended, and nothing of it runs any more; says why it couldn't be done, if so.</summary>
        public TaskCompletionSource<string?> Ended { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
    }

    /// <summary>The checks, the one that is going on first: one at a time, since a build takes the computer's time.</summary>
    private readonly List<CheckRun> _checks = [];

    /// <summary>The checks under way: done when none is.</summary>
    public Task Checking { get; private set; } = System.Threading.Tasks.Task.CompletedTask;

    /// <summary>How many lines of what a failing command said the chat shows, and how many its agent gets.</summary>
    private const int CheckShown = 12, CheckTold = 60;

    /// <summary>How long a feature's folder for checks is kept unused: the next check there has less to do.</summary>
    private const int CheckFolderDays = 14;

    // ---------- the folders ----------

    private string ChecksOf(string projectId) => Path.Combine(DataFolder, "checks", projectId.Replace(':', '-'));

    /// <summary>Where a feature is checked: each has a folder, so that what one feature's build leaves there isn't taken for another's.</summary>
    public string CheckFolder(string projectId, string feature) => Path.Combine(ChecksOf(projectId), "check-" + feature.Replace('/', '+'));

    /// <summary>Where a feature that uses others is put together with them, on the way there.</summary>
    private static string PartsFolder(string checkFolder) => checkFolder + ".parts";

    private void RemoveCheckFolder(string folder, IEnumerable<CheckRun> after)
        => Tidying = Then(System.Threading.Tasks.Task.WhenAll([Tidying, .. after.Select(c => c.Ended.Task)]), () =>
        {
            TaskFolder.Remove(PartsFolder(folder));
            TaskFolder.Remove(folder);
        });

    /// <summary>When the app starts: removes the folders of features that weren't checked for a while, or are no more.</summary>
    private void TidyCheckFolders()
    {
        var root = Path.Combine(DataFolder, "checks");
        if (!Directory.Exists(root)) return;
        var kept = D.Projects.Where(p => p.Checks.Count > 0)
            .SelectMany(p => p.Checked.Where(c => c.Value.Time > Now - CheckFolderDays * Day).Select(c => CheckFolder(p.Id, c.Key))).ToHashSet(StringComparer.OrdinalIgnoreCase);
        foreach (var folder in Directory.EnumerateDirectories(root).SelectMany(Directory.EnumerateDirectories).Where(f => !kept.Contains(f) && !kept.Any(k => PartsFolder(k).Equals(f, StringComparison.OrdinalIgnoreCase))).ToList())
            RemoveCheckFolder(folder, []);
    }

    // ---------- how a feature stands ----------

    /// <summary>All that runs in a check: what gets a new folder ready comes first, since a task may have changed what that installs.</summary>
    private static List<string> CheckCommands(Project p) => p.Checks.Count == 0 ? [] : [.. p.Prepare, .. p.Checks];

    public CheckState CheckOf(Project p, string feature)
    {
        var i = _checks.FindIndex(c => c.Project == p.Id && c.Feature == feature);
        if (i >= 0) return i == 0 ? CheckState.Running : CheckState.Waiting;
        if (!p.Checked.TryGetValue(feature, out var last) || last.Commit is null || last.With != string.Join('\n', CheckCommands(p))) return CheckState.None;
        // One that failed stays so until it is checked again, whatever was recorded since.
        return last.Failed is not null ? CheckState.Failed : Sol(p.Id)?.Feature(feature)?.Tip == last.Commit ? CheckState.Passed : CheckState.None;
    }

    /// <summary>How a feature stands with its check, in a line; null when there is nothing to say.</summary>
    public string? CheckText(Project p, string feature)
        => CheckOf(p, feature) switch
        {
            CheckState.Running => $"Checking /{feature}" + (_checks[0].Command is { } now ? $": {now}…" : "…"),
            CheckState.Waiting => $"/{feature} is checked after /{_checks[0].Feature}.",
            CheckState.Passed => $"/{feature} passes its check ({string.Join(", ", p.Checks)}; {When(p.Checked[feature].Time)}).",
            CheckState.Failed => $"{HowItFailed(p.Checked[feature])} in /{feature} ({When(p.Checked[feature].Time)}).",
            _ => null,
        };

    /// <summary>“dotnet test” doesn't pass.</summary>
    private static string HowItFailed(FeatureCheck c) => $"“{c.Failed}” {(c.Code is null ? "can't be run" : "doesn't pass")}";

    /// <summary>The end of what the failing command said, as the chat shows it.</summary>
    public static string SaidLast(FeatureCheck c, int lines = CheckShown)
        => c.Said is not { Length: > 0 } said ? "" : said.Split('\n') is var all && all.Length <= lines ? said : "…\n" + string.Join('\n', all.TakeLast(lines));

    /// <summary>The feature the chat is in, when it doesn't pass its check and none of its tasks is open there.</summary>
    public (Project Project, string Feature, FeatureCheck Check)? FailingHere()
        => Here is { } n && Task(U.Task) is null or { Done: true } && Proj(n.Project) is { } p && CheckOf(p, n.Feature) == CheckState.Failed ? (p, n.Feature, p.Checked[n.Feature]) : null;

    /// <summary>What the check of the feature the chat is in does now; null when none is going on.</summary>
    public string? CheckingHere()
        => Here is { } n && Proj(n.Project) is { } p && CheckOf(p, n.Feature) is CheckState.Running or CheckState.Waiting ? CheckText(p, n.Feature) : null;

    // ---------- checking ----------

    /// <summary>After a recording: has the feature checked with it, when the project has commands for that.</summary>
    private void CheckAfter(WorkTask t, Project p)
    {
        if (p.Checks.Count == 0) return;
        var feature = FeatureOf(t);
        if (!p.Checked.TryGetValue(feature, out var last)) p.Checked[feature] = last = new FeatureCheck();
        last.Tasks.Remove(t.Id);
        last.Tasks.Add(t.Id);
        CheckSoon(p, feature).Tell.Add(t.Id);
        Commit();
    }

    /// <summary>Checks a feature when its turn comes. One that is going on has what was recorded when it began: another follows it.</summary>
    private CheckRun CheckSoon(Project p, string feature)
    {
        if (_checks.Skip(1).FirstOrDefault(c => c.Project == p.Id && c.Feature == feature) is { } waits) return waits;
        var run = new CheckRun { Project = p.Id, Feature = feature };
        _checks.Add(run);
        if (_checks.Count == 1) Checking = RunChecks();
        return run;
    }

    private async Task RunChecks()
    {
        while (_checks.Count > 0)
        {
            var run = _checks[0];
            string? why = null;
            try
            {
                if (!run.Cancel.IsCancellationRequested && Proj(run.Project) is { Checks.Count: > 0 } p && Sol(p.Id) is { } s) why = await Check(run, p, s);
            }
            catch (Exception e) when (IsTrouble(e)) { why = e.Message; }
            _checks.Remove(run);
            if (why is not null && !run.Cancel.IsCancellationRequested)
                foreach (var t in run.Tell.Select(Task).OfType<WorkTask>()) Say(t, "note", $"/{run.Feature} isn't checked: {why}");
            run.Ended.TrySetResult(why);
            Commit();
        }
    }

    /// <summary>Checks a feature: puts it in its folder and runs the commands there, up to the first that doesn't pass. Returns why it couldn't be, if so.</summary>
    private async Task<string?> Check(CheckRun run, Project p, Solution s)
    {
        var (feature, cancel) = (run.Feature, run.Cancel.Token);
        if (!p.Checked.TryGetValue(feature, out var last)) p.Checked[feature] = last = new FeatureCheck();
        // Those recorded from here on may not be in it, and are checked after this.
        var tasks = last.Tasks.ToList();
        var commands = CheckCommands(p);
        var folder = CheckFolder(p.Id, feature);
        var time = Stopwatch.StartNew();
        await Tidying;
        if (cancel.IsCancellationRequested) return null;
        var (tip, clashes) = await System.Threading.Tasks.Task.Run(() =>
        {
            var made = s.PutRecorded(folder, feature, AllUses(s, feature).Count > 0 ? PartsFolder(folder) : null);
            if (made.Clashes.Count == 0) TaskFolder.Copy(p.Folder, folder, p.Copies);
            return made;
        });
        if (clashes.Count > 0) return $"it and a feature it uses both changed {string.Join("; ", clashes.Take(5))}.";

        (string Command, int? Code, List<string> Said)? failed = null;
        foreach (var command in commands)
        {
            if (cancel.IsCancellationRequested) return null;
            run.Command = command;
            Commit();
            var (code, said) = await RunToEnd(folder, command, cancel, unattended: true);
            if (cancel.IsCancellationRequested) return null;
            if (code == 0) continue;
            failed = (command, code, said);
            break;
        }

        var failedBefore = last.Failed is not null;
        (last.Commit, last.Time, last.With) = (tip, Now, string.Join('\n', commands));
        (last.Failed, last.Code) = (failed?.Command, failed?.Code);
        last.Said = failed is { Said: var lines } ? Plain(lines, folder) : null;
        if (failed is null) last.Tasks.RemoveAll(tasks.Contains);
        Tell(run, p, last, failedBefore, tasks, $"{Math.Max(1, Math.Round(time.Elapsed.TotalSeconds))} s");
        return null;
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

    /// <summary>Says how a check went: in the tasks it was for, and above the blades when it didn't pass.</summary>
    private void Tell(CheckRun run, Project p, FeatureCheck last, bool failedBefore, List<string> tasks, string took)
    {
        var told = run.Tell.Select(Task).OfType<WorkTask>().ToList();
        if (told.Count == 0) return;
        if (last.Failed is null)
        {
            foreach (var t in told) Say(t, "note", $"Checked /{run.Feature} with this recorded: {string.Join(", ", p.Checks)} {(p.Checks.Count == 1 ? "passes" : "pass")}{(failedBefore ? " again" : "")} ({took}).");
            return;
        }
        var since = tasks.Select(Task).OfType<WorkTask>().Select(t => $"“{t.Title}”").ToList();
        var more = last.Code is null ? " The project's settings have the commands."
            : failedBefore ? " It didn't pass before this was recorded, either."
            : since.Count > 1 ? $" Recorded since it last passed: {string.Join(", ", since)}." : "";
        foreach (var t in told)
            Say(t, "error", $"Checked /{run.Feature} with this recorded: {HowItFailed(last)} ({(last.Code is { } code ? $"code {code}, " : "")}{took}).{more}" + (SaidLast(last) is { Length: > 0 } said ? "\n\n" + said : ""));
        // Not over a dialog, which would take it for its own.
        if (PForm is not null) return;
        var id = p.Id;
        var text = $"{HowItFailed(last)} in /{run.Feature} with “{told[^1].Title}” recorded.";
        Problem = last.Code is null ? new Problem(text) : new Problem(text, $"Ask {AgentOf(FixerOf(p, run.Feature) ?? told[^1]).Name} to fix it", () => _ = FixCheck(id, run.Feature));
    }

    // ---------- having it fixed ----------

    /// <summary>The task whose agent is asked to make a feature pass: the last one recorded since it did, which knows what it changed.</summary>
    public WorkTask? FixerOf(Project p, string feature)
        => p.Checked.GetValueOrDefault(feature)?.Tasks.Select(Task).OfType<WorkTask>().LastOrDefault(t => FeatureOf(t) == feature && ProjectOf(t) == p.Id && !IsQuestion(t));

    /// <summary>
    /// Has the agent make a feature pass its check: in the last task recorded since it did, which is opened again, or in a
    /// new task when there is none.
    /// </summary>
    public async Task FixCheck(string projectId, string feature)
    {
        if (Proj(projectId) is not { } p || Node(NodeId(projectId, feature)) is not { } n) return;
        if (CheckOf(p, feature) != CheckState.Failed || p.Checked[feature] is not { Code: { } code, Failed: { } command } last)
        {
            Fail(CheckOf(p, feature) == CheckState.Failed ? CheckText(p, feature) + " That isn't for an agent to fix: look at the command in the project's settings."
                : CheckText(p, feature) is { } now ? now + " There is nothing to fix now." : $"/{feature} has no check that failed.");
            return;
        }
        var t = FixerOf(p, feature);
        var since = last.Tasks.Select(Task).OfType<WorkTask>().Select(x => $"- {x.Title}").ToList();
        var text = $"""
            Make “{command}” pass again

            It was run on everything recorded in this feature{(t is null ? "" : ", this task's work included")}, together with the features it uses, and ended with code {code}. Work that was put together without a clash can still not fit together.
            {(since.Count > 1 ? "\nRecorded since it last passed, oldest first:\n" + string.Join('\n', since) + "\n" : "")}
            The end of what it said:

            {last.Said}

            Find out why and fix it, so that it passes and all this work still does what it was made for. Change nothing else. If the cause isn't in the code, a missing program or setting for example, change nothing and say what the user should do.
            """;
        if (t is { Done: true })
        {
            await ToggleDone(t.Id);
            if (t.Done) return;   // the reason shows as the problem
        }
        if (t is not null) GoTo(t);
        else
        {
            if (U.Node != n.Id) SelectNode(n.Id);
            ClearTask();
        }
        if (Start(text, note: t is null ? null : $"{AgentOf(t).Name} is asked to make “{command}” pass. Look at the result, then mark the task as done again.") is { } work) await work;
    }

    // ---------- stopping and forgetting ----------

    /// <summary>Stops the checks of a project (or all), those that wait included; returns whether there were any.</summary>
    public bool StopChecks(string? projectId = null) => StopChecks(c => projectId is null || c.Project == projectId).Count > 0;

    private List<CheckRun> StopChecks(Func<CheckRun, bool> which)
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
    private void SetChecks(Project p, List<string> checks)
    {
        if (checks.SequenceEqual(p.Checks)) return;
        p.Checks = checks;
        if (checks.Count == 0) DropChecks(p);
    }

    /// <summary>Forgets how a project's features were checked, and removes the folders for it.</summary>
    private void DropChecks(Project p)
    {
        var stopped = StopChecks(c => c.Project == p.Id);
        p.Checked = [];
        if (!Directory.Exists(ChecksOf(p.Id))) return;
        foreach (var folder in Directory.EnumerateDirectories(ChecksOf(p.Id)).ToList()) RemoveCheckFolder(folder, stopped);
    }

    /// <summary>Features were renamed or deleted (<paramref name="map"/> gives the new name, or null): how they were checked goes with them.</summary>
    private void MoveChecks(Project p, Func<string, string?> map)
    {
        var stopped = StopChecks(c => c.Project == p.Id && map(c.Feature) != c.Feature);
        foreach (var feature in p.Checked.Keys.Where(f => map(f) != f)) RemoveCheckFolder(CheckFolder(p.Id, feature), stopped);
        p.Checked = p.Checked.Where(x => map(x.Key) is not null).ToDictionary(x => map(x.Key)!, x => x.Value);
        foreach (var c in stopped)
            if (map(c.Feature) is { } now) CheckSoon(p, now).Tell.AddRange(c.Tell);
    }

    // ---------- the command ----------

    /// <summary>/check: checks this feature now, says how it went last, has it fixed, or stops it.</summary>
    internal async Task CmdCheck(string args)
    {
        if (Proj(U.Project) is not { } p || Here is not { } n) { Err("Pick a feature first: /cd <feature>"); return; }
        if (n.IsTrunk) { Err($"/{n.Feature} holds the releases. Pick a feature to check: /cd <feature>"); return; }
        if (p.Checks.Count == 0) { Err("There is nothing to check with yet: /project check <command>, e.g. /project check dotnet test"); return; }
        switch (args.Trim().ToLowerInvariant())
        {
            case "":
                var run = CheckSoon(p, n.Feature);
                Commit();   // the chat shows what it does
                var why = await run.Ended.Task;
                if (run.Cancel.IsCancellationRequested) Out("The check is stopped.");
                else if (why is not null) Err($"/{n.Feature} isn't checked: {why}");
                else if (CheckOf(p, n.Feature) == CheckState.Failed) Err(Last());
                else Out(Last());
                return;
            case "show":
                Out(Last());
                return;
            case "fix":
                await FixCheck(p.Id, n.Feature);
                return;
            case "stop":
                Out(StopChecks(c => c.Project == p.Id && c.Feature == n.Feature).Count > 0 ? "Stopping the check." : $"/{n.Feature} isn't being checked.");
                return;
            default:
                Err("/check checks this feature now; /check show says how it went last, /check fix has the agent make it pass, /check stop stops it.");
                return;
        }

        string Last()
        {
            var state = CheckOf(p, n.Feature);
            if (state == CheckState.None) return $"/{n.Feature} wasn't checked as it is now. /check checks it.";
            var text = CheckText(p, n.Feature)!;
            return state != CheckState.Failed ? text
                : text + (SaidLast(p.Checked[n.Feature], CheckTold) is { Length: > 0 } said ? $"\n\n{said}\n" : "") + (p.Checked[n.Feature].Code is null ? "\n/project check not <command> takes it out." : "\n/check fix has the agent make it pass.");
        }
    }
}
