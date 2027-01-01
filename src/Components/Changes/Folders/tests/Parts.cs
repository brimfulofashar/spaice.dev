using spaice.dev.Changes;

namespace spaice.dev.App.Tests;

/// <summary>The parts of this feature, by name (see <see cref="Parts"/>).</summary>
internal static class ChangesFoldersParts
{
    extension(Parts parts)
    {
        public TaskFolders TaskFolders => parts.App.Get<TaskFolders>();
        public SolutionFolder SolutionFolder => parts.App.Get<SolutionFolder>();
    }
}
