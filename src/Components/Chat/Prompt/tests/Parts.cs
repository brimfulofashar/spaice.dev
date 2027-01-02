using spaice.dev.Chat;

namespace spaice.dev.App.Tests;

/// <summary>The parts of this feature, by name (see <see cref="Parts"/>).</summary>
internal static class ChatPromptParts
{
    extension(Parts parts)
    {
        public PromptLine PromptLine => parts.App.Get<PromptLine>();
        public Completion Completion => parts.App.Get<Completion>();
    }
}
