using System.Reflection;
using System.Text.Json;

namespace spaice.dev.App.Frame;

/// <summary>A component in the layout, with what shows in its own places.</summary>
/// <param name="Component">Its project's name after "spaice.dev.": "Features.Menu".</param>
/// <param name="Places">What shows in its own places here; null for what says itself that it does.</param>
/// <param name="With">What is told to it here, for one that shows in more than one place and differs between them.</param>
/// <param name="At">Where it comes in the place: the lowest first.</param>
public sealed record LayoutNode(string Component, Dictionary<string, List<LayoutNode>>? Places = null, Dictionary<string, string>? With = null, int At = 0)
{
    public static readonly IReadOnlyDictionary<string, string> Nothing = new Dictionary<string, string>();

    public static readonly IReadOnlyDictionary<string, List<LayoutNode>> None = new Dictionary<string, List<LayoutNode>>();
}

/// <summary>
/// Which features there are, and which of their components shows where. Each says so itself, in the layout.json in its
/// folder: a place is one of the window's, such as "features", or one of another component's, such as "Features.Blade/tree".
/// So there is no list of them. A file layout.json beside the program says otherwise for the places it names; an empty list
/// leaves a place empty, which is how a faulty component is taken out.
/// </summary>
public sealed class Layout
{
    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web) { ReadCommentHandling = JsonCommentHandling.Skip, AllowTrailingCommas = true, RespectNullableAnnotations = true, RespectRequiredConstructorParameters = true };

    private readonly Dictionary<string, List<LayoutNode>> _places = [];
    private readonly Dictionary<string, Dictionary<string, List<LayoutNode>>> _within = [];
    private readonly Dictionary<string, Type> _types = [];

    /// <param name="own">The user's own layout, over what the features say.</param>
    /// <param name="without">Features that count as missing, for a test.</param>
    /// <param name="instead">What shows instead of some, for a test.</param>
    public Layout(string? own = null, IReadOnlyCollection<string>? without = null, IReadOnlyDictionary<string, Type>? instead = null)
    {
        var there = There(without ?? [], out var unusable);
        Features = there.ToDictionary(f => f.Name, f => f.Assembly);
        foreach (var f in there)
        {
            if (instead?.GetValueOrDefault(f.Name) is { } other) _types[f.Name] = other;
            else if (f.Page is not null) _types[f.Name] = f.Page;
            foreach (var (place, shown) in f.Shows) _places[place] = [.. _places.GetValueOrDefault(place, []).Concat(shown).OrderBy(n => n.At)];
        }
        if (unusable.Count > 0) Problem = $"{string.Join(", ", unusable)} can't be used: for another version of spaice, or damaged. A file for it in the folder “components” beside spaice is the likely cause: take it away and open spaice again.";
        try
        {
            if (own is not null)
                foreach (var (place, shown) in Read(own)) _places[place] = shown;
        }
        catch (JsonException e) { Problem = $"The file layout.json beside spaice can't be read, so the usual layout is shown: {e.Message}"; }
        foreach (var (place, shown) in _places)
            if (place.Split('/') is [var component, var name]) (_within.TryGetValue(component, out var all) ? all : _within[component] = [])[name] = shown;
    }

    /// <summary>The layout as it is on this computer.</summary>
    public static Layout Here()
    {
        var file = Path.Combine(AppContext.BaseDirectory, "layout.json");
        return new Layout(File.Exists(file) ? File.ReadAllText(file) : null);
    }

    /// <summary>What is wrong with the user's own layout or a feature's file, or null.</summary>
    public string? Problem { get; }

    /// <summary>The features that are there, by name, whether they show anything or only work for others.</summary>
    public IReadOnlyDictionary<string, Assembly> Features { get; }

    /// <summary>The components that are there, by name.</summary>
    public IReadOnlyDictionary<string, Type> Components => _types;

    /// <summary>What shows in a place of the window.</summary>
    public IReadOnlyList<LayoutNode> Of(string place) => _places.GetValueOrDefault(place, []);

    /// <summary>What shows in a component's own places.</summary>
    public IReadOnlyDictionary<string, List<LayoutNode>> Within(string component) => _within.GetValueOrDefault(component) ?? LayoutNode.None;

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

    /// <summary>A feature as its file has it.</summary>
    /// <param name="Page">What it shows, if anything.</param>
    /// <param name="Uses">The features it relies on.</param>
    private sealed record Feature(string Name, Assembly Assembly, Type? Page, IReadOnlyList<string> Uses, IReadOnlyDictionary<string, List<LayoutNode>> Shows);

    /// <summary>Every feature with a file; null for one that can't be used. They are read once.</summary>
    private static readonly Lazy<Dictionary<string, Feature?>> All = new(() => ComponentFiles.Names.Select(n => (Name: n, Feature: ReadFeature(n))).ToDictionary(x => x.Name, x => x.Feature));

    /// <summary>The features that are there: without one, those that rely on it aren't either.</summary>
    private static List<Feature> There(IReadOnlyCollection<string> without, out List<string> unusable)
    {
        unusable = All.Value.Where(f => f.Value is null).Select(f => f.Key).Order(StringComparer.Ordinal).ToList();
        var there = All.Value.Values.OfType<Feature>().Where(f => !without.Contains(f.Name)).OrderBy(f => f.Name, StringComparer.Ordinal).ToList();
        for (var left = there.Count + 1; left != there.Count;)
        {
            left = there.Count;
            var names = there.Select(f => f.Name).ToHashSet(StringComparer.Ordinal);
            there.RemoveAll(f => !f.Uses.All(names.Contains));
        }
        return there;
    }

    private static Feature? ReadFeature(string name)
    {
        try
        {
            if (ComponentFiles.Load(name) is not { } file) return null;
            using var said = file.GetManifestResourceStream("layout.json");
            var uses = file.GetReferencedAssemblies().Select(a => ComponentFiles.NameOf(a.Name!)).OfType<string>().ToList();
            // Without one that it relies on it can't be read, which is no fault of its own.
            if (!uses.All(ComponentFiles.Names.Contains)) return new(name, file, null, uses, LayoutNode.None);
            return new(name, file, file.GetTypes().SingleOrDefault(t => !t.IsAbstract && t.IsSubclassOf(typeof(SpaiceComponent))),
                uses, said is null ? LayoutNode.None : Read(new StreamReader(said).ReadToEnd()));
        }
        // One made for another version looks for what isn't there any more.
        catch (Exception e) when (e is ReflectionTypeLoadException or TypeLoadException or FileNotFoundException or InvalidOperationException or JsonException) { return null; }
    }
}
