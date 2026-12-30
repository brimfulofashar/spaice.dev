using System.Text.RegularExpressions;

namespace AIWorkspace.App.Services;

/// <summary>
/// What npm puts on PATH on Windows is a .cmd file that starts the real program. Windows runs such a file with cmd.exe,
/// which ends the command line at its first line break, takes no more than 8,191 characters, and reads what follows a
/// quotation mark as its own. So the program behind the file is started instead.
/// </summary>
public static partial class CommandShim
{
    /// <summary>The longest command line cmd.exe takes.</summary>
    private const int Longest = 8_191;

    public static bool IsScript(string program)
        => OperatingSystem.IsWindows() && Path.GetExtension(program).ToLowerInvariant() is ".cmd" or ".bat";

    /// <summary>The program a .cmd file made by npm (or pnpm) starts, with the arguments it puts first; null when it is another kind of file.</summary>
    /// <param name="script">The .cmd file.</param>
    /// <param name="node">Finds Node.js on PATH, for a file that doesn't have it beside it.</param>
    public static (string Program, string[] First)? Behind(string script, Func<string?> node)
    {
        string[] lines;
        try { lines = File.ReadAllLines(script); }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { return null; }
        // Its last line that passes the arguments on; one that does more with them isn't known.
        if (lines.LastOrDefault(l => l.Contains("%*", StringComparison.Ordinal)) is not { } line || Start().Match(line) is not { Success: true } m) return null;
        var folder = Path.GetDirectoryName(Path.GetFullPath(script))!;
        var target = Path.GetFullPath(Path.Combine(folder, m.Groups["target"].Value.TrimStart('\\', '/')));
        if (!File.Exists(target)) return null;
        if (!m.Groups["node"].Success) return Path.GetExtension(target).Equals(".exe", StringComparison.OrdinalIgnoreCase) ? (target, []) : null;
        var beside = Path.Combine(folder, "node.exe");
        var options = m.Groups["options"].Value.Split(' ', StringSplitOptions.RemoveEmptyEntries);
        return (File.Exists(beside) ? beside : node() ?? "node.exe", [.. options, target]);
    }

    /// <summary>Whether cmd.exe hands these arguments on as they are.</summary>
    public static bool CanTake(string script, IReadOnlyCollection<string> args)
        => !args.Any(a => a.AsSpan().ContainsAny('\n', '\r', '"')) && script.Length + args.Sum(a => a.Length + 3) < Longest;

    /// <summary>
    /// The end of the line: <c>"%dp0%\…\claude.exe" %*</c>, or <c>"%_prog%" --option "%dp0%\…\cli.js" %*</c>, where pnpm
    /// writes <c>node "%~dp0\…"</c>.
    /// </summary>
    [GeneratedRegex("""(?:^|[\s&@])(?:(?<node>"%_prog%"|node)(?<options>(?:\s+-[\w=.:-]+)*)\s+)?"(?:%dp0%|%~dp0)(?<target>[^"%]+)"\s+%\*\s*\)?\s*$""", RegexOptions.IgnoreCase)]
    private static partial Regex Start();
}
