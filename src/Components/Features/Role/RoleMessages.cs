namespace spaice.dev.Features;

/// <summary>What asks for the dialog with a feature's role (see <see cref="Messages"/>).</summary>
public static class RoleMessages
{
    /// <summary>Show the role of the feature picked in the tree, to change it.</summary>
    public const string Edit = "feature.menu.role.edit";

    /// <summary>The same, typed as a command, which is about the feature the chat is in.</summary>
    public const string EditTyped = "feature.command.role.edit";
}
