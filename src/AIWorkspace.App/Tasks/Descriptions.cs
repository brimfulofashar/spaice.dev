using System.Text;
using AIWorkspace.App.Agents;
using AIWorkspace.App.Base;
using AIWorkspace.App.Changes;
using AIWorkspace.App.Model;
using ChangeGraph.Storage;
using static AIWorkspace.App.Base.Words;

namespace AIWorkspace.App.Tasks;

/// <summary>Has the agent say what the files of a recording are for.</summary>
[Part]
public sealed class Descriptions(AppData data, Activity activity, Notices notices, Solutions solutions, Workers workers, AgentTurns agents, TaskFolders folders,
    TaskChanges taskChanges)
{
    /// <summary>The schema of the agent's answer when it describes a recording's files.</summary>
    public const string AboutSchema = """
        {"type":"object","properties":{"files":{"type":"array","items":{"type":"object",
        "properties":{"path":{"type":"string"},"about":{"type":["string","null"]}},"required":["path","about"]}},"note":{"type":["string","null"]}},"required":["files"]}
        """;

    /// <summary>
    /// After a recording, asks the agent (reading only, in a copy of the task's session, so it knows what it did) what
    /// each file the recording created or changed is for. A file that had a description keeps it unless its purpose or
    /// behaviour changed. The answers are kept with the recording, as "About this file" from that version on.
    /// </summary>
    public async Task DescribeRecording(WorkTask t, Project p, Solution s, Recording rec)
    {
        List<(string Path, string Act, string? Was)> files;
        var said = taskChanges.SaidHere();
        try
        {
            files = await Task.Run(() =>
            {
                var changes = s.Group(rec.Group);
                var before = s.SetAt(changes[0], including: false);
                return s.ActsOf(changes).Where(a => a.Value != "D").OrderBy(a => a.Key, StringComparer.Ordinal)
                    .Select(a => (a.Key, a.Value, TaskChanges.AboutIn(s, before, a.Key, said))).ToList();
            });
        }
        catch (Exception e) when (e is CgException or IOException) { return; }
        if (files.Count == 0) return;

        var prompt = new StringBuilder()
            .AppendLine("The task's changes were just recorded. For each file below, write \"About this file\": what the file is for and how it does it, in one to three short sentences of Markdown, no heading.")
            .AppendLine("For a file that already has a description, return null unless the file's purpose or behaviour changed; then return the new description.")
            .AppendLine();
        foreach (var (path, act, was) in files)
            prompt.AppendLine($"- `{path}` ({(act == "A" ? "created" : "changed")}): " + (was is null ? "no description yet" : "current description: " + OneLine(was, 600)));
        var feature = t.Feature;
        prompt.AppendLine().AppendLine($"Also give a \"note\" for whoever works in /{feature} next: something you found that they should know and that neither the code nor these descriptions say, such as why something is done the way it is, or a trap. " +
                                       "One or two sentences. Most work leaves nothing of the kind: null then.");
        if (Roles.NotesFor(p, feature).Take(20).ToList() is { Count: > 0 } known) prompt.AppendLine("Noted already: " + string.Join(" ", known.Select(x => "- " + x.Note)));
        prompt.AppendLine().Append("""Reply with JSON only: {"files":[{"path":"...","about":"... or null"}],"note":null}""");

        var agent = workers.AgentOf(t);
        var key = Activity.AboutKey(rec.Group);
        var cancel = activity.Runs(key);
        data.Commit();
        AgentResult result;
        try
        {
            result = await agents.Ask(agent, p, new AgentRequest(folders.WorkFolder(t), prompt.ToString(), t.Session, [], AgentMode.ReadOnly,
                Fork: t.Session is not null, Schema: AboutSchema), _ => { }, cancel.Token, feature);
        }
        catch (Exception ex)
        {
            result = new AgentResult(null, null, ex.Message);
        }
        activity.Ran(key);
        var answers = result.Error is null ? ParseAbout(result.Reply) : null;
        if (answers is null)
            notices.Problem = new Problem(agent.Name + " couldn't describe the files “" + t.Title + "” changed: " + (result.Error ?? "its answer wasn't readable."));
        else
            foreach (var (path, _, _) in files)
                if (answers.GetValueOrDefault(path) is { Length: > 0 } about) rec.About[path] = about.Trim();
        if (answers is not null && ParseNote(result.Reply) is { } note && solutions.Sol(p.Id)?.HasFeature(t.Feature) == true && Roles.AddNote(p, t.Feature, note))
            t.Say("note", $"Noted for later work in /{t.Feature}: {OneLine(note, NoteLimit)} (/feature note lists the notes and takes one away)");
        data.Commit();
    }

    /// <summary>What the agent wants whoever works in the feature next to know; null when it is nothing.</summary>
    public static string? ParseNote(string? reply)
        => JsonReply.Text(reply, "note")?.Trim() is { Length: > 0 } text && text != "null" ? text : null;

    /// <summary>The agent's descriptions: path → text, or null to keep the old one. Null when the answer isn't JSON.</summary>
    public static Dictionary<string, string?>? ParseAbout(string? reply)
    {
        if (JsonReply.List(reply, "files") is not { } files) return null;
        var answers = new Dictionary<string, string?>(StringComparer.Ordinal);
        foreach (var item in files)
            if (JsonReply.Text(item, "path") is { } path) answers[path.Trim('`')] = JsonReply.Text(item, "about");
        return answers;
    }
}
