using System.Text;
using VersionControl.Text;

namespace VersionControl.Syntax.Markup;

/// <summary>Splits an HTML or Razor file into units: those of the code embedded in it.</summary>
public static class MarkupOutline
{
    /// <summary>What a page is taken apart into, one line for each piece of code (cg outline --tokens).</summary>
    public static IEnumerable<string> Describe(string path, string text, Language language)
    {
        var file = Parse(path, text, language).Markup!;
        foreach (var d in file.Directives) yield return $"{file.LineOf(d.Start) + 1}: @{d.Name} {d.Value}";
        foreach (var p in file.Pieces) yield return $"{file.LineOf(p.Start) + 1}: {p.Language} {p.Kind.ToString().ToLowerInvariant()}  {p.Text.ReplaceLineEndings("\u21b5")}";
    }

    public static ParsedFile Parse(string path, string text, Language language)
    {
        var kind = language.Template!;
        var component = path.EndsWith(".razor", StringComparison.OrdinalIgnoreCase);
        Language? Embedded(string what) => language.Embedded.GetValueOrDefault(what);
        var file = kind == "vue" ? TemplateReader.ReadVue(text, Embedded("script")?.Name ?? "", Embedded("typed")?.Name ?? "", Embedded("style")?.Name ?? "")
            : MarkupReader.Read(text, kind == "razor", component, Embedded("script")?.Name ?? "", Embedded("style")?.Name ?? "", Embedded("code")?.Name ?? "");
        if (kind == "html" && Embedded("typed") is { } typed && TemplateReader.IsAngular(path, text)) file.Pieces.AddRange(TemplateReader.ReadAngular(text, 0, text.Length, typed.Name).Pieces);

        var lines = Lines.Split(text);
        var root = new ParsedUnit { TempId = "root", Kind = "file", Name = path, StartLine = 0, EndLine = lines.Count - 1 };
        var identifiers = new List<IdentifierToken>();
        var byName = language.Embedded.Values.Distinct().ToDictionary(l => l.Name, StringComparer.Ordinal);
        // Of the members the text without the markup in it, which is no code.
        var parts = file.Pieces.Where(p => p.Kind == PieceKind.Whole).Concat(Embedded("code") is { } code ? file.Members.Select(m => new Piece(code.Name, PieceKind.Members, m.Start, m.Text)) : []);
        foreach (var p in parts.Where(p => p.Text.Length > 0).OrderBy(p => p.Start))
        {
            if (!byName.TryGetValue(p.Language, out var inner) || !inner.HasGrammar) continue;
            var first = file.LineOf(p.Start);
            var last = file.LineOf(Math.Min(text.Length, p.Start + p.Text.Length));
            // Members only make sense in a class; it opens on the line of the "@code {".
            var members = p.Kind == PieceKind.Members;
            var parsed = UnitExtractor.Parse(path, members ? "class Component {" + p.Text + "}" : p.Text, inner);
            var units = members ? parsed.Root.Children.FirstOrDefault()?.Children ?? new List<ParsedUnit>() : parsed.Root.Children;
            foreach (var u in units)
            {
                foreach (var d in u.SelfAndDescendants())
                {
                    d.StartLine += first;
                    d.EndLine += first;
                    d.Language = inner.Name;
                }
                // Units are whole lines: what shares one with the tag or brace around it stays part of the file's text.
                if (u.StartLine <= first && p.Start > file.LineStarts[first] || u.EndLine >= last && last < lines.Count - 1 + (text.EndsWith('\n') ? 0 : 1)) continue;
                if (root.Children.Count > 0 && u.StartLine <= root.Children[^1].EndLine) continue;
                u.Parent = root;
                root.Children.Add(u);
            }
        }
        root.Children.Sort((a, b) => a.StartLine.CompareTo(b.StartLine));
        foreach (var group in root.Children.GroupBy(c => (c.Kind, c.Name)))
        {
            var i = 0;
            foreach (var c in group) c.Ordinal = i++;
        }

        // The names in the code, where they stand: renames follow them into the page.
        foreach (var part in file.Pieces.Where(p => p.Kind != PieceKind.Glue).GroupBy(p => p.Language))
        {
            if (!byName.TryGetValue(part.Key, out var inner) || !inner.HasGrammar) continue;
            var blank = new StringBuilder(text.Length);
            foreach (var c in text) blank.Append(c is '\n' or '\r' ? c : ' ');
            foreach (var p in part) for (var i = 0; i < p.Text.Length && p.Start + i < text.Length; i++) if (text[p.Start + i] == p.Text[i]) blank[p.Start + i] = p.Text[i];
            identifiers.AddRange(Grammar.GrammarOutline.IdentifiersOf(blank.ToString(), text, inner.Grammar).Select(i => i with { Language = inner.Name }));
        }
        // </OrderCard> goes by the name of the component as well.
        if (component)
            foreach (System.Text.RegularExpressions.Match m in System.Text.RegularExpressions.Regex.Matches(text, @"</([A-Z]\w*)"))
                identifiers.Add(Grammar.GrammarOutline.IdentifierAt(text, file.LineStarts, m.Groups[1].Index, m.Groups[1].Length) with { Language = Embedded("code")?.Name });

        return new ParsedFile
        {
            Path = path, Language = language, Lines = lines, Root = root, Markup = file,
            Identifiers = identifiers.OrderBy(i => i.Line).ThenBy(i => i.ByteColumn).ToList(),
        };
    }
}
