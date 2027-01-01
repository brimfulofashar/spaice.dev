using spaice.dev.Projects;

namespace spaice.dev.App.Tests;

/// <summary>The parts of this feature, by name (see <see cref="Parts"/>).</summary>
internal static class ProjectsSetupParts
{
    extension(Parts parts)
    {
        public CommandFinder CommandFinder => parts.App.Get<CommandFinder>();
        public ProjectForms ProjectForms => parts.App.Get<ProjectForms>();
    }
}
