using spaice.dev.Checks;

namespace spaice.dev.App.Tests;

/// <summary>The parts of this feature, by name (see <see cref="Parts"/>).</summary>
internal static class ChecksBuildsParts
{
    extension(Parts parts)
    {
        public CheckQueue CheckQueue => parts.App.Get<CheckQueue>();
    }
}
