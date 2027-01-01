using spaice.dev.Tasks;

namespace spaice.dev.App.Tests;

/// <summary>The parts of this feature, by name (see <see cref="Parts"/>).</summary>
internal static class TasksRejectingParts
{
    extension(Parts parts)
    {
        public Rejecting Rejecting => parts.App.Get<Rejecting>();
    }
}
