# Commands

[Guide](README.md) › Commands

Everything you can click, you can also type in the chat box. When you click something, the chat shows the command for it, so you pick them up as you go.

## What you can type

| Start with | What happens |
|---|---|
| nothing | Plain text goes to the agent, as the next prompt of the picked task or the first one of a new task. In `main` it's a question about the project |
| `/` | Runs a command, such as `/done` |
| `!` | Runs one of the project's allowed commands, such as `!npm test`, and shows the result in the chat |

`/help` lists all commands, and `/help release` explains one.

## Type less

- **`Tab`** completes commands, features, tasks and files. `↑` and `↓` choose from the list, and `Enter` or `Tab` takes the choice.
- **`↑`** in an empty box brings back what you typed before. **`Ctrl+R`** searches it.
- **`;`** puts commands in a row: `/cd /Banner; /tick; /release v1.2`. They run in order. If one fails, the rest don't run.
- **`/yes`** and **`/no`** answer a question. You can answer in the same line: `/feature delete; /yes`.

![The chat in the Banner feature: its two tasks in short, the commands typed there, and three commands in a row in the box](../images/chat-chain.png)

In the lists below, `< >` is something you fill in, `[ ]` is optional, and `|` means one or the other.

## Go places

| Command | What it does |
|---|---|
| `/cd <feature>` | Goes to a feature: `/cd Close` for one under this one, `/cd /Banner/Close` from the top, `/cd ..` one up. With a task open, `/cd ..` leaves the task for its feature |
| `/cd <project>:` | Goes to a project. `/cd shop:/Banner` goes to a feature in it |
| `/ls` | Lists the features and tasks here, with numbers for the tasks |
| `/period [all \| today \| yesterday \| 7d \| <day>..<day>]` | Shows only the work of some days, for example `/period 18 Dec..20 Dec` |

## Projects

