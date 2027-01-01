using spaice.dev.Tasks;

namespace spaice.dev.App.Tests;

/// <summary>The parts of this feature, by name (see <see cref="Parts"/>).</summary>
internal static class TasksTreeParts
{
    extension(Parts parts)
    {
        public SubTasks SubTasks => parts.App.Get<SubTasks>();
    }
}
