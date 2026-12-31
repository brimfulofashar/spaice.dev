using System.Text.Json;
using System.Text.RegularExpressions;
using Microsoft.Extensions.AI;

namespace spaice.dev.App.Agents;

/// <summary>
/// What a local model was asked and did, in a file beside the app's own data: a server for local models keeps nothing. A
/// coding agent's own program would do this itself.
/// </summary>
public sealed partial class KeptTalk
{
    /// <summary>One that nobody went on with for so long is deleted, with others, when one is saved.</summary>
    private static readonly TimeSpan Kept = TimeSpan.FromDays(180);

    private static readonly JsonSerializerOptions Json = new(AIJsonUtilities.DefaultOptions) { WriteIndented = false };

    private readonly string? _folder;

    public string Id { get; }

    /// <summary>What it held when it was opened.</summary>
    public List<ChatMessage> Messages { get; } = [];

    /// <summary>Whether it should go on from one that isn't there any more.</summary>
    public bool IsLost { get; }

    public KeptTalk(AgentRequest request)
    {
        _folder = request.Home is { Length: > 0 } home ? Path.Combine(home, "conversations") : null;
        var goesOn = request.Session is { } s && Name().IsMatch(s) ? s : null;
        Id = goesOn is null || request.Fork ? Guid.NewGuid().ToString("N") : goesOn;
        if (request.Session is null) return;
        try
        {
            if (goesOn is not null && _folder is not null && JsonSerializer.Deserialize<List<ChatMessage>>(File.ReadAllText(FileOf(goesOn)), Json) is { } had) Messages = had;
            else IsLost = true;
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or JsonException or NotSupportedException) { IsLost = true; }
    }

    private string FileOf(string id) => Path.Combine(_folder!, id + ".json");

    [GeneratedRegex("^[0-9a-f]{32}$")]
    private static partial Regex Name();

    public void Save(IEnumerable<ChatMessage> messages)
    {
        if (_folder is null) return;
        try
        {
            Directory.CreateDirectory(_folder);
            var tmp = FileOf(Id) + ".tmp";
            File.WriteAllText(tmp, JsonSerializer.Serialize(messages.Select(Bare).ToList(), Json));
            File.Move(tmp, FileOf(Id), overwrite: true);
            foreach (var old in new DirectoryInfo(_folder).EnumerateFiles("*.json").Where(f => DateTime.UtcNow - f.LastWriteTimeUtc > Kept)) old.Delete();
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { /* the next prompt starts afresh, and says so */ }
    }

    /// <summary>A message without the marks the harness puts on it for itself.</summary>
    private static ChatMessage Bare(ChatMessage message)
    {
        var bare = message.Clone();
        bare.AdditionalProperties = null;
        return bare;
    }
}
