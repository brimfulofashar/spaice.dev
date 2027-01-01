using spaice.dev.Tasks;

namespace spaice.dev.App.Tests;

/// <summary>The parts of this feature, by name (see <see cref="Parts"/>).</summary>
internal static class TasksRunsParts
{
    extension(Parts parts)
    {
        public Briefs Briefs => parts.App.Get<Briefs>();
        public Prompts Prompts => parts.App.Get<Prompts>();
    }
}
