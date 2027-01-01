using spaice.dev.Tasks;

namespace spaice.dev.App.Tests;

/// <summary>The parts of this feature, by name (see <see cref="Parts"/>).</summary>
internal static class TasksRecordingParts
{
    extension(Parts parts)
    {
        public Reopening Reopening => parts.App.Get<Reopening>();
    }
}
