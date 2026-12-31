using AIWorkspace.App.Agents;
using AIWorkspace.App.Base;
using Microsoft.Extensions.DependencyInjection;

namespace AIWorkspace.App;

/// <summary>
/// An open workspace. Its parts are the classes marked with <see cref="PartAttribute"/>: they are found here, and given to
/// each other and to the pages. A new part is there as soon as it is written, with nothing else to change.
/// </summary>
public sealed class Spaice
{
    /// <summary>The kinds of parts there are.</summary>
    public static IReadOnlyList<Type> Parts { get; } =
        typeof(Spaice).Assembly.GetTypes().Where(t => t.IsDefined(typeof(PartAttribute), inherit: false)).OrderBy(t => t.FullName, StringComparer.Ordinal).ToList();

    private readonly ServiceProvider _parts;

    /// <param name="file">Where the app's data is saved.</param>
    /// <param name="agent">What runs prompts: the chosen agent's CLI unless a test gives a stand-in for all of them.</param>
    public Spaice(string file, IAgent? agent = null)
    {
        var services = new ServiceCollection().AddSingleton(new AppData(file));
        foreach (var part in Parts)
        {
            services.AddSingleton(part);
            foreach (var hook in part.GetInterfaces().Where(i => i != typeof(IHook) && i.IsAssignableTo(typeof(IHook)))) services.AddSingleton(hook, x => x.GetRequiredService(part));
        }
        _parts = services.BuildServiceProvider();
        if (agent is not null) Get<AgentTurns>().Runner = _ => agent;
        // Opening each project's repository now takes in what was recorded outside the app since it last ran, before
        // anything is drawn (see RepositoryNotes).
        foreach (var p in Get<AppData>().D.Projects.ToList()) Get<Solutions>().Sol(p.Id);
        foreach (var x in Get<Hooks>().Of<IFollowsProjects>()) x.Starts();
    }

    public T Get<T>() where T : notnull => _parts.GetRequiredService<T>();

    /// <summary>Gives the pages the same parts.</summary>
    public void AddTo(IServiceCollection services)
    {
        services.AddSingleton(Get<AppData>());
        foreach (var part in Parts) services.AddSingleton(part, _parts.GetRequiredService(part));
    }
}
