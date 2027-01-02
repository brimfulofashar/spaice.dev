using spaice.dev.Projects;

namespace spaice.dev.App.Tests;

/// <summary>The parts of this feature, by name (see <see cref="Parts"/>).</summary>
internal static class ProjectsDialogParts
{
    extension(Parts parts)
    {
        public ProjectDialogCommands ProjectDialogCommands => parts.App.Get<ProjectDialogCommands>();
    }
}
