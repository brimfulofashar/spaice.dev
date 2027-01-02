using spaice.dev.App.Base;
using spaice.dev.App.Frame;
using static spaice.dev.App.Base.Words;

namespace spaice.dev.Chat;

/// <summary>The command that shows what was said before.</summary>
[Part]
public sealed class MoreCommand(CommandLog log, Conversation chat) : ICommands
{
    public IEnumerable<SpaiceCommand> Commands =>
    [
        new(600, "more", "", "Show more of what happened earlier in this feature or project", CmdMore),
    ];

    /// <summary>/more: shows earlier blocks. It leaves no line of its own, which would take the chat back to its end.</summary>
    private Task CmdMore(string args)
    {
        if (chat.Chat().Earlier == 0) { log.Out("There's nothing earlier here."); return Done; }
        log.TakeBack();
        chat.ShowEarlier();
        return Done;
    }
}
