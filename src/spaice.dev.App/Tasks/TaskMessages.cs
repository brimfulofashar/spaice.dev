namespace spaice.dev.App.Tasks;

/// <summary>What the components of the Tasks blade tell each other (see <see cref="Frame.Messages"/>).</summary>
public static class TaskMessages
{
    /// <summary>Name a new sub-task under the task picked in the tree.</summary>
    public const string AddSubtask = "task.menu.subtask.add";

    /// <summary>Give the task picked in the tree another name.</summary>
    public const string Rename = "task.menu.task.rename";

    /// <summary>Delete the task picked in the tree, after asking.</summary>
    public const string Delete = "task.menu.task.delete";
}