| Command | What it does |
|---|---|
| `/project` | Shows the project's folder, repository, agent and allowed commands |
| `/project new <name> [in <folder>]` | Starts a new project |
| `/project open <folder>` | Adds a folder you already have |
| `/project clone <address> <folder>` | Gets a project from GitHub |
| `/project way [<as-is \| new \| spaice>]` | Says [how the project is worked on](Projects.md#choose-how-to-work-on-existing-code), or changes it |
| `/arrange [now \| not]` | [Moves existing code into a folder for each feature](Projects.md#move-the-code-into-feature-folders), or leaves it where it is |
| `/project plan [<text>]` | Plans more features for the picked project |
| `/project start [main]` | Says which code features start from. With `main`, they start from `main` as it is now, if none has work yet |
| `/project describe <text>` | Asks for features for the project you're adding or planning |
| `/project suggest` | Asks for another proposal |
| `/project keep <feature>`, `/project drop <feature>` | Ticks or unticks a proposed feature |
| `/project move <feature> <under \| before \| after> <feature>` | Moves a proposed feature. `under main` puts it at the top |
| `/project create [bare]` | Makes the project, or makes it without features |
| `/project back`, `/project cancel` | Goes one step back, or closes the dialog |
| `/project settings` | Opens the settings |
| `/project rename <name>` | Changes its name in spaice |
| `/project remote <address \| none>` | Sets or removes the GitHub repository |
| `/project agent <claude \| codex \| antigravity \| local>` | Chooses the agent |
| `/project model <name \| default>` | Chooses the model |
| `/project effort <level \| default>` | Chooses the effort |
| `/project server [<address> \| usual]` | Says where Lemonade runs your local models, for all projects. Without an address it shows it, with what was found there |
| `/project allow <command>`, `/project deny <command>` | Adds or removes a command the agent may run |
| `/project copy [not] <file or folder>` | Adds or removes something that git ignores and each task's folder gets a copy of |
| `/project prepare [not] <command>` | Adds or removes a command that is run in each task's new folder |
| `/project check [not] <command>` | Adds or removes a command that builds or tests the project |
| `/project check found` | Adds the build and test commands your project's files suggest |
| `/project remove` | Takes the project off the list. The folder stays |

## Features

| Command | What it does |
|---|---|
| `/feature` | Shows what the feature is for, and who works in it |
| `/feature new <name>` | Adds a feature under this one |
| `/feature rename <name>` | Renames it |
| `/feature move <up \| down \| first \| last>` | Changes its place among the features beside it. Also `before <feature>` and `after <feature>` |
| `/feature role` | Opens [its role](Features.md#give-a-feature-a-role): agent, model, effort, what it's for and notes |
| `/feature agent <name>`, `/feature model <name>`, `/feature effort <level>` | Sets one of them for new work in the feature. `default` goes back to what the feature above it or the project has |
| `/feature purpose <text \| none>` | Says what the feature is for |
| `/feature note [<text>]` | Lists the notes for whoever works there, or adds one. `/feature note not <number>` takes one away |
| `/assign` | Lists the files that belong to this feature |
| `/assign <file or folder/> <feature \| none>` | Says which feature a file or folder belongs to |
| `/feature delete` | Deletes it, after asking |

## Tasks

| Command | What it does |
|---|---|
| `/new` | Your next prompt starts a new task |
| `/task <number \| title>` | Opens a task. The numbers come from the last `/ls` |
| `/task sub <title>` | Adds a sub-task |
| `/task rename <title>`, `/task delete` | Renames or deletes the open task |
| `/done`, `/reopen` | Marks the task as done or not done |
| `/reject [<why>]` | [Turns the task down](Tasks.md#turn-a-task-down): nothing is recorded, and it stays in the list with its chat and its changes. `/reopen` brings it back |
| `/done <move \| here>` | When a task [changed another feature's files](Tasks.md#when-a-task-changed-another-features-files): `move` records those there, `here` with this task |
| `/handover [go \| wait \| here \| open \| drop]` | Shows the [change in another feature](Tasks.md#when-an-agent-needs-another-feature) a task waits for, or answers it. `go` makes it now, `wait` waits for the edits there, `here` makes it in this feature, `open` goes to it, `drop` goes on without it |
| `/stop [<number> \| all]` | Stops this task's agent or tests, or a `!` command or check. With a number, the work `/jobs` lists under it. `all` stops every agent in the project, and its checks |
| `/test [fix \| stop]` | [Builds and tests](Tasks.md#test-a-task) what this task changed. `fix` asks the agent to make it pass, `stop` stops it |
| `/check [show \| fix \| stop]` | Builds and tests this feature with everything recorded in it. `show` says how it went last, `fix` asks the agent to make it pass, `stop` stops it |
| `/discard` | Throws away the task's edits not recorded yet, after asking. In a feature, those you made in the project's folder |
| `/folder [open [<number>] \| show]` | Says where the task's files and the project's folder are. `open` opens the task's folder, or with a number that of the task `/jobs` lists under it; `show` puts this feature in the project's folder |
| `/share` | Lets the task's chat go to GitHub, after asking |

## Plans

| Command | What it does |
|---|---|
| `/plan` | Shows the plan, or how far it is |
| `/plan go` | Carries it out |
| `/plan here` | Does everything in the feature you're in |
| `/plan move <number> <feature>` | Moves a part to another feature. The number is the one the plan shows |
| `/plan cancel` | Drops the task |
| `/plan open` | Opens the part that is holding things up |
| `/plan next` | Carries on with the plan |
| `/stop` | In the task you started, stops all parts being built |

## Changes

| Command | What it does |
|---|---|
| `/log` | Lists the files the task changed or, with no task open, those of the feature. `/log <file>` lists a file's versions |
| `/files <list \| tree>` | Shows the changed files, or the whole project |
| `/diff <file \| number>` | Opens a file |
| `/version [<number> [open]]` | Lists the versions, picks one, or opens the task that made it. 1 is the newest |
| `/compare <number \| before>` | Compares with another version, or with the one before |
| `/diffview <side \| inline \| changes \| whole>` | Changes how the diff looks |
| `/why [file]` | Says why the picked version of the file changed |

## Shipping

| Command | What it does |
|---|---|
| `/push` | Sends the task's feature to GitHub |
| `/get` | Gets what others have sent to GitHub |
| `/tick [feature]`, `/untick [feature \| all]` | Ticks or unticks a feature, with those under it |
| `/publish` | Sends the ticked features, after asking |
| `/build [on <release>]` | Builds and tests the ticked features together. Nothing is released |
| `/build [show \| stop \| open]` | Says how it went last, stops it, or opens the folder it was built in |
| `/build fix` | When they don't pass, has the agent find out why and which feature should change. It changes nothing yet |
| `/build [go \| cancel]` | Starts that fix, or drops it |
| `/build move <number> <feature>` | Makes a part of the fix in another of the features |
| `/release <name>` | Releases the ticked features |
| `/release <name> on <release>` | The same, on top of an earlier release |
| `/release <name> to <folder>` | Puts the release's files into a folder as well, now and next time. `to none` ends that |
| `/release <name> to <folder> with <path>, …` | Puts what the build makes there instead, such as `with dist` |

If nothing is ticked, `/publish`, `/build` and `/release` tick the feature you're in and use that.

## The window

| Command | What it does |
|---|---|
| `/peek <blade>` | Goes to a blade, and opens it if it's folded |
| `/fold <blade>`, `/unfold <blade>` | Folds a blade to a strip, or opens it. `files` is the list of files, and `task-chat` the chat under the tasks |
| `/chat <full \| partial \| strip>` | The chat across the window, beside the other blades, or folded |
| `/theme [light \| dark \| system]` | Light or dark colours, or whichever your system uses. On its own, says which it is |
| `/close <features \| tasks \| changes \| file>` | Closes a blade, or the open file |
| `/problem [fix \| dismiss]` | Shows the message at the top, does what it offers, or hides it |
| `/jobs [<number> \| open \| close \| clear \| most <n>]` | Lists all work: what agents are doing, what waits and for whom, and what needs you. With a number, goes to it. `open` shows the list over the blades, and `close` shuts it. `clear` drops the ones that ended. `most 5` lets five agents work at once |
| `/more` | Shows more of what happened earlier in this feature or project |
| `/clear` | Removes the commands typed in this feature or task, and those below it, from the chat. The conversation stays |

A blade is `chat`, `projects`, `features`, `tasks` or `changes`.

## The agent's own commands

With a task open, commands of the agent itself also work. See [Choosing an agent](Choosing-an-agent.md#use-the-agents-own-commands).
