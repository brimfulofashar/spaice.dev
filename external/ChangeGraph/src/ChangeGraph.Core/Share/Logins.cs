using System.Diagnostics;
using System.Text;
using ChangeGraph.Git;
using ChangeGraph.Git.Transfer;
using ChangeGraph.Storage;

namespace ChangeGraph.Share;

/// <summary>
/// Logins for other repositories: from the helpers that git's settings name, from Windows' own store, or from the user.
/// cg keeps none itself.
/// </summary>
public sealed class Logins(GitRepo git) : ILogins
{
    private readonly Dictionary<string, string> _right = new(StringComparer.OrdinalIgnoreCase);
    private string? _typed;

    /// <param name="address">May name the user: "https://ada@example.org/shop.git".</param>
    public string? Get(string address)
    {
        var at = new Uri(address);
        var user = at.UserInfo.Length > 0 ? Uri.UnescapeDataString(at.UserInfo) : null;
        if (_right.TryGetValue(Host(at), out var known) && (user == null || known.StartsWith(user + ":", StringComparison.Ordinal))) return known;
        foreach (var helper in Helpers(at))
            if (helper("get", at, user, null) is { } login) return login;
        return WindowsLogins.Read(Host(at), user) ?? (_typed = Ask(at, user));
    }

    public void Told(string address, string login, bool right)
    {
        var at = new Uri(address);
        if (right && _right.GetValueOrDefault(Host(at)) == login) return;
        if (right) _right[Host(at)] = login;
        else _right.Remove(Host(at));
        if (right && login != _typed) return; // it is where it came from
        var kept = false;
        foreach (var helper in Helpers(at)) kept |= helper(right ? "store" : "erase", at, login[..login.IndexOf(':')], login) != null;
        if (right && !kept) WindowsLogins.Write(Host(at), login);
        if (!right) WindowsLogins.Remove(Host(at), login);
    }

    private static string Host(Uri at) => $"{at.Scheme}://{at.Authority}";

    private static string? Ask(Uri at, string? user)
    {
        if (Console.IsInputRedirected) return null;
        var hub = at.Host is "github.com" or "gitlab.com" or "bitbucket.org" or "dev.azure.com";
        if (user == null)
        {
            Console.Error.Write($"User name for {Host(at)}: ");
            user = Console.ReadLine();
            if (user == null) return null;
        }
        Console.Error.Write((hub ? "Access token" : "Password") + $" for {Host(at)}: ");
        var typed = new StringBuilder();
        while (Console.ReadKey(intercept: true) is var key && key.Key != ConsoleKey.Enter)
            if (key.Key == ConsoleKey.Backspace) typed.Length = Math.Max(0, typed.Length - 1);
            else if (!char.IsControl(key.KeyChar)) typed.Append(key.KeyChar);
        Console.Error.WriteLine();
        return typed.Length == 0 ? null : user + ":" + typed;
    }

    // ---- git's helpers --------------------------------------------------------------------------------

    /// <summary>Does "get", "store" or "erase". Null when there is nothing to get, or it does not work.</summary>
    private delegate string? Helper(string what, Uri at, string? user, string? login);

    private List<Helper> Helpers(Uri at)
    {
        var names = new List<string>();
        foreach (var s in git.RemoteSettings.Where(s => s is { Section: "credential", Name: "helper" } && (s.Within == null || Covers(s.Within, at))))
            if (s.Value.Length == 0) names.Clear(); // starts anew
            else names.Add(s.Value);
        return names.Distinct().Select(Of).OfType<Helper>().ToList();
    }

    private static bool Covers(string address, Uri at)
        => Uri.TryCreate(address, UriKind.Absolute, out var of) && of.Scheme == at.Scheme && of.Authority.Equals(at.Authority, StringComparison.OrdinalIgnoreCase) && at.AbsolutePath.StartsWith(of.AbsolutePath, StringComparison.Ordinal);

    private Helper? Of(string name)
    {
        if (name == "store" || name.StartsWith("store ", StringComparison.Ordinal))
        {
            var rest = Command.Words(name);
            var file = rest.Select((w, i) => w.StartsWith("--file=", StringComparison.Ordinal) ? w[7..] : w == "--file" && i + 1 < rest.Count ? rest[i + 1] : null).FirstOrDefault(f => f != null);
            return (what, at, user, login) => LoginFile.Do(file, what, Host(at), user, login);
        }
        List<string> command;
        if (name.StartsWith('!')) command = OperatingSystem.IsWindows() ? Command.Words(name[1..]) : ["/bin/sh", "-c", name[1..] + " \"$@\"", "sh"];
        else
        {
            command = Command.Words(name);
            if (!Path.IsPathRooted(command[0])) command[0] = Command.Find("git-credential-" + command[0]) ?? "";
        }
        if (command[0].Length == 0) return null;
        return (what, at, user, login) => Run(command, what, at, user, login);
    }

