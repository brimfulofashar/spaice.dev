using System.Text.RegularExpressions;

namespace VersionControl.Resolve;

/// <summary>Which shell scripts others can see into: a function of a script that nothing sources is called by nobody else.</summary>
internal sealed partial class Project
{
    /// <param name="Files">What the scripts are called that are sourced somewhere, without folder and ending.</param>
    /// <param name="Exported">The variables that programs started by a script see as well.</param>
    /// <param name="Any">Some script sources a file whose name is only known when it runs.</param>
    private sealed record Shell(HashSet<string> Files, HashSet<string> Exported, bool Any);
    private Shell? _sourced;

    [GeneratedRegex("""(?:^|[;&|{(]|\b(?:then|do|else))\s*(?:\.|source)\s+("[^"]*"|'[^']*'|[^\s;&|)]+)""")]
    private static partial Regex Sources();

    [GeneratedRegex("""(?:^|[;&|{(]|\b(?:then|do|else))\s*(?:export|declare\s+-\w*x\w*|typeset\s+-\w*x\w*)\s+([^;&|#]+)""")]
    private static partial Regex Exports();

    [GeneratedRegex(@"[A-Za-z_]\w*")]
    private static partial Regex Names();

    private bool IsSourced(Symbol s)
    {
        var shell = _sourced ?? Interlocked.CompareExchange(ref _sourced, ReadShell(), null) ?? _sourced!;
        var name = s.Code.Stem[(s.Code.Stem.LastIndexOf('/') + 1)..];
        return shell.Any || shell.Files.Contains(name) || s.Role == Role.Value && shell.Exported.Contains(s.Name);
    }

    private Shell ReadShell()
    {
        var shell = new Shell(new(StringComparer.Ordinal), new(StringComparer.Ordinal), false);
        foreach (var f in _files)
        {
            if (!f.Rules.Commands || f.Rules.TypeBrackets) continue;
            var all = false; // set -a: every variable from there on
            foreach (var line in f.Parsed.Lines)
            {
                foreach (Match m in Sources().Matches(line))
                {
                    var path = m.Groups[1].Value.Trim('"', '\'').TrimEnd('/');
                    path = path[(path.LastIndexOf('/') + 1)..];
                    if (path.Contains('$') || path.Contains('`')) { shell = shell with { Any = true }; continue; }
                    if (path.LastIndexOf('.') is > 0 and var dot) shell.Files.Add(path[..dot]);
                    shell.Files.Add(path);
                }
                all |= line.Contains("set -a", StringComparison.Ordinal) || line.Contains("allexport", StringComparison.Ordinal);
                if (all) foreach (Match m in Names().Matches(line)) shell.Exported.Add(m.Value);
                foreach (Match m in Exports().Matches(line))
                    foreach (var word in m.Groups[1].Value.Split(' ', StringSplitOptions.RemoveEmptyEntries))
                        if (Names().Match(word) is { Success: true, Index: 0 } name) shell.Exported.Add(name.Value);
            }
        }
        return shell;
    }
}
