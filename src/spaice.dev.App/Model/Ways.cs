namespace spaice.dev.App.Model;

/// <summary>How a project is worked on. The user chooses it when they open one that is there already; a new one has <see cref="Ways.LikeSpaice"/>.</summary>
/// <param name="Id">What the saved data and /project way call it.</param>
/// <param name="About">What it means for the project, for the user to choose by.</param>
/// <param name="Rules">What every agent is told with every prompt, so that it keeps to the choice.</param>
/// <param name="HasFeatures">Whether features are made, each with a branch of its own. Without, tasks work on the branches the project has.</param>
public sealed record WayOfWork(string Id, string Name, string About, string Rules, bool HasFeatures = true);

public static class Ways
{
    public static readonly WayOfWork AsItIs = new("as-is", "Carry on as it is",
        "No feature branches. Tasks are recorded straight on the branch the project is on, and agents keep to the code as it is laid out.",
        """
        How this solution is worked on, as its author chose: it carries on as it is, without feature branches.
        - Keep to the structure, style and conventions that are there, also where you would do it otherwise.
        - Change only what the work needs. Don't reorganise the code, and don't propose to split it into features or branches.
        """, HasFeatures: false);

    public static readonly WayOfWork NewFeatures = new("new", "Feature branches for new work",
        "The code there stays where it is. What you build from now on goes into features, each on a branch of its own.",
        """
        How this solution is worked on, as its author chose: the code that was there stays as it is, and new work goes into features, each on a branch of its own.
        - Keep to the structure, style and conventions that are there. Change the code that was there only where the work needs it, and don't reorganise it.
        - Feature names are not folder names: put files where the solution's own layout and conventions say (for example a components folder), never in folders named after features.
        """);

    public static readonly WayOfWork LikeSpaice = new("spaice", "Rebuild it the way spaice is built",
        "Each feature gets a folder and a branch of its own, and depends on the others as little as it can. An agent first moves the code there into those folders, and you test the result before it counts.",
        """
        How this solution is built, as its author chose. Keep to all of it, and say so when a request goes against it:
        - One feature, one folder. All of a feature is in a folder named after it, where the solution keeps its features: its pages, logic, data and tests. A sub-feature's folder is in its parent's. Where the solution has several programs, such as a server and a page, the feature has a folder of the same name in each.
        - Loose coupling. A feature uses another only through the little that one offers for it, never through what is inside it, and never in a circle. Where it only has to react to another, it does so through a message or an event, without either knowing the other. What starts the program finds the features by itself where it can, and does nothing else for them. A change in one feature leaves the files of the others alone.
        - KISS: the simplest code that does what is asked.
        - YAGNI: nothing for a need that isn't there yet, such as options, layers or interfaces in advance.
        - DRY: each thing is said in one place. What two features need is a feature of its own, which both use. Two things that only look alike stay apart.
        - SOLID: a class or module has one reason to change; new behaviour is added beside what works; what stands in for another keeps its promises; interfaces are small; and code depends on what a thing offers, not on how it is made.
        Where two of these pull apart, the simpler code wins.
        """);

    public static readonly IReadOnlyList<WayOfWork> All = [AsItIs, NewFeatures, LikeSpaice];

    /// <summary>Why a project that carries on as it is gets no features.</summary>
    public const string NoFeatures = "This project carries on as it is, without feature branches. To use them, change how it is worked on in its settings (/project way).";

    public static WayOfWork? Find(string? id) => All.FirstOrDefault(x => x.Id.Equals(id, StringComparison.OrdinalIgnoreCase));

    /// <summary>A project's. One that was opened before there was a choice goes on as it did.</summary>
    public static WayOfWork Of(Project? p) => Find(p?.Way) ?? NewFeatures;
}
