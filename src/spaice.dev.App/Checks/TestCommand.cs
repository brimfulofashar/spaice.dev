using spaice.dev.App.Base;
using spaice.dev.App.Frame;

namespace spaice.dev.App.Checks;

/// <summary>The command that builds and tests a task before it is recorded.</summary>
[Part]
public sealed class TestCommand(AppData data, TaskBook book, CommandLog log, TaskChecks checks) : ICommands
{
    public IEnumerable<SpaiceCommand> Commands =>
    [
        new(275, "test", "[fix | stop]", "Build and test what this task changed, with the project's commands for that, on this computer; fix has the agent make it pass, stop stops it. /check does it for the whole feature", CmdTest, _ => ["fix", "stop"]),
    ];

    private async Task CmdTest(string args)
    {
        if (book.Task(data.U.Task) is not { } t) { log.Err("Pick a task first. /check tests what is recorded in a feature."); return; }
        switch (args.Trim().ToLowerInvariant())
        {
            case "":
                if (await checks.Test(t) is { } why) log.Err(why);
                return;
            case "fix":
                await checks.Fix(t);
                return;
            case "stop":
                log.Out(checks.Stop(t) ? "Stopping the tests." : "This task isn't being tested.");
                return;
            default:
                log.Err("/test builds and tests this task; /test fix has the agent make it pass, /test stop stops it.");
                return;
        }
    }
}
