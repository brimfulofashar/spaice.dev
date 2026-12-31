using AIWorkspace.App.Model;
using static AIWorkspace.App.Base.Words;

namespace AIWorkspace.App.Tasks;

/// <summary>What agents are told in more than one place, and what the user is told of a task that can't go on now.</summary>
public static class Rules
{
    /// <summary>How features go together, for whoever proposes some: the mapping of a project, a task's plan, an answer on main.</summary>
    public const string TreeRules =
        "Prefer a sub-feature over a new top-level one: group features that go together under a parent (a parent may be only that, with no files of its own), " +
        "and put a feature inside another when that is the only one it builds on. " +
        "Two levels are the rule; use a third only where the parts of a sub-feature have nothing to do with each other.";

    /// <summary>What an agent is told of why the user rejected a task: ", saying: “…”", or nothing when they didn't say.</summary>
    public static string Saying(WorkTask t) => t.RejectedFor is { Length: > 0 } why ? $", saying: “{OneLine(why, 600)}”" : "";

    /// <summary>
    /// A prompt with what the agent can't know: that the user had rejected the task, and why. It goes with the first prompt
    /// after the task was taken up again, since the agent's session holds nothing of it. An agent's own command is left as it is.
    /// </summary>
    public static string WithRejection(WorkTask t, string text)
        => t.RejectedFor is null || text.StartsWith('/') ? text
            : $"{text}\n\n(Since your last reply the user rejected this task{Saying(t)}. They have now taken it up again, with the edits it had. "
              + (t.RejectedFor.Length > 0 ? "Keep to what they said, unless this prompt says otherwise.)" : "They gave no reason.)");

    public static string QueuedText(WorkTask t)
        => t.AskedBy is null ? "This task waits for its turn in the plan." : "This change hasn't been begun yet: the task that asked for it says what it waits for.";

    public static string HandingText(WorkTask waited)
        => $"This task waits for a change in /{waited.Feature}. /handover says how far it is; /handover drop goes on without it.";

    /// <summary>The one line of the brief and the plan that keeps files out of folders named after features.</summary>
    public const string LayoutRule =
        "Feature names are not folder names: put files where the solution's own layout and conventions say (for example a components folder), " +
        "never in folders named after features.";

    /// <summary>What a run that the user stopped says.</summary>
    public const string StoppedText = "Stopped.";

    public const string NotAnotherWay = "Don't build it or something like it here either, or ask for it in another feature, even where the request asks for it, unless the user asks for it again after this; say in your reply what you left out.";
}
