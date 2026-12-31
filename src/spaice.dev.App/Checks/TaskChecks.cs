using System.Diagnostics;
using spaice.dev.App.Agents;
using spaice.dev.App.Base;
using spaice.dev.App.Changes;
using spaice.dev.App.Frame;
using spaice.dev.App.Model;
using spaice.dev.App.Tasks;
using Activity = spaice.dev.App.Base.Activity;
using CheckRun = spaice.dev.App.Checks.FeatureChecks.CheckRun;
using static spaice.dev.App.Base.Words;

namespace spaice.dev.App.Checks;

/// <summary>
/// An agent only edits. When the user asks for it, spaice runs the project's build and test commands on what a task changed
/// (see Tasks/BuildsWith.cs), with the programs of this computer. When something doesn't pass, the user can have the agent
/// fix it. They run where the feature is checked, and not in the task's own folder: builds are quicker where others were
/// before, and what they leave behind isn't taken for the task's work.
/// </summary>
[Part]
public sealed class TaskChecks(AppData data, Activity activity, Notices notices, Solutions solutions, TaskFolders folders, TaskBook book, Workers workers, JobList jobs,
    Navigation go, Prompts prompts, FeatureChecks checks, Hooks hooks) : IKnowsTasks
{
    /// <summary>How often the chat shows anew how long the tests have taken, in milliseconds.</summary>
    private const int Tick = 5_000;

    /// <summary>The tests going on, or waiting for their turn, by task.</summary>
    private readonly Dictionary<string, (CheckRun Run, Stopwatch Time)> _going = new(StringComparer.Ordinal);

    /// <summary>How the tests of each task went last, and for which edits.</summary>
    private readonly Dictionary<string, (string Edits, FeatureCheck Result)> _last = new(StringComparer.Ordinal);

    // ---------- whether, and how it stands ----------

    /// <summary>Why a task can't be tested now, or null.</summary>
    public string? Problem(WorkTask t)
        => book.IsQuestion(t) ? "A question changes nothing, so there is nothing to test."
            : t.Rejected ? "This task was rejected, so there is nothing to test."
            : t.Done ? "This task is recorded in its feature. /check tests the feature."
            : solutions.Proj(t.Project) is not { } p ? "The project can't be opened."
            : BuildsWith.Problem(p) is { } nothing ? nothing
            : workers.IsBusy(t) ? workers.AtWork(t.Project, x => x == t)
            : book.InPlace(t) ? "This task works in the solution folder itself: build and test it there, or mark it as done and type /check."
            : !book.HasEdits(t) ? "This task has changed nothing yet, so there is nothing to test."
            : null;

    /// <summary>What the tests of a task do now, in a line; null when none go on.</summary>
    public string? TextOf(WorkTask t)
        => !_going.TryGetValue(t.Id, out var x) ? null
            : checks.Before(x.Run) is { } first ? $"Its tests wait for those of {first.Name}."
            : $"Testing it: {x.Run.Command ?? "getting the files ready"}… {FeatureChecks.Lasted(x.Time.Elapsed)}";

    /// <summary>What didn't pass in a task as it is now, for its agent to fix; null when nothing did, or when it was changed since.</summary>
    public FeatureCheck? FailedIn(WorkTask t)
        => !t.Done && !workers.IsBusy(t) && _last.TryGetValue(t.Id, out var last) && last.Result is { Failed: not null, Code: not null }
           && folders.FolderOf(t) is { } folder && folder.EditsId == last.Edits ? last.Result : null;

    public IEnumerable<TaskState> StatesOf(WorkTask t)
    {
        if (!_going.TryGetValue(t.Id, out var x)) yield break;
        yield return checks.Before(x.Run) is { } first ? new(20, "waits to be tested", WorkKind.Waiting, "waiting to be tested", $"after {first.Name}")
            : new(20, "is being tested", WorkKind.Working, "testing", x.Run.Command);
    }

    // ---------- testing ----------

    /// <summary>Tests a task and says in its chat how it went. Returns why it can't be tested now, or null.</summary>
    public async Task<string?> Test(WorkTask t)
    {
        if (Problem(t) is { } problem) return problem;
        var p = solutions.Proj(t.Project)!;
        var result = new FeatureCheck();
        jobs.JobStarts(t);
        var (why, stopped, took) = await Run(t, result);

        if (stopped) return Ends("note", "The tests were stopped.", null);
        if (why is not null) return Ends("note", $"This isn't tested: {why}", JobEnd.Problem);
        activity.Went(t.Id, result.Failed is null || result.Code is null);
        if (result.Failed is null) return Ends("note", $"Tested: {BuildsWith.PassText(p)} ({took}).", JobEnd.Finished);
        var said = FeatureChecks.SaidLast(result) is { Length: > 0 } text ? "\n\n" + text : "";
        return result.Code is { } code ? Ends("error", $"{FeatureChecks.HowItFailed(result)} (code {code}, {took}).{said}", JobEnd.Problem)
            // Nothing of the task is wrong then.
            : Ends("note", $"This isn't tested: {FeatureChecks.HowItFailed(result)}. The project's settings have the commands.{said}", JobEnd.Problem);

        string? Ends(string who, string text, JobEnd? end)
        {
            t.Say(who, text);
            jobs.JobEnds(t, end);
            data.Commit();
            // What waited for the task can begin.
            foreach (var x in hooks.Of<IFollowsTasks>()) x.Freed(t.Project, but: t);
            return null;
        }
    }

    /// <summary>Stops the tests of a task; returns whether there were any.</summary>
    public bool Stop(WorkTask t)
    {
        var testing = activity.IsTesting(t.Id);
        if (testing) activity.Stop(t.Id);
        return testing;
    }

    /// <summary>Runs the tests when their turn comes. The task counts as at work until they end: they can be stopped, and nobody changes its files.</summary>
    private async Task<(string? Why, bool Stopped, string Took)> Run(WorkTask t, FeatureCheck result)
    {
        var run = new CheckRun
        {
            Project = t.Project, Task = t.Id, Name = $"“{t.Title}”",
            Work = async (run, p, s) =>
            {
                if (folders.FolderOf(t) is not { } folder) return "its folder is not there any more.";
                _going[t.Id] = (run, Stopwatch.StartNew());
                // The user may have edited its files since they were looked at last.
                await folders.LookAt(t);
                var edits = folder.EditsId;
                var why = await checks.TryWork(run, p, s, t.Feature, folder, result);
                if (why is null && !run.Cancel.IsCancellationRequested) _last[t.Id] = (edits, result);
                return why;
            },
        };
        using var testing = activity.Tests(t.Id);
        _going[t.Id] = (run, Stopwatch.StartNew());
        var stop = activity.Runs(t.Id);
        try
        {
            using var stops = stop.Token.Register(() => checks.StopChecks(c => c == run));
            checks.Queue(run);
            data.Commit();
            while (await Task.WhenAny(run.Ended.Task, Task.Delay(Tick)) != run.Ended.Task) data.Refresh();
            var why = await run.Ended.Task;
            // It may not have come to it: the project was closed meanwhile, for example.
            return (why, run.Cancel.IsCancellationRequested || why is null && result.With is not { Length: > 0 }, FeatureChecks.Lasted(_going[t.Id].Time.Elapsed));
        }
        finally
        {
            _going.Remove(t.Id);
            activity.Ran(t.Id);
        }
    }

    // ---------- having it fixed ----------

    /// <summary>Has the task's agent fix what didn't pass.</summary>
    public async Task Fix(WorkTask t)
    {
        if (FailedIn(t) is not { } last || solutions.Sol(t.Project) is not { } s)
        {
            notices.Fail("There is nothing to fix: the tests didn't fail with this task as it is now. /test runs them.");
            return;
        }
        if (data.U.Task != t.Id) go.GoTo(t);
        if (prompts.Start(ToFix(t, last, s), note: $"{workers.AgentOf(t).Name} is asked to make “{last.Failed}” pass. When it has finished, test the task again.") is { } work) await work;
    }

    /// <summary>What the agent is told of a command that doesn't pass.</summary>
    private static string ToFix(WorkTask t, FeatureCheck result, Solution s)
        => $"""
            “{result.Failed}” doesn't pass with your work

            spaice ran it on the files of /{t.Feature} with your changes in them{(FeatureMap.AllUses(s, t.Feature).Count > 0 ? ", together with the features it uses" : "")}. It ended with code {result.Code}. The end of what it said:

            {result.Said}

            Find out why and fix it, so that it passes and your work still does what was asked for. Change nothing else, and don't take a test out or weaken it only to have it pass. Don't run it yourself: the user has spaice run it again when you have finished. If the cause isn't in your work, a missing program or setting for example, change nothing and say what the user should do.
            """;
}
