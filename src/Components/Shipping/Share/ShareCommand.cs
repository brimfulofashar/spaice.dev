using spaice.dev.App.Base;
using spaice.dev.App.Frame;
using static spaice.dev.App.Base.Words;

namespace spaice.dev.Shipping;

/// <summary>The command that shares a task's chat.</summary>
[Part]
public sealed class ShareCommand(AppData data, Notices notices, TaskBook book, CommandLog log, ChatSharing sharing) : ICommands
{
    public IEnumerable<SpaiceCommand> Commands =>
    [
        new(420, "share", "", "Let the task's chat go to GitHub with the next push (asks first); without it, chats stay on this computer", CmdShare),
    ];

    private Task CmdShare(string args)
    {
        if (book.Task(data.U.Task) is not { } t) { log.Err("Open a task first: /share shares its chat."); return Done; }
        sharing.AskShareChat(t.Id);
        if (notices.Confirm is not null) log.SayAnswer();
        return Done;
    }
}
