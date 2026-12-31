namespace VersionControl.Storage;

/// <summary>
/// One command at a time may change a repository. The lock is an open file, .git/cg/lock, so the system gives it up when
/// the program ends, however it ends: there are no locks left behind to clean up. Commands that only look do not
/// take it.
/// </summary>
public sealed class RepoLock : IDisposable
{
    private readonly FileStream _file;
    private readonly string _by;

    private RepoLock(FileStream file, string by)
    {
        _file = file;
        _by = by;
    }

    /// <summary>How long a command waits for another one: CG_LOCK_WAIT seconds, or 60.</summary>
    private static TimeSpan Patience
        => double.TryParse(Environment.GetEnvironmentVariable("CG_LOCK_WAIT"), System.Globalization.CultureInfo.InvariantCulture, out var s) && s >= 0 ? TimeSpan.FromSeconds(s) : TimeSpan.FromSeconds(60);

    /// <summary>Takes the lock, or returns null when another command has it.</summary>
    public static RepoLock? Try(string dir, string command) => Try(dir, command, out _);

    private static RepoLock? Try(string dir, string command, out string why)
    {
        why = "";
        var by = Path.Combine(dir, "lock.by");
        FileStream file;
        try { file = new FileStream(Path.Combine(dir, "lock"), FileMode.OpenOrCreate, FileAccess.ReadWrite, FileShare.None, 1); }
        catch (IOException e) when (e.GetType() == typeof(IOException)) { why = e.Message; return null; }
        try { File.WriteAllText(by, $"'{command}' (process {Environment.ProcessId}, since {DateTime.Now:HH:mm:ss})"); }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { /* only says who it is */ }
        return new RepoLock(file, by);
    }

    /// <summary>Takes the lock, waiting for the command that has it.</summary>
    /// <param name="waiting">Told once, after a second, what it is waiting for.</param>
    public static RepoLock Take(string dir, string command, Action<string>? waiting)
    {
        var clock = System.Diagnostics.Stopwatch.StartNew();
        var told = false;
        for (var pause = 20; ; pause = Math.Min(pause * 2, 200))
        {
            if (Try(dir, command, out var why) is { } taken) return taken;
            if (clock.Elapsed >= Patience)
                throw new CgException($"Another cg command is still running here: {Holder(dir) ?? why}. Nothing was changed; try again when it has finished.");
            if (!told && clock.Elapsed.TotalSeconds >= 1)
            {
                told = true;
                waiting?.Invoke($"waiting for another cg command to finish: {Holder(dir) ?? "unknown"}");
            }
            Thread.Sleep(pause);
        }
    }

    private static string? Holder(string dir)
    {
        try { return Files.ReadText(Path.Combine(dir, "lock.by")) is { Length: > 0 } text ? text : null; }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { return null; }
    }

    public void Dispose()
    {
        // The lock file itself stays: deleting it would let two commands lock two different files of that name.
        try { File.Delete(_by); } catch (Exception e) when (e is IOException or UnauthorizedAccessException) { /* only says who it is */ }
        _file.Dispose();
    }
}
