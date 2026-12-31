using AIWorkspace.App.Base;
using AIWorkspace.App.Frame;

namespace AIWorkspace.App.Chat;

/// <summary>A completion offered while typing a command: what Tab puts in the box, and where the command comes from.</summary>
public sealed record Suggestion(string Insert, string Label, string From, string Help);

/// <summary>What can follow what is typed in the prompt.</summary>
[Part]
public sealed class Completion(PromptLine prompt, CommandList commands)
{
    // ---------- completion ----------

    /// <summary>What can follow what's typed: command names after "/", and a command's arguments after it.</summary>
    public List<Suggestion> Suggest(string? draft)
    {
        draft ??= "";
        // In a chain, complete the command after the last semicolon, keeping what's before it.
        if (draft.StartsWith('/') && LastSemicolon(draft) is var semi && semi >= 0)
        {
            var rest = draft[(semi + 1)..];
            var before = draft[..(semi + 1)] + rest[..(rest.Length - rest.TrimStart().Length)];
            return Suggest(rest.TrimStart()).Select(s => s with { Insert = before + s.Insert }).ToList();
        }
        if (draft.Length == 0 || draft[0] != '/' || draft.Contains('\n')) return [];
        var space = draft.IndexOf(' ');
        var list = new List<Suggestion>();
        if (space < 0)
        {
            var typed = draft[1..];
            var forced = typed.StartsWith("spaice:", StringComparison.OrdinalIgnoreCase);
            var stem = forced ? typed["spaice:".Length..] : typed;
            if (!forced)
                list.AddRange(prompt.AgentCommands.Where(c => c.StartsWith(stem, StringComparison.OrdinalIgnoreCase))
                    .Select(c => new Suggestion("/" + c + " ", "/" + c, "agent", "goes to the agent")));
            foreach (var c in commands.All.Where(c => c.Name.StartsWith(stem, StringComparison.OrdinalIgnoreCase)))
            {
                var name = (forced || prompt.IsAgentCommand(c.Name) ? "spaice:" : "") + c.Name;
                list.Add(new Suggestion("/" + name + (c.Args.Length > 0 ? " " : ""), ("/" + name + " " + c.Args).TrimEnd(), "spaice", c.Help));
            }
            return list;
        }
        var command = SpaiceCommand.Split(draft[..space]).Name.Replace("spaice:", "");
        var arg = draft[(space + 1)..];
        var head = draft[..(space + 1)];
        var options = commands.Find(command)?.Options?.Invoke(arg) ?? [];
        list.AddRange(options.Where(o => o.StartsWith(arg, StringComparison.OrdinalIgnoreCase)).Distinct().Take(40)
            .Select(o => new Suggestion(head + o, o, "", "")));
        return list;
    }

    /// <summary>The last semicolon outside quotes, or -1.</summary>
    private static int LastSemicolon(string text)
    {
        var quoted = false;
        var last = -1;
        for (var i = 0; i < text.Length; i++)
        {
            if (text[i] == '"') quoted = !quoted;
            else if (text[i] == ';' && !quoted) last = i;
        }
        return last;
    }

    /// <summary>Tab: completes what's typed as far as every suggestion agrees.</summary>
    public string Complete(string? draft)
    {
        draft ??= "";
        var s = Suggest(draft);
        if (s.Count == 0) return draft;
        if (s.Count == 1) return s[0].Insert;
        var common = s[0].Insert;
        foreach (var x in s.Skip(1))
        {
            var i = 0;
            while (i < common.Length && i < x.Insert.Length && char.ToLowerInvariant(common[i]) == char.ToLowerInvariant(x.Insert[i])) i++;
            common = common[..i];
        }
        return common.Length > draft.Length ? common : draft;
    }
}
