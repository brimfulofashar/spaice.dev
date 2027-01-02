using System.Text;
using VersionControl.Syntax;

namespace VersionControl.Resolve;

/// <summary>What a unit is to other code (CodeGraph).</summary>
/// <param name="Key">Which unit it is, in its file.</param>
/// <param name="All">Stands for all of its tokens.</param>
/// <param name="Face">Stands for those that others can learn something from.</param>
/// <param name="Teaches">Its code gives types to things that declare none.</param>
internal readonly record struct Shown(ulong Key, ulong All, ulong Face, bool Teaches);

// What of a file is of concern to others.
internal sealed partial class Project
{
    /// <summary>By family: the names that code has to say to teach a type to anything; null when all code may.</summary>
    private Dictionary<string, HashSet<string>?> _open = new(StringComparer.Ordinal);
    private Dictionary<CodeFile, HashSet<string>> _besides = new();
    private Func<CodeFile, ParsedUnit, bool>? _teaches;
    private Dictionary<string, CodeFile>? _codeByPath;

    internal HashSet<string> SkippedPaths => _skippedPaths ??= Skipped.ToHashSet(StringComparer.Ordinal);
    private HashSet<string>? _skippedPaths;

    /// <summary>Set once it is whole: files are read side by side, and another may ask meanwhile.</summary>
    internal CodeFile? CodeAt(string path) => (_codeByPath ??= _files.DistinctBy(f => f.Path).ToDictionary(f => f.Path, StringComparer.Ordinal)).GetValueOrDefault(path);

    /// <summary>The code in a file: for a page, each language of it.</summary>
    internal IEnumerable<CodeFile> CodeIn(string path) => (_codeIn ??= _files.ToLookup(f => f.Path, StringComparer.Ordinal))[path];
    private ILookup<string, CodeFile>? _codeIn;

    internal ILookup<ParsedUnit, Symbol> Inside() => Symbols.ToLookup(s => s.Unit);

    /// <summary>Which code teaches types, in a few characters. As long as it is the same, code that did not teach any still does not.</summary>
    internal string TeachersSaid
    {
        get
        {
            var sb = new StringBuilder();
            foreach (var (family, names) in _open.OrderBy(o => o.Key, StringComparer.Ordinal)) sb.Append(family).Append(names == null ? " *" : " " + string.Join(' ', names.Order(StringComparer.Ordinal))).Append('\n');
            foreach (var (f, names) in _besides.OrderBy(b => b.Key.Path, StringComparer.Ordinal)) sb.Append(f.Path).Append(' ').AppendJoin(' ', names.Order(StringComparer.Ordinal)).Append('\n');
            if (_sourced is { } shell) sb.Append("sourced ").AppendJoin(' ', shell.Files.Concat(shell.Exported).Append(shell.Any ? "$" : "-").Order(StringComparer.Ordinal)).Append(" *\n");
            return sb.ToString();
        }
    }

    /// <summary>
    /// Whether anything is known of what others see of it: not where all code may teach, nor for pages, components and what
    /// belongs to them. Languages that see each other's names go together.
    /// </summary>
    internal bool CanBeSlim(CodeFile f)
        => f.Page == null && f.Home == null && f.Parsed.Markup == null && f.TemplateAt == int.MaxValue && f.Tags.Count == 0 && IsTold(f.Rules.Family)
           && (FamilyOf(f).Platform is not { } platform || _families.All(o => o.Value.Platform != platform || IsTold(o.Key)));

    private bool IsTold(string family) => !_open.TryGetValue(family, out var names) || names != null;

    /// <summary>Types were given to something that is not among the symbols, such as the member of an object made on the spot.</summary>
    internal bool LearnsElsewhere(Func<Symbol, bool> known)
    {
        bool Learned(Symbol s, int depth) => !known(s) && (s.Observed != null || s.Parameters?.Any(p => p.Observed != null) == true) || depth < 6 && s.Members?.Values.Any(m => m.Any(x => !known(x) && Learned(x, depth + 1))) == true;
        return _files.Where(CanBeSlim).Any(f => f.Made.Values.Concat(f.Stores.Values).Concat(f.Small.Values).Concat(f.Mixins.Values).Any(s => Learned(s, 0)));
    }

    internal bool KeepsLearned(Symbol s) => IsTold(s.Code.Rules.Family);

