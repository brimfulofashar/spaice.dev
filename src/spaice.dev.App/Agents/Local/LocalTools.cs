using System.ComponentModel;
using System.Text;
using System.Text.Json;
using Microsoft.Agents.AI;
using Microsoft.Extensions.AI;
using spaice.dev.App.Base;

namespace spaice.dev.App.Agents;

/// <summary>
/// What a local model can do besides Microsoft's file tools: find files by name, and run the project's commands. Every
/// use of a tool goes through <see cref="Use"/>, which shows it in the chat and answers in a way small models get on with.
/// </summary>
/// <param name="most">The most characters of a tool's answer that go to the model.</param>
public sealed class LocalTools(AgentFiles files, AgentRequest request, int most, Action<AgentEvent> onEvent)
{
    public const string FindName = "find_files", RunName = "run_command";

    /// <summary>Stands for a text that was left out of the conversation to make room (see <see cref="Shortening"/>).</summary>
    public const string LeftOut = "[left out to save room]";

    /// <summary>How often the same step may be repeated before it is refused, and before the run is given up.</summary>
    private const int Refused = 4, GivenUp = 8;

    private static readonly TimeSpan CommandTime = TimeSpan.FromMinutes(10);

    private (string Step, int Times) _last = ("", 0);

    /// <summary>Whether the model did the same thing over and over, and was stopped.</summary>
    public bool WentInCircles { get; private set; }

    /// <summary>The commands it may run; none when it may only read.</summary>
    private readonly List<List<string>> _allowed = request.Mode != AgentMode.Edit ? [] : [.. request.Commands.Select(PlainCommand.Split).Where(x => x.Count > 0)];

    public IList<AITool> Own()
    {
        List<AITool> tools = [AIFunctionFactory.Create(FindFiles, FindName)];
        if (_allowed.Count > 0)
            tools.Add(AIFunctionFactory.Create(RunCommand, RunName, "Run one of the project's commands in the folder you work in, and get what it says. Only these may be run, each with any arguments: "
                + string.Join(", ", _allowed.Select(x => string.Join(' ', x))) + ". One plain command at a time: no pipes, no redirection, no chaining."));
        return tools;
    }

    [Description("Find files by name. Give a pattern: *.cs, Order*, src/**/*.razor. Returns their paths.")]
    private string FindFiles(string pattern, [Description("A folder to look in; leave it out to look everywhere.")] string? directory = null, CancellationToken cancel = default)
        => files.Find(pattern, directory, cancel);

    private async Task<string> RunCommand([Description("The whole command line, such as: dotnet build")] string command, CancellationToken cancel = default)
    {
        command = command.Trim();
        if (PlainCommand.Problem(command) is { } problem) return $"Not run: {problem}";
        var words = PlainCommand.Split(command);
        if (!_allowed.Exists(x => x.Count <= words.Count && x.SequenceEqual(words.Take(x.Count), StringComparer.Ordinal)))
            return $"Not run: only these commands are allowed here: {string.Join(", ", _allowed.Select(x => string.Join(' ', x)))}. Go on without it, and say in your last answer what still has to be run.";
        using var time = CancellationTokenSource.CreateLinkedTokenSource(cancel);
        time.CancelAfter(CommandTime);
        var (code, said) = await PlainCommand.Run(request.Folder, command, time.Token, unattended: true);
        cancel.ThrowIfCancellationRequested();
        var end = code is null ? "It couldn't be started." : time.IsCancellationRequested ? $"Stopped: it took longer than {CommandTime.TotalMinutes:0} minutes." : code == 0 ? "It ended well (exit code 0)." : $"It failed (exit code {code}).";
        return $"{end}\n{files.Named(Last(string.Join('\n', said)))}".TrimEnd();
    }

    /// <summary>The end of what a command said, which tells how it went.</summary>
    private string Last(string text) => text.Length <= most ? text : $"[The start is left out.]\n{text[^most..]}";

    // ---------- every use of a tool ----------

