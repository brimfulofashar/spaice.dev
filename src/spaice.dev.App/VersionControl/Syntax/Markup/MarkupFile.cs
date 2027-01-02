namespace VersionControl.Syntax.Markup;

/// <summary>How a piece of embedded code is to be read.</summary>
internal enum PieceKind
{
    /// <summary>Statements or an expression, or a part of them: "foreach (var o in Orders) {" up to where markup starts.</summary>
    Code,

    /// <summary>Added between pieces, so that they read as the code the page is compiled to.</summary>
    Glue,

    /// <summary>What @code { … } holds: members of the component. Where there is markup in it, this is what comes before; the rest follows as in the page.</summary>
    Members,

    /// <summary>A member written as a directive: "Order Model", "IStore Store".</summary>
    Field,

    /// <summary>A type the component builds on: @inherits, @implements.</summary>
    Base,

    /// <summary>@typeparam T</summary>
    TypeParameter,

    /// <summary>The name of a component's parameter.</summary>
    Parameter,

    /// <summary>The value of a component's parameter, written without '@': code, unless the parameter is a string.</summary>
    Maybe,

    /// <summary>What a &lt;script&gt; or &lt;style&gt; holds: a file of its own, but for where it stands.</summary>
    Whole,
}

/// <summary>A piece of code in a markup file.</summary>
/// <param name="Start">Where its text stands in the file; for glue, where it is put.</param>
internal sealed record Piece(string Language, PieceKind Kind, int Start, string Text)
{
    /// <summary>For a Parameter or a Maybe: the component and its parameter.</summary>
    public string? Component { get; init; }
    public string? Parameter { get; init; }

    /// <summary>The @code { … } it is in, counted from 1; 0 when it is in none.</summary>
    public int Block { get; init; }
}

/// <param name="Start">Offset of the value, or of the name when there is none.</param>
/// <param name="HasCode">Part of the value is only known when the page runs.</param>
internal sealed record MarkupAttribute(string Name, string Value, int Start, bool HasCode);

internal sealed class MarkupElement
{
    public string Tag = "";
    public int Start, End;
    public readonly List<MarkupAttribute> Attributes = new();

    public MarkupAttribute? this[string name] => Attributes.FirstOrDefault(a => a.Name.Equals(name, StringComparison.OrdinalIgnoreCase));
}

/// <summary>An HTML or Razor file taken apart.</summary>
internal sealed class MarkupFile
{
    public readonly List<MarkupElement> Elements = new();
    public readonly List<Piece> Pieces = new();

    /// <summary>Razor directives that are not code: page, layout, namespace.</summary>
    public readonly List<(string Name, string Value, int Start)> Directives = new();

    /// <summary>What each @code { … } holds, with spaces for the markup in it: where it starts, and its text.</summary>
    public readonly List<(int Start, string Text)> Members = new();

    /// <summary>It has a &lt;head&gt; or &lt;body&gt;: a page by itself, not a part of one.</summary>
    public bool IsPage => Elements.Any(e => e.Tag.ToLowerInvariant() is "head" or "body" or "html");

    /// <summary>Offset of each line, to say where something stands.</summary>
    public int[] LineStarts = { 0 };

    public int LineOf(int offset)
    {
        var i = Array.BinarySearch(LineStarts, offset);
        return i >= 0 ? i : ~i - 1;
    }
}
