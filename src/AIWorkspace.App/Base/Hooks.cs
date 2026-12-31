using AIWorkspace.App.Model;
using Microsoft.Extensions.DependencyInjection;

namespace AIWorkspace.App.Base;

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

/// <summary>Knows something of how a task is doing.</summary>
public interface IKnowsTasks : IHook
{
    IEnumerable<TaskState> StatesOf(WorkTask t);
}

/// <summary>Follows what happens to tasks.</summary>
public interface IFollowsTasks : IHook
{
    /// <summary>An agent begins to work on it.</summary>
    void Begins(WorkTask t) { }

    /// <summary>The files of a project's tasks changed, or may have.</summary>
    void Edited(string project) { }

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
}

/// <summary>What follows from an agent's run.</summary>
/// <param name="Over">Whether the task's job has ended with the run.</param>
/// <param name="GoOn">Goes on; returns whether the task finished without a problem in the end.</param>
public sealed record AfterRun(bool Over, Func<Task<bool>> GoOn);
