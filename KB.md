# spaice knowledge base

Every feature spaice has, and every decision behind it: what was decided, why, and what it replaced. It was put together from all the working sessions and their forks, the notes of every release, and the code.

- [README.md](README.md) explains in detail how the app behaves today. [AGENTS.md](AGENTS.md) holds the rules for working on it. This file adds the reasons.
- Where an old decision and the code disagree, the code was taken as true and the old decision is marked as replaced.

**Contents**

1. [What spaice is](#1-what-spaice-is)
2. [How it came about](#2-how-it-came-about)
3. [Features](#3-features)
4. [Decisions](#4-decisions)
5. [Ideas not built, dropped or replaced](#5-ideas-not-built-dropped-or-replaced)
6. [Known limits](#6-known-limits)
7. [Open points](#7-open-points)
8. [Problems worth remembering](#8-problems-worth-remembering)
9. [Sources](#9-sources)

---

## 1. What spaice is

A desktop app for building software feature by feature with a coding agent (Claude Code, Codex, Antigravity, or spaice's own for a model on your computer). Each request to the agent is a **task** inside a **feature**. Marking the task as done records its changes in that feature, with the reason. A release is put together from the features you pick, instead of from whatever was merged.

| Word | Meaning |
|---|---|
| **Project** | A solution folder with a git repository that ChangeGraph works in |
| **Feature** | A long-lived line of work: an ordinary git branch. Features nest; a sub-feature branches off its parent |
| **Task** | A set of prompts to the agent within one feature. It can have sub-tasks |
| **Recording** | What a task changed, saved in its feature when the task is marked as done. A reopened task can have several |
| **Release** | One tagged commit on `main`, holding the picked features and what they build on |
| **`r0`** | The project's original code, from before any feature. Every top-level feature starts there. It is `r1`, `r2`… once features were moved on to a newer `main` |
| **`main`** | Holds releases and nothing else. It is the root of the feature tree. It takes no work, only questions about the project. In a project that carries on as it is, it takes the work, and there are no features |
| **Way** | How a project is worked on: as it is, with features for new work, or the way spaice is built |
| **Blade** | A panel of the window. Each one is in the context of the blade to its left |
| **Brief** | What spaice tells the agent about the feature and the work already done in it |
| **ChangeGraph** | The part of spaice that records changes by feature on top of git. `cg` is its own command-line program, which spaice doesn't need |

The projects, namespaces and program are called `spaice.dev`; in texts the app is spaice.

---

## 2. How it came about

1. A mind map of another app's features and their dependencies, then the same app drawn as a tree of git branches: every branch a feature, every sub-branch a sub-feature.
2. An interactive web prototype with the blades: Projects, Features, Conversation, Files, History, Diff. It simulated the agent's changes. The question of whether git supports long-lived features led to the idea of features as long-lived branches.
3. Conversation becomes Tasks with sub-tasks. Files becomes Changes, with a list and a tree. Diff becomes Context, with what the file is for and why it changed.
4. Rebuilt as a desktop app with Avalonia and Blazonia. ChangeGraph and Claude Code replace the simulation.
5. Publishing, releasing, the project dialog, planning a new project's features, planning each task. The first website and the first release.
6. Typed commands, chaining, the chat pinned on the left, one Changes blade, the text look, and releases of only the ticked features.
7. Every blade folds; the agent, model and effort can be chosen.
8. The new ChangeGraph: features are git branches, and tasks travel with the project.
9. The repository's history starts again from a single commit, "v0 initial commit". The tags and releases stay.

What each release brought is in the [notes of the releases](https://github.com/brimfulofashar/spaice.dev/releases).

---

## 3. Features

### 3.1 Projects

| Feature | What it does | Command |
|---|---|---|
| New project | Makes a new folder from a name and a place, then goes on to describing the project. Back or Cancel removes the folder while it is still empty | `/project new <name> [in <folder>]` |
| Open a folder | Adds a folder on this computer. An existing git repository starts from its `main` (or `master`) as it is | `/project open <folder>` |
| Choose how to work on it | Asked of every project that is there already, opened or cloned. **Carry on as it is**: no feature branches, tasks go straight on the project's own branch. **Feature branches for new work**: the code stays, new work goes into features. **Rebuild it the way spaice is built**: a folder and a branch for each feature, loosely coupled, with KISS, DRY, SOLID and YAGNI. Kept with the project, told to the agent with every request, and changed in the settings. New projects have the last | `/project way <as-is, new or spaice>` |
| Move the code into feature folders | For a project that is to be built the way spaice is: an agent moves the code there in one task on `main`, and the features start from the result. Or the code is left where it is. Until one of them, features take no work | `/arrange now`, `/arrange not` |
| Suggest how to build and test | Finds .NET solutions and projects, `package.json` and `Cargo.toml` in the project, and suggests the commands for each, with its subfolder. Shown when opening a folder and in the settings of a project without any; set and told in the chat for a clone. Nothing runs by it | `/project check found` |
| Clone | Clones a shared project from GitHub. Its tasks come along | `/project clone <url> <folder>` |
| Describe it, get features | Shown for every project without features. The agent gets the list of files and types, changes nothing, and proposes in one run a tree of features with purposes, files and links. You untick, rearrange, go back or ask again before anything is made | `/project describe <text>`, `suggest`, `keep`, `drop`, `move`, `create`, `back`, `cancel` |
| Rearrange the proposal | Drag a feature into another one or between two; Alt with the arrow keys does the same | `/project move <feature> under, before or after <feature>` |
| Plan features later | **Plan features…** on `main` proposes what is missing and fills in the files. Existing features stay as they are | `/project plan [<text>]` |
| Ask about the project | A prompt on `main` is a question: the agent only reads. Its answer can lead on to **Plan features…** | type it on `main` |
| Start from a newer `main` | When `main` has moved on and no feature has work, all of them can start from there. Otherwise spaice only says so | `/project start [main]` |
| Create without features | Starts with only `main` | `/project create bare` |
| Settings | Name, GitHub repository, how it is worked on, agent with model and effort, the allowed commands, and what each task's folder needs beyond what is recorded: ignored files to copy in, commands to run in a new one; and the commands that build and test the project | `/project settings`, `rename`, `remote <url or none>`, `copy [not] <file>`, `prepare [not] <command>`, `check [not] <command>` |
| Remove | Takes the project off the list and leaves the folder alone. Opening it again brings its recorded tasks back | `/project remove` |

Folder names are checked against Windows' rules by spaice itself, because .NET's own list lets `:` through.

### 3.2 Allowed commands

| Feature | What it does | Command |
|---|---|---|
| Allowed commands | The shell commands the agent may run in the project, one per line. Each allows that command with any arguments | `/project allow <command>`, `/project deny <command>` |
| Popular commands | A button opens a tree of common commands by tool (.NET, Node, Python, Git, Other), with tick boxes and a hint on what allowing each one means | in the dialog |
| Suggestions | The field suggests known commands for the line being typed | in the dialog |
| Run one yourself | Runs an allowed command and shows its output in the chat. No shell is involved: `&`, `\|`, `;` and the like are refused | `!<command>` |

### 3.3 Features tree

| Feature | What it does | Command |
|---|---|---|
| Tree | The project's features under `main`. Folding is remembered; the arrow keys work | `/cd`, `/ls` |
| Add, rename, delete | A sub-feature goes under the picked one. Names are checked while you type: letters, digits, `-`, `_` and `.` | `/feature new`, `rename`, `delete` |
| Order | Dragging a feature between those beside it, or Alt with ↑ ↓, changes the order shown. It stays under its parent | `/feature move up`, `down`, `first`, `last`, `before`, `after` |
| Files of a feature | With no task picked, the Changes blade shows the files that belong to the feature and those under it; under `main`, those that belong to none. "Belongs to" gives a file to another feature | `/assign <file or folder/> <feature or none>`, `/log` |
| Safe deletion | The confirmation names the recordings that are in no release and no other feature, since they would go too | asks first |
| Purpose | One sentence on what the feature is for. It shows as a hint and goes into the brief | `/feature`, `/feature purpose <text>` |
| Role | The agent, model and effort for work in the feature, and notes for whoever works there. What isn't set is as in the feature it is in, or the project. The agent can add a note when its work is recorded, and the chat says so | **Role…**, `/feature role`, `agent`, `model`, `effort`, `note [not]` |
| Uses and used by | ↗ ↙ ⇅ mark the features that depend on the picked one, or the other way round. Links come from recorded work, from the original code that belongs to the features, from a task's plan, or by hand | shown in the tree |
| "in folder" | Marks the feature whose files are in the solution folder now. A button puts the picked feature there | `/folder show` |
| Tick boxes | Choose features to publish or release. Ticking one ticks those under it. Half ticked (`[~]`) means only part of it is ticked, or the ticked ones build on it | `/tick`, `/untick [feature or all]` |
| Period | A range slider under a histogram of each day's activity. Outside the period, tasks and messages are grey and changes are hidden with a count. Sending a prompt stretches it to today | `/period all`, `today`, `yesterday`, `7d`, `18 Dec..20 Dec` |

### 3.4 Tasks

| Feature | What it does | Command |
|---|---|---|
| Start a task | A prompt with no task picked starts one; its first line is the title until the agent names it | type it, or `/new` first |
| Names | The agent gives a task a short name with its plan, or else with its first reply. One you give it counts instead. Until there is one, others see "Task in /Banner" and you see your first line | `/task rename <title>` |
| Sub-tasks | Nested as deep as you like. A task can't be done while one is open. Each records its own changes. One can't be added or reopened while a task above it has unrecorded edits or the agent is working on it; the bar offers to mark that task as done | `/task sub <title>` |
| Open, rename, delete | By number from `/ls`, or by the start of the title. Deleting keeps what was recorded in the feature | `/task <number or title>`, `rename`, `delete` |
| Done | Records the edits in the feature, with the title as the reason and the agent's final reply. It sends nothing to GitHub | `/done`, or Space in the tree |
| Reopen | A done task takes no prompts until it is marked as not done. Finishing it again adds a second recording | `/reopen` |
| Reject | Closes a task that isn't wanted, without recording what it changed. It stays in the list with its chat and its edits, to look at, and takes its open sub-tasks along. Nothing waits for it any more. Marking it as not done brings its edits back. A done task can't be rejected. Its name goes along with the next push, as a log of what was turned down | `/reject [<why>]`, **Reject** |
| Discard edits | Throws away the task's edits not recorded yet, or, in a feature, those made by hand in the solution folder | `/discard`, asks first |
| Stop | Ends the agent's run, or a running `!command`. Closing spaice stops them all; what they changed stays with their tasks | `/stop [<number>, all]`, Esc |
| A folder per task | Each task works in its own copy of its feature's files, beside the app's data. It survives a restart and is removed when the task is done, rejected or deleted. The edits reach the feature, and the solution folder if it shows that feature, when the task is done | `/folder [open [<number>]]`, **Open folder** |
| Several at once | Tasks run side by side, in one feature or several. Three agents work at once unless you change it; further prompts wait their turn. A task and its sub-tasks take turns | `/jobs most <n>` |
| A list of all work | The top bar counts what is at work, waits, needs you or has ended, in every project. A click lists it: each task with how it is doing, what it waits for and why, with buttons to go there, open its folder or stop it. It is a drawer over the blades, which stay where they are. It closes with Esc, or when you go to a task | click the count, or `/jobs open`, `/jobs close` |
| Work beside a feature | Icons after a feature's name say that an agent is at work there, that something waits, that something needs you, or that two tasks change the same places, with a number when there are several. Pointing at one names the tasks. A folded feature shows those of the features under it | automatic |
| Two tasks in the same file | Said while the agents are still at work. When two open tasks change the same places, in one feature or two, both chats say so once, and it shows in the Tasks blade, the list and the top bar. Other places in the same file only show in the list. Nobody is stopped: you can stop one, or let both go on | automatic |
| Build and test a task | spaice runs the project's build and test commands on a task's work when you ask: those set for it or, without any, the allowed ones that build or test. The agent only edits. The chat shows the command and the time so far. When one fails, a button gives the agent the end of what it said. While the tests of a Node project run, spaice notes what kind of value each function is given, so that what features use is known instead of guessed | **Test**, `/test`, `/test fix`, `stop` |
| Check a feature | The same commands on everything recorded in a feature, with the features it uses, when you ask. The tree says checking, passes or fails; a failure has a button to have the last task's agent fix it | the Check button, `/check`, `/check show`, `fix`, `stop` |
| Handing work over | An agent that needs a change in another feature asks for it. It becomes a small task there: made by the same agent when nobody works there, after the run that is going on otherwise. With unrecorded edits there and nobody at work, you choose. The first agent then goes on by itself | `/handover [go, wait, here, open, drop]` |
| Edits that belong elsewhere | A task that changed files that mainly belong to another feature isn't recorded until you say whether they move there or stay | `/done move`, `/done here` |
| Sorting out clashes | Work in different places is put together. When two tasks changed the same place, the second isn't recorded: its agent gets both versions, puts them together, and the task stays open for you to look at | mark it as done again |
| Edits by hand | What you changed in the solution folder goes along with the first task you start in the feature it shows | automatic |
| Work recorded elsewhere | Recordings made with `cg` or on another computer show up as done tasks. Each is taken in once, so one you delete stays deleted | automatic |

### 3.5 Planning a task

| Feature | What it does | Command |
|---|---|---|
| Plan first | Before a new task changes anything, the agent decides which features its work belongs in, reusing one that fits. If it all fits the picked feature, the task just starts | automatic for new tasks |
| Plan card | When the work spreads, the chat shows the parts in build order, and when each begins. Nothing is made until you answer | `/plan`, `/plan go`, `here`, `cancel` |
| Put it in | Moves a part to another feature | `/plan move <n> <feature>` |
| Same name, same feature | A proposed new feature named like an existing one becomes that one | automatic |
| Nothing to build | A part whose code is there already only makes the feature and says which files are its own. No agent run is started for it | automatic |
| Linked tasks | Each part is a task in its own feature, recorded when the agent finishes it. The original task comes last and stays open | automatic |
| Parts at the same time | A part begins once the parts it needs are recorded: those it uses, those its feature uses already, and those above it. Parts that don't need each other are built at the same time, within the number of agents that may work at once | automatic |
| Stop the plan | Stops every part being built. One that hadn't begun can go on later | **Stop the plan**, or `/stop` in the plan's own task |
| Parts under their task | The task's chat shows each part where it was built, with what was asked, answered and recorded, and the parts still to come. From the task's feature they are a line each, under the task | automatic |
| Back to the task | A part names the task it is part of, in its row and in the chat's heading, and a change another task asked for names that task. A click goes there | click it, or `/cd /<feature>; /task <title>` |
| Stuck part | A part that fails, is stopped or is reopened holds up the parts that need it, and the original task. The others go on. Marking it as done lets what waited begin, also while others are being built | `/plan next`, `/plan open` |

Only new tasks are planned. Later prompts to a task, and sub-tasks, aren't.

### 3.6 The agent

| Feature | What it does | Command |
|---|---|---|
| Choose the agent | Claude Code (the default), Codex, Antigravity or a local model (spaice's own agent), per project. New tasks use it; a started task keeps its own | `/project agent <claude, codex, antigravity or local>` |
| Say where local models run | In a project's settings, below the agent: the local model's address, with what was found there. One for all projects on this computer | `/project server <address or usual>` |
| Model and effort | Kept separately for each agent. "Its default" leaves it to the agent; any other model name can be typed | `/project model`, `/project effort` |
| Brief | The feature's purpose, which of the original files belong to it and to the features its code uses, the work recorded in it and in what it builds on, what its files are for, and a request for short replies | automatic |
| Code of used features | When a feature uses others, the agent gets a separate copy of the solution with them in it, to read only | automatic |
| About this file | After a task is done, the agent describes the files it created, and those whose purpose or behaviour changed. Each version keeps its own description | automatic |
| Progress | What the agent says and does shows small while it works; its final reply is the answer | automatic |

How they differ:

| | Claude Code | Codex | Antigravity | Local model |
|---|---|---|---|---|
| Run as | `claude -p`, streaming JSON | `codex exec --json` | `agy`, streaming JSON | No program: spaice asks the model itself, on Microsoft's agent harness |
| Allowed commands | Enforced: anything else is refused | Only told the list. Its sandbox limits it to the project's folder, without network | Enforced, unless the user's own settings allow more. On Windows, plain arguments only | Enforced: spaice runs them itself |
| Brief | With every prompt | With a task's first prompt | With a task's first prompt | With every prompt |
| Its own slash commands | Yes; it lists them itself | None are sent | Yes; common ones are suggested, others are sent on | It has none |
| Describing files | In a copy of the task's session | In a copy of the task's session | In a new session, without the task's conversation | In a copy of the task's conversation |
| Tried for real | Yes | No | No | No |

### 3.7 Changes

| Feature | What it does | Command |
|---|---|---|
| Files | What the task and its sub-tasks created (A), edited (M) or deleted (D), as a list or in a tree of the whole solution. The column folds | `/log`, `/files list`, `/files tree`, `/fold files` |
| History | One entry per recording that changed the file, from any task in any feature, plus the edits not recorded yet | `/log <file>`, `/version [n]` |
| Open the task behind a version | Jumps to the task and conversation that made it | `/version <n> open` |
| Diff | Side by side or inline, changes only or the whole file, with changed words highlighted | `/diff <file>`, `/diffview inline`, `side`, `whole`, `changes` |
| Compare | With the version before, or with any other | `/compare before`, `/compare <n>` |
| Why it changed | The task, the agent's reply, and what changed in the file ("Add method …") | `/why [file]` |
| Binary files | Recorded and released whole. Their size shows in place of lines | shown in the blade |

Files, History, the diff, "Why it changed" and "About this file" are all in this one blade.

### 3.8 GitHub, publishing and releasing

| Feature | What it does | Command |
|---|---|---|
| Push a task | Sends its feature's branch and those it builds on. | `/push` |
| Publish features | Sends the ticked features, and what they build on, each as its own branch | `/publish`, asks first |
| Release | Makes one tagged commit from `r0`, the ticked features and what they build on, and moves `main` to it. With a GitHub repository, it is published too | `/release <name>` |
| Build on | Starts from an earlier release instead: everything in that one stays, ticked or not | `/release <name> on <release>` |
| Check before releasing | Shows whether the features fit together. Two that changed the same thing are named, and Release stays off until that is settled. Features that are left out although all they build on is in it are named too | in the release box |
| Build together | Puts the ticked features together as a release would have them, in a separate folder, and runs the project's build and test commands there. Nothing is released. A failure is shown, and spaice asks before it releases those features | `/build`, `/build on <release>`, `show`, `stop`, `open` |
| Fix features that fail together | An agent reads the features together, with the error, and says why they fail and which of them should change. You can pick another feature, go ahead or drop it. Each part becomes a task in its feature. Once those are done, you build the features together again | **Ask … to fix it**, `/build fix`, `go`, `move <number> <feature>`, `cancel` |
| Release into a folder | Each release also goes into a new folder of its own at a place you choose, with or without GitHub: its files or, once the features have passed together, only what the build makes | `/release <name> to <folder> [with <path>, …]`, `to none` |
| Get what others sent | Brings teammates' new features, their work in features you have too, their releases and their tasks. spaice also looks by itself when it opens and as you go, at most every ten minutes, and only once the project has been to GitHub | `/get` |
| Both changed the same feature | Work in different places is put together, also when a push needs it. Where both changed the same place, both versions are kept, and a button puts them into the feature for a task to make one of them | automatic, `/problem fix` |
| Someone released first | Your release isn't sent and theirs stays. The release box opens again, with yours on top of theirs | automatic |
| Commits on GitHub's `main` | Commits that spaice didn't make are listed, and replaced only when you say so. A release is never replaced | asks first |
| Commits on the local `main` | Commits made by hand are kept as a feature named `main-before-<release>` | automatic |
| Progress | The top bar shows what is being sent, and the window stays usable | automatic |
| Tasks travel along | The names of done and rejected tasks, final replies and file descriptions go with every push, so a clone has them. Questions and unfinished tasks don't | automatic |
| Share a chat | Lets one task's chat go with the next push. It can't be taken back afterwards | `/share`, asks first |

What is kept where:

| What | On this computer | On GitHub |
|---|---|---|
| Code, features, releases | The project's git repository | With a push, publish or release |
| Names of tasks that recorded something or were rejected, final replies, file descriptions | ChangeGraph's data in `.git/cg` | With every push, in `refs/cg/data` |
| Questions, tasks that recorded nothing yet, a task's earlier names | The app's own file and `.git/cg` | Never |
| The first line of a prompt, and why a task was rejected | The app's own file, and in the chat in `.git/cg` | Only with a chat you shared |
| Chats (prompts and what the agent said) | The app's own file and `.git/cg` | Only a chat you shared |
| What a local model was asked and did | `conversations`, beside the app's own file. Deleted 180 days after it was last used | Never |
| Projects, settings, agent sessions, plans, layout, which files belong to which feature, the features' roles and what tasks asked other features for | The app's own file, `%LOCALAPPDATA%\spaice.dev\workspace.json` | Never |

### 3.9 Chat and commands

| Feature | What it does | How |
|---|---|---|
| One prompt for everything | Plain text goes to the agent, `/` runs a command, `!` runs an allowed command | type it |
| Every click has a command | Clicking a button shows its command in the chat | automatic |
| A place | The chat is in a project, a feature or a task, as a shell is in a folder. Its heading and its prompt say which, and each step of the path goes there. A task is the last step: `..` leaves it for its feature | `/cd`, `/task`, or click a step |
| What a place shows | A task: everything. A feature: its tasks with their prompts, answers and what was recorded, the steps only counted; tasks further down as one line each. `main`: the questions with their answers, and the features' tasks as one line each. Clicking a task or a feature goes there | automatic |
| Long histories | A feature or project starts with its latest 30 blocks | `/more` |
| Commands stay where they were typed | Another place doesn't show them, and an answer that comes late goes to where its command was typed. From a level above, a command shows with the first line of its answer | `/clear` clears this place and those below it |
| A draft for each place | What was typed and not sent waits there. ↑ still goes through everything typed | automatic |
| Work elsewhere | One line above the prompt says what goes on where you aren't, and how it ended: planning, working, recording, building parts 1 and 2 of 4, finished, answered, recorded, a plan to review, a plan that waits, a problem. What ended comes first, with how many more there are. It goes away once you have been there. What you stopped yourself isn't reported, and neither is what the chat shows already | click it, or `/jobs`, `/jobs <number>`, `/jobs clear` |
| Chaining | Runs commands in order and stops at the first that fails. A line is split only when every piece starts with `/` | `/cd /Banner; /tick; /publish` |
| Answering | Questions can be answered by typing, also in a chain | `/yes`, `/no` |
| The agent's commands | Pass through when a task is open. If both have a name, the agent's wins and `/spaice:<name>` reaches spaice's | `/compact` and others |
| Completion | Commands, options, features and files | Tab, ↑ ↓, Enter |
| History | Earlier lines, and a search through them | ↑ ↓, Ctrl+R |
| Problem bar | What went wrong, sometimes with something to do about it | `/problem [fix or dismiss]` |

All commands: `/help` `/cd` `/ls` `/project` `/feature` `/period` `/assign` `/task` `/new` `/plan` `/handover` `/done` `/reject` `/reopen` `/stop` `/discard` `/log` `/files` `/diff` `/version` `/compare` `/diffview` `/why` `/tick` `/untick` `/share` `/push` `/get` `/publish` `/build` `/release` `/yes` `/no` `/problem` `/peek` `/close` `/fold` `/unfold` `/chat` `/theme` `/jobs` `/folder` `/test` `/check` `/more` `/clear`

### 3.10 The window

| Feature | What it does | How |
|---|---|---|
| Blades | Chat, Projects, Features, Tasks, Changes. The chat stays put while the others scroll beside it | Alt+1 to Alt+5, `/peek` |
| Resize | Drag a blade's edge, or use the arrow keys on it. Widths are remembered | drag |
| Fold | Any blade folds to a strip. The last open one fills the space | `/fold`, `/unfold` |
| Chat sizes | A strip, its own width, or the whole window | `/chat strip`, `partial`, `full` |
| Chat under the tasks | The picked task's conversation, with its own prompt. It folds down to its heading | `/fold task-chat` |
| Light and dark | The window follows the system's colours until light or dark is picked, which is then remembered. Both are soft: no pure white or black anywhere, the diff, the Markdown, menus and dialogs included, and all text stays easy to read | the sun or moon at the top right, `/theme light`, `dark`, `system` |
| Text look | Inside the blades, controls are text: `[Rename]`, `[x]`, `(•) List  ( ) Tree`. A task is `[✔]` when done and `[×]` when rejected, as in `/ls`; `[x]` is for what you pick. The frames stay drawn | automatic |
| Keyboard | Alt with the arrow keys moves a feature, F2 renames, Delete deletes after asking, Space marks a task as done, Esc stops | in the trees and the prompt |
| Parts that stand alone | When a part of the window fails (a menu, a list, a file's diff, the prompt, a card in the chat or a dialog), it says so in its place with **Try again**, and the rest goes on. Any one can be left out, or replaced by a file of its own without a new spaice | automatic; `layout.json` or a folder `components` beside the program |
| Picks up where you left off | What was picked, folded and typed before is kept | automatic |

### 3.11 The website

[brimfulofashar.github.io/spaice.dev](https://brimfulofashar.github.io/spaice.dev/) is the single page `index.html`, with the pieces to try in `site`, served by GitHub Pages from `main`. Its Download button always gives the latest release's `spaice.exe`.

It looks like the app, with its colours, its monospace font, its blades and its marks, in light or dark. It opens as the visitor's system is set. One switch in the top bar changes the page and the app on it, and is remembered. The eight things spaice does stand beside a tree that follows the reader, and the comparison with using an agent directly is a diff. A prompt at the bottom takes commands, reached with `/`: `/ls` and `/cd` for the parts of the page, `/chat` for the window in the banner, `/theme` for light or dark, `/download`, `/guide`, `/source` and `/help`. As in the app, `;` chains them and one that fails stops the rest.

The sections have no screenshots but pieces of the app that work, all with the same made-up project, a bakery's website: answer a task's plan, compare the versions of a file, tick features to publish or release, rearrange proposed features, follow the map of the code, allow commands and try them, change the agent, keep several agents busy, and make releases by picking features. A section on git worktrees has three still drawings and a table instead: what git gives each task, and what spaice adds to it. Nothing is sent anywhere and no agent runs. Every click shows its command, and the prompt takes those commands too while the section is on screen. Start over puts a piece back.

---

## 4. Decisions

**Who** says where a decision came from:

- **Owner**: asked for or chosen by the project's owner.
- **Agreed**: proposed by the agent and accepted by the owner.
- **Agent**: a choice the agent made while building and reported, which nobody has changed.

### 4.1 Features, branches and ChangeGraph

| # | Decision | Who | Why, and what it replaced |
|---|---|---|---|
| 1 | Features are long-lived branches in a tree. No short-lived branches | Owner | The agent had suggested a separate feature registry with short-lived task branches |
| 2 | ChangeGraph records the features, inside the app. spaice never runs `git` or `cg` | Owner | Git has no idea of a feature or a task. Nothing extra has to be installed |
| 3 | The solution folder holds one feature at a time, and is the user's: agents work in folders of their own | Owner | Tasks have to run side by side. A finished task's feature is put there when nothing else is going on |
| 4 | Feature names follow ChangeGraph's rule, checked while typing | Owner | Names become branch names |
| 5 | The tree's root is `main` | Owner | The root was briefly named after the project |
| 6 | In existing code, feature names aren't folder names: files go where the code's own layout puts them. In a project built the way spaice is, each feature has a folder | Agreed | The agent had copied the feature path into folders. See decision 160 for the second part |
| 7 | A feature's branch holds only its own work | Owner | A published branch used to hold everything the feature needed. A top-level feature's branch is `r0` plus its own work; a sub-feature's also has its parent's |
| 8 | Replace ChangeGraph completely with its new version, which works inside the git repository | Owner | The old one kept its own `.cg` folder and needed git installed |
| 9 | Every top-level feature branches off `main` at `r0`, whatever has been released since. A sub-feature branches off its parent. While no feature has work, `r0` can give way to `main` as it is now (`r1`, `r2`…) | Owner | ChangeGraph's default is the latest release, which would bring in other features' code. The start can move because features made from an old `r0` lacked everything committed since |
| 10 | Features sit beside `main` in git (`Banner`), though the tree shows them under it | Agreed | With features under `main`, a release filled their branches with other features' files. It was `main/Banner` before |
| 11 | No migration of older projects. `.cg` folders are ignored; what is in `.git` is the only truth | Owner | The formats have nothing in common. Older projects start afresh, best with a new GitHub repository |
| 12 | A sub-feature brings its parent along | Owner | It builds on it |
| 13 | A feature branch may not compile on its own | Owner | It follows from decision 7. The agent gets a copy with the used features to read |
| 14 | A feature may use one that is under it | Owner | This used to be refused, because pulled work then leaked into every feature. Now features are linked and nothing is copied |
| 15 | Links ChangeGraph can't see are accepted, without extra warnings | Owner | Reflection, configuration and the like can't be followed. Link the features by hand if it matters |
| 16 | `refs/cg/data` is always pushed | Owner | "Do not turn this off": a clone needs it |
| 17 | ChangeGraph is part of spaice, not a library brought in from outside | Owner | Its source and tests are beside the app's, and a change to it is made here once. While it was a copy, every change had to be made again when the copy was replaced. Its git, which began as the library Lokad/Git, is one project with it (`src/spaice.dev.App/VersionControl`): both had their own ignore rules, settings and merge states. The price is that newer versions of that library can't be copied over it. It lies in the app's folder, as the part of the app that it is, but is a project of its own: `cg` and the server use it without the window. Those two are programs that nothing builds on, so they are in `src/Tools` |
| 18 | Which files belong to a feature is only a label. Existing code isn't moved into feature branches | Agreed | It follows from decision 7. The label tells the agent where to look and shows how features relate |
| 19 | Mapping is one run that only reads, given the files and types up front, and makes everything after one review | Agreed | Each part of the plan had been a run of its own, most of which answered "Already exists" |
| 20 | Sub-features before new top-level ones; two levels, a third only where parts are really separate; at most eight at the top | Agreed | Proposals came out flat |
| 21 | A proposed feature can be dragged anywhere. One that is made only changes its order | Agreed | Moving one that has work to another parent means moving its work too. That is for later |
| 22 | Questions on `main` are allowed, and only read | Agreed | `main` used to refuse every prompt, so there was nowhere to ask about the project |
| 159 | The user chooses what becomes of a project that is there already: it carries on as it is, has feature branches for new work, or is rebuilt the way spaice is built | Owner | Every project used to get features, whether its owner wanted them or not. The choice holds for every prompt |
| 160 | New projects, and existing ones that choose spaice's way, follow KISS, DRY, SOLID, YAGNI and loose coupling, with one folder for each feature | Owner | Features whose code is spread over shared files can't be changed or released one at a time |
| 161 | Existing code is moved into feature folders in one task on `main`, before any feature has work. The user starts it, tests it and marks it as done | Agent | Moving it feature by feature would have each branch move the same files. Once a feature has work, the code all features start from can't change |
| 162 | Without feature branches, tasks go on the branch the project's folder is on. That isn't offered once `main` holds a release | Agent | A release replaces what `main` holds, so work put there directly would be lost |

### 4.2 Tasks

| # | Decision | Who | Why, and what it replaced |
|---|---|---|---|
| 23 | The Conversation panel is a Tasks panel, and tasks have sub-tasks | Owner | |
| 24 | A task is a set of prompts within one feature. Its changes are recorded when it is marked as done | Owner | |
| 25 | A done task takes no prompts until it is marked as not done | Owner | Commands can still be typed there |
| 26 | Reopening and finishing again adds a second recording | Owner | Recorded changes aren't edited |
| 27 | A task can't be done while a sub-task is open | Agreed | |
| 28 | One task per folder, and a folder per task. Between a task and its sub-tasks, still only one may have unrecorded edits, so a sub-task can't be added or reopened while a task above it has them | Owner | Several agents can work at once. A sub-task builds on what the task above did, so it would work without those edits, and would keep the task above from being finished |
| 28a | When two tasks clash, the second one's own agent puts them together, and the user looks at the result before it is recorded | Owner | It knows what its work was for. Nothing is recorded that nobody has seen |
| 28b | The project's build and test commands can run on a feature with everything recorded in it. A recording stands when they fail | Agreed | Work put together without a clash can still break |
| 28c | A check runs in a folder kept for the feature, with what is recorded there and in the features it uses | Agreed | A feature's own branch doesn't have the code it uses. Kept, the folder makes the next build short |
| 28d | An agent is asked to fix what fails only when the user says so. For a feature's check that is the one of the last task recorded | Agreed | It uses the account, and opens a finished task again |
| 28e | A feature has a role (agent, model, effort, purpose, notes), not one agent that keeps running | Agreed | Several tasks can work in one feature, each with a short conversation of its own. What is worth keeping goes into the notes |
| 28f | A change that a task needs in another feature is recorded there, as a small linked task | Agreed | Otherwise the other feature's code ends up in the wrong branch, and a release of that feature misses it |
| 28g | With an agent at work in the other feature, the request waits for it. With nobody there, the agent that asked makes the change itself | Owner | It knows what it needs, and nobody is in its way. An agent at work isn't interrupted, and the first one uses nothing while it waits |
| 28h | With edits there that aren't recorded and nobody at work, the user chooses between going ahead and waiting | Agreed | Only the user knows whether that work is nearly finished |
| 28i | Agents don't talk to each other. spaice passes on the request and the answer, and shows both | Agreed | It works the same with every agent, and nothing happens out of sight |
| 28j | After five requests since the last prompt, and when two tasks would wait for each other, the user is asked | Agreed | Agents could otherwise go on asking each other, on the user's account |
| 28k | Edits in files that mainly belong to another feature are asked about before they are recorded | Agreed | An agent can forget to ask. The label can be wrong too, so it is the user's choice |
| 29 | Done only records. Pushing, publishing and releasing are separate steps | Owner | Done used to push, and to publish the feature once all its tasks were done |
| 30 | Work recorded outside spaice appears as done tasks | Agent | Changes nobody could see were stopping a feature from being deleted |
| 30a | A task can be rejected: it is closed and records nothing, but stays in the list | Owner | Deleting was the only way to be rid of a task, and its history went with it |
| 30b | A rejected task keeps the files it changed, and not its whole folder | Agent | They are enough to look at and to go on with, and a copy of the solution for each would fill the disk |
| 30c | Nothing waits for a rejected task, and rejecting one starts no agent. A plan goes on without it when the user says so | Agent | Rejecting says what isn't wanted, not what is to be done next |
| 30d | The agents are told why a task was rejected: those of its plan's other parts, and its own with the first prompt after it is taken up again | Agreed | An agent that wasn't told built the rejected part itself, and one that went on with its task didn't know what had been wrong |
| 31 | A new task is planned across the features before anything is made | Owner | A "hero" task had built its own button although a CallToAction feature existed |
| 32 | The plan shows only when the work spreads | Agreed | A task that fits its feature shouldn't be held up |
| 33 | Work in other features becomes linked tasks, recorded automatically | Agreed | Each part ends up in the feature it belongs in |
| 33a | Parts of a plan that don't need each other are built at the same time | Owner | Each works in a folder of its own, and waiting for work it doesn't use only takes longer |
| 33b | What a feature uses already counts for the order too, but makes no new link | Agent | An agent may not mention it, and would otherwise build beside the code it uses |
| 33c | A part that is left off holds up only those that need it, and can be finished while others are built | Agent | The other parts have nothing to do with it |
| 34 | Reuse beats a new feature: stricter instructions, a same-name check, and "Put it in" | Owner | "This reduces reusability if new features are continuously being created" |
| 35 | While a plan builds, its tasks can't be ticked or unticked | Agent | A part had been reopened in the middle of a build |
| 145 | The files a task changes show while its agent is still at work | Owner | They only showed once it had ended, so a long run looked as if nothing had been done |
| 146 | Closing spaice stops its agents. Each task says so, and keeps what was changed | Agent | An agent went on unseen after the window was closed, using the account, with nobody to show or keep what it said |

### 4.3 The agent

| # | Decision | Who | Why, and what it replaced |
|---|---|---|---|
| 36 | Drop the simulation and use Claude Code through its command line. The app starts empty | Owner | The prototype made random changes to sample projects |
| 37 | The agent may edit files freely, but run only the commands on the project's list | Agreed | Nobody can answer a permission question in a non-interactive run |
| 38 | Find `claude` on PATH, else use the copy inside the Claude desktop app | Owner | It wasn't on PATH |
| 39 | Every prompt carries a brief of what is already known | Agreed | A new task made the agent learn the project again |
| 40 | "About this file" is written automatically, and rewritten only when what the file does changes | Owner | It was a button at first. Files that came with the folder are described when a task first changes them |
| 41 | Replies are kept short, and only the final one is shown as the answer | Owner | |
| 42 | The agent's own slash commands go through to it. If both have a name, the agent's wins | Owner | "Can't agent native commands be passed through to the agent itself?" |
| 43 | One adapter per agent | Owner | The agent had first recommended one shared protocol (ACP) |
| 44 | Codex and Antigravity beside Claude Code | Owner | People have accounts with different ones |
| 45 | Agent, model and effort are set per project | Owner | Per feature or per task was discussed and not asked for |
| 46 | A started task keeps its agent | Agent | No other agent can continue its conversation |
| 47 | Slash commands go to Antigravity too, but not to Codex | Owner | Codex has them only on its interactive screen |
| 126 | Local models work through Lemonade alone, with no other agent program in between | Owner | Claude Code or Qwen Code in front of the model was suggested first. Then spaice has to do the agent's part itself |
| 127 | That part stands on Microsoft's agent harness | Owner | It has the working loop and the tools for files, so only what spaice decides is written here. SharpClawCode, a whole agent of its own, was looked at for ideas |
| 128 | The built-in agent reads, searches, edits, and runs the listed commands. Nothing else | Agreed | No web, plug-ins, memory or agents of its own: spaice has tasks, plans and recording already, and each more thing is one that can go wrong |
| 129 | It shortens long conversations in its own way | Agent | The harness's way keeps the texts of earlier steps whole and then drops the oldest messages, so a long task lost what it was asked to do |
| 130 | It never has a model downloaded, and refuses one that runs in the cloud | Agent | A model can be tens of gigabytes, and "local" has to mean that the code stays on the user's computer |
| 131 | The agent is called "Local model" and Lemonade only the server. The chat names the model that works | Owner | Lemonade runs the model and spaice does the agent's part, so calling Lemonade the agent was wrong |
| 132 | The server's address has a field in the settings, kept once for the computer and not with a project | Owner | Without it nothing on screen said where spaice looks, or whether anything answers there |
| 133 | Its key stays in Lemonade's own variable | Agreed | The app's file is plain text |
| 134 | The field is called "Local model's address", not Lemonade's | Owner | Microsoft's harness isn't tied to one server, so others can follow under the same name. For now only Lemonade works |
| 147 | An agent only edits. spaice builds and tests, with the programs on the user's computer | Owner | An agent needed three minutes for a change and then nineteen for running every test twice. A mistake only a build finds comes out later, so some tasks need a second round |
| 149 | Nothing is built or tested by itself. The user presses Test on a task, Check on a feature or Build together | Owner | Building was started by hand already, and tests can take minutes. Two tasks that break each other are only found when one of these is pressed |
| 150 | A task's work is tested in the folder kept for its feature's checks, and not in its own | Agent | A task's folder is new, so every first build would take long, and what a build leaves there could be recorded with the task. The feature may also have gone on since the task began, or use others |
| 151 | Without commands of its own for this, a project's allowed commands that build or test are used | Agent | They were allowed for just that |
| 152 | spaice suggests a project's build and test commands from its files, for .NET, Node and Rust, and the user can change them | Owner | A project may be made with any of these or several, and naming the commands by hand is easily forgotten. They are only filled in: they run the project's own code, so running them stays the user's step |

### 4.4 Releasing and GitHub

| # | Decision | Who | Why, and what it replaced |
|---|---|---|---|
| 48 | Tick features to publish or release. What they use comes along and shows as half ticked | Owner | A missing piece shouldn't be found out after shipping |
| 49 | You name a release yourself, and it goes to `main` with a tag of that name | Agreed | |
| 50 | A release holds only the ticked features and what they depend on. Nothing comes from earlier releases | Owner | Each release used to build on the one before, so a feature that had shipped couldn't be taken out |
| 51 | Only tagged releases are on `main`. Everything else is in a feature | Owner | Nothing is ever pulled from `main`. ChangeGraph would put releases on a branch called `latest` and treat `main` as a feature, so spaice moves `main` itself |
| 52 | Ask before replacing commits on GitHub's `main`, and never replace a release | Owner | Publishing used to be refused, with no way forward. The replaced commits also leave the branch's history. A teammate's release counted as such commits, so one click could remove it |
| 53 | Binary files are recorded and released like any other file | Owner | They were skipped without a word, so pages were released without their images |
| 54 | Publishing never holds up the window, and shows how far it is | Owner | The window used to hang |
| 55 | An optional "Build on" an earlier release, with `r0` as the default | Owner | For adding to a release or fixing an old one, without giving up decision 50. Decision 116 is the exception |
| 56 | Two features that change the same thing stop the release until it is settled | Owner | Accepted as it is; the release box shows it beforehand |
| 135 | The ticked features can be built and tested together before a release, with the project's build and test commands, in a folder of their own | Owner | Each was only checked alone. This had been suggested before and not taken up |
| 136 | A build together that fails is a warning, not a stop | Agent | Like a feature's check. Two features that change the same thing do stop a release |
| 159 | Releasing features that failed their build together asks first | Owner | Such a release went out as a success, without a word about the build |
| 160 | What only a feature's tests use doesn't come along in a release | Owner | One small feature took nineteen others with it, because of its tests |
| 161 | The release box names features that are left out although all they build on is in it | Owner | Nothing in the release needs an add-on, so nobody noticed that it was missing |
| 162 | Test files that can't be built without a left-out feature are in the release, but not in a build together | Agent | The features have to be built to be tried, and a release holds all of a feature's work |
| 163 | ChangeGraph says a feature may use another only when the code leaves it open, also with everything the feature needs at hand | Agent | A release of spaice itself listed dozens of such guesses, nearly all wrong, and nobody finds the right one among them. Hiding them by name would hide the right ones too |
| 164 | How well ChangeGraph reads code is measured against the language's own compiler | Agent | That showed what it misread: a page with markup in its code took a feature along that nothing used |
| 165 | Where a language declares no types, a parameter is certain once every call of its function is known, and a guess as soon as one is not | Agent | Calling everything learned from callers a guess made most of that code uncertain. Calling it certain with one unknown call would link things that have nothing to do with each other |
| 166 | When the user has the tests run, spaice notes what the project's functions are given, and ChangeGraph goes by it. JavaScript comes first | Owner | Without declared types, the code alone doesn't say what a framework or a file hands in. Running it does |
| 167 | Only kinds of values and the names of fields are noted, never the values, and nothing of it leaves the computer | Agent | Tests can work with real names and addresses |
| 168 | Noting never decides whether tests pass: what fails with it is run again without it | Agent | Adding calls to code can change it, for a test that reads a function's text or its time |
| 140 | When features fail together, an agent can find out where to fix it. It only reads, and the user agrees to the features it names before anything is made | Owner | It knows which features were built, what was done in them and what the command said. A fix in the wrong feature would be recorded and released there |
| 141 | The fix is made as ordinary tasks in the features themselves, and never in the folder they were put together in | Agent | A release is made from the features, so a fix made anywhere else would be lost |
| 142 | A fix that keeps the features apart is preferred, and one that would tie two together says so first | Agent | Features that use each other are always released together |
| 143 | Without commands set for it, features are built together with the project's allowed commands | Owner | With commands allowed in the settings, it still said that there was nothing to build with |
| 144 | Of the allowed commands, only those that build or test are used, after those that install packages | Agent | Others may start the app and never end, or need more after them |
| 137 | A release can go into a folder as well, with or without GitHub | Owner | It could only go to a git repository |
| 138 | Each release gets a new folder there, and nothing is ever replaced | Agent | What somebody else keeps there is safe |
| 139 | What the build makes goes there only from a build of exactly these features that passed. It takes the place of the source files | Agent | Otherwise an old or broken build could go out under the release's name |
| 116 | When the latest release is a teammate's, a new one builds on it unless you choose otherwise | Agent | On the original code, the next release would drop the teammate's features without anyone having decided it. The box says what is left out when you choose `r0` |
| 117 | What teammates sent is brought in without being asked for, but only read. Nothing is sent, and where two people changed the same place, nothing is mixed until you say so | Agent | New work of others showed up only with `cg` or in a new clone |

### 4.5 What is kept, and privacy

| # | Decision | Who | Why, and what it replaced |
|---|---|---|---|
| 57 | History has one entry per recording, not one per small change | Owner | |
| 58 | ChangeGraph also keeps tasks, replies and file descriptions, so they travel with the project | Owner | They were only in the app's own file |
| 59 | Names, replies and descriptions go with every push. Chats only when shared | Agent | A chat can hold anything, and can't be taken back once pushed |
| 118 | The agent sums a task up in a short name, which takes the place of the first line of its prompt. It comes with the plan or the first reply, so it costs no request of its own | Owner | The first line was sent to GitHub as the name, with whatever had been typed in it |
| 119 | Of a task, others get only the name it has when it is sent, and a neutral one if it was never named | Agreed | Every earlier name went along too, so renaming a task didn't help |
| 120 | Rejected tasks are sent, under their short names. Questions, and tasks that recorded nothing, aren't | Owner | What was tried and turned down is a log worth having. A question is nobody else's business |
| 121 | Why a task was rejected stays on this computer | Agent | It is typed freely, like a prompt |
| 60 | Keeping these notes never holds up the agent, a plan or the screen. If it fails, the next push makes up for it | Agent | A plan's status had been waiting for it |

### 4.6 The window and the chat

| # | Decision | Who | Why, and what it replaced |
|---|---|---|---|
| 61 | Blades: every panel is in the context of the one to its left | Owner | Taken from the Azure portal |
| 62 | A period slider that greys out what is outside it | Owner | One range slider, not two stacked ones |
| 63 | The Changes panel has a list, and a tree of the whole solution | Owner | |
| 64 | Show what a file is for and why it changed, beside the diff | Owner | |
| 65 | Real tree views, with keyboard support | Owner | They were hand-built rows |
| 66 | Side-by-side and inline diffs | Owner | The library only had side by side |
| 67 | The project form is a dialog, and popular commands are a tree in a flyout | Owner | Tick boxes in the form, then a row of buttons, took too much space |
| 68 | Success is green, problems are red; all buttons are one height; all hints look alike | Owner | |
| 69 | Keep the app a window, and make its chat a real prompt | Owner | Rather than a terminal app or an embedded terminal |
| 70 | Everything you can click has a command, and clicks show theirs | Owner | So the chat can drive the whole app |
| 71 | Chain with `;`, stopping at the first failure | Owner | Paths contain `/`, so a separator is needed. A failed `/cd` mustn't let the next command act on the wrong feature |
| 72 | The chat is its own blade, pinned at the far left, before Projects | Owner | It drives the blades to its right, and stays in sight while they scroll |
| 73 | Remove the prompt view | Owner | "Too much of the original design becomes hidden". The pinned chat does its job |
| 74 | Changes, History and Context are one blade | Owner | Everything about a file is in one place |
| 75 | Labels, the prompt and your own messages are monospaced. The agent's replies aren't | Agreed | Long prose reads better in a proportional font |
| 76 | "Textify" what is inside the blades and keep their structure drawn | Owner | Rather than a terminal theme or a separate terminal app |
| 77 | List and Tree, and the diff's switches, are radio pairs | Owner | Both could be switched off at once |
| 78 | A chat under the tasks as well, folding downwards | Owner | It had been taken out when the chat became a blade |
| 79 | Every blade folds, and the chat has three sizes | Owner | |
| 80 | The chat is always in a place (the project, a feature or a task) and shows that place and what is below it, the nearer the more | Owner | It showed the picked task only, with every command typed anywhere mixed in, unlike the blades. No tab per task and no tree in the chat: it stays one stream with one prompt, as a terminal is |
| 81 | In a feature or project the work stays in the order it happened: going back to a task adds a block at the end | Agreed | Nothing already read moves, and the newest is always at the bottom |
| 82 | The chat under the tasks shows the picked task only | Agreed | The Chat blade already shows the feature and the project |
| 83 | Work going on elsewhere is one line above the prompt, gone once you have been there | Agreed | As a shell reports its background jobs. How it goes comes first in the line, since a narrow chat cuts the end |
| 84 | All work is one list in a drawer over the blades, with icons beside the features | Owner | A list under the top bar pushed all the blades down. The icons say where something goes on without opening it |
| 85 | Two tasks in the same places get a warning, and nobody is stopped | Agreed | You can stop one early, or let both carry on, since the second task's agent puts the two together anyway |
| 86 | A plan's parts show under the task that started them | Agreed | Each is a task in its own feature, so the task's chat only said that they were made |
| 87 | Light and dark both have soft tones: nothing is pure white or pure black | Owner | The light cards were pure white, and the dark background was almost black |
| 88 | The window follows the system until the user picks light or dark | Agent | As before for whoever picks nothing. The button switches between the two; going back to the system's is a command |
| 89 | What is picked is filled in, without a border, the same in every list | Owner | Projects and files had a border and the trees and History had none, for no reason but how each was built |

### 4.7 The website

| # | Decision | Who | Why, and what it replaced |
|---|---|---|---|
| 90 | One page on GitHub Pages, from the root of this repository | Owner | The first version, in a `docs` folder, was deleted |
| 91 | The program is downloaded from GitHub releases, always as `spaice.exe` | Agreed | GitHub refuses files over 100 MB in a repository |
| 92 | Sell the benefits, in plain words that don't sound written by AI | Owner | |
| 93 | Work with any agent, and name no operating system | Owner | Agents are named only where it makes a difference |
| 94 | Light and dark, with one switch for the page and for the app on it. It opens as the system is set | Owner | It was always dark. The app has both |
| 95 | No invented quotes, numbers or customers | Agent | |
| 96 | Section titles of the form "Reuse not Rebuild" | Owner | The one on commands is "Keys or Clicks", because both are fine |
| 97 | Compare "Merge, then release" with "Pick features, then release", in git-flow diagrams | Owner | The right-hand one shows a buggy feature left out of the next release |
| 98 | Say plainly that support for Codex, Antigravity and local models hasn't been proven | Agent | To come out once each has done a real task |
| 99 | A line over the banner's window, from top to bottom, is dragged left and right: fully left shows all the blades, fully right just the chat, and the blades fold one by one in between | Owner | It was one fixed picture |
| 100 | That window is HTML made to match the app, not a row of screenshots | Agent | The chat's text wraps differently at every width, so pictures would jump or weigh megabytes. It has to be kept in step with the app by hand |
| 101 | Three cards under the window, one for each view (everything, chat beside changes, chat alone). The one the line is nearest to is lit, and a click takes the line there | Owner | Notes laid over the window covered the blades and only spoke of one position |
| 102 | The banner's window follows the page's switch | Owner | It had its own switch in its title bar, when the page was always dark |
| 103 | "Keys or Clicks" is the title over the banner's window, and its points are in the three cards, three to each. It has no section of its own | Owner | The section was very long, and the cards make the same point. The rest of it is in the user guide |
| 122 | The page looks like the app: modern, in a monospace font, at home among AI developer tools. The banner stays as it was | Owner | It was navy and orange with rounded letters, which had nothing of the app |
| 123 | It is built from the app's own things (colours, blades, tree, `[buttons]`, a diff for the comparison) and has a prompt that works, also for the piece of the app on screen | Agent | The page then shows what spaice is like to use before it is downloaded |
| 124 | Each section has a piece of the app to play with, filled with a simple brochure site | Owner | They were screenshots. Trying it gives a better feel for the app. The pieces have to be kept in step with the app by hand |
| 125 | The release diagrams and the map of the code are drawn in the app's style, and work too | Owner | They looked like they came from somewhere else |

### 4.8 How spaice is built and released

| # | Decision | Who | Why, and what it replaced |
|---|---|---|---|
| 104 | Avalonia, with the interface written in Razor through Blazonia, and MarkView for Markdown | Owner | |
| 105 | BlazorTextDiff for the diffs, with a renderer of our own | Owner | It draws web pages, so its comparison was kept and the drawing rewritten |
| 106 | One self-contained program: no installer, no .NET needed | Agreed | |
| 107 | Tests drive the real window without showing it, with a stand-in for the agent | Agent | The test with the real Claude Code runs only when asked, since it uses the account |
| 108 | v2.0.0 rather than v1.5.0 for the new ChangeGraph | Agreed | Older projects can't be opened as they are |
| 109 | Files end their lines with LF in every checkout | Agreed | Nine tests failed on a Windows checkout |
| 110 | The libraries are in this repository as plain copies with our changes | Owner | They existed on one computer only, and a fresh clone didn't build |
| 111 | `AGENTS.md` holds the rules; `CLAUDE.md`, `GEMINI.md` and Copilot's file lead to it | Owner | One place to keep current |
| 112 | README, `AGENTS.md`, the website, the user guide and this file are brought up to date before every commit | Owner | |
| 113 | `bin`, `obj` and `dist` are ignored | Owner | |
| 114 | The app is a core with features on top, each a folder with its logic, commands, pages and tests. Within the core a folder uses only those below it, and a test checks that | Owner | One class held everything the user can do, split over many files, so features built side by side kept changing the same ones |
| 115 | A feature takes part through hooks and is found when the app starts: no file lists the features, and each says itself where it shows | Agreed | A list would be changed by every new feature, which is the conflict this avoids |
| 148 | All tests run with one command, in several programs at once | Agent | One after the other they need over eight minutes |
| 153 | Every section of a blade is a feature, a project of its own that is built, left out or fails without the others. That holds for the cards and buttons in them too, and for what several of them share | Owner | A blade with a mistake in it closed the whole app, and couldn't be left out. As one project, a feature of spaice could never be released without the rest |
| 154 | What shows tells other sections something only with a message, named `blade.component.thing.action`, and only the one that acts on it knows of it | Owner | The menu of the Features blade doesn't know that there is a tree |
| 155 | Features are loaded by name when spaice starts. It stays one program all the same | Owner; one file: Agent | One can be taken out or added on one computer without building anything. A release as a folder of files would have ended the single download |
| 156 | What several sections need to know, such as the picked feature, stays in the core | Agent | One that starts later couldn't have heard it in a message |
| 157 | A feature of spaice is one folder with all of it: what shows, logic, data, commands and tests. It may use other features, and names them in its project file; what two need is a feature that both use | Owner | Each feature can then have a branch of its own, as spaice asks of the projects made with it. With the logic in the core, changing one feature meant releasing the others too. Using another is fine; having to release it because this one changed is not |
| 158 | Each feature is a file of its own inside the program, and one beside the program is used instead | Agent | A changed feature can be handed out as that one file, and the download stays a single program |

---

## 5. Ideas not built, dropped or replaced

| Idea | What became of it |
|---|---|
| A feature registry beside git, with task branches and commit trailers | Not wanted: features are long-lived branches |
| Merging parents into children regularly, with a bot | Not needed: releases are put together from features |
| An arrow for every merge in the branch view | Dropped: merges are implied |
| One entry in History for everything a task did | Dropped for one entry per recording |
| Publishing a feature automatically once its tasks are done | Built, then removed |
| A real terminal app; a built-in terminal; opening the agent in your own terminal | Not wanted: the app should feel right to terminal users without being a terminal |
| spaice as tools an agent can call (MCP), and a `spaice` command outside the app | Not built |
| A command palette, tasks grouped by "needs you", notifications, keys you can change | Not built. The list of commands was made so that a palette could use it |
| Answering the agent's permission questions in the chat | Not built: what isn't allowed is refused |
| `@` to complete file names in a prompt | Not built |
| The prompt view: a full-window chat with the blades on a rail | Shipped as a preview, then removed |
| The chat in a dock under the blades, in several versions | Drawn, not chosen |
| A choice of where the chat docks | One place is clearer, and half the work to maintain |
| A terminal theme for the whole window | Only the contents of the blades became text |
| A small model to find links between files by their ids | Only discussed. The advice was to start with an exact search for shared ids, without a model |
| Rewriting "Pick not Merge" as a fair trade-off | Not taken up. Releases were changed so that the page's claim became true |
| One shared protocol (ACP) for many agents | Replaced by one adapter per agent |
| Local models through Foundry Local, Ollama or LM Studio | Not built: Lemonade is the one there is |
| An agent per feature or per task | Not built: it is set per project |
| A second branch per feature with only its own work | Not needed: the newer ChangeGraph keeps branches that way |
| Converting older projects | Decided against |
| Forks of the libraries on GitHub | Plain copies instead |
| A Mac version | It can be built (`-r osx-arm64`), but it was never run on a Mac, and it would need signing |
| The site on its own domain | Not set up |

---

## 6. Known limits

**Agents**
- Codex and Antigravity have never been run against the real programs. Their adapters follow the published documentation.
- The agent for local models has never worked with a real model, only with a stand-in that answers as Lemonade's documentation says. How well one does depends on the model, and on how much it can take at once: below about 32,000 tokens there is little room for work on files.
- Lemonade usually answers one request at a time, so tasks side by side wait for each other there.
- Codex isn't held to the list of allowed commands. It is only told the list.
- In a long Codex or Antigravity task, the agent isn't told about work recorded or features linked since the task began.
- The brief holds at most 16,000 characters. In a feature with many tasks, the older ones are named by their title only, and the oldest are left out. The rules, what the files are for and the newest work always fit.
- An agent is told not to change the copy it reads from; for Claude Code and Antigravity nothing enforces that.
- Agents working side by side use up the account's allowance faster. One that hands work over adds at least one run.
- Handing work over, and plans with parts at the same time, have been tried with Claude Code only. The three with a program of their own document `--add-dir` for a second folder; a local model gets it under a name. If one can't change files there, spaice has the change made in that folder on its own.
- An agent decides for itself when to ask. One that edits another feature's files instead is noticed when its task is marked as done, and only for files that have a feature as their label.
- A task made in the solution folder, from before each had a folder of its own, can't hand work over.
- A task's folder has only what is recorded. What git ignores has to be named in the project's settings.
- Two tasks that change different places can still break each other, for example by both adding a method of one name. Only the project's build and tests find that, when you run them and as far as they test it.
- Build and test commands are suggested for .NET, Node and Rust only, and from files at most three folders deep. For anything else you name them.
- In a project with more than 6,000 files, the original code isn't mapped: the agent gets the list of files without their types, and only recorded work links features.
- Nothing reminds you to test. A task can be recorded, and a feature released, without a test ever having run.
- A check is of one feature. Those that use it have to be checked on their own.
- A test or check that waited or ran when spaice was closed isn't taken up again, and after a restart a failed task has to be tested again before its agent can be asked to fix it.
- An agent can't try anything while it works. That its work doesn't build shows only when you test it.
- An agent isn't kept from building all the same where its own settings allow it. It is only told not to.

**Features and releases**
- ChangeGraph can miss a link it can't see in the code: reflection, configuration, ids shared between files.
- What the tests show of a project's code is noted for JavaScript and TypeScript that Node runs as written. Jest and Vitest load code their own way, so with them nothing is noted; they haven't been tried. Compiled code isn't traced back to its source either. It takes Node 18 or newer, and has only been tried with 26.
- What tests show is kept on the computer they ran on. Two people can see different guesses until both have run them.
- A test command that fails while this is noted runs a second time without it, and that run counts. So failing tests take about twice as long.
- ChangeGraph guesses little where the code says what things are: in C# and Razor, and in the other languages with declared types. In JavaScript, Python, PHP, Lua, R, PowerShell and Bash it goes by who calls what. Where a value comes from a framework, a file or a caller that it can't see, a release can still list features that it may not use at all.
- When a newer ChangeGraph reads a file better than the one that recorded it, the first edit of that file lists more changes than were made. Nothing is lost, but two features that both do this to one file get a conflict.
- Two features that work alone can still break each other. **Build together** finds that before a release, but only when you press it, and only as far as the project's commands test it.
- A release without some features can hold tests that don't build, because they use one that was left out. The release box names them, and Build together leaves them out.
- Fixing features that fail together has only been tested with a stand-in for the agent. The agent can't run the build on them itself. Whether its fix helped shows when you build them together again.
- A release that has been made can't be put into a folder later.
- A feature that a teammate deleted on GitHub stays in your project until you delete it there too.
- Bringing back a deleted feature needs `cg op undo`.
- A release that wasn't published before spaice was closed can't be published by itself afterwards. It goes along with the next one.
- An SSH key with a passphrase needs `ssh-agent`.

**Tasks**
- A task can still take a prompt while it has open sub-tasks. They then have to wait for it, and it can't be done until each of them is marked as done, even with nothing in it. They can be reopened afterwards.

**The chat**
- Commands and their answers aren't kept when spaice closes, nor are drafts and the reports of work elsewhere. The conversations are.

**Working together**
- If someone still on v2.0.0 pushes, task names, replies and descriptions disappear from GitHub until someone on v2.1.0 pushes again.
- In a clone, sub-tasks are ordinary tasks.
- The agent is told to keep private things out of a task's name, but nothing checks that it did.
- A commit keeps the name its task had when it was marked as done. Tasks from before there were short names keep the first line as their name, and what is on GitHub already stays there.
- A task that recorded something before it was rejected is an ordinary done task for others.
- Projects from v1.4.0 or earlier start afresh.

**The program**
- A feature can be handed out alone only while what others call in it stays as it was. When that changes, those that use it have to come with it, and a change to the core needs the whole program.
- Without a feature that others use, those are gone too. Without the one that runs agents (`Tasks.Runs`), for example, there is little left but the window.
- A component put beside the program stays in use after spaice is updated, until it is taken out. One made for another version may not work.
- The top bar, the message bar and the question before something is deleted are part of the window, not components. A mistake in those, or in the engine, can still close the app.
- An error in a component is kept there when it comes from drawing, a click or a message. One from work it left running in the background isn't.
- In a project with thousands of files the window still stops for a moment: 2 to 3 seconds when the project opens or a new task starts (measured with 1,600 files). Marking a task as done takes several seconds there. The window stays free, but the project takes no prompts until it is recorded.
- Releases are for 64-bit Windows only, and the program isn't signed, so Windows may warn about it.
- Changes in binary files can't be shown.

---

## 7. Open points

**To decide**
- **Moving a made feature to another parent.** Agreed as the next step after rearranging the proposal and the order. A feature with work needs its work moved along.
- **Every agent's brief, kept current.** Tell Codex and Antigravity about work recorded since a long task began. Suggested, not started.
- **A real task that hands work over, and a real plan with parts at the same time**, with Codex and with Antigravity.
- **Undoing a deletion inside spaice**, so that nobody needs `cg`. ChangeGraph can do it.
- **A real task with Codex, with Antigravity and with a local model**, after which the caution on the website can go.
- **`/peek`** is named after the removed prompt view; `/show` would say better what it does.

**Out of step**
- **Licences.** `AGENTS.md` says to keep the libraries' licence files, but the main ones of Blazonia (with its `NOTICE`), BlazorTextDiff and MarkView.Avalonia are missing. The MIT licence asks for them to go along with the code.
- **Pictures.** Ten files in `images` aren't used anywhere, most of them from the removed prompt view.

---

## 8. Problems worth remembering

| What happened | Why | What changed |
|---|---|---|
| With Claude Code installed by npm on Windows, the agent worked without its brief, without the format its answer had to have, and without the task's earlier conversation | npm puts a `.cmd` file on PATH. Windows runs it with `cmd.exe`, which ends the command line at the first line break, and the brief has many | The program behind the file is started directly. A `.cmd` file of another kind isn't started at all when it would cut something off, and the message says why |
| The slider jumped back while being dragged | The thumb's movements were added up twice | It follows the pointer directly |
| Dragging the slider closed the app | One control was used in two places | The diff's heading is drawn anew each time |
| A feature couldn't be deleted because of "2 changes" nobody could see | They had been recorded with `cg` | Outside recordings appear as tasks |
| Every feature's branch held every file | A task in `main` had pulled in its sub-features' work, and every feature inherits from `main` | It was forbidden at first; now nothing is copied between features |
| A feature that had shipped stayed in every later release | Releases were built on the release before | Decision 50 |
| Released pages had no images | ChangeGraph skipped binary files | Decision 53 |
| Black windows flashed during a push | Git, and later the sign-in helper, opened a console each time | Both start without a window. |
| In a project of 1,600 files, each prompt froze the window for 16 seconds, and a new task's first one hadn't started after four minutes | The brief searched all recorded changes again for every file. While something was being saved, nothing read was remembered either, and every prompt starts a save | The changes of all files are gathered in one pass, what is read during a save is kept until it ends, and the brief is put together away from the window |
| Marking a task as done froze a project of 1,600 files for 5 seconds | It was done on the window's thread. The folder was checked three times, every file was read again, and the tree of every folder was written again and waited for on the disk | It runs in the background. The folder is checked once, and only what was edited is read and written. |
| With 200 tasks in a feature, the window hardly answered while the agent worked | Each step of the agent drew every task again and saved the whole data file | A step is drawn and saved a few times a second at most, and only the tasks that changed are drawn again |
| Nine tests failed after switching branches | Git had changed the line endings | Decision 107 |
| A plan seemed to be waiting although its part was finished | It waited for notes to be saved | Decision 60 |
| Three libraries were missing from the repository for a while | `external` was on the ignore list, so git skipped them without a word | Decision 108 |
| A task had been at work for a quarter of an hour, with no files to see. Closing spaice didn't end it | The folder was only looked at when a run ended; the agent ran all tests twice; and an agent is a program of its own, which closing the window left alone | The folder is looked at during the run, the agent doesn't test any more (you do, with a button), and closing stops every agent |

---

## 9. Sources

Sessions and forks, by title. The messages in them were read, not every tool result.

| Session | Covers |
|---|---|
| Feature dependency mindmap Web | The mind map, the branch tree and the web prototype |
| Feature dependency mindmap Desktop (fork) | The start of the desktop app |
| ChangeGraphIntegration | The desktop app, ChangeGraph, Claude Code, planning, the first website and release |
| Website and prompt forks | The website's text, commands, chaining, the pinned chat |
| Terminal | The terminal strategy and the prompt view |
| ChangeGraphInt2, with its forks | The text look, releases of ticked features, binary files, folding, the agents |
| New ChangeGraph (fork) | Features as git branches, "Build on" |
| This session (fork) | The two releases after that, the agent files and this knowledge base |

Also used: the notes of all the releases, the pull requests, README, AGENTS.md, the website, and the code and tests.
