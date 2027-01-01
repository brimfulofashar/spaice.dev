using spaice.dev.Tasks;

namespace spaice.dev.App.Tests;

/// <summary>The parts of this feature, by name (see <see cref="Parts"/>).</summary>
internal static class TasksNotesParts
{
    extension(Parts parts)
    {
        public RepositoryNotes RepositoryNotes => parts.App.Get<RepositoryNotes>();
    }
}
