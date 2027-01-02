using System.Diagnostics;
using System.Text;

namespace spaice.dev.App.Base;

/// <summary>One plain command: a program with its arguments, started without a shell, so nothing can be chained to it.</summary>
public static class PlainCommand
{
    private static readonly char[] ShellMeta = ['&', '|', ';', '<', '>', '^', '%', '$', '`', '\n', '\r'];

    /// <summary>The most lines <see cref="Run(string,string,CancellationToken,bool,IReadOnlyDictionary{string,string})"/> keeps of what a command says: its last ones.</summary>
    private const int SaidMost = 200;

    /// <summary>Why a line isn't one plain command, or null when it is.</summary>
    public static string? Problem(string line)
        => line.IndexOfAny(ShellMeta) >= 0 ? "one plain command only: no & | ; < > ^ % $ ` or line breaks." : null;

    /// <summary>Splits a command line at spaces, keeping "quoted parts" together.</summary>
    public static List<string> Split(string line)
    {
        var args = new List<string>();
        var current = new StringBuilder();
        var quoted = false;
        var any = false;
        foreach (var ch in line)
        {
            if (ch == '"') { quoted = !quoted; any = true; }
            else if (char.IsWhiteSpace(ch) && !quoted)
            {
                if (any) args.Add(current.ToString());
                current.Clear();
                any = false;
            }
            else { current.Append(ch); any = true; }
        }
        if (any) args.Add(current.ToString());
        return args;
    }

    /// <summary>
    /// Runs a command to its end, or until it is stopped, with all it started. Returns what it ended with (null when it
    /// couldn't be started: why is what it said then) and the end of what it said.
    /// </summary>
    /// <param name="unattended">Whether to tell it that nobody watches: test runners that would wait for changes run once then.</param>
    /// <param name="with">What it is told besides, as environment variables.</param>
    public static async Task<(int? Code, List<string> Said)> Run(string folder, string line, CancellationToken cancel, bool unattended = false, IReadOnlyDictionary<string, string>? with = null)
    {
        var args = Split(line);
        if (args.Count == 0) return (null, ["there is no command."]);
        var said = new Queue<string>();
        var (code, why) = await Run(folder, args, l =>
        {
            lock (said)
            {
                said.Enqueue(l);
                if (said.Count > SaidMost) said.Dequeue();
            }
        }, cancel, unattended, with);
        lock (said) return (code, why is null ? [.. said] : [why]);
    }

    /// <summary>Runs a command as the other <see cref="Run(string,string,CancellationToken,bool,IReadOnlyDictionary{string,string})"/> does, telling each line it says, on any thread.</summary>
    /// <returns>What it ended with, or why it couldn't be started.</returns>
    public static async Task<(int? Code, string? NotStarted)> Run(string folder, List<string> args, Action<string> says, CancellationToken cancel, bool unattended = false, IReadOnlyDictionary<string, string>? with = null)
    {
        var start = new ProcessStartInfo(LocateIn(folder, args[0])) { WorkingDirectory = folder, RedirectStandardOutput = true, RedirectStandardError = true, RedirectStandardInput = true, UseShellExecute = false, CreateNoWindow = true };
        foreach (var a in args.Skip(1)) start.ArgumentList.Add(a);
        if (unattended)
        {
            start.Environment["CI"] = "true";
            // Told so, .NET's own command waits for its usage statistics to be sent: some ten seconds each time.
            start.Environment["DOTNET_CLI_TELEMETRY_OPTOUT"] = "1";
            // .NET builds leave helpers behind for the next one, which keep the folder from being removed.
            start.Environment["MSBUILDDISABLENODEREUSE"] = "1";
        }
        foreach (var (name, value) in with ?? new Dictionary<string, string>()) start.Environment[name] = value;
        using var process = new Process { StartInfo = start, EnableRaisingEvents = true };
        var gone = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        void Said(object _, DataReceivedEventArgs e) { if (e.Data is not null) says(e.Data); }
        process.OutputDataReceived += Said;
        process.ErrorDataReceived += Said;
        process.Exited += (_, _) => gone.TrySetResult();
        try { process.Start(); }
        catch (Exception e) when (e is System.ComponentModel.Win32Exception or InvalidOperationException) { return (null, e.Message); }
        process.StandardInput.Close();
        process.BeginOutputReadLine();
        process.BeginErrorReadLine();
        using var stop = cancel.Register(() =>
        {
            try { process.Kill(entireProcessTree: true); }
            catch (Exception e) when (e is InvalidOperationException or System.ComponentModel.Win32Exception) { }
        });
        await gone.Task;
        // The rest of what it said. Not for ever: a program it left running may hold on to the output.
        await Task.WhenAny(process.WaitForExitAsync(CancellationToken.None), Task.Delay(3000, CancellationToken.None));
        return (process.ExitCode, null);
    }

    /// <summary>A program's full path: one given with folders, such as "./gradlew", is in the folder the command runs in, as in a shell.</summary>
    private static string LocateIn(string folder, string program)
    {
        if (Path.IsPathRooted(program) || !program.Contains('/') && !program.Contains('\\')) return Locate(program);
        var path = Path.GetFullPath(Path.Combine(folder, program));
        // On Windows, "gradlew" beside "gradlew.bat" is the script for other systems.
        return Extensions.Select(e => path + e).FirstOrDefault(File.Exists) ?? path;
    }

    /// <summary>What a program's file may end with.</summary>
    private static string[] Extensions => OperatingSystem.IsWindows()
        ? (Environment.GetEnvironmentVariable("PATHEXT") ?? ".EXE;.CMD;.BAT").Split(';', StringSplitOptions.RemoveEmptyEntries)
        : [""];

    /// <summary>A program's full path from PATH (with PATHEXT on Windows, so "npm" finds npm.cmd); else the name.</summary>
    private static string Locate(string program)
    {
        if (Path.IsPathRooted(program)) return program;
        var exts = Extensions;
        foreach (var dir in (Environment.GetEnvironmentVariable("PATH") ?? "").Split(Path.PathSeparator, StringSplitOptions.RemoveEmptyEntries))
            foreach (var ext in exts)
            {
                try
                {
                    var path = Path.Combine(dir.Trim('"'), program + ext);
                    if (File.Exists(path)) return path;
                }
                catch (ArgumentException) { }
            }
        return program;
    }
}
