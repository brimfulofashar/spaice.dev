using System.Reflection;
using System.Text.Json;
using ChangeGraph.Syntax.Grammar;

namespace ChangeGraph.Syntax;

/// <summary>
/// Where grammar files come from: a folder, or the copies built into ChangeGraph.Core.dll (and so
/// into a single-file cg.exe). Paths are relative and use '/', e.g. "csharp/outline.ebnf".
/// </summary>
public abstract class GrammarSource
{
    public abstract string? Read(string relativePath);

    /// <summary>Where a file is, for messages: a full path, or "built-in:csharp/outline.ebnf".</summary>
    public abstract string Describe(string relativePath);

    public bool Has(string relativePath) => Read(relativePath) != null;

    public static GrammarSource Folder(string dir) => new FolderSource(dir);

    public static GrammarSource BuiltIn { get; } = new EmbeddedSource();

    private sealed class FolderSource(string dir) : GrammarSource
    {
        private string Full(string rel) => Path.Combine(dir, rel.Replace('/', Path.DirectorySeparatorChar));
        public override string? Read(string rel) => File.Exists(Full(rel)) ? File.ReadAllText(Full(rel)) : null;
        public override string Describe(string rel) => Full(rel);
    }

    /// <summary>
    /// The grammars folder as embedded resources named "grammars/&lt;path&gt;" (built on Windows the
    /// path has '\\' separators, so names are normalised to '/').
    /// </summary>
    private sealed class EmbeddedSource : GrammarSource
    {
        private static readonly Assembly Assembly = typeof(GrammarSource).Assembly;
        private readonly Lazy<Dictionary<string, string>> _names = new(() =>
            Assembly.GetManifestResourceNames()
                .Select(n => (Name: n, Rel: n.Replace('\\', '/')))
                .Where(x => x.Rel.StartsWith("grammars/", StringComparison.Ordinal))
                .ToDictionary(x => x.Rel["grammars/".Length..], x => x.Name, StringComparer.Ordinal));
        private readonly Dictionary<string, string?> _cache = new(StringComparer.Ordinal);

        public override string? Read(string rel)
        {
            lock (_cache)
            {
                if (_cache.TryGetValue(rel, out var cached)) return cached;
                string? text = null;
                if (_names.Value.TryGetValue(rel, out var name))
                {
                    using var stream = Assembly.GetManifestResourceStream(name)!;
                    using var reader = new StreamReader(stream);
                    text = reader.ReadToEnd();
                }
                return _cache[rel] = text;
            }
        }

        public override string Describe(string rel) => "built-in:" + rel;

        public IEnumerable<string> Files => _names.Value.Keys.OrderBy(k => k, StringComparer.Ordinal);
    }

    /// <summary>Writes the built-in grammars to a folder (to edit them, or add languages).</summary>
    public static int ExportBuiltIn(string dir)
    {
        var source = (EmbeddedSource)BuiltIn;
        var count = 0;
        foreach (var rel in source.Files)
        {
            var path = Path.Combine(dir, rel.Replace('/', Path.DirectorySeparatorChar));
            Directory.CreateDirectory(Path.GetDirectoryName(path)!);
            File.WriteAllText(path, source.Read(rel));
            count++;
        }
        return count;
    }
}

/// <summary>An entry in grammars/languages.json.</summary>
public sealed class LanguageSpec
{
    public string Name { get; set; } = "";
    public List<string> Extensions { get; set; } = new();

    /// <summary>Path of the EBNF outline grammar (default: &lt;name&gt;/outline.ebnf).</summary>
    public string? Grammar { get; set; }
}

/// <summary>A language: its file extensions and the EBNF outline grammar that describes its syntax.</summary>
public sealed class Language
{
    private static readonly JsonSerializerOptions Options = new()
    {
        PropertyNameCaseInsensitive = true,
        ReadCommentHandling = JsonCommentHandling.Skip,
        AllowTrailingCommas = true,
    };

    public LanguageSpec Spec { get; }
    public string Name => Spec.Name;
    private readonly GrammarSource _source;
    private readonly object _gate = new();

