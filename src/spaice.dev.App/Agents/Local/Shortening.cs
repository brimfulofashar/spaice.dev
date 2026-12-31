using Microsoft.Agents.AI.Compaction;
using Microsoft.Extensions.AI;
using Microsoft.Extensions.Logging;

namespace spaice.dev.App.Agents;

/// <summary>
/// Makes room in a conversation that gets too long for the model: first the texts of earlier steps are left out, oldest
/// first, then whole earlier messages. What was asked last and the newest step always stay. (The harness's own way keeps
/// the texts of earlier steps whole, and then drops the oldest messages, the task itself among them.)
/// </summary>
/// <param name="most">The most tokens a conversation may have, estimated. When it has more, it is shortened to well below, so that it isn't done again at every step: the model has to read all of it anew each time.</param>
public sealed class Shortening(int most) : CompactionStrategy(CompactionTriggers.TokensExceed(most), CompactionTriggers.TokensBelow(most * 6 / 10))
{
    /// <summary>A text this short stays: leaving it out saves nothing.</summary>
    private const int Short = 200;

    protected override ValueTask<bool> CompactCoreAsync(CompactionMessageIndex index, ILogger logger, CancellationToken cancellationToken)
    {
        var any = false;
        foreach (var group in index.Groups.Where(g => !g.IsExcluded && g.Kind == CompactionGroupKind.ToolCall).SkipLast(1).ToList())
        {
            if (Target(index)) return new(any);
            index.InsertGroup(index.Groups.IndexOf(group) + 1, CompactionGroupKind.Summary, group.Messages.Select(Shorter).ToList(), group.TurnIndex);
            group.IsExcluded = any = true;
        }
        var asked = index.Groups.LastOrDefault(g => !g.IsExcluded && g.Kind == CompactionGroupKind.User);
        foreach (var group in index.Groups.Where(g => !g.IsExcluded && g.Kind != CompactionGroupKind.System && g != asked).SkipLast(1).ToList())
        {
            if (Target(index)) break;
            group.IsExcluded = any = true;
        }
        return new(any);
    }

    /// <summary>A message of an earlier step: which tool was used on what stays, long texts go.</summary>
    private static ChatMessage Shorter(ChatMessage message)
    {
        var shorter = message.Clone();
        shorter.Contents = [.. message.Contents.Select(c => c switch
        {
            FunctionResultContent r when r.Result?.ToString() is { Length: > Short } => new FunctionResultContent(r.CallId, LocalTools.LeftOut),
            FunctionCallContent { Arguments: { } given } f => new FunctionCallContent(f.CallId, f.Name, given.ToDictionary(a => a.Key, a => a.Value?.ToString() is { Length: > Short } ? LocalTools.LeftOut : a.Value)),
            _ => c,
        })];
        shorter.AdditionalProperties = message.AdditionalProperties is { } had ? new(had) : [];
        shorter.AdditionalProperties[CompactionMessageGroup.SummaryPropertyKey] = true;
        return shorter;
    }
}

/// <summary>
/// Puts right what a server for local models stumbles over: a tool used with nothing that could be read, and one that was
/// never answered because the run was stopped.
/// </summary>
public sealed class MendedMessages(IChatClient inner) : DelegatingChatClient(inner)
{
    public override Task<ChatResponse> GetResponseAsync(IEnumerable<ChatMessage> messages, ChatOptions? options = null, CancellationToken cancellationToken = default)
        => base.GetResponseAsync(Mend(messages), options, cancellationToken);

    public override IAsyncEnumerable<ChatResponseUpdate> GetStreamingResponseAsync(IEnumerable<ChatMessage> messages, ChatOptions? options = null, CancellationToken cancellationToken = default)
        => base.GetStreamingResponseAsync(Mend(messages), options, cancellationToken);

    public static List<ChatMessage> Mend(IEnumerable<ChatMessage> messages)
    {
        var all = messages.ToList();
        var answered = all.SelectMany(m => m.Contents).OfType<FunctionResultContent>().Select(r => r.CallId).ToHashSet();
        var mended = new List<ChatMessage>();
        foreach (var message in all)
        {
            var calls = message.Contents.OfType<FunctionCallContent>().ToList();
            if (calls.Exists(c => c.Arguments is null))
            {
                var whole = message.Clone();
                whole.Contents = [.. message.Contents.Select(c => c is FunctionCallContent { Arguments: null } f ? new FunctionCallContent(f.CallId, f.Name, new Dictionary<string, object?>()) : c)];
                mended.Add(whole);
            }
            else mended.Add(message);
            if (calls.Where(c => !answered.Contains(c.CallId)).ToList() is { Count: > 0 } open)
                mended.Add(new(ChatRole.Tool, [.. open.Select(c => new FunctionResultContent(c.CallId, "The run was stopped before this was done."))]));
        }
        return mended;
    }
}
