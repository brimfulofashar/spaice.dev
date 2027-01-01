using spaice.dev.Chat;

namespace spaice.dev.App.Tests;

/// <summary>The parts of this feature, by name (see <see cref="Parts"/>).</summary>
internal static class ChatConversationParts
{
    extension(Parts parts)
    {
        public Conversation Conversation => parts.App.Get<Conversation>();
    }
}
