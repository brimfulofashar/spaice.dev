using spaice.dev.Tasks;

namespace spaice.dev.App.Tests;

/// <summary>The parts of this feature, by name (see <see cref="Parts"/>).</summary>
internal static class TasksStraysParts
{
    extension(Parts parts)
    {
        public StrayEdits StrayEdits => parts.App.Get<StrayEdits>();
    }
}
