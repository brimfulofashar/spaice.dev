using spaice.dev.App.Agents;
using spaice.dev.App.Base;
using spaice.dev.App.Model;

namespace spaice.dev.Projects;

/// <summary>The form of the Projects blade: open a solution folder, clone one from GitHub, or change a project's settings.</summary>
public sealed class ProjectForm
{
    /// <summary>"new" (a new folder), "open" (a folder that's there), "clone", "settings", or "plan" (features for a project that's there).</summary>
    public string Mode { get; init; } = "open";
    /// <summary>For a new project: the folder its own folder, named after it, is made in.</summary>
    public string Location { get; set; } = "";
    /// <summary>Whether this form made the project's folder (a new project), so going back or cancelling can take it away.</summary>
    public bool MadeFolder { get; set; }
    public string? ProjectId { get; init; }
    public string Name { get; set; } = "";
    public string Folder { get; set; } = "";
    /// <summary>The GitHub repository: cloned from, or shared to.</summary>
    public string Remote { get; set; } = "";
    /// <summary>Shell commands the agent may run, one per line.</summary>
    public string Commands { get; set; } = "";
    /// <summary>Files and folders git ignores that each task's folder gets a copy of, one per line.</summary>
    public string Copies { get; set; } = "";
    /// <summary>Commands run in each task's new folder, one per line.</summary>
    public string Prepare { get; set; } = "";
    /// <summary>Commands that have to pass with everything recorded in a feature, one per line.</summary>
    public string Checks { get; set; } = "";
    /// <summary>Those that were filled in from the project's files; see <see cref="CommandFinder"/>.</summary>
    public string Found { get; set; } = "";
    /// <summary>Whether they still are as they were filled in, or empty as they began.</summary>
    public bool ChecksAsFound => CommandCatalog.Lines(Checks).SequenceEqual(CommandCatalog.Lines(Found));
    /// <summary>How often the files were looked at: only what the last look finds counts.</summary>
    public int Looks { get; set; }

    /// <summary>The coding agent's id.</summary>
    public string Agent { get; set; } = AgentCatalog.Claude.Id;
    /// <summary>The model and effort for each agent, by its id: picking another agent and back keeps them.</summary>
    public Dictionary<string, AgentSetup> Setups { get; init; } = [];
    /// <summary>The picked agent's model and effort.</summary>
    public AgentSetup Setup
    {
        get => Setups.GetValueOrDefault(Agent) ?? new();
        set => Setups[Agent] = value;
    }

    /// <summary>The agent by the name it goes by, with the model that is picked.</summary>
    public AgentInfo Worker => Roles.Called(AgentCatalog.Of(Agent), Setup.Model);

    /// <summary>Where the server for local models is, as typed.</summary>
    public string Server { get; set; } = Lemonade.Here.Shown;
    /// <summary>The server that was last looked at there, whose models are offered.</summary>
    public Lemonade LookedAt { get; set; } = Lemonade.Here;

    /// <summary>
    /// "details" (folder, name, repository, agent, commands); for a project that is there already, "way" (how it is to be
    /// worked on); for one with no features yet, or to plan more, "describe" (what the project is, to plan its features) and
    /// then "review" (the agent's proposed features).
    /// </summary>
    public string Step { get; set; } = "details";
    /// <summary>How the project is to be worked on; null until the user has chosen.</summary>
    public WayOfWork? Way { get; set; }
    /// <summary>What the user says the project is, for the agent to plan its first features.</summary>
    public string Description { get; set; } = "";
    /// <summary>The features the agent proposed, in tree order.</summary>
    public List<PlannedFeature> Plan { get; set; } = [];

    /// <summary>The folder's ChangeGraph repository, when it was started there before: the project goes on from it.</summary>
    public Solution? Opened { get; set; }
    /// <summary>With main newer than where features start (see <see cref="Solution.Ahead"/>): whether they are to start from main as it is now.</summary>
    public bool FromMain { get; set; } = true;
    /// <summary>What the agent was told of the folder's code, once it was read; see <see cref="ProjectCode"/>.</summary>
    public ProjectCode? Code { get; set; }
    /// <summary>The question on main whose conversation the planning goes on from, by its task's id.</summary>
    public string? Asked { get; init; }

    /// <summary>The feature of each of the folder's files that the plan gives one, the features not kept left out.</summary>
    public Dictionary<string, string> Owners()
        => Code is null ? [] : FileOwners.Of(Code.Files, Plan.Where(x => x.Keep).Select(x => (x.Path, (IReadOnlyList<string>)x.Files)));
}

/// <summary>A feature the agent proposed: its path under main, what it's for, its files, and whether to make it.</summary>
public sealed class PlannedFeature
{
    public string Path { get; set; } = "";
    public string Purpose { get; set; } = "";
    public bool Keep { get; set; } = true;
    /// <summary>It is there already: shown to place the new ones by, and never made again.</summary>
    public bool Exists { get; init; }
    /// <summary>The files and folders there already that mainly belong to it (see <see cref="FileOwners"/>).</summary>
    public List<string> Files { get; set; } = [];
    /// <summary>The features the agent says it uses: for those with no code yet, since code says it itself.</summary>
    public List<string> Uses { get; set; } = [];
    public int Depth => Path.Count(c => c == '/');
    public string Name => Path[(Path.LastIndexOf('/') + 1)..];
}
