using spaice.dev.Features;

namespace spaice.dev.App.Tests;

/// <summary>The parts of this feature, by name (see <see cref="Parts"/>).</summary>
internal static class FeaturesPicksParts
{
    extension(Parts parts)
    {
        public Picks Picks => parts.App.Get<Picks>();
    }
}
