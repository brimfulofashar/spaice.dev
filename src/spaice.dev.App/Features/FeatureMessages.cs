namespace spaice.dev.App.Features;

/// <summary>What the components of the Features blade tell each other (see <see cref="Frame.Messages"/>).</summary>
public static class FeatureMessages
{
    /// <summary>Name a new feature under the one picked in the tree.</summary>
    public const string AddSubfeature = "feature.menu.subfeature.add";

    /// <summary>Give the feature picked in the tree another name.</summary>
    public const string Rename = "feature.menu.feature.rename";

    /// <summary>Delete the feature picked in the tree, after asking.</summary>
    public const string Delete = "feature.menu.feature.delete";

    /// <summary>Show the role of the picked feature, to change it.</summary>
    public const string EditRole = "feature.menu.role.edit";

    /// <summary>The same, typed as a command, which is about the feature the chat is in.</summary>
    public const string EditRoleTyped = "feature.command.role.edit";
}