    /// <summary>
    /// The first token of the part of a unit that nobody else can see into, and the one after the last; the whole unit is to be
    /// seen when this is null.
    /// </summary>
    private (int From, int To)? Body(CodeFile f, ParsedUnit unit, List<(int Start, int End)> ranges, ILookup<ParsedUnit, Symbol> inside)
    {
        if (ranges.Count != 1 || unit.Children.Count > 0 || !f.SymbolOf.TryGetValue(unit, out var s) || s.Unit != unit || s.Role != Role.Callable || Face(s, inside) == null) return null;
        var (start, end) = ranges[0];
        var t = f.T;
        var i = s.BodyAt;
        if (i < start) return null;
        while (i < end && !(t[i].Kind != TokKind.String && t[i].Text is "{" or "=>" or "=")) i = t[i].Match > i ? t[i].Match + 1 : i + 1;
        if (i >= end) return null;
        (int From, int To) body;
        if (t[i].Text == "{")
        {
            if (t[i].Match <= i || t[i].Match >= end) return null;
            body = (i + 1, t[i].Match);
        }
        else
        {
            body = (i + 1, t[end - 1].Is(";") ? end - 1 : end);
        }
        if (body.To <= body.From) return null;
        // Things that count for the file, or have a name of their own, may be written in a body as well.
        bool Within(int at) => at >= body.From && at < body.To;
        if (f.Made.Keys.Any(Within) || f.Stores.Keys.Any(Within) || f.Small.Keys.Any(Within) || f.Elements.Keys.Any(Within) || f.ImportSpans.Any(x => Within(x.Key) || Within(x.Value)) || f.ImportUses.Any(x => Within(x.At)) || f.Extends.Any(x => Within(x.At))) return null;
        return body;
    }

    /// <summary>The tokens that are in no part of a unit that others can see. Code that teaches types is there as a whole, to teach them again.</summary>
    internal bool[] Hidden(CodeFile f, ILookup<ParsedUnit, Symbol> inside)
    {
        var hidden = new bool[f.T.Length];
        foreach (var (unit, ranges) in f.Ranges)
            if (!_teaches!(f, unit) && Body(f, unit, ranges, inside) is var (from, to)) Array.Fill(hidden, true, from, to - from);
        // A bracket and its partner go together.
        for (var i = 0; i < hidden.Length; i++) if (f.T[i].Match is >= 0 and var m && hidden[i] != hidden[m]) hidden[i] = hidden[m] = false;
        return hidden;
    }

    internal Shown[] Shows(CodeFile f, ILookup<ParsedUnit, Symbol> inside)
    {
        var shown = new Shown[f.Ranges.Count];
        var k = 0;
        foreach (var (unit, ranges) in f.Ranges)
        {
            var body = Body(f, unit, ranges, inside);
            ulong all = 14695981039346656037, face = all;
            foreach (var (start, end) in ranges)
                for (var i = start; i < end && i < f.T.Length; i++)
                {
                    var t = f.T[i];
                    all = Mixed(all, t);
                    if (body is not var (from, to) || i < from || i >= to) face = Mixed(face, t);
                }
            // What is read from the lines and not from the tokens.
            if (k == 0) { var told = Remarks(f); (all, face) = ((all ^ told) * 1099511628211, (face ^ told) * 1099511628211); }
            shown[k++] = new Shown(KeyOf(unit), all, face, _teaches!(f, unit));
        }
        return shown;
    }

    private static ulong KeyOf(ParsedUnit? unit)
    {
        var m = new Mix();
        for (; unit != null; unit = unit.Parent) { m.Add(unit.Kind); m.Add(unit.Name); m.Add(unit.Ordinal); }
        return m.Value;
    }

    /// <summary>Types in comments, and lines that take in another file.</summary>
    private static ulong Remarks(CodeFile f)
    {
        ulong hash = 14695981039346656037;
        var many = f.Rules.DocTypes || f.Rules.Include.Count > 0;
        if (!many && !SaysTypes(f.Parsed)) return hash;
        foreach (var line in f.Parsed.Lines)
        {
            var text = line.Trim();
            if (!many && !text.Contains('@')) continue;
            if (text.Length > 0 && (text[0] is '#' or '*' or '/' or '-' or ';' or '%' || text.Contains('@') || text.Contains(':') && text.Contains("\"\"\"", StringComparison.Ordinal)))
                foreach (var c in text) hash = (hash ^ c) * 1099511628211;
        }
        return hash;
    }

    /// <summary>Some comment in it may say a type: @param {Order} order.</summary>
    internal static bool SaysTypes(ParsedFile p) => p.SaysTypes ?? p.Lines.Any(l => l.Contains('@') && DocTag().IsMatch(l));

    private static ulong Mixed(ulong hash, in Tok t)
    {
        const ulong prime = 1099511628211;
        foreach (var c in t.Text) hash = (hash ^ c) * prime;
        return (hash ^ (uint)((int)t.Kind | (t.NewLine ? 8 : 0) | (t.Adjacent ? 16 : 0) | (t.Var ? 32 : 0) | (t.Reserved ? 64 : 0) | (t.Hole ? 128 : 0) | 1 << 20)) * prime;
    }
}
