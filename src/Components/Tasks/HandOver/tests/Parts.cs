using spaice.dev.Tasks;

namespace spaice.dev.App.Tests;

/// <summary>The parts of this feature, by name (see <see cref="Parts"/>).</summary>
internal static class TasksHandOverParts
{
    extension(Parts parts)
    {
        public HandOvers HandOvers => parts.App.Get<HandOvers>();
    }
}
