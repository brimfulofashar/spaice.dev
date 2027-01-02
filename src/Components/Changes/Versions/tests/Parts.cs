using spaice.dev.Changes;

namespace spaice.dev.App.Tests;

/// <summary>The parts of this feature, by name (see <see cref="Parts"/>).</summary>
internal static class ChangesVersionsParts
{
    extension(Parts parts)
    {
        public TaskChanges TaskChanges => parts.App.Get<TaskChanges>();
    }
}
