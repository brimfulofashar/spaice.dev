# Choosing an agent

[Guide](README.md) › Choosing an agent

You choose the agent for each project, along with its model and effort, and a feature can [have its own](Features.md#give-a-feature-a-role). Your features, tasks and history belong to the project, so you can change the agent without losing them.

## Change it

Open the project's **Settings** and pick a **Coding agent**, **Model** and **Effort**.

![Project settings with the list of agents open](../images/agent-settings.png)

Or in the chat:

```text
/project agent codex
/project model default
/project effort high
```

- **Its default** leaves the model or the effort to the agent's own settings.
- **Other…** lets you type any model name. Which ones work depends on your account.
- **Higher effort** is slower and uses more of your allowance.
- New tasks use the new agent. A task you've already started stays with its own, because no other agent can carry on its conversation.

## How they differ

| | Claude Code | Codex | Antigravity |
|---|---|---|---|
| Used on real projects with spaice | Yes | Not yet | Not yet |
| Keeps to your list of commands | Yes | It is told the list, but nothing enforces it | Yes, unless your own Antigravity settings allow more |
| Its own slash commands work in the chat | Yes | No | Yes, except those that need its own screen |

Support for Codex and Antigravity follows their published documentation. Try them on something small first, and please [report what goes wrong](https://github.com/brimfulofashar/spaice.dev/issues).

## What the agent may run

Every agent may change the files in the project's folder. What else it can do depends on the agent:

- **Claude Code** refuses any command that isn't on [the project's list](Projects.md#decide-what-the-agent-may-run).
- **Codex** works in its own sandbox: its commands can change files only in the task's folder, and can't use the network. Downloading packages may fail because of that.
- **Antigravity** runs the commands on the list with simple arguments, and refuses others unless your own settings for it allow them.

Nobody can answer the agent's permission questions while it works, so a command that isn't allowed is simply refused. If the agent tells you it couldn't run something, add the command in the settings and ask again.

## Use the agent's own commands

With a task open, type the agent's command as you would in a terminal, for example `/compact`. When spaice has a command of the same name, the agent's is used. To get spaice's, put `spaice:` in front: `/spaice:clear`.
