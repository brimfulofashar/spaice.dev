using System.Text;
using VersionControl.Text;

namespace VersionControl.Syntax;

/// <summary>A declaration found in a file: a whole-line span that becomes a versioned unit.</summary>
public sealed class ParsedUnit
{
    public string TempId { get; init; } = "";
    public string Kind { get; init; } = "";
    public string Name { get; init; } = "";
    public int StartLine { get; set; }
    public int EndLine { get; set; }
    public ParsedUnit? Parent { get; set; }
    public List<ParsedUnit> Children { get; } = new();

    /// <summary>The language it is written in, when that is not the file's: a function in a page's &lt;script&gt;.</summary>
    public string? Language { get; set; }

    /// <summary>Position among siblings with the same kind and name (overloads).</summary>
    public int Ordinal { get; set; }

    public string Key => $"{Kind}:{Name}#{Ordinal}";

    public IEnumerable<ParsedUnit> SelfAndDescendants()
    {
        yield return this;
        foreach (var c in Children)
        foreach (var d in c.SelfAndDescendants())
            yield return d;
    }
}

/// <param name="Language">In a page: the language of the code it stands in.</param>
public readonly record struct IdentifierToken(int Line, int ByteColumn, int ByteLength, string Text, string? Language = null);

/// <summary>A file split into a unit tree. Files without a grammar are a single root unit.</summary>
public sealed class ParsedFile
{
    public string Path { get; init; } = "";
    public Language? Language { get; init; }
    public List<string> Lines { get => _lines ??= ReadLines?.Invoke() ?? new(); init => _lines = value; }
    private List<string>? _lines;

    /// <summary>Reads them when somebody asks: few do, once the units and tokens are known.</summary>
    internal Func<List<string>>? ReadLines { get; init; }

    /// <summary>How many lines it has, also when they were not read (CodeGraph).</summary>
    public int Length => LineCount ?? Lines.Count;
    internal int? LineCount { get; init; }

    /// <summary>Whether a comment in it may say a type, if that is known.</summary>
    internal bool? SaysTypes { get; init; }
    public ParsedUnit Root { get; init; } = null!;
    public List<IdentifierToken> Identifiers { get; init; } = new();
    public bool HasSyntaxErrors { get; init; }

    /// <summary>Its tokens as the resolver reads them, when they are known already (CodeCache).</summary>
    internal Resolve.Tok[]? Tokens { get; init; }

    /// <summary>For HTML and Razor: its elements and the code in them.</summary>
    internal Markup.MarkupFile? Markup { get; init; }

    /// <summary>
    /// The unit's own text: its lines with each child span replaced by a marker line.
    /// <paramref name="idOf"/> maps a parsed unit to the persistent unit id used in markers.
    /// </summary>
    public string OwnText(ParsedUnit unit, Func<ParsedUnit, string> idOf)
    {
        var sb = new StringBuilder();
        var line = unit.StartLine;
        foreach (var child in unit.Children.OrderBy(c => c.StartLine))
        {
            for (; line < child.StartLine; line++) sb.Append(Lines[line]);
            sb.Append(Markers.Line(idOf(child)));
            line = child.EndLine + 1;
        }
        for (; line <= unit.EndLine && line < Lines.Count; line++) sb.Append(Lines[line]);
        return sb.ToString();
    }

    /// <summary>Identifier names used in the unit's own lines (not in its children).</summary>
    public HashSet<string> OwnIdentifiers(ParsedUnit unit)
    {
        var own = new HashSet<string>(StringComparer.Ordinal);
        foreach (var id in Identifiers)
        {
            if (id.Line < unit.StartLine || id.Line > unit.EndLine) continue;
            if (unit.Children.Any(c => id.Line >= c.StartLine && id.Line <= c.EndLine)) continue;
            own.Add(id.Text);
        }
        return own;
    }
}

/// <summary>Splits a file into units using its language's EBNF outline grammar.</summary>
public static class UnitExtractor
{
    public static ParsedFile Parse(string path, string text, LanguageRegistry registry)
        => Parse(path, text, registry.ForPath(path));

    public static ParsedFile Parse(string path, string text, Language? lang)
    {
        if (lang is { Template: not null }) return Markup.MarkupOutline.Parse(path, text, lang);
        var minified = lang is { HasGrammar: true } && IsMinified(text, lang);
        if (lang != null && lang.HasGrammar && !minified)
            return Grammar.GrammarOutline.Parse(path, text, lang, lang.Grammar);

        // Unknown language, or nothing to tell apart by lines: the whole file is one text unit.
        var lines = Lines.Split(text);
        var root = new ParsedUnit { TempId = "root", Kind = "file", Name = path, StartLine = 0, EndLine = lines.Count - 1 };
        return minified ? new ParsedFile { Path = path, Language = lang, Lines = lines, Root = root, Tokens = Array.Empty<Resolve.Tok>() }
            : new ParsedFile { Path = path, Lines = lines, Root = root };
    }

    /// <summary>Written by a tool in a few very long lines: more than &lt;?minified 300?&gt; characters in one, on average.</summary>
    private static bool IsMinified(string text, Language lang)
    {
        if (text.Length < 20_000 || lang.Grammar.Source.Setting("minified") is not { } most) return false;
        var lines = 1;
        foreach (var c in text) if (c == '\n') lines++;
        return text.Length / lines > int.Parse(most, System.Globalization.CultureInfo.InvariantCulture);
    }
}
