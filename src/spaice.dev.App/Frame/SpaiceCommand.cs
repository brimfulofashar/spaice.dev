using spaice.dev.App.Base;
namespace spaice.dev.App.Frame;

/// <summary>
/// A command typed after "/" in the prompt. Whatever the user can click, they can also type; a click runs, and shows, the
/// command it stands for.
/// </summary>
/// <param name="At">Where it comes in the list /help shows: from 100 on places, 200 tasks, 300 files, 400 shipping, 500 answers and the window.</param>
/// <param name="Name">What follows the "/", e.g. "cd".</param>
/// <param name="Args">How its arguments are written, for the help, e.g. "&lt;feature&gt;".</param>
/// <param name="Help">What it does, in a few words.</param>
/// <param name="Run">Runs it with the text after its name; the task is done when the command is.</param>
/// <param name="Options">What can follow its name, given what is typed there already.</param>
public sealed record SpaiceCommand(int At, string Name, string Args, string Help, Func<string, Task> Run, Func<string, IEnumerable<string>>? Options = null)
{
    /// <summary>"/cd Pages/Banner" → ("cd", "Pages/Banner"). The name is lower case; the rest is trimmed.</summary>
    public static (string Name, string Args) Split(string line)
    {
        var text = line.TrimStart('/');
        var i = text.IndexOfAny([' ', '\t', '\n']);
        return i < 0 ? (text.ToLowerInvariant(), "") : (text[..i].ToLowerInvariant(), text[(i + 1)..].Trim());
    }
}

/// <summary>Has slash commands.</summary>
public interface ICommands : IHook
{
    IEnumerable<SpaiceCommand> Commands { get; }
}

/// <summary>Takes what is typed in the prompt after a mark of its own, as "!" for the project's allowed commands.</summary>
public interface ITyped : IHook
{
    char Mark { get; }

    /// <param name="line">What follows the mark.</param>
    Task Run(string line);
}

/// <summary>spaice's own slash commands, from all its parts.</summary>
[Part]
public sealed class CommandList(AppData data, CommandLog log, Hooks hooks)
{
    public IReadOnlyList<SpaiceCommand> All => field ??= hooks.Of<ICommands>().SelectMany(x => x.Commands).OrderBy(c => c.At).ThenBy(c => c.Name, StringComparer.Ordinal).ToList();

    public SpaiceCommand? Find(string name) => All.FirstOrDefault(c => c.Name == name);

    /// <summary>Runs a command; what goes wrong is told in the chat.</summary>
    public async Task Run(SpaiceCommand command, string args)
    {
        try { await command.Run(args); }
        catch (Exception e) { log.Err(e.Message); }
        data.Commit();
    }

    /// <summary>Runs the command a click stands for, as if it had been typed: it shows in the chat.</summary>
    public Task Click(string line)
        => log.FromHere(() =>
        {
            log.Add("cmd", line);
            var (name, args) = SpaiceCommand.Split(line);
            if (Find(name) is { } command) return Run(command, args);
            log.Err($"What /{name} does isn't in this copy of spaice.");
            return Task.CompletedTask;
        })!;
}
