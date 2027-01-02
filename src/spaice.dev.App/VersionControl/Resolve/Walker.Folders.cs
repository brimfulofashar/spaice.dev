using System.Text.RegularExpressions;
using VersionControl.Syntax;

namespace VersionControl.Resolve;

/// <summary>Files loaded by a name that is made when the code runs: require(`./commands/${name}`), import(path.join(__dirname, 'commands', name)).</summary>
internal sealed partial class Walker
{
    /// <summary>Why a name of such a file is meant.</summary>
    private const string ByName = "loaded by its name";

    [GeneratedRegex(@"\$\{[^}]*\}")]
    private static partial Regex Filled();

    /// <summary>The path written from token i on, with a * for what isn't known. i moves past it.</summary>
    private string PathOf(ref int i, int end, int depth = 0)
    {
        var said = new System.Text.StringBuilder();
        while (i < end)
        {
            var t = _t[i];
            if (t.Kind == TokKind.String)
            {
                said.Append(Filled().Replace(Project.Unquote(t.Text), "*"));
                i++;
                while (i < end && _t[i].Hole && _t[i].Match > i) i = _t[i].Match + 1; // the code in it
            }
            else if (t.Name && t.Text is "path" or "join" or "resolve" && Joins(i, end) is > 0 and var open && Close(open, end) is > 0 and var close)
            {
                var parts = new List<string>();
                foreach (var (a, b) in Project.SplitCommas(_t, open + 1, close)) { var k = a; parts.Add(depth < 4 ? PathOf(ref k, b, depth + 1) : "*"); }
                said.AppendJoin('/', parts);
                i = close + 1;
            }
            else if (t.Is("__dirname")) { said.Append('.'); i++; }
            else
            {
                said.Append(t.Name && (i + 1 >= end || _t[i + 1].Is("+")) && depth < 4 && GivenAs(t.Text) is { } path ? path : "*");
                i++;
                while (i < end && !_t[i].Is("+")) i = _t[i].Match > i ? _t[i].Match + 1 : i + 1;
            }
            if (i >= end || !_t[i].Is("+")) { if (i < end) said.Append('*'); break; }
            i++;
        }
        i = end;
        return Regex.Replace(said.ToString(), @"\*+", "*");

        int Joins(int at, int stop) => At(at + 1, stop, "(") ? at + 1 : _t[at].Is("path") && At(at + 1, stop, ".") && _t[at + 2].Text is "join" or "resolve" && At(at + 3, stop, "(") ? at + 3 : -1;

        // const folder = path.join(__dirname, 'commands')
        string? GivenAs(string name)
        {
            var at = -1;
            for (var k = 1; k + 2 < _t.Length; k++)
                if (_t[k].Is(name) && _t[k + 1].Is("=") && _t[k - 1].Text is "const" or "let" or "var") { if (at >= 0) return null; at = k + 2; }
            if (at < 0) return null;
            var stop = at;
            while (stop < _t.Length && _t[stop].Kind != TokKind.End && (stop == at || !_t[stop].NewLine)) stop = _t[stop].Match > stop ? _t[stop].Match + 1 : stop + 1;
            return PathOf(ref at, stop, depth + 1);
        }
    }

    /// <summary>require('./commands/' + name), import(`./commands/${name}.js`): what the files of the folder give out; null when the folder isn't said.</summary>
    private Ty? Loaded(int open, int close)
    {
        if (_r.Family != "javascript" || open + 1 >= close) return null;
        var i = open + 1;
        return PathOf(ref i, close) is var path && path.Contains('*') ? Project.RequiredFrom(File, path) : null;
    }

    /// <summary>new this.constructor(…), new loaded.default(…): where the class ends that a value holds; -1 when it is a type's name.</summary>
    private int ClassEnd(int i, int end)
    {
        if (_r.Family != "javascript" || !(_r.Self.Contains(_t[i].Text) || _vars.ContainsKey(_t[i].Text)) || !At(i + 1, end, ".")) return -1;
        while (i + 2 < end && _t[i + 1].Is(".") && _t[i + 2].Kind == TokKind.Word) i += 2;
        return i + 1;
    }

    private static bool IsOfClass(Symbol s)
    {
        for (var (k, t) = (s.NameAt - 1, s.Code.T); k > 0 && t[k].Kind == TokKind.Word && t[k].Line == t[s.NameAt].Line; k--) if (t[k].Is("static")) return true;
        return false;
    }

    private readonly HashSet<string> _imported = new(StringComparer.Ordinal);

    /// <summary>const { pay } = require('./bills') in a function: the names mean what they would mean at the top of the file.</summary>
    private void Imported(int i, string path)
    {
        if (i < 3 || !_t[i - 1].Is("=")) return;
        var from = _t[i - 2].Is("}") && _t[i - 2].Match >= 0 ? _t[i - 2].Match : i - 2;
        for (var k = from; k < i - 1; k++)
            if (_t[k].Name && File.Imports.TryGetValue(_t[k].Text, out var import) && import.Path == path) _imported.Add(_t[k].Text);
    }

    /// <summary>A new one of what a folder holds: its constructors learn what they are given, and nothing is linked to them.</summary>
    private void Construct(Ty made, List<Argument> args, int line, CallShape? shape)
    {
        var quiet = _quiet;
        _quiet |= made.Plug;
        Construct(made.Of.ToList(), args, line, emitType: false, made.Plug ? null : shape);
        _quiet = quiet;
    }
}
