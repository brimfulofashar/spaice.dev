using spaice.dev.Tasks;

namespace spaice.dev.App.Tests;

/// <summary>The parts of this feature, by name (see <see cref="Parts"/>).</summary>
internal static class TasksJobsParts
{
    extension(Parts parts)
    {
        public JobList JobList => parts.App.Get<JobList>();
        public TaskStates TaskStates => parts.App.Get<TaskStates>();
        public AllWork AllWork => parts.App.Get<AllWork>();
    }
}
