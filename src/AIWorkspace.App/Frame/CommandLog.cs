using AIWorkspace.App.Base;
using AIWorkspace.App.Model;
using static AIWorkspace.App.Base.Words;

namespace AIWorkspace.App.Frame;

/// <summary>
/// A line the prompt put in the stream: "cmd" (a command typed or clicked), "out" (its answer), "diff" (a diff, one
/// line per changed line) or "err". Kept while the app runs, not saved.
/// </summary>
public sealed class ShellLine
{
    public string Who { get; init; } = "out";
    public string Text { get; set; } = "";
    public long Time { get; init; }
    /// <summary>Where it was typed or clicked; for a command that took the user elsewhere, where it took them.</summary>
    public Place At { get; internal set; }
    /// <summary>It is of a command that took the user to another place.</summary>
    public bool Moved { get; internal set; }
}

/// <summary>The lines the prompt puts in the chat: the commands typed or clicked, and their answers. Kept while the app runs, not saved.</summary>
[Part]
public sealed class CommandLog(AppData data, Notices notices, Places places) : IFollowsProjects, IFollowsUser
{
    int IHook.Order => 1;   // after what is news is known

    // ---------- where the prompt's lines belong ----------

    /// <summary>A command that is running, with the lines it has put in the chat.</summary>
    private sealed class CommandRun
    {
        public Place At { get; set; }
        /// <summary>It took the user to another place.</summary>
        public bool Moved { get; set; }
        public List<ShellLine> Lines { get; } = [];
    }

    /// <summary>
    /// The command this code runs for. It follows the command across its waits, so that an answer that comes late still
    /// goes where the command was given, wherever the user is by then.
    /// </summary>
    private readonly AsyncLocal<CommandRun?> _run = new();

    /// <summary>Runs a command: its lines belong to where it is given.</summary>
    public Task? FromHere(Func<Task?> run)
    {
        var before = _run.Value;
        _run.Value = new CommandRun { At = places.Place };
        try { return run(); }
        finally { _run.Value = before; }
    }

    /// <summary>Takes the lines of the running command out of the chat again.</summary>
    public void TakeBack()
    {
        if (_run.Value is { } run) _shell.RemoveAll(run.Lines.Contains);
    }

    /// <summary>Takes the lines of some places out of the chat.</summary>
    public void ClearLines(Predicate<Place> of) => _shell.RemoveAll(l => of(l.At));

    /// <summary>The command a click showed last, for when the click moves the user.</summary>
    private ShellLine? _clicked;

    /// <summary>
    /// After the user is taken to another place: the command that did it (typed, or shown for a click) goes along, so the
    /// chat there says how they came.
    /// </summary>
    public void Arrived()
    {
        var to = places.Place;
        if (_run.Value is { } run)
        {
            if (run.At == to) return;
            (run.At, run.Moved) = (to, true);
            foreach (var line in run.Lines) (line.At, line.Moved) = (to, true);
        }
        else if (_clicked is { } c && _shell.Count > 0 && ReferenceEquals(_shell[^1], c) && c.At != to)
            (c.At, c.Moved) = (to, true);
    }

    /// <summary>After a feature was renamed: where the lines belong follows.</summary>
    public void Moved(Project p, Func<string, string?> path)
    {
        var map = Tree.Moves(p, path);
        foreach (var line in _shell) line.At = line.At.Moved(map);
    }

    /// <summary>After a command that asks first: says how to answer.</summary>
    public void SayAnswer()
    {
        if (notices.Confirm is { } c) Out($"{c.Title}: {c.Text}\nAnswer with /yes or /no.");
    }

    public FeatureNode? NotThere(string error)
    {
        Err(error);
        return null;
    }

    /// <summary>Shows a command a click ran, replacing the last line when that was the same command (a slider being dragged).</summary>
    public void EchoReplacing(string command)
    {
        var name = command.Split(' ')[0];
        if (_shell.Count > 0 && _shell[^1] is { Who: "cmd" } last && last.At == places.Place && last.Text.Split(' ')[0] == name) last.Text = command;
        else Add("cmd", command);
        data.Refresh();
    }
    private readonly List<ShellLine> _shell = [];
    private const int ShellMax = 400;

    /// <summary>The prompt's lines in the stream, oldest first.</summary>
    public IReadOnlyList<ShellLine> Shell => _shell;

    /// <summary>A command that a click ran, shown in the stream as if it had been typed.</summary>
    /// <param name="at">The task it is about, when that isn't the one the chat is in.</param>
    public void Echo(string command, WorkTask? at = null)
    {
        var line = Add("cmd", command);
        if (at is not null) line.At = Places.PlaceOf(at);
        data.Commit();
    }

    public void Out(string text) => Add("out", text);

    public void Err(string text)
    {
        Errors++;
        Add("err", text);
    }

    /// <summary>How many errors the prompt has shown: a chain stops when a command adds one.</summary>
    public int Errors { get; private set; }

    /// <summary>Puts a line in the chat: in the place of the command that runs, else where the user is.</summary>
    public ShellLine Add(string who, string text)
    {
        var run = _run.Value;
        var line = new ShellLine { Who = who, Text = text.Replace("\r\n", "\n"), Time = Now, At = run?.At ?? places.Place, Moved = run?.Moved ?? false };
        run?.Lines.Add(line);
        if (run is null && who == "cmd") _clicked = line;
        _shell.Add(line);
        if (_shell.Count > ShellMax) _shell.RemoveRange(0, _shell.Count - ShellMax);
        return line;
    }
}
