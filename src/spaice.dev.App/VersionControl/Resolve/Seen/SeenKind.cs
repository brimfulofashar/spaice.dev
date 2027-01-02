using System.Text;
using System.Text.Json.Nodes;

namespace VersionControl.Resolve;

/// <summary>What kind of thing a value was, as the recorder writes it down.</summary>
/// <param name="What">s text, n number, b yes or no, y symbol, f function, O one of something that isn't the project's, C one of a class of it, K that class itself, A list, M map, S object, P promise, ? can't be told.</param>
/// <param name="Name">For O, C and K: which.</param>
/// <param name="Parts">What is in it: one without a name for a list, two for a map, and one for each name of an object.</param>
internal sealed record SeenKind(string What, string? Name, IReadOnlyList<(string? Name, IReadOnlyList<SeenKind> Kinds)> Parts)
{
    private static readonly IReadOnlyList<(string?, IReadOnlyList<SeenKind>)> None = [];

    /// <param name="named">Names a class of the project that is told by number.</param>
    /// <param name="doubted">Which others may be one of the project's after all.</param>
    public static SeenKind Read(JsonNode? said, Func<int, string>? named = null, Func<string, bool>? doubted = null)
    {
        if (said is not JsonArray a) return new((string?)said ?? "?", null, None);
        var what = (string)a[0]!;
        return what switch
        {
            "C" or "K" => new(what, named == null ? (string?)a[1] : named((int)a[1]!), None),
            "O" when doubted?.Invoke((string)a[1]!) == true => new("?", null, None),
            "O" => new(what, (string?)a[1], None),
            "S" => new(what, null, a[1]!.AsObject().Select(x => ((string?)x.Key, List(x.Value, named, doubted))).OrderBy(x => x.Item1, StringComparer.Ordinal).ToList()),
            _ => new(what, null, a.Skip(1).Select(x => ((string?)null, List(x, named, doubted))).ToList()),
        };
    }

    /// <summary>Each kind once, in an order that doesn't say who came first.</summary>
    public static IReadOnlyList<SeenKind> List(JsonNode? said, Func<int, string>? named = null, Func<string, bool>? doubted = null)
        => Once(said!.AsArray().Where(k => k != null).Select(k => Read(k, named, doubted)));
    public static IReadOnlyList<SeenKind> Once(IEnumerable<SeenKind> kinds) => kinds.DistinctBy(k => k.Text).OrderBy(k => k.Text, StringComparer.Ordinal).ToList();

    /// <summary>As it is written down.</summary>
    public string Text => _text ??= What switch
    {
        "C" or "K" or "O" => $"[{Quote(What)},{Quote(Name!)}]",
        "S" => $"[\"S\",{{{string.Join(",", Parts.Select(p => Quote(p.Name!) + ":" + Write(p.Kinds)))}}}]",
        _ when Parts.Count > 0 || What == "P" => $"[{string.Join(",", Parts.Select(p => Write(p.Kinds)).Prepend(Quote(What)))}]",
        _ => Quote(What),
    };
    private string? _text;

    public static string Write(IEnumerable<SeenKind> kinds) => $"[{string.Join(",", kinds.Select(k => k.Text))}]";
    public static string Quote(string text) => JsonValue.Create(text).ToJsonString();

    /// <summary>The classes named in it.</summary>
    public IEnumerable<string> Classes => What is "C" or "K" ? [Name!] : Parts.SelectMany(p => p.Kinds).SelectMany(k => k.Classes);
}
