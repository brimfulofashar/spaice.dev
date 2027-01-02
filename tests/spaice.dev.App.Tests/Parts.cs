using spaice.dev.App.Agents;
using spaice.dev.App.Base;
using spaice.dev.App.Frame;

namespace spaice.dev.App.Tests;

/// <summary>The parts of an open workspace, by name, for tests to work with. The core's are here, and a feature's in the Parts.cs of its tests.</summary>
public sealed class Parts(string file, IAgent? agent = null, Layout? layout = null)
{
    public Spaice App { get; } = new(file, agent, layout);

    public AppData Data => App.Get<AppData>();
    public Activity Activity => App.Get<Activity>();
    public Tidier Tidier => App.Get<Tidier>();
    public Notices Notices => App.Get<Notices>();
    public Solutions Solutions => App.Get<Solutions>();
    public Tree Tree => App.Get<Tree>();
    public TaskBook TaskBook => App.Get<TaskBook>();
    public Places Places => App.Get<Places>();
    public CommandLog CommandLog => App.Get<CommandLog>();
    public Workers Workers => App.Get<Workers>();
    public AgentTurns AgentTurns => App.Get<AgentTurns>();
    public FeatureMap FeatureMap => App.Get<FeatureMap>();
    public Period Period => App.Get<Period>();
    public Blades Blades => App.Get<Blades>();
    public Navigation Navigation => App.Get<Navigation>();
    public InlineNames InlineNames => App.Get<InlineNames>();

    /// <summary>All of spaice's slash commands, for tests that need no workspace.</summary>
    public static CommandList SlashCommands => new Spaice(Path.Combine(Path.GetTempPath(), "spaice.dev-tests", "none.json")).Get<CommandList>();
}
