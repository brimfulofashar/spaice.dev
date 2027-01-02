using spaice.dev.Changes;

namespace spaice.dev.App.Tests;

/// <summary>The parts of this feature, by name (see <see cref="Parts"/>).</summary>
internal static class ChangesOverlapsParts
{
    extension(Parts parts)
    {
        public Overlaps Overlaps => parts.App.Get<Overlaps>();
    }
}
