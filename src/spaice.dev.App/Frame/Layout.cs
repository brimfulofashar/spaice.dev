using System.Reflection;
using System.Runtime.Loader;
using System.Text.Json;

namespace spaice.dev.App.Frame;

/// <summary>A component in the layout, with what shows in its own places.</summary>
/// <param name="Component">Its project's name after "spaice.dev.": "Features.Menu".</param>
/// <param name="With">What is told to it here, for one that shows in more than one place and differs between them.</param>
public sealed record LayoutNode(string Component, Dictionary<string, List<LayoutNode>>? Places = null, Dictionary<string, string>? With = null)
{
    public static readonly IReadOnlyDictionary<string, string> Nothing = new Dictionary<string, string>();

    public static readonly IReadOnlyDictionary<string, List<LayoutNode>> None = new Dictionary<string, List<LayoutNode>>();
}

/// <summary>
/// Which component shows where: src/Components/layout.json, built into the program. A file layout.json beside the program
/// says otherwise for the places it names; an empty list leaves a place empty, which is how a faulty component is taken out.
/// Components are loaded by their names when the app starts: from the program itself, or else from a folder "components" beside it.
/// </summary>
public sealed class Layout
{
    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web) { ReadCommentHandling = JsonCommentHandling.Skip, AllowTrailingCommas = true, RespectNullableAnnotations = true, RespectRequiredConstructorParameters = true };

    private readonly Dictionary<string, List<LayoutNode>> _places;
    private readonly Dictionary<string, Type?> _types = [];

    static Layout() => AssemblyLoadContext.Default.Resolving += (context, name) =>
        Path.Combine(AppContext.BaseDirectory, "components", name.Name + ".dll") is var file && File.Exists(file) ? context.LoadFromAssemblyPath(file) : null;

    /// <param name="own">The user's own layout, over the built-in one.</param>
    /// <param name="find">Finds a component by its name; by default, it is loaded.</param>
    public Layout(string? own = null, Func<string, Type?>? find = null)
    {
        _places = Read(BuiltIn);
        try
        {
            if (own is not null)
                foreach (var (place, shown) in Read(own)) _places[place] = shown;
        }
        catch (JsonException e) { Problem = $"The file layout.json beside spaice can't be read, so the usual layout is shown: {e.Message}"; }
        foreach (var name in _places.Values.SelectMany(Names).Distinct()) _types[name] = (find ?? Load)(name);
    }

    /// <summary>The layout as it is on this computer.</summary>
    public static Layout Here()
    {
        var file = Path.Combine(AppContext.BaseDirectory, "layout.json");
        return new Layout(File.Exists(file) ? File.ReadAllText(file) : null);
    }

    public static string BuiltIn
    {
        get
        {
            using var text = new StreamReader(typeof(Layout).Assembly.GetManifestResourceStream("layout.json")!);
            return text.ReadToEnd();
        }
    }

    /// <summary>Why the user's own layout isn't used, or null.</summary>
    public string? Problem { get; }

    /// <summary>The components that are there, by name.</summary>
    public IReadOnlyDictionary<string, Type> Components => _types.Where(x => x.Value is not null).ToDictionary(x => x.Key, x => x.Value!);

    /// <summary>What shows in a place of the window.</summary>
    public IReadOnlyList<LayoutNode> Of(string place) => _places.GetValueOrDefault(place, []);

    /// <summary>Whether a place of the window was left empty on purpose.</summary>
    public bool IsLeftOut(string place) => _places.TryGetValue(place, out var shown) && shown.Count == 0;

    /// <summary>A component by its name; null when it isn't there.</summary>
    public Type? Find(string component) => _types.GetValueOrDefault(component);

    private static Dictionary<string, List<LayoutNode>> Read(string json)
    {
        var places = JsonSerializer.Deserialize<Dictionary<string, List<LayoutNode>>>(json, Json) ?? [];
        return IsWhole(places) ? places : throw new JsonException("A place needs a list of components, which can be empty: [].");
    }

    /// <summary>Whether nothing in it is null, which the serializer lets through in a list.</summary>
    private static bool IsWhole(Dictionary<string, List<LayoutNode>> places)
        => places.Values.All(shown => shown is not null && shown.All(n => n is not null && (n.Places is null || IsWhole(n.Places)) && (n.With is null || n.With.Values.All(x => x is not null))));

    private static IEnumerable<string> Names(List<LayoutNode> shown) => shown.SelectMany(n => (n.Places?.Values.SelectMany(Names) ?? []).Prepend(n.Component));

    /// <summary>The one component of a project. One that isn't there, or was built for another version of spaice, is told of in its place.</summary>
    private static Type? Load(string component)
    {
        try { return Assembly.Load("spaice.dev." + component).GetTypes().SingleOrDefault(t => !t.IsAbstract && t.IsSubclassOf(typeof(SpaiceComponent))); }
        catch (Exception e) when (e is IOException or BadImageFormatException or ReflectionTypeLoadException or InvalidOperationException) { return null; }
    }
}
