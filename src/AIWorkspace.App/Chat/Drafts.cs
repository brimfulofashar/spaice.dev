using AIWorkspace.App.Base;
using AIWorkspace.App.Frame;
using AIWorkspace.App.Model;

namespace AIWorkspace.App.Chat;

/// <summary>What is typed and not sent yet, by the chat it is in and its place: what was meant for one task never goes to another.</summary>
[Part]
public sealed class Drafts(Places places) : IFollowsProjects
{
    /// <summary>What is typed and not sent yet, by the chat it is in (the Chat blade, or the one under the tasks) and its place.</summary>
    private readonly Dictionary<(string Chat, Place At), string> _drafts = [];

    /// <summary>
    /// What is typed and not sent yet in a chat, in the place it is in: what was meant for one task never goes to another.
    /// Kept here, so folding a chat keeps it.
    /// </summary>
    public string DraftOf(string chat) => _drafts.GetValueOrDefault((chat, places.Place), "");

    public void KeepDraft(string chat, string text)
    {
        if (text.Length > 0) _drafts[(chat, places.Place)] = text;
        else _drafts.Remove((chat, places.Place));
    }

    /// <summary>After a feature was renamed: what was typed there follows.</summary>
    public void Moved(Project p, Func<string, string?> path)
    {
        var map = Tree.Moves(p, path);
        foreach (var (key, text) in _drafts.ToList())
        {
            _drafts.Remove(key);
            _drafts[(key.Chat, key.At.Moved(map))] = text;
        }
    }
}
