using System.Text;
using VersionControl.Text;

namespace VersionControl.Syntax.Grammar;

/// <summary>Turns a file into a unit tree with its language's outline grammar.</summary>
public static class GrammarOutline
{
    /// <summary>When set, parsing reports units and skipped code (cg outline --trace).</summary>
    public static Action<string>? Trace { get; set; }

    /// <summary>Time spent lexing and parsing since start (for benchmarks).</summary>
    public static long LexTicks, ParseTicks;
    public static Dictionary<string, long>? Histogram { get => GrammarParser.Histogram; set => GrammarParser.Histogram = value; }
    public static (long Calls, long Computed, long Derive, long RecognizeTicks, long DeriveTicks) Counters
        => (GrammarParser.Calls, GrammarParser.Computed, GrammarParser.DeriveCalls, GrammarParser.RecognizeTicks, GrammarParser.DeriveTicks);

    public static ParsedFile Parse(string path, string text, Language language, OutlineGrammar grammar)
    {
        var lines = Lines.Split(text);
        var t0 = System.Diagnostics.Stopwatch.GetTimestamp();
        var lex = grammar.Lexer.Lex(text);
        var t1 = System.Diagnostics.Stopwatch.GetTimestamp();
        LexTicks += t1 - t0;
        ParsedUnit root = null!;
        var complete = true;
        var unbalanced = false;
        var trace = Trace;
        Exception? failure = null;
        void Run()
        {
            try
            {
                var parser = new GrammarParser(grammar, lex) { Trace = trace };
                root = parser.Parse(path, out complete);
                unbalanced = parser.Unbalanced;
            }
            catch (Exception e) { failure = e; }
        }
        // Recursion follows the nesting of the code; big files get a roomy stack of their own.
        if (lex.Tokens.Count < 20000) Run();
        else
        {
            var thread = new Thread(Run, 256 * 1024 * 1024);
            thread.Start();
            thread.Join();
        }
        ParseTicks += System.Diagnostics.Stopwatch.GetTimestamp() - t1;
        if (failure != null) throw new InvalidOperationException($"{path}: {failure.Message}", failure);

        root.EndLine = lines.Count - 1;
        foreach (var unit in root.SelfAndDescendants())
            foreach (var group in unit.Children.GroupBy(c => (c.Kind, c.Name)))
            {
                var i = 0;
                foreach (var c in group) c.Ordinal = i++;
            }

        var identifiers = IdentifiersOf(lex, text, grammar);

        return new ParsedFile
        {
            Path = path,
            Language = language,
            Lines = lines,
            Root = root,
            Identifiers = identifiers,
            HasSyntaxErrors = !complete || unbalanced,
        };
    }

    private static List<IdentifierToken> IdentifiersOf(LexResult lex, string text, OutlineGrammar grammar)
    {
        var identifiers = new List<IdentifierToken>();
        if (grammar.IdentifierKinds == 0) return identifiers;
        foreach (var t in lex.Tokens)
            if (!t.Virtual && (t.Kinds & grammar.IdentifierKinds) != 0) identifiers.Add(IdentifierAt(text, lex.LineStarts, t.Start, t.End - t.Start));
        return identifiers;
    }

    /// <summary>The identifiers in the code of a page, where <paramref name="code"/> is the page with spaces for all that is not code.</summary>
    internal static List<IdentifierToken> IdentifiersOf(string code, string text, OutlineGrammar grammar) => IdentifiersOf(grammar.Lexer.Lex(code), text, grammar);

    internal static IdentifierToken IdentifierAt(string text, int[] lineStarts, int start, int length)
    {
        var line = Array.BinarySearch(lineStarts, start);
        if (line < 0) line = ~line - 1;
        var word = text.Substring(start, length);
        return new IdentifierToken(line, Encoding.UTF8.GetByteCount(text.AsSpan(lineStarts[line], start - lineStarts[line])), Encoding.UTF8.GetByteCount(word), word);
    }

    /// <summary>The tokens of a file, one per line (cg outline --tokens).</summary>
    public static IEnumerable<string> DescribeTokens(string text, OutlineGrammar grammar)
    {
        var lex = grammar.Lexer.Lex(text);
        foreach (var t in lex.Tokens)
        {
            var kinds = Enumerable.Range(0, grammar.Lexer.KindNames.Count).Where(k => (t.Kinds & (1UL << k)) != 0)
                .Select(k => grammar.Lexer.KindNames[k]).ToList();
            if (t.Literal >= 0) kinds.Add("'" + grammar.Lexer.Literals[t.Literal] + "'");
            var shown = t.Virtual ? "" : text[t.Start..t.End].Replace("\n", "\\n");
            if (shown.Length > 60) shown = shown[..60] + "…";
            yield return $"{lex.LineOf(t.Start) + 1,5}{(t.NewlineBefore ? "*" : " ")} {string.Join(" ", kinds),-28} {shown}";
        }
    }
}
