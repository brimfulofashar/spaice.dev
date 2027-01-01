using spaice.dev.Projects;

namespace spaice.dev.App.Tests;

/// <summary>The parts of this feature, by name (see <see cref="Parts"/>).</summary>
internal static class ProjectsMappingParts
{
    extension(Parts parts)
    {
        public Mapping Mapping => parts.App.Get<Mapping>();
    }
}
