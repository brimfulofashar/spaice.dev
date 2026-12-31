using VersionControl.Syntax;

namespace VersionControl.Resolve;

/// <summary>
/// SQL: a column is found through the tables a statement reads. FROM payment p JOIN customer USING (customer_id)
/// makes p.amount the column of payment, and a bare first_name the one of whichever table has it.
/// </summary>
internal sealed partial class Walker
{
    /// <summary>One table a statement reads, by the name it goes by there. Table is null for a subquery or anything else whose columns are not known.</summary>
    private readonly record struct Source(string Name, Symbol? Table);

    private readonly Stack<List<Source>> _sources = new();

    private static readonly HashSet<string> Queries = new("select with insert update delete begin declare merge".Split(' '), StringComparer.OrdinalIgnoreCase);
    private static readonly HashSet<string> SetWords = new("union intersect except".Split(' '), StringComparer.OrdinalIgnoreCase);
    private static readonly HashSet<string> BeforeValues = new("select by where and or not distinct all set then else when case having between like in is limit offset return values returning if elsif while end loop key unique using".Split(' '), StringComparer.OrdinalIgnoreCase);

    private bool Says(int i, string word) => _t[i].Kind == TokKind.Word && _t[i].Text.Equals(word, StringComparison.OrdinalIgnoreCase);

    /// <summary>Statements one after another; each sees the tables it names itself, and those around it.</summary>
    private void SqlBlock(int i, int end)
    {
        while (i < end)
        {
            var stop = i;
            while (stop < end && _t[stop].Kind != TokKind.End && !(stop > i && _t[stop].Kind == TokKind.Word && SetWords.Contains(_t[stop].Text))) stop = _t[stop].Match > stop ? _t[stop].Match + 1 : stop + 1;
            stop = Math.Min(stop, end);
            _sources.Push(ReadSources(i, stop, false));
            Block(i, stop);
            _sources.Pop();
            i = stop + 1;
        }
    }

    private List<Source> ReadSources(int i, int end, bool inFrom)
    {
        var list = new List<Source>();
        var indexed = Unit.Kind is "index" or "trigger";
        for (var k = i; k < end; k = _t[k].Match > k ? _t[k].Match + 1 : k + 1)
        {
            if (!(inFrom && k == i))
            {
                if (_t[k].Kind != TokKind.Word) continue;
                var from = Says(k, "from") && !(k > i && Says(k - 1, "distinct"));
                if (!from && !Says(k, "join") && !Says(k, "update") && !Says(k, "into") && !(indexed && Says(k, "on")) && !Says(k, "using")) continue;
                if (Says(k, "using") && !(k + 1 < end && _t[k + 1].Name)) continue; // USING (customer_id)
                inFrom = from;
                k++;
            }
            while (k < end)
            {
                while (k < end && (Says(k, "only") || Says(k, "lateral") || Says(k, "table"))) k++;
                if (k >= end) break;
                Symbol? table = null;
                string? name = null;
                if (_t[k].Is("(") && _t[k].Match > k)
                {
                    var close = Math.Min(_t[k].Match, end);
                    if (!(k + 1 < close && Queries.Contains(_t[k + 1].Text))) list.AddRange(ReadSources(k + 1, close, true));
                    k = close + 1;
                }
                else if (_t[k].Kind == TokKind.Word && !_t[k].Reserved)
                {
                    name = _t[k].Text;
                    var ns = "";
                    for (k++; k + 1 < end && _t[k].Is(".") && _t[k + 1].Kind == TokKind.Word; k += 2) { ns = name; name = _t[k + 1].Text; }
                    if (k < end && _t[k].Is("(") && _t[k].Match > k && !Says(k - 1, "into") && inFrom) k = _t[k].Match + 1;
                    else table = Project.TableNamed(File, name, ns);
                }
                else break;
                if (k < end && Says(k, "as")) k++;
                if (k < end && _t[k].Name) { name = _t[k].Text; k++; }
                if (name != null) list.Add(new Source(name, table));
                if (inFrom && k < end && _t[k].Is(",")) { k++; continue; }
                break;
            }
            inFrom = false;
            k--;
        }
        return list;
    }

