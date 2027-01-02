using spaice.dev.Features;

namespace spaice.dev.App.Tests;

/// <summary>The parts of this feature, by name (see <see cref="Parts"/>).</summary>
internal static class FeaturesRoleParts
{
    extension(Parts parts)
    {
        public RoleDialogs RoleDialogs => parts.App.Get<RoleDialogs>();
    }
}
