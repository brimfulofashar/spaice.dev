using spaice.dev.App.Frame;
using spaice.dev.App.Model;
using spaice.dev.Tasks;

namespace spaice.dev.Chat;

/// <summary>One thing the chat shows: a message of a task, or a line of the prompt.</summary>
/// <param name="Answer">For a command shown in short: what it answered.</param>
public sealed record ChatEntry(Message? Message, ShellLine? Line, ShellLine? Answer = null)
{
    public long Time => Message?.Time ?? Line!.Time;
}

/// <summary>
/// What happened in one place without anything elsewhere in between. How much of it shows depends on how far below the
/// chat's own place it is: there everything, one level down the prompts and the answers, deeper only that it happened.
/// </summary>
public sealed class ChatBlock
{
    /// <summary>The task it is in; null for what was typed in a feature.</summary>
    public WorkTask? Task { get; init; }
    public string? Node { get; init; }
    /// <summary>0 for the chat's own place, 1 for one level below it, and so on.</summary>
    public int Depth { get; init; }
    /// <summary>The feature to name above it ("/Site/Guide"), when it is another than the block's above; else null.</summary>
    public string? Feature { get; internal set; }
    /// <summary>It shows under the task whose plan it is a part of, or that asked for it, not under its own feature.</summary>
    public bool IsPart { get; init; }
    public List<ChatEntry> Entries { get; } = [];
    /// <summary>How many of the agent's steps are left out.</summary>
    public int Steps { get; internal set; }
    /// <summary>How many prompts it holds.</summary>
    public int Prompts { get; internal set; }
    /// <summary>When the last of it happened.</summary>
    public long Time { get; internal set; }
    /// <summary>It is the task's newest one here.</summary>
    public bool Newest { get; internal set; }
}

/// <param name="Earlier">How many blocks before these are left out (see <see cref="WorkspaceStore.Conversation.ShowEarlier"/>).</param>
/// <param name="Stamp">Differs when something was added at the end, not when earlier blocks are shown.</param>
public sealed record ChatView(IReadOnlyList<ChatBlock> Blocks, int Earlier, (int, long, int) Stamp);
