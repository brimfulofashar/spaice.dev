using spaice.dev.App.Agents;
using spaice.dev.App.Base;
using spaice.dev.App.Changes;
using spaice.dev.App.Chat;
using spaice.dev.App.Checks;
using spaice.dev.App.Features;
using spaice.dev.App.Frame;
using spaice.dev.App.Projects;
using spaice.dev.App.Shipping;
using spaice.dev.App.Tasks;
using spaice.dev.Features;

namespace spaice.dev.App.Tests;

/// <summary>The parts of an open workspace, by name, for tests to work with. Those of a module without a name here are had with <c>App.Get</c>.</summary>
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
    public TaskFolders TaskFolders => App.Get<TaskFolders>();
    public Overlaps Overlaps => App.Get<Overlaps>();
    public TaskChanges TaskChanges => App.Get<TaskChanges>();
    public Blades Blades => App.Get<Blades>();
    public JobList JobList => App.Get<JobList>();
    public Navigation Navigation => App.Get<Navigation>();
    public SolutionFolder SolutionFolder => App.Get<SolutionFolder>();
    public RepositoryNotes RepositoryNotes => App.Get<RepositoryNotes>();
    public Briefs Briefs => App.Get<Briefs>();
    public StrayEdits StrayEdits => App.Get<StrayEdits>();
    public HandOvers HandOvers => App.Get<HandOvers>();
    public Plans Plans => App.Get<Plans>();
    public Planning Planning => App.Get<Planning>();
    public Rejecting Rejecting => App.Get<Rejecting>();
    public Reopening Reopening => App.Get<Reopening>();
    public TaskStates TaskStates => App.Get<TaskStates>();
    public Prompts Prompts => App.Get<Prompts>();
    public SubTasks SubTasks => App.Get<SubTasks>();
    public FeatureChecks FeatureChecks => App.Get<FeatureChecks>();
    public CommandFinder CommandFinder => App.Get<CommandFinder>();
    public Picks Picks => App.Get<Picks>();
    public Publishing Publishing => App.Get<Publishing>();
    public Releases Releases => App.Get<Releases>();
    public FeatureEdits FeatureEdits => App.Get<FeatureEdits>();
    public RoleDialogs RoleDialogs => App.Get<RoleDialogs>();
    public ProjectForms ProjectForms => App.Get<ProjectForms>();
    public Mapping Mapping => App.Get<Mapping>();
    public InlineNames InlineNames => App.Get<InlineNames>();
    public AllWork AllWork => App.Get<AllWork>();
    public Conversation Conversation => App.Get<Conversation>();
    public AllowedCommands AllowedCommands => App.Get<AllowedCommands>();
    public PromptLine PromptLine => App.Get<PromptLine>();
    public Completion Completion => App.Get<Completion>();
    public ProjectDialogCommands ProjectDialogCommands => App.Get<ProjectDialogCommands>();

    /// <summary>All of spaice's slash commands, for tests that need no workspace.</summary>
    public static CommandList SlashCommands => new Spaice(Path.Combine(Path.GetTempPath(), "spaice.dev-tests", "none.json")).Get<CommandList>();
}
