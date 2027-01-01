using spaice.dev.Checks;

namespace spaice.dev.App.Tests;

/// <summary>The parts of this feature, by name (see <see cref="Parts"/>).</summary>
internal static class ChecksFeatureParts
{
    extension(Parts parts)
    {
        public FeatureChecks FeatureChecks => parts.App.Get<FeatureChecks>();
    }
}
