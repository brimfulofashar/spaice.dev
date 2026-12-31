using System.Text.Json;

namespace AIWorkspace.App.Services;

/// <summary>Reads what an agent answered in JSON: it may have written something around it.</summary>
public static class JsonReply
{
    /// <summary>The list an answer has under a name; null when there is no such list, or the answer isn't JSON.</summary>
    public static List<JsonElement>? List(string? reply, string name)
        => Read(reply) is { } root && root.TryGetProperty(name, out var list) && list.ValueKind == JsonValueKind.Array ? list.EnumerateArray().ToList() : null;

    /// <summary>The text an answer has under a name; null when there is none.</summary>
    public static string? Text(string? reply, string name) => Read(reply) is { } root ? Text(root, name) : null;

    public static string? Text(JsonElement of, string name)
        => of.ValueKind == JsonValueKind.Object && of.TryGetProperty(name, out var text) && text.ValueKind == JsonValueKind.String ? text.GetString() : null;

    /// <summary>The texts in the list something has under a name; none when it has no such list.</summary>
    public static List<string> Texts(JsonElement of, string name)
        => of.ValueKind == JsonValueKind.Object && of.TryGetProperty(name, out var list) && list.ValueKind == JsonValueKind.Array
            ? list.EnumerateArray().Where(x => x.ValueKind == JsonValueKind.String).Select(x => x.GetString()!).ToList() : [];

    private static JsonElement? Read(string? reply)
    {
        if (reply is null) return null;
        int a = reply.IndexOf('{'), b = reply.LastIndexOf('}');
        if (a < 0 || b < a) return null;
        try
        {
            using var doc = JsonDocument.Parse(reply[a..(b + 1)]);
            return doc.RootElement.Clone();
        }
        catch (JsonException) { return null; }
    }
}