    internal Language(LanguageSpec spec, GrammarSource source)
    {
        Spec = spec;
        _source = source;
    }

    private string GrammarFile => (Spec.Grammar ?? $"{Spec.Name}/outline.ebnf").Replace('\\', '/');

    /// <summary>Where the EBNF outline grammar is: a file path, or "built-in:&lt;name&gt;/outline.ebnf".</summary>
    public string GrammarPath => _source.Describe(GrammarFile);

    /// <summary>The grammar's text, or null when the language has none.</summary>
    public string? GrammarText => _source.Read(GrammarFile);

    public bool HasGrammar => _source.Has(GrammarFile);

    private OutlineGrammar? _grammar;

    /// <summary>The compiled outline grammar, loaded on first use.</summary>
    public OutlineGrammar Grammar
    {
        get
        {
            lock (_gate)
                return _grammar ??= OutlineGrammar.Compile(EbnfGrammar.Parse(
                    GrammarText ?? throw new FileNotFoundException("no outline grammar", GrammarPath), Path.GetFileName(GrammarFile)));
        }
    }

    /// <summary>True for kinds whose members are units of their own (namespaces, classes, ...).</summary>
    public bool IsContainer(string kind)
        => HasGrammar && Grammar.IsContainer(kind);

    internal static JsonSerializerOptions JsonOptions => Options;
}

/// <summary>Loads languages from grammars/languages.json.</summary>
public sealed class LanguageRegistry
{
    private readonly Dictionary<string, Language> _byName = new(StringComparer.OrdinalIgnoreCase);
    private readonly Dictionary<string, Language> _byExtension = new(StringComparer.OrdinalIgnoreCase);

    /// <summary>
    /// The grammars in use: the folder named by CG_GRAMMAR_DIR, else a "grammars" folder next to
    /// cg (to customise them: cg grammar export), else the ones built into cg.
    /// </summary>
    public static LanguageRegistry Default { get; } = Load(DefaultSource());

    /// <summary>Where the default grammars come from, for messages.</summary>
    public static string DefaultSourceDescription
        => DefaultSource() is var s && ReferenceEquals(s, GrammarSource.BuiltIn) ? "built into cg" : DefaultSource().Describe("");

    public static GrammarSource DefaultSource()
    {
        var env = Environment.GetEnvironmentVariable("CG_GRAMMAR_DIR");
        if (!string.IsNullOrEmpty(env)) return GrammarSource.Folder(env);
        var beside = Path.Combine(AppContext.BaseDirectory, "grammars");
        if (File.Exists(Path.Combine(beside, "languages.json"))) return GrammarSource.Folder(beside);
        return GrammarSource.BuiltIn;
    }

    public static LanguageRegistry Load(string grammarDir) => Load(GrammarSource.Folder(grammarDir));

    public static LanguageRegistry Load(GrammarSource source)
    {
        var reg = new LanguageRegistry();
        var json = source.Read("languages.json");
        if (json == null) return reg;
        using var doc = JsonDocument.Parse(json,
            new JsonDocumentOptions { CommentHandling = JsonCommentHandling.Skip, AllowTrailingCommas = true });
        foreach (var el in doc.RootElement.GetProperty("languages").EnumerateArray())
        {
            var spec = el.Deserialize<LanguageSpec>(Language.JsonOptions)!;
            var lang = new Language(spec, source);
            reg._byName[spec.Name] = lang;
            foreach (var ext in spec.Extensions) reg._byExtension[ext] = lang;
        }
        return reg;
    }

    public IEnumerable<Language> All => _byName.Values;

    public Language? ByName(string? name)
        => name != null && _byName.TryGetValue(name, out var l) ? l : null;

    public Language? ForPath(string path)
        => _byExtension.TryGetValue(Path.GetExtension(path), out var l) ? l : null;

    /// <summary>True when the language's outline grammar loads and declares some unit.</summary>
    public bool IsAvailable(Language lang)
    {
        try { return lang.HasGrammar && lang.Grammar.UnitKinds.Count > 0; }
        catch (Exception) { return false; }
    }
}
