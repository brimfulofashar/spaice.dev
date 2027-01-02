using spaice.dev.App.Model;
using Microsoft.Extensions.DependencyInjection;

namespace spaice.dev.App.Base;

/// <summary>
/// What a part does when something happens in a part it doesn't know, or that doesn't know it. A part takes part by having
/// one of the interfaces below; the others find it through <see cref="Hooks"/>.
/// </summary>
public interface IHook
{
    /// <summary>Whose turn comes first when several do something: the lowest.</summary>
    int Order => 0;
}

/// <summary>Finds the parts that take part in something.</summary>
[Part]
public sealed class Hooks(IServiceProvider parts)
{
    public IReadOnlyList<T> Of<T>() where T : IHook => parts.GetServices<T>().OrderBy(x => x.Order).ToList();

    /// <summary>What the user has to answer before a task begins; null when nothing is asked (see <see cref="IStartsTasks"/>).</summary>
    public string? Asks(WorkTask? t) => t is null ? null : Of<IStartsTasks>().Select(x => x.Asks(t)).FirstOrDefault(x => x is not null);
}

/// <summary>Follows what happens to projects and their features.</summary>
public interface IFollowsProjects : IHook
{
    /// <summary>The app starts, and every project is open.</summary>
    void Starts() { }

    /// <summary>A project's repository was opened. Returns whether something is to be saved.</summary>
    bool Opened(Project p, Solution s) => false;

    /// <summary>Features have other paths now: <paramref name="path"/> gives the new one of any, or null when it is no more.</summary>
    void Moved(Project p, Func<string, string?> path) { }

    /// <summary>A project was taken out of spaice. Its folder stays.</summary>
    void Removed(Project p) { }
}

/// <summary>Follows the user: they have picked another project, feature or task.</summary>
public interface IFollowsUser : IHook
{
    void Arrived();
}

/// <summary>Has something to tell the agent with every prompt of a task.</summary>
public interface IBriefs : IHook
{
    IEnumerable<BriefSection> Brief(WorkTask t, string? copy);
}

/// <summary>
/// A part of what an agent is told with every prompt. What the app itself knows is taken when it is made, on the window's
/// thread, which changes it; its text is made on another, since reading the rest from the repository takes a while.
/// </summary>
/// <param name="At">Where it comes: what matters most first, since the brief has a limit.</param>
/// <param name="Text">Makes the text, given how many characters are left; null when there is nothing to say.</param>
/// <param name="GoesOn">Whether it goes on in the paragraph before it.</param>
public sealed record BriefSection(int At, Func<int, string?> Text, bool GoesOn = false);

/// <summary>What a task in the list of work needs: nothing (an agent is on it, or it waits), the user, or to be read once.</summary>
public enum WorkKind { Working, Waiting, You, Ended }

/// <summary>Something to say of how a task is doing.</summary>
/// <param name="At">What counts most first: the list of work shows only the first that has something for it.</param>
/// <param name="Short">In a few words, beside the others, for the chat and the tree of tasks; null to say nothing there.</param>
/// <param name="Listed">For the list of all work, with what the task needs; null when it isn't to be listed for this.</param>
/// <param name="Why">What it waits for, or what more there is to say, in the list.</param>
public sealed record TaskState(int At, string? Short, WorkKind Kind = WorkKind.Working, string? Listed = null, string? Why = null);

/// <summary>Something more to say of a task in the list of all work, in a line of its own.</summary>
/// <param name="Warning">In two words, what the user should look at, for where there is no room for more; null when it is only to be known.</param>
public sealed record WorkNote(string Text, string? Warning = null);

/// <summary>Knows something of how a task is doing.</summary>
public interface IKnowsTasks : IHook
{
    IEnumerable<TaskState> StatesOf(WorkTask t);

    /// <summary>What more the list of all work says of it.</summary>
    IEnumerable<WorkNote> NotesOf(WorkTask t) => [];
}

/// <summary>Has something going on that can be stopped, beside the agents.</summary>
public interface IStops : IHook
{
    /// <summary>Whether the user is looking at it: then it is what they mean by stopping, whatever else goes on.</summary>
    bool IsShown => false;

    /// <summary>Stops what goes on in a project, or everywhere when none is named. Returns what the chat says of it; null when there was nothing.</summary>
    string? Stop(string? project) => null;

    /// <summary>Stops what goes on elsewhere for a task that waits. Returns what the chat says of it; null when there was nothing.</summary>
    string? StopFor(WorkTask t) => null;
}

/// <summary>Does something when Esc is pressed in the window, where nothing else takes it.</summary>
public interface IEscapes : IHook
{
    /// <param name="fromPrompt">Whether it was pressed in the chat's prompt.</param>
    /// <returns>Whether it did something: the others don't get to then.</returns>
    bool Esc(bool fromPrompt);
}