    /// <summary>Uses a tool: whatever goes wrong is told to the model in words, so that it can go on.</summary>
    public async ValueTask<object?> Use(AIAgent agent, FunctionInvocationContext context, Func<FunctionInvocationContext, CancellationToken, ValueTask<object?>> next, CancellationToken cancel)
    {
        var name = context.Function.Name;
        if (context.CallContent.Exception is not null)
            return "Nothing was done: what you gave the tool was cut off or isn't valid JSON. Try again with less at once: write a long file in parts, a first part with file_access_write and the rest with file_access_replace.";
        foreach (var path in new[] { "fileName", "directory" })
            if (Text(context.Arguments, path) is { } given) context.Arguments[path] = files.Tidy(given);
        if (context.Arguments.Any(a => a.Value?.ToString()?.Contains(LeftOut) == true))
            return $"Nothing was done: “{LeftOut}” stands for a text of yours that isn't shown any more. Read the file again, and give the whole text.";

        var step = $"{name} {JsonSerializer.Serialize(context.Arguments.OrderBy(a => a.Key, StringComparer.Ordinal), AIJsonUtilities.DefaultOptions)}";
        _last = _last.Step == step ? (step, _last.Times + 1) : (step, 1);
        if (_last.Times >= GivenUp) context.Terminate = WentInCircles = true;
        if (_last.Times >= Refused) return $"Not done: this is the same step for the {_last.Times}th time in a row, and nothing has changed. Do something else, or end with what you have.";

        onEvent(new("tool", Step(name, context.Arguments)));
        try
        {
            return Shown(name, await next(context, cancel));
        }
        catch (Exception e) when (e is not OperationCanceledException || !cancel.IsCancellationRequested)
        {
            return "It didn't work: " + files.Named(e is ArgumentException { ParamName: "arguments" } ? "something the tool needs is missing. " + e.Message : e.Message);
        }
    }

    /// <summary>What a tool answered, as plain text: quoted as JSON, a file's text would come back with every line end and quote mark escaped.</summary>
    private string Shown(string name, object? result)
    {
        var text = result switch
        {
            null => "",
            string s => s,
            JsonElement { ValueKind: JsonValueKind.String } s => s.GetString()!,
            JsonElement { ValueKind: JsonValueKind.Array } list when name == FileAccessProvider.LsToolName => Listed(list),
            JsonElement { ValueKind: JsonValueKind.Array } list when name == FileAccessProvider.GrepToolName => Matches(list),
            JsonElement other => other.GetRawText(),
            _ => result.ToString() ?? "",
        };
        if (text.Length <= most) return text;
        var cut = text.LastIndexOf('\n', most) is var end and > 0 ? text[..end] : text[..most];
        return $"{cut}\n[Cut off here, after {cut.Count(c => c == '\n') + 1} lines: it is too long to be shown at once." + (name is FileAccessProvider.ReadFileToolName or FileAccessProvider.ReadLinesToolName
            ? $" See the rest with {FileAccessProvider.ReadLinesToolName}, a part at a time.]" : " Ask for something narrower.]");
    }

    private static string Listed(JsonElement list)
    {
        var names = (list.Deserialize<List<FileStoreEntry>>(AIJsonUtilities.DefaultOptions) ?? []).Select(e => e.Type == FileStoreEntry.Directory ? e.Name + "/" : e.Name).ToList();
        return names.Count == 0 ? "It is empty." : string.Join('\n', names);
    }

    /// <summary>What a search found, a line each: "src/Cart.cs:12: the line".</summary>
    private static string Matches(JsonElement list)
    {
        const int longest = 240, each = 20;
        var sb = new StringBuilder();
        foreach (var file in list.Deserialize<List<FileSearchResult>>(AIJsonUtilities.DefaultOptions) ?? [])
        {
            foreach (var m in file.MatchingLines.Take(each))
                sb.Append($"{file.FileName}:{m.LineNumber}: ").AppendLine(m.Line.TrimEnd() is { Length: > longest } line ? line[..longest] + "…" : m.Line.TrimEnd());
            if (file.MatchingLines.Count > each) sb.AppendLine($"{file.FileName}: {file.MatchingLines.Count - each} more lines match");
        }
        return sb.Length == 0 ? "Nothing matches." : sb.ToString().TrimEnd();
    }

    private static string? Text(IDictionary<string, object?> given, string name)
        => given.TryGetValue(name, out var value) ? value switch { string s => s, JsonElement { ValueKind: JsonValueKind.String } e => e.GetString(), _ => null } : null;

    /// <summary>A step in a few words, as the other agents' are: "Edit app/index.html", "Run dotnet build".</summary>
    private static string Step(string name, IDictionary<string, object?> given)
    {
        var (verb, about) = name switch
        {
            FileAccessProvider.ReadFileToolName or FileAccessProvider.ReadLinesToolName => ("Read", "fileName"),
            FileAccessProvider.WriteToolName => ("Write", "fileName"),
            FileAccessProvider.ReplaceToolName or FileAccessProvider.ReplaceLinesToolName => ("Edit", "fileName"),
            FileAccessProvider.DeleteFileToolName => ("Delete", "fileName"),
            FileAccessProvider.LsToolName => ("List", "directory"),
            FileAccessProvider.GrepToolName => ("Search", "regexPattern"),
            FindName => ("Find", "pattern"),
            RunName => ("Run", "command"),
            _ => (name, ""),
        };
        return Text(given, about) is { Length: > 0 } what ? $"{verb} {Words.OneLine(what, 200)}" : verb == "List" ? "List the folder" : verb;
    }
}
