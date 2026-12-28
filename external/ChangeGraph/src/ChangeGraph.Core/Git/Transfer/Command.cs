using System.Text;

namespace ChangeGraph.Git.Transfer;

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