    private string? Run(List<string> command, string what, Uri at, string? user, string? login)
    {
        // A helper may then give a finished header, and say that it is not to be kept: cg keeps none that a helper gave.
        var text = (what == "get" ? "capability[]=authtype\n" : "") + $"protocol={at.Scheme}\nhost={at.Authority}\n";
        if (git.RemoteSettings.LastOrDefault(s => s is { Section: "credential", Name: "usehttppath" } && (s.Within == null || Covers(s.Within, at))).Value == "true") text += $"path={at.AbsolutePath.TrimStart('/')}\n";
        if (user != null) text += $"username={user}\n";
        if (login != null) text += $"password={login[(login.IndexOf(':') + 1)..]}\n";
        var start = new ProcessStartInfo(command[0]) { UseShellExecute = false, RedirectStandardInput = true, RedirectStandardOutput = true };
        foreach (var w in command.Skip(1).Append(what)) start.ArgumentList.Add(w);
        try
        {
            using var p = Process.Start(start)!;
            p.StandardInput.NewLine = "\n";
            p.StandardInput.Write(text + "\n");
            p.StandardInput.Close();
            var said = p.StandardOutput.ReadToEnd().Split('\n').Select(l => l.TrimEnd('\r')).ToList();
            p.WaitForExit();
            if (p.ExitCode != 0) return null;
            if (what != "get") return "";
            string? Of(string name) => said.FirstOrDefault(l => l.StartsWith(name + "=", StringComparison.Ordinal))?[(name.Length + 1)..];
            if (Of("password") is { } password) return (Of("username") ?? user ?? "") + ":" + password;
            return Of("authtype") is { } type && type.Equals("Basic", StringComparison.OrdinalIgnoreCase) && Of("credential") is { } ready
                && Encoding.UTF8.GetString(Convert.FromBase64String(ready)) is var both && both.Contains(':') ? both : null;
        }
        catch (Exception e) when (e is System.ComponentModel.Win32Exception or IOException or FormatException) { return null; }
    }
}

/// <summary>The file that git's helper "store" writes: an address with a login on each line.</summary>
internal static class LoginFile
{
    public static string? Do(string? file, string what, string host, string? user, string? login)
    {
        var home = Environment.GetEnvironmentVariable("HOME") is { Length: > 0 } h ? h : Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
        var path = file == null ? Path.Combine(home, ".git-credentials") : file.StartsWith("~/", StringComparison.Ordinal) ? Path.Combine(home, file[2..]) : file;
        var lines = File.Exists(path) ? File.ReadAllLines(path).ToList() : new();
        bool Is(string line, out string of)
        {
            of = "";
            if (!Uri.TryCreate(line, UriKind.Absolute, out var u) || !u.UserInfo.Contains(':') || !$"{u.Scheme}://{u.Authority}".Equals(host, StringComparison.OrdinalIgnoreCase)) return false;
            var parts = u.UserInfo.Split(':', 2);
            of = Uri.UnescapeDataString(parts[0]) + ":" + Uri.UnescapeDataString(parts[1]);
            return user == null || of.StartsWith(user + ":", StringComparison.Ordinal);
        }
        if (what == "get") return lines.Select(l => Is(l, out var of) ? of : null).FirstOrDefault(l => l != null);
        var left = lines.Where(l => !(Is(l, out var of) && (what == "store" || of == login))).ToList();
        if (what == "store")
        {
            var at = login!.IndexOf(':');
            left.Insert(0, host.Replace("://", $"://{Uri.EscapeDataString(login[..at])}:{Uri.EscapeDataString(login[(at + 1)..])}@", StringComparison.Ordinal));
        }
        if (left.SequenceEqual(lines)) return "";
        var fresh = path + ".cg-new";
        using (var to = new FileStream(fresh, OperatingSystem.IsWindows()
                   ? new FileStreamOptions { Mode = FileMode.Create, Access = FileAccess.Write }
                   : new FileStreamOptions { Mode = FileMode.Create, Access = FileAccess.Write, UnixCreateMode = UnixFileMode.UserRead | UnixFileMode.UserWrite }))
            to.Write(Encoding.UTF8.GetBytes(string.Concat(left.Select(l => l + "\n"))));
        File.Move(fresh, path, overwrite: true);
        return "";
    }
}
