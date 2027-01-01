using spaice.dev.Chat;

namespace spaice.dev.App.Tests;

/// <summary>The parts of this feature, by name (see <see cref="Parts"/>).</summary>
internal static class ChatRunningParts
{
    extension(Parts parts)
    {
        public AllowedCommands AllowedCommands => parts.App.Get<AllowedCommands>();
    }
}
