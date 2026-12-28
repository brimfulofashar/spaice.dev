using System.Globalization;
using System.Text;
using System.Text.RegularExpressions;
using AIWorkspace.App.Model;

namespace AIWorkspace.App.Services;

/// <summary>
/// A task's chat as the text ChangeGraph keeps: Markdown that people can read, with a heading for each message, and that
/// spaice reads back into messages. It holds what was said (the prompts, what the agent said along the way, its replies),
/// not what the agent did or what the app noted.
/// </summary>
public static partial class Transcript
{
    [GeneratedRegex(@"^(#{2,3}) (.+), (\d{4}-\d\d-\d\dT\d\d:\d\d:\d\d\.\d{3}Z)$")]
    private static partial Regex Heading();

    [GeneratedRegex(@"^(.+) in /(\S+)$")]
    private static partial Regex Place();

    private static bool IsSaid(Message m) => m.Who is "you" or "claude" or "step";

    /// <summary>The chat as text, or null when nothing was said.</summary>
    public static string? Write(string title, string agent, string feature, IEnumerable<Message> messages)
    {
        var said = messages.Where(IsSaid).ToList();
        if (said.Count == 0) return null;
        var sb = new StringBuilder($"# {title}\n\n{agent} in /{feature}\n");
        foreach (var m in said)
            sb.Append($"\n{(m.Who == "step" ? "###" : "##")} {(m.Who == "you" ? "You" : agent)}, {Stamp(m.Time)}\n\n").Append(Guard(m.Text)).Append('\n');
        return sb.ToString();
    }

    /// <summary>Reads a chat back: its feature and messages. Null when the text isn't one that spaice wrote.</summary>
    public static (string Feature, List<Message> Messages)? Read(string text)
    {
        var lines = text.Replace("\r\n", "\n").Split('\n');
        if (lines.Length < 4 || !lines[0].StartsWith("# ", StringComparison.Ordinal) || Place().Match(lines[2]) is not { Success: true } place) return null;
        var messages = new List<Message>();
        var body = new List<string>();
        Message? at = null;
        void End()
        {
            if (at is not null) messages.Add(at);
            // One empty line comes before the text and one after it; those are the format's own.
            if (at is not null) at.Text = string.Join('\n', body.Skip(1).Take(Math.Max(0, body.Count - 2)));
            body.Clear();
        }
        foreach (var line in lines.Skip(3))
        {
            if (Heading().Match(line) is not { Success: true } h) { body.Add(Unguard(line)); continue; }
            End();
            at = new Message
            {
                Who = h.Groups[1].Value == "###" ? "step" : h.Groups[2].Value == "You" ? "you" : "claude",
                Time = DateTimeOffset.Parse(h.Groups[3].Value, CultureInfo.InvariantCulture).ToUnixTimeMilliseconds(),
            };
        }
        End();
        return messages.Count == 0 ? null : (place.Groups[2].Value, messages);
    }

    private static string Stamp(long time) => DateTimeOffset.FromUnixTimeMilliseconds(time).UtcDateTime.ToString("yyyy-MM-ddTHH:mm:ss.fffZ", CultureInfo.InvariantCulture);

    /// <summary>A line of a message that looks like one of the headings gets a backslash, so it isn't read as one.</summary>
    private static string Guard(string text)
        => string.Join('\n', text.Replace("\r\n", "\n").Split('\n').Select(l => Heading().IsMatch(l.TrimStart('\\')) ? "\\" + l : l));

    private static string Unguard(string line) => line.StartsWith('\\') && Heading().IsMatch(line.TrimStart('\\')) ? line[1..] : line;
}
