using spaice.dev.Projects;

namespace spaice.dev.App.Tests;

/// <summary>The parts of this feature, by name (see <see cref="Parts"/>).</summary>
internal static class ProjectsArrangingParts
{
    extension(Parts parts)
    {
        public Arranging Arranging => parts.App.Get<Arranging>();
    }
}