/// <summary>Has a say before a task's edits are recorded.</summary>
public interface IBeforeRecording : IHook
{
    /// <summary>Whether they can be recorded now; when not, it has said why, or asked the user.</summary>
    /// <param name="answer">What the user answered when they were asked before; null when they weren't.</param>
    Task<bool> MayRecord(WorkTask t, TaskFolder? folder, string? answer);
}

/// <summary>Has a say in a new task before its agent begins.</summary>
public interface IStartsTasks : IHook
{
    /// <summary>Takes on a new task, and has its agent work when it is ready. Returns whether that went well in the end; null to leave the task to others.</summary>
    /// <param name="prompt">Its first prompt.</param>
    /// <param name="cancel">What stops it: the task counts as at work already.</param>
    Task<bool>? Starts(WorkTask t, Project p, Solution s, string prompt, CancellationTokenSource cancel);

    /// <summary>What the user has to answer before it begins; null when nothing is asked. Until then it takes no prompts, and others don't hear of it.</summary>
    string? Asks(WorkTask t);
}

/// <summary>Keeps work from beginning in a project for now.</summary>
public interface IHoldsWork : IHook
{
    /// <summary>Why a prompt can't be sent, or null when nothing here is against it.</summary>
    /// <param name="t">The task it is for; null for a new one.</param>
    Problem? Holds(Project p, WorkTask? t);
}

/// <summary>Something to say of how a feature is doing.</summary>
/// <param name="Short">In a word or two, beside its name.</param>
/// <param name="Text">In a sentence.</param>
/// <param name="Problem">What is wrong with it, to follow its name; null when nothing is.</param>
public sealed record FeatureState(string Short, string Text, string? Problem = null);

/// <summary>Knows something of how a feature is doing.</summary>
public interface IKnowsFeatures : IHook
{
    IEnumerable<FeatureState> StatesOf(Project p, string feature);
}

/// <summary>Has other tasks do part of a task's work (those with <see cref="WorkTask.PartOf"/> set to it).</summary>
public interface ISplitsWork : IHook
{
    /// <summary>The parts that agents are on, or that wait for their turn.</summary>
    IEnumerable<WorkTask> AtWork(WorkTask t);

    /// <summary>Begins no other part. Those at work go on.</summary>
    void Halt(WorkTask t);

    /// <summary>How far it is, in a few words: what is being built for it, or what it waits for. Null when it has no parts.</summary>
    string? Progress(WorkTask t);
}

/// <summary>Follows what happens to tasks.</summary>
public interface IFollowsTasks : IHook
{
    /// <summary>An agent begins to work on it.</summary>
    void Begins(WorkTask t) { }

    /// <summary>The files of a project's tasks changed, or may have.</summary>
    /// <param name="live">Whether an agent is still at work, and more will follow.</param>
    void Edited(string project, bool live = false) { }

    /// <summary>Something ended that other tasks of the project may have waited for.</summary>
    /// <param name="but">A task that is seen to already.</param>
    void Freed(string project, WorkTask? but = null) { }

    /// <summary>What the chat shows of an agent's reply.</summary>
    string Shown(WorkTask t, string reply) => reply;

    /// <summary>The task's agent has finished, and the chat shows what it said. Returns what follows from it, if anything does.</summary>
    /// <param name="ok">It wasn't stopped, and had no problem.</param>
    AfterRun? RunEnds(WorkTask t, bool ok, string? reply) => null;

    /// <summary>Why it can't be marked as done now, or null when nothing here is against it.</summary>
    string? Refuses(WorkTask t) => null;

    /// <summary>It was to be recorded and couldn't be: it doesn't go on by itself.</summary>
    void Stuck(WorkTask t) { }

    /// <summary>It is marked as done, with this recorded, if anything was. What is returned goes on meanwhile.</summary>
    Task Completed(WorkTask t, Recording? made) => Task.CompletedTask;

    /// <summary>All that follows from marking it as done is over.</summary>
    Task Settled(WorkTask t) => Task.CompletedTask;

    /// <summary>It was rejected: nothing waits for it, and it waits for nothing.</summary>
    void Rejected(WorkTask t) { }

    /// <summary>It is to be open again. Takes it up in a way of its own; null to leave it to the others.</summary>
    Task? TakesUp(WorkTask t) => null;

    /// <summary>It was deleted, and is no longer among the tasks.</summary>
    void Removed(WorkTask t) { }
}

/// <summary>What follows from an agent's run.</summary>
/// <param name="Over">Whether the task's job has ended with the run.</param>
/// <param name="GoOn">Goes on; returns whether the task finished without a problem in the end.</param>
public sealed record AfterRun(bool Over, Func<Task<bool>> GoOn);
