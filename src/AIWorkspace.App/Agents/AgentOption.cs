namespace AIWorkspace.App.Agents;

/// <summary>An entry of the agent, model and effort drop-downs; "" is the agent's own default.</summary>
public sealed record AgentOption(string Id, string Text)
{
    public override string ToString() => Text;
}
