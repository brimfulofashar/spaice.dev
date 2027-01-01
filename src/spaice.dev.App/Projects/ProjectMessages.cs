namespace spaice.dev.App.Projects;

/// <summary>What the components of the Projects blade tell each other (see <see cref="Frame.Messages"/>).</summary>
public static class ProjectMessages
{
    /// <summary>Show the dialog for a project from scratch.</summary>
    public const string New = "project.menu.project.new";

    /// <summary>Show the dialog for a folder on this computer.</summary>
    public const string Open = "project.menu.project.open";

    /// <summary>Show the dialog for a project on GitHub.</summary>
    public const string Clone = "project.menu.project.clone";

    /// <summary>Take the project picked in the list off it, after asking.</summary>
    public const string Remove = "project.menu.project.remove";

    /// <summary>Show the settings of the picked project, to change them.</summary>
    public const string EditSettings = "project.menu.settings.edit";

    /// <summary>The same, typed as a command.</summary>
    public const string EditSettingsTyped = "project.command.settings.edit";
}
