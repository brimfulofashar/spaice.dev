# spaice user guide

spaice is a desktop app for building software with an AI coding agent, one feature at a time. You ask for something in a feature, the agent changes the code, and when you mark the task as done, the change is recorded there with the reason for it. When you're ready, you pick the features to ship.

![The spaice window: the chat on the left, then features, tasks and the changes of one task](../images/hero.png)

*In the app's own title bar spaice is called "AI Workspace". It's the same program.*

## Start here

1. [Getting started](Getting-started.md): install spaice, sign in your agent, and finish your first task.
2. [A day with spaice](A-day-with-spaice.md): the usual round, from request to release, on one page.

## How to

| Page | What it covers |
|---|---|
| [Projects](Projects.md) | Start, open or clone a project, get its first features, change its settings |
| [Features](Features.md) | Add, rename and delete features, and see what uses what |
| [Tasks](Tasks.md) | Ask the agent for work, finish it, split it up, stop it or throw it away |
| [Plans](Plans.md) | What happens when a request belongs in more than one feature |
| [Reviewing changes](Reviewing-changes.md) | See what changed in a file, compare versions, and find out why |
| [Publishing and releasing](Publishing-and-releasing.md) | Send features to GitHub and put a release together |
| [Working with others](Working-with-others.md) | Share a project, and what your teammates get to see |
| [Choosing an agent](Choosing-an-agent.md) | Claude Code, Codex and Antigravity, their models and what they may run |

## Look something up

| Page | What it covers |
|---|---|
| [Commands](Commands.md) | The chat box, and every command you can type in it |
| [The window and the keyboard](Window-and-keyboard.md) | Blades, folding, resizing and shortcuts |
| [Troubleshooting](Troubleshooting.md) | Messages you may see, and what to do about them |

## Words used in this guide

| Word | Meaning |
|---|---|
| **Project** | A folder with your code, and a git repository of its own |
| **Feature** | A part of your project that is built, reviewed and released on its own. In git it's a branch |
| **Task** | One piece of work in a feature: your prompts, the agent's replies and what changed |
| **Recording** | What a task changed, saved in its feature when you mark the task as done |
| **Release** | The features you picked, put together under a name such as `v1.0` |
| **`main`** | Where releases go. You don't work in it, but you can ask about the project there |
| **Blade** | A panel of the window. Each one shows more about what you picked in the one before it |
