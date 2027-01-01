using spaice.dev.Features;

namespace spaice.dev.App.Tests;

/// <summary>The parts of this feature, by name (see <see cref="Parts"/>).</summary>
internal static class FeaturesEditsParts
{
    extension(Parts parts)
    {
        public FeatureEdits FeatureEdits => parts.App.Get<FeatureEdits>();
    }
}