    /// <summary>A name in SQL: what stands for a table, one of its columns, or something of the schema. Null when it is read like any other name.</summary>
    private int? SqlName(int i, int end, out Ty? type)
    {
        type = null;
        var word = _t[i].Text;
        var dotted = At(i + 1, end, ".");
        if (dotted)
        {
            foreach (var level in _sources)
                foreach (var s in level)
                    if (_r.Comparer.Equals(s.Name, word))
                    {
                        type = s.Table != null ? Ty.Is(s.Table) : Ty.Outside;
                        return Postfix(i + 1, end, ref type, null, true);
                    }
            if (i + 2 < end && _t[i + 2].Kind == TokKind.Word && Project.InSchema(File, word, _t[i + 2].Text) is { } inside && (inside.Named.Count > 0 || inside.Schema.Count > 0))
            {
                foreach (var s in inside.Schema) Use(s, _t[i].Line, true, "named in full", i);
                if (inside.Named.Count == 0) { type = Ty.Outside; return i + 3; }
                if (inside.Named is [{ Role: Role.Type } only] && At(i + 3, end, "(") && i > 0 && (Says(i - 1, "into") || Says(i - 1, "references") || Says(i - 1, "on")) && Close(i + 3, end) is > 0 and var close)
                {
                    Use(only, _t[i + 2].Line, true, "named in full", i + 2);
                    return Columns(i + 3, close, only);
                }
                return Postfix(i + 3, end, ref type, inside.Named.Select(s => (s, (Ty?)null)).ToList(), true, i + 2, true, "named in full");
            }
            return null;
        }
        if (At(i + 1, end, "("))
        {
            // INSERT INTO orders (total), REFERENCES orders (id), ON orders (total): the table's own columns
            if (i > 0 && _t[i - 1].Kind == TokKind.Word && (Says(i - 1, "into") || Says(i - 1, "references") || Says(i - 1, "on")) && Close(i + 1, end) is > 0 and var close && Project.TableNamed(File, word, "") is { } table)
            {
                Use(table, _t[i].Line, true, "named in the schema", i);
                return Columns(i + 1, close, table);
            }
            return null;
        }
        var prev = i > 0 && !(_t[i].NewLine && _t[i - 1].Kind == TokKind.End) ? _t[i - 1] : default;
        var follows = prev.Text != null && prev.Kind == TokKind.Word;
        if (follows && (prev.Name || Says(i - 1, "as")) && _sources.Count > 0 && _sources.Peek().Any(s => _r.Comparer.Equals(s.Name, word) && (s.Table == null || !_r.Comparer.Equals(s.Table.Name, word)))) return i + 1; // FROM payment p: the alias itself
        if (follows && prev.Name && Unit.Kind == "table" || follows && Says(i - 1, "as") && InCast(i - 1))
        {
            // total money: a column's type, even if a column is called that too
            if (Project.Lookup(File, Unit, null, word, true) is not { Outside: false, Symbols.Count: > 0 } kind) return i + 1;
            foreach (var s in kind.Symbols) Use(s, _t[i].Line, kind.Sure, kind.Why, i);
            return i + 1;
        }
        if (follows && Says(i - 1, "as") && Unit.Kind is "view" or "materialized view" or "function" or "procedure" && _sources.Count > 0 && _sources.Peek().Count > 0) return i + 1; // SELECT … AS total
        foreach (var level in _sources)
        {
            var hits = level.Where(s => s.Table?.Members != null && s.Table.Members.ContainsKey(word)).Select(s => s.Table!).Distinct().ToList();
            if (hits.Count == 0) continue;
            var sure = level.All(s => s.Table != null) && !_vars.ContainsKey(word);
            foreach (var t in hits) foreach (var m in t.Members![word]) Use(m, _t[i].Line, sure, "a column of a table it reads", i);
            type = Ty.Outside;
            return i + 1;
        }
        if (i == 0 || _t[i].NewLine && _t[i - 1].Kind == TokKind.End) return null;
        var before = _t[i - 1];
        var named = before.Kind == TokKind.Word && !BeforeValues.Contains(before.Text) || before.Is(":") || before.Is("::") || before.Is(".") || before.Is(",") && _sources.Any(l => l.Any(s => _r.Comparer.Equals(s.Name, word) || s.Table != null && _r.Comparer.Equals(s.Table.Name, word)));
        if (named) return null;
        type = Ty.Outside;
        return i + 1;
    }

    /// <summary>CAST ( … AS here: a type, where any other AS gives a name.</summary>
    private bool InCast(int i)
    {
        for (var k = i - 1; k > 0; k--)
        {
            if (_t[k].Kind == TokKind.Close && _t[k].Match >= 0) { k = _t[k].Match; continue; }
            if (_t[k].Kind == TokKind.Open) return Says(k - 1, "cast") || Says(k - 1, "try_cast");
            if (_t[k].Kind == TokKind.End) return false;
        }
        return false;
    }

    private int Columns(int open, int close, Symbol table)
    {
        for (var k = open + 1; k < close; k++)
            if (_t[k].Kind == TokKind.Word && _t[k - 1].Text is "(" or "," && table.Members != null && table.Members.TryGetValue(_t[k].Text, out var ms)) foreach (var m in ms) Use(m, _t[k].Line, true, "a column of a table it reads", k);
            else if (_t[k].Kind == TokKind.Word && At(k + 1, close, "(")) { _sources.Push(new List<Source> { new(table.Name, table) }); k = Math.Max(k, Expression(k, close, out _) - 1); _sources.Pop(); }
        return close + 1;
    }
}
