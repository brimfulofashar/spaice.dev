using spaice.dev.App.Base;
using spaice.dev.App.Frame;
using spaice.dev.Features;
using static spaice.dev.App.Base.Words;

namespace spaice.dev.Shipping;

/// <summary>The command that publishes the ticked features.</summary>
[Part]
public sealed class PublishCommand(Notices notices, CommandLog log, Picks picks, Publishing publishing) : ICommands
{
    public IEnumerable<SpaiceCommand> Commands =>
    [
        new(440, "publish", "", "Publish the ticked features (or this one), each as its own branch", CmdPublish),
    ];

    private Task CmdPublish(string args)
    {
        if (!picks.TickIfNone()) return Done;
        publishing.AskPublish();
        if (notices.Confirm is not null) log.Out("Answer in the dialog: it lists what gets published.");
        return Done;
    }
}
