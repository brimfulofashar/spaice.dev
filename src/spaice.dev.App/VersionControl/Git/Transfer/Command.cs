using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Text;

namespace VersionControl.Git.Transfer;

/// <summary>Programs that are named in git's settings.</summary>
internal static class Command
{
    /// <summary>Takes a command apart into words, as a shell would.</summary>
    public static List<string> Words(string command)
    {
        var words = new List<string>();
        var word = new StringBuilder();
        var (quote, any) = ('\0', false);
        foreach (var c in command)
            if (quote != '\0') { if (c == quote) quote = '\0'; else word.Append(c); }
            else if (c is '"' or '\'') (quote, any) = (c, true);
            else if (c != ' ') (_, any) = (word.Append(c), true);
            else if (any) { words.Add(word.ToString()); word.Clear(); any = false; }
        if (any) words.Add(word.ToString());
        return words;
    }

    /// <summary>
    /// Whether a console program started from here would open a window of its own: in Windows, from an app with windows.
    /// It is hidden then, and cannot ask the user anything.
    /// </summary>
    public static bool Hidden { get; } = OperatingSystem.IsWindows() && GetConsoleWindow() == 0;

    /// <summary>How to start one that is spoken to over its input and output.</summary>
    public static ProcessStartInfo Talk(string program)
        => new(program) { UseShellExecute = false, RedirectStandardInput = true, RedirectStandardOutput = true, CreateNoWindow = Hidden };

    [DllImport("kernel32.dll")]
    private static extern nint GetConsoleWindow();

    /// <summary>Looks for one where programs are, and where git keeps its own.</summary>
    public static string? Find(string name)
    {
        var folders = (Environment.GetEnvironmentVariable("PATH") ?? "").Split(Path.PathSeparator).Where(p => p.Length > 0).ToList();
        if (OperatingSystem.IsWindows())
        {
            var own = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Programs");
            foreach (var programs in new[] { Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles), Environment.GetFolderPath(Environment.SpecialFolder.ProgramFilesX86), own })
                folders.AddRange([Path.Combine(programs, "Git", "mingw64", "bin"), Path.Combine(programs, "Git Credential Manager")]);
        }
        else folders.AddRange(["/usr/lib/git-core", "/usr/libexec/git-core", "/usr/local/libexec/git-core", "/opt/homebrew/opt/git/libexec/git-core", "/Applications/Xcode.app/Contents/Developer/usr/libexec/git-core", "/Library/Developer/CommandLineTools/usr/libexec/git-core"]);
        return folders.Select(f => Path.Combine(f, OperatingSystem.IsWindows() ? name + ".exe" : name)).FirstOrDefault(File.Exists);
    }
}
