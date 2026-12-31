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

| | Claude Code | Codex | Antigravity | Local model |
|---|---|---|---|---|
| Where the model runs | With its maker | With its maker | With its maker | On your computer |
| Used on real projects with spaice | Yes | Not yet | Not yet | Not yet |
| Keeps to your list of commands | Yes | It is told the list, but nothing enforces it | Yes, unless your own Antigravity settings allow more | Yes |
| Its own slash commands work in the chat | Yes | No | Yes, except those that need its own screen | It has none |

Support for Codex, Antigravity and local models follows published documentation. Try them on something small first, and please [report what goes wrong](https://github.com/brimfulofashar/spaice.dev/issues).

## What the agent may run

Every agent may change the files in the project's folder. What else it can do depends on the agent:

- **Claude Code** refuses any command that isn't on [the project's list](Projects.md#decide-what-the-agent-may-run).
- **Codex** works in its own sandbox: its commands can change files only in the task's folder, and can't use the network. Downloading packages may fail because of that.
- **Antigravity** runs the commands on the list with simple arguments, and refuses others unless your own settings for it allow them.
- **A local model** can only find, read, search and change files in the task's folder, and have spaice run the commands on the list. It has no way to do anything else.

Nobody can answer the agent's permission questions while it works, so a command that isn't allowed is simply refused. If the agent tells you it couldn't run something, add the command in the settings and ask again.

## Use a model on your own computer

You can work with a model that runs on your own computer. Your code isn't sent to an AI company, and there is no account or allowance. The model runs in [Lemonade](https://lemonade-server.ai), a server for local models. spaice does the agent's part itself, so you need no other agent.

1. Install Lemonade and start it.
2. Download a model in it that is marked for **tool calling**, such as `Qwen4-35B-A3B-GGUF`. Models are large, often tens of gigabytes, and a good graphics card makes them much faster.
3. In the project's settings, pick **Local model** as the coding agent. Under **Local model's address** it says whether Lemonade was found and how many of its models can be used.
4. Choose the model, and save.

![Project settings with a local model and its address](../images/local-model-settings.png)

Or type it:

```
/project agent local
/project model Qwen4-35B-A3B-GGUF
```

Good to know:

- **This is new.** Local models make more mistakes than the large ones, so give them small tasks and look closely at what they changed.
- **The first prompt takes longer**, because Lemonade has to load the model.
- **Give the model enough room.** If spaice says that it takes too little at once, set a larger context size (`ctx_size`) for it in Lemonade, 32768 or more.
- **One at a time.** Lemonade usually answers one request after the other, so several tasks at once don't go faster.
- spaice never has Lemonade download a model, and doesn't use those that Lemonade only passes on to the cloud.
- **Lemonade can be on another computer of yours.** Type that computer's address, such as `192.168.1.5`, or use `/project server 192.168.1.5`. What the model reads of your code is then sent there, without encryption unless the address starts with `https://`. The address counts for all your projects on this computer; `/project server usual` goes back to the usual one.
- **If Lemonade wants a key**, set the environment variable `LEMONADE_API_KEY`, as for its own programs, and open spaice again.

## Use the agent's own commands

With a task open, type the agent's command as you would in a terminal, for example `/compact`. When spaice has a command of the same name, the agent's is used. To get spaice's, put `spaice:` in front: `/spaice:clear`.
