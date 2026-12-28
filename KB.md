# spaice knowledge base

Every feature spaice has, and every decision behind it: what was decided, when, why, and what it replaced. It was put together on 29 December 2026 from all the working sessions and their forks (10 to 28 December), the notes of every release, and the code as it is now (v2.1.0).

- [README.md](README.md) explains in detail how the app behaves today. [AGENTS.md](AGENTS.md) holds the rules for working on it. This file adds the history and the reasons.
- Where an old decision and the code disagree, the code was taken as true and the old decision is marked as replaced.
- Dates are in UTC.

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

A desktop app for building software feature by feature with a coding agent (Claude Code, Codex or Antigravity). Each request to the agent is a **task** inside a **feature**. Marking the task as done records its changes in that feature, with the reason. A release is put together from the features you pick, instead of from whatever was merged.

| Word | Meaning |
|---|---|
| **Project** | A solution folder with a git repository that ChangeGraph works in |
| **Feature** | A long-lived line of work: an ordinary git branch. Features nest; a sub-feature branches off its parent |
| **Task** | A set of prompts to the agent within one feature. It can have sub-tasks |
| **Recording** | What a task changed, saved in its feature when the task is marked as done. A reopened task can have several |
| **Release** | One tagged commit on `main`, holding the picked features and what they build on |
| **`r0`** | The project's original code, from before any feature. Every top-level feature starts there |
| **`main`** | Holds releases and nothing else. It is the root of the feature tree, but takes no tasks |
| **Blade** | A panel of the window. Each one is in the context of the blade to its left |
| **Brief** | What spaice tells the agent about the feature and the work already done in it |
| **ChangeGraph** | The library that records changes by feature on top of git. `cg` is its own command-line program, which spaice doesn't need |

In the code the app is called `AIWorkspace`; users know it as spaice.

---

## 2. How it came about

| Date | Step |
|---|---|
| 10 Dec | A mind map of another app's features and their dependencies, then the same app drawn as a tree of git branches: every branch a feature, every sub-branch a sub-feature |
| 11 Dec | An interactive web prototype with the blades: Projects, Features, Conversation, Files, History, Diff. It simulated the agent's changes. The question of whether git supports long-lived features led to the idea of features as long-lived branches |
| 14 to 17 Dec | Conversation becomes Tasks with sub-tasks. Files becomes Changes, with a list and a tree. Diff becomes Context, with what the file is for and why it changed |
| 17 Dec | Rebuilt as a desktop app with Avalonia and Blazonia. ChangeGraph and Claude Code replace the simulation |
| 18 Dec | Publishing, releasing, the project dialog, planning a new project's features, planning each task. First website and **v1.0.0** |
| 19 to 20 Dec | Typed commands, chaining, the chat pinned on the left, one Changes blade, the text look, releases of only the ticked features: **v1.1.0 to v1.3.2** |
| 25 to 26 Dec | Every blade folds; the agent, model and effort can be chosen: **v1.3.3** and **v1.4.0** |
| 28 Dec | The new ChangeGraph: features are git branches, tasks travel with the project: **v2.0.0** and **v2.1.0** |
| 28 Dec | The repository's history starts again from a single commit, "v0 initial commit". The tags and releases stay |

### Releases

| Version | Date | What it brought |
|---|---|---|
| [v1.0.0](https://github.com/brimfulofashar/spaice.dev/releases/tag/v1.0.0) | 18 Dec | First release: projects, features, tasks with Claude Code, planning, publishing and releasing |
| [v1.1.0](https://github.com/brimfulofashar/spaice.dev/releases/tag/v1.1.0) | 20 Dec | Every click has a command; the agent's own slash commands; `!command`; history and completion; a full-window "prompt view" as a preview |
| [v1.1.1](https://github.com/brimfulofashar/spaice.dev/releases/tag/v1.1.1) | 20 Dec | Chain commands with `;` |
| [v1.2.0](https://github.com/brimfulofashar/spaice.dev/releases/tag/v1.2.0) | 20 Dec | Chat pinned at the far left; Changes, History and Context in one blade; monospaced labels; the prompt view removed |
| [v1.3.0](https://github.com/brimfulofashar/spaice.dev/releases/tag/v1.3.0) | 20 Dec | What is inside the blades is drawn as text |
| [v1.3.1](https://github.com/brimfulofashar/spaice.dev/releases/tag/v1.3.1) | 20 Dec | A release holds only the ticked features and what they use |
| [v1.3.2](https://github.com/brimfulofashar/spaice.dev/releases/tag/v1.3.2) | 20 Dec | A feature's branch holds only its own work; publishing in the background; binary files; asking before replacing commits on GitHub's `main` |
| [v1.3.3](https://github.com/brimfulofashar/spaice.dev/releases/tag/v1.3.3) | 25 Dec | Every blade folds; the chat can fill the window; a chat under the tasks again |
| [v1.4.0](https://github.com/brimfulofashar/spaice.dev/releases/tag/v1.4.0) | 26 Dec | Agent, model and effort per project; Codex and Antigravity |
| [v2.0.0](https://github.com/brimfulofashar/spaice.dev/releases/tag/v2.0.0) | 28 Dec | Features are git branches; `main` holds only releases; building on an earlier release. Older projects start afresh |
| [v2.1.0](https://github.com/brimfulofashar/spaice.dev/releases/tag/v2.1.0) | 28 Dec | Tasks, replies and file descriptions travel with the project; sharing a chat |

---

## 3. Features

"Since" is the first release that had it. Where it changed a lot later, that is noted. Most typed commands came with 1.1.0, also for features that are older.

### 3.1 Projects

| Feature | What it does | Command | Since |
|---|---|---|---|
| New project | Makes a new folder from a name and a place, then goes on to describing the project. Back or Cancel removes the folder while it is still empty | `/project new <name> [in <folder>]` | 1.0.0 |
| Open a folder | Adds a folder on this computer. An existing git repository starts from its `main` (or `master`) as it is | `/project open <folder>` | 1.0.0 |
| Clone | Clones a shared project from GitHub. Since 2.1.0 its tasks come along | `/project clone <url> <folder>` | 1.0.0 |
| Describe it, get features | You describe the project; the agent reads the folder, changes nothing, and proposes a tree of features with a purpose each. You untick, go back or ask again before anything is made | `/project describe <text>`, `suggest`, `keep`, `drop`, `create`, `back`, `cancel` | 1.0.0 |
| Create without features | Starts with only `main` | `/project create bare` | 1.0.0 |
| Settings | Name, GitHub repository, agent with model and effort, and the allowed commands | `/project settings`, `rename`, `remote <url or none>` | 1.0.0 |
| Remove | Takes the project off the list and leaves the folder alone. Opening it again brings its recorded tasks back (2.1.0) | `/project remove` | 1.0.0 |

Folder names are checked against Windows' rules by spaice itself, because .NET's own list lets `:` through.

### 3.2 Allowed commands

| Feature | What it does | Command | Since |
|---|---|---|---|
| Allowed commands | The shell commands the agent may run in the project, one per line. Each allows that command with any arguments | `/project allow <command>`, `/project deny <command>` | 1.0.0 |
| Popular commands | A button opens a tree of common commands by tool (.NET, Node, Python, Git, Other), with tick boxes and a hint on what allowing each one means | in the dialog | 1.0.0 |
| Suggestions | The field suggests known commands for the line being typed | in the dialog | 1.0.0 |
| Run one yourself | Runs an allowed command and shows its output in the chat. No shell is involved: `&`, `\|`, `;` and the like are refused | `!<command>` | 1.1.0 |

### 3.3 Features tree

| Feature | What it does | Command | Since |
|---|---|---|---|
| Tree | The project's features under `main`. Folding is remembered; the arrow keys work | `/cd`, `/ls` | 1.0.0 |
| Add, rename, delete | A sub-feature goes under the picked one. Names are checked while you type: letters, digits, `-`, `_` and `.` | `/feature new`, `rename`, `delete` | 1.0.0 |
| Safe deletion | The confirmation names the recordings that are in no release and no other feature, since they would go too | asks first | 1.0.0 |
| Purpose | One sentence on what the feature is for. It shows as a hint and goes into the brief | `/feature` | 1.0.0 |
| Uses and used by | ↗ ↙ ⇅ mark the features that depend on the picked one, or the other way round. Links come from the code, from a task's plan, or by hand | shown in the tree | 1.0.0, fixed before release to count work taken from another feature |
| "in folder" | Marks the feature whose files are in the solution folder now | shown in the tree | 1.0.0 |
| Tick boxes | Choose features to publish or release. Ticking one ticks those under it. Half ticked (`[~]`) means only part of it is ticked, or the ticked ones build on it | `/tick`, `/untick [feature or all]` | 1.0.0 |
| Period | A range slider under a histogram of each day's activity. Outside the period, tasks and messages are grey and changes are hidden with a count. Sending a prompt stretches it to today | `/period all`, `today`, `yesterday`, `7d`, `18 Dec..20 Dec` | 1.0.0 |

### 3.4 Tasks

| Feature | What it does | Command | Since |
|---|---|---|---|
| Start a task | A prompt with no task picked starts one; its first line is the title | type it, or `/new` first | 1.0.0 |
| Sub-tasks | Nested as deep as you like. A task can't be done while one is open. Each records its own changes | `/task sub <title>` | 1.0.0 |
| Open, rename, delete | By number from `/ls`, or by the start of the title. Deleting keeps what was recorded in the feature | `/task <number or title>`, `rename`, `delete` | 1.0.0 |
| Done | Records the edits in the feature, with the title as the reason and the agent's final reply. It sends nothing to GitHub | `/done`, or Space in the tree | 1.0.0 |
| Reopen | A done task takes no prompts until it is marked as not done. Finishing it again adds a second recording | `/reopen` | 1.0.0 |
| Discard edits | Throws away the edits not recorded yet | `/discard`, asks first | 1.0.0 |
| Stop | Ends the agent's run, or a running `!command` | `/stop`, Esc | 1.0.0 |
| One task at a time | Only one task per project may have unrecorded edits, and only one agent runs in a project | enforced | 1.0.0 |
| Work recorded elsewhere | Recordings made with `cg` or on another computer show up as done tasks. Each is taken in once, so one you delete stays deleted | automatic | 1.0.0 |

### 3.5 Planning a task

| Feature | What it does | Command | Since |
|---|---|---|---|
| Plan first | Before a new task changes anything, the agent decides which features its work belongs in, reusing one that fits. If it all fits the picked feature, the task just starts | automatic for new tasks | 1.0.0 |
| Plan card | When the work spreads, the chat shows the parts in build order. Nothing is made until you answer | `/plan`, `/plan go`, `here`, `cancel` | 1.0.0 |
| Put it in | Moves a part to another feature | `/plan move <n> <feature>` | 1.0.0 |
| Same name, same feature | A proposed new feature named like an existing one becomes that one | automatic | 1.0.0 |
| Linked tasks | Each part is a task in its own feature, built in order and recorded when the agent finishes it. The original task comes last and stays open | automatic | 1.0.0 |
| Stuck part | The plan waits if a part fails, is stopped or is reopened. Marking that part as done resumes it | `/plan next`, `/plan open` | 1.0.0 |

Only new tasks are planned. Later prompts to a task, and sub-tasks, aren't.

### 3.6 The agent

| Feature | What it does | Command | Since |
|---|---|---|---|
| Choose the agent | Claude Code (the default), Codex or Antigravity, per project. New tasks use it; a started task keeps its own | `/project agent <claude, codex or antigravity>` | 1.4.0 |
| Model and effort | Kept separately for each agent. "Its default" leaves it to the agent; any other model name can be typed | `/project model`, `/project effort` | 1.4.0 |
| Brief | The feature's purpose, the work recorded in it and in what it builds on, what its files are for, and a request for short replies | automatic | 1.0.0 |
| Code of used features | When a feature uses others, the agent gets a separate copy of the solution with them in it, to read only | automatic | 2.0.0 |
| About this file | After a task is done, the agent describes the files it created, and those whose purpose or behaviour changed. Each version keeps its own description | automatic | 1.0.0 |
| Progress | What the agent says and does shows small while it works; its final reply is the answer | automatic | 1.0.0 |

How the three differ:

| | Claude Code | Codex | Antigravity |
|---|---|---|---|
| Run as | `claude -p`, streaming JSON | `codex exec --json` | `agy`, streaming JSON |
| Allowed commands | Enforced: anything else is refused | Only told the list. Its sandbox limits it to the project's folder, without network | Enforced, unless the user's own settings allow more. On Windows, plain arguments only |
| Brief | With every prompt | With a task's first prompt | With a task's first prompt |
| Its own slash commands | Yes; it lists them itself | None are sent | Yes; common ones are suggested, others are sent on |
| Describing files | In a copy of the task's session | In a copy of the task's session | In a new session, without the task's conversation |
| Tried for real | Yes, last on 28 Dec for v2.1.0 | No | No |

### 3.7 Changes

| Feature | What it does | Command | Since |
|---|---|---|---|
| Files | What the task and its sub-tasks created (A), edited (M) or deleted (D), as a list or in a tree of the whole solution. The column folds | `/log`, `/files list`, `/files tree`, `/fold files` | 1.0.0 |
| History | One entry per recording that changed the file, from any task in any feature, plus the edits not recorded yet | `/log <file>`, `/version [n]` | 1.0.0 |
| Open the task behind a version | Jumps to the task and conversation that made it | `/version <n> open` | 1.0.0 |
| Diff | Side by side or inline, changes only or the whole file, with changed words highlighted | `/diff <file>`, `/diffview inline`, `side`, `whole`, `changes` | 1.0.0 |
| Compare | With the version before, or with any other | `/compare before`, `/compare <n>` | 1.0.0 |
| Why it changed | The task, the agent's reply, and what changed in the file ("Add method …") | `/why [file]` | 1.0.0 |
| Binary files | Recorded and released whole. Their size shows in place of lines | shown in the blade | 1.3.2 |

Files, History, the diff, "Why it changed" and "About this file" have been in one blade since 1.2.0.

### 3.8 GitHub, publishing and releasing

| Feature | What it does | Command | Since |
|---|---|---|---|
| Push a task | Sends its feature's branch and those it builds on. Before 2.0.0 it sent everything recorded | `/push` | 1.0.0 |
| Publish features | Sends the ticked features, and what they build on, each as its own branch | `/publish`, asks first | 1.0.0 |
| Release | Makes one tagged commit from `r0`, the ticked features and what they build on, and moves `main` to it. With a GitHub repository, it is published too | `/release <name>` | 1.0.0; only the ticked features since 1.3.1 |
| Build on | Starts from an earlier release instead: everything in that one stays, ticked or not | `/release <name> on <release>` | 2.0.0 |
| Check before releasing | Shows whether the features fit together. Two that changed the same thing are named, and Release stays off until that is settled | in the release box | 2.0.0 |
| Commits on GitHub's `main` | Commits that spaice didn't make are listed, and replaced only when you say so | asks first | 1.3.2 |
| Commits on the local `main` | Commits made by hand are kept as a feature named `main-before-<release>` | automatic | 2.0.0 |
| Progress | The top bar shows what is being sent, and the window stays usable | automatic | 1.3.2 |
| Tasks travel along | Task names, final replies and file descriptions go with every push, so a clone has them | automatic | 2.1.0 |
| Share a chat | Lets one task's chat go with the next push. It can't be taken back afterwards | `/share`, asks first | 2.1.0 |

What is kept where:

| What | On this computer | On GitHub |
|---|---|---|
| Code, features, releases | The project's git repository | With a push, publish or release |
| Task names, final replies, file descriptions | ChangeGraph's data in `.git/cg` | With every push, in `refs/cg/data` |
| Chats (prompts and what the agent said) | The app's own file and `.git/cg` | Only a chat you shared |
| Projects, settings, agent sessions, plans, layout | The app's own file, `%LOCALAPPDATA%\AIWorkspace\workspace.json` | Never |

### 3.9 Chat and commands

| Feature | What it does | How | Since |
|---|---|---|---|
| One prompt for everything | Plain text goes to the agent, `/` runs a command, `!` runs an allowed command | type it | 1.1.0 |
| Every click has a command | Clicking a button shows its command in the chat | automatic | 1.1.0 |
| Chaining | Runs commands in order and stops at the first that fails. A line is split only when every piece starts with `/` | `/cd /Banner; /tick; /publish` | 1.1.1 |
| Answering | Questions can be answered by typing, also in a chain | `/yes`, `/no` | 1.1.0 |
| The agent's commands | Pass through when a task is open. If both have a name, the agent's wins and `/spaice:<name>` reaches spaice's | `/compact` and others | 1.1.0 |
| Completion | Commands, options, features and files | Tab, ↑ ↓, Enter | 1.1.0 |
| History | Earlier lines, and a search through them | ↑ ↓, Ctrl+R | 1.1.0 |
| Problem bar | What went wrong, sometimes with something to do about it | `/problem [fix or dismiss]` | 1.0.0 |

All commands: `/help` `/cd` `/ls` `/project` `/feature` `/period` `/task` `/new` `/plan` `/done` `/reopen` `/stop` `/discard` `/log` `/files` `/diff` `/version` `/compare` `/diffview` `/why` `/tick` `/untick` `/share` `/push` `/publish` `/release` `/yes` `/no` `/problem` `/peek` `/close` `/fold` `/unfold` `/chat` `/clear`

### 3.10 The window

| Feature | What it does | How | Since |
|---|---|---|---|
| Blades | Chat, Projects, Features, Tasks, Changes. The chat stays put while the others scroll beside it | Alt+1 to Alt+5, `/peek` | 1.0.0; this order since 1.2.0 |
| Resize | Drag a blade's edge, or use the arrow keys on it. Widths are remembered | drag | 1.0.0 |
| Fold | Any blade folds to a strip. The last open one fills the space | `/fold`, `/unfold` | all blades since 1.3.3 |
| Chat sizes | A strip, its own width, or the whole window | `/chat strip`, `partial`, `full` | 1.3.3 |
| Chat under the tasks | The same conversation with its own prompt. It folds down to its heading | `/fold task-chat` | 1.3.3 |
| Text look | Inside the blades, controls are text: `[Rename]`, `[x]`, `(•) List  ( ) Tree`. The frames stay drawn | automatic | 1.3.0 |
| Keyboard | F2 renames, Delete deletes after asking, Space marks a task as done, Esc stops | in the trees and the prompt | 1.0.0 |
| Picks up where you left off | What was picked, folded and typed before is kept | automatic | 1.0.0 |

### 3.11 The website

[brimfulofashar.github.io/spaice.dev](https://brimfulofashar.github.io/spaice.dev/) is the single page `index.html`, served by GitHub Pages from `main`. Its Download button always gives the latest release's `spaice.exe`.

---

## 4. Decisions

**Who** says where a decision came from:

- **Owner**: asked for or chosen by the project's owner.
- **Agreed**: proposed by the agent and accepted by the owner.
- **Agent**: a choice the agent made while building and reported, which nobody has changed.

### 4.1 Features, branches and ChangeGraph

| # | Decision | Date | Who | Why, and what it replaced |
|---|---|---|---|---|
| 1 | Features are long-lived branches in a tree. No short-lived branches | 11 Dec | Owner | The agent had suggested a separate feature registry with short-lived task branches |
| 2 | ChangeGraph records the features, as a library inside the app. spaice never runs `git` or `cg` | 17 Dec, confirmed 28 Dec | Owner | Git has no idea of a feature or a task. Nothing extra has to be installed |
| 3 | The solution folder holds one feature at a time, and follows the task being worked on | 17 Dec | Owner | It is how ChangeGraph works. To be looked at again if tasks have to run side by side |
| 4 | Feature names follow ChangeGraph's rule, checked while typing | 17 Dec | Owner | Names become branch names |
| 5 | The tree's root is `main` | 18 Dec | Owner | For a few hours on 17 Dec the root was named after the project |
| 6 | Feature names aren't folder names: files go where the code's own layout puts them | 18 Dec | Agreed | The agent had copied the feature path into folders |
| 7 | A feature's branch holds only its own work | 20 Dec | Owner | A published branch used to hold everything the feature needed. A top-level feature's branch is `r0` plus its own work; a sub-feature's also has its parent's |
| 8 | Replace ChangeGraph completely with its new version, which works inside the git repository | 28 Dec | Owner | The old one kept its own `.cg` folder and needed git installed |
| 9 | Every top-level feature branches off `main` at `r0`, whatever has been released since. A sub-feature branches off its parent | 28 Dec | Owner | ChangeGraph's default is the latest release, which would bring in other features' code |
| 10 | Features sit beside `main` in git (`Banner`), though the tree shows them under it | 28 Dec | Agreed | With features under `main`, a release filled their branches with other features' files. It was `main/Banner` before |
| 11 | No migration of older projects. `.cg` folders are ignored; what is in `.git` is the only truth | 28 Dec | Owner | The formats have nothing in common. Older projects start afresh, best with a new GitHub repository |
| 12 | A sub-feature brings its parent along | 28 Dec | Owner | It builds on it |
| 13 | A feature branch may not compile on its own | 28 Dec | Owner | It follows from decision 7. The agent gets a copy with the used features to read |
| 14 | A feature may use one that is under it | 28 Dec | Owner | v1.3.2 refused this, because pulled work then leaked into every feature. Now features are linked and nothing is copied |
| 15 | Links ChangeGraph can't see are accepted, without extra warnings | 28 Dec | Owner | Reflection, configuration and the like can't be followed. Link the features by hand if it matters |
| 16 | `refs/cg/data` is always pushed | 28 Dec | Owner | "Do not turn this off": a clone needs it |
| 17 | spaice's copy of ChangeGraph carries two small changes of its own | 28 Dec | Agreed | No console windows while signing in, and describing a file while the folder is on another feature |

### 4.2 Tasks

| # | Decision | Date | Who | Why, and what it replaced |
|---|---|---|---|---|
| 18 | The Conversation panel is a Tasks panel, and tasks have sub-tasks | 14 Dec | Owner | |
| 19 | A task is a set of prompts within one feature. Its changes are recorded when it is marked as done | 17 Dec | Owner | |
| 20 | A done task takes no prompts until it is marked as not done | 17 Dec | Owner | Commands can still be typed there since v1.1.0 |
| 21 | Reopening and finishing again adds a second recording | 17 Dec | Owner | Recorded changes aren't edited |
| 22 | A task can't be done while a sub-task is open | 17 Dec | Agreed | |
| 23 | Only one task may have unrecorded edits. This stays strict, also between a task and its sub-task | 17 Dec | Owner | ChangeGraph records everything in the folder. "Keep it strict" |
| 24 | Done only records. Pushing, publishing and releasing are separate steps | 18 Dec | Owner | Done used to push, and to publish the feature once all its tasks were done |
| 25 | Work recorded outside spaice appears as done tasks | 18 Dec | Agent | Changes nobody could see were stopping a feature from being deleted |
| 26 | A new task is planned across the features before anything is made | 18 Dec | Owner | A "hero" task had built its own button although a CallToAction feature existed |
| 27 | The plan shows only when the work spreads | 18 Dec | Agreed | A task that fits its feature shouldn't be held up |
| 28 | Work in other features becomes linked tasks, built in order and recorded automatically | 18 Dec | Agreed | Each part ends up in the feature it belongs in |
| 29 | Reuse beats a new feature: stricter instructions, a same-name check, and "Put it in" | 18 Dec | Owner | "This reduces reusability if new features are continuously being created" |
| 30 | While a plan builds, its tasks can't be ticked or unticked | 18 Dec | Agent | A part had been reopened in the middle of a build |

### 4.3 The agent

| # | Decision | Date | Who | Why, and what it replaced |
|---|---|---|---|---|
| 31 | Drop the simulation and use Claude Code through its command line. The app starts empty | 17 Dec | Owner | The prototype made random changes to sample projects |
| 32 | The agent may edit files freely, but run only the commands on the project's list | 17 Dec | Agreed | Nobody can answer a permission question in a non-interactive run |
| 33 | Find `claude` on PATH, else use the copy inside the Claude desktop app | 17 Dec | Owner | It wasn't on PATH |
| 34 | Every prompt carries a brief of what is already known | 17 Dec | Agreed | A new task made the agent learn the project again |
| 35 | "About this file" is written automatically, and rewritten only when what the file does changes | 17 Dec | Owner | It was a button at first. Files that came with the folder are described when a task first changes them |
| 36 | Replies are kept short, and only the final one is shown as the answer | 17 Dec | Owner | |
| 37 | The agent's own slash commands go through to it. If both have a name, the agent's wins | 19 Dec | Owner | "Can't agent native commands be passed through to the agent itself?" |
| 38 | One adapter per agent | 25 Dec | Owner | The agent had first recommended one shared protocol (ACP) |
| 39 | Codex and Antigravity for now. Local models wait | 25 Dec | Owner | See section 5 |
| 40 | Agent, model and effort are set per project | 25 Dec | Owner | Per feature or per task was discussed and not asked for |
| 41 | A started task keeps its agent | 25 Dec | Agent | No other agent can continue its conversation |
| 42 | Slash commands go to Antigravity too, but not to Codex | 26 Dec | Owner | Codex has them only on its interactive screen |

### 4.4 Releasing and GitHub

| # | Decision | Date | Who | Why, and what it replaced |
|---|---|---|---|---|
| 43 | Tick features to publish or release. What they use comes along and shows as half ticked | 18 Dec | Owner | A missing piece shouldn't be found out after shipping |
| 44 | You name a release yourself, and it goes to `main` with a tag of that name | 18 Dec | Agreed | |
| 45 | A release holds only the ticked features and what they depend on. Nothing comes from earlier releases | 20 Dec | Owner | Each release used to build on the one before, so a feature that had shipped couldn't be taken out |
| 46 | Only tagged releases are on `main`. Everything else is in a feature | 20 Dec, again 28 Dec | Owner | Nothing is ever pulled from `main`. ChangeGraph would put releases on a branch called `latest` and treat `main` as a feature, so spaice moves `main` itself |
| 47 | Ask before replacing commits on GitHub's `main` | 20 Dec | Owner | Publishing used to be refused, with no way forward. Since v2.0.0 the replaced commits also leave the branch's history |
| 48 | Binary files are recorded and released like any other file | 20 Dec | Owner | They were skipped without a word, so pages were released without their images |
| 49 | Publishing never holds up the window, and shows how far it is | 20 Dec | Owner | The window used to hang |
| 50 | An optional "Build on" an earlier release, with `r0` as the default | 28 Dec | Owner | For adding to a release or fixing an old one, without giving up decision 45 |
| 51 | Two features that change the same thing stop the release until it is settled | 28 Dec | Owner | Accepted as it is; the release box shows it beforehand |

### 4.5 What is kept, and privacy

| # | Decision | Date | Who | Why, and what it replaced |
|---|---|---|---|---|
| 52 | History has one entry per recording, not one per small change | 17 Dec | Owner | |
| 53 | ChangeGraph also keeps tasks, replies and file descriptions, so they travel with the project | 28 Dec | Owner | They were only in the app's own file |
| 54 | Names, replies and descriptions go with every push. Chats only when shared | 28 Dec | Agent | A chat can hold anything, and can't be taken back once pushed |
| 55 | Keeping these notes never holds up the agent, a plan or the screen. If it fails, the next push makes up for it | 28 Dec | Agent | A plan's status had been waiting for it |

### 4.6 The window and the chat

| # | Decision | Date | Who | Why, and what it replaced |
|---|---|---|---|---|
| 56 | Blades: every panel is in the context of the one to its left | 11 Dec | Owner | Taken from the Azure portal |
| 57 | A period slider that greys out what is outside it | 11 Dec | Owner | One range slider, not two stacked ones (17 Dec) |
| 58 | The Changes panel has a list, and a tree of the whole solution | 17 Dec | Owner | |
| 59 | Show what a file is for and why it changed, beside the diff | 17 Dec | Owner | |
| 60 | Real tree views, with keyboard support | 17 Dec | Owner | They were hand-built rows |
| 61 | Side-by-side and inline diffs | 17 Dec | Owner | The library only had side by side |
| 62 | The project form is a dialog, and popular commands are a tree in a flyout | 18 Dec | Owner | Tick boxes in the form, then a row of buttons, took too much space |
| 63 | Success is green, problems are red; all buttons are one height; all hints look alike | 18 Dec | Owner | |
| 64 | Keep the app a window, and make its chat a real prompt | 19 Dec | Owner | Rather than a terminal app or an embedded terminal |
| 65 | Everything you can click has a command, and clicks show theirs | 20 Dec | Owner | So the chat can drive the whole app |
| 66 | Chain with `;`, stopping at the first failure | 20 Dec | Owner | Paths contain `/`, so a separator is needed. A failed `/cd` mustn't let the next command act on the wrong feature |
| 67 | The chat is its own blade, pinned at the far left, before Projects | 20 Dec | Owner | It drives the blades to its right, and stays in sight while they scroll |
| 68 | Remove the prompt view | 20 Dec | Owner | "Too much of the original design becomes hidden". The pinned chat does its job |
| 69 | Changes, History and Context are one blade | 20 Dec | Owner | Everything about a file is in one place |
| 70 | Labels, the prompt and your own messages are monospaced. The agent's replies aren't | 20 Dec | Agreed | Long prose reads better in a proportional font |
| 71 | "Textify" what is inside the blades and keep their structure drawn | 20 Dec | Owner | Rather than a terminal theme or a separate terminal app |
| 72 | List and Tree, and the diff's switches, are radio pairs | 20 Dec | Owner | Both could be switched off at once |
| 73 | A chat under the tasks as well, folding downwards | 25 Dec | Owner | It had been taken out when the chat became a blade |
| 74 | Every blade folds, and the chat has three sizes | 25 Dec | Owner | |

### 4.7 The website

| # | Decision | Date | Who | Why, and what it replaced |
|---|---|---|---|---|
| 75 | One page on GitHub Pages, from the root of this repository | 18 Dec | Owner | The first version, in a `docs` folder, was deleted on 28 Dec |
| 76 | The program is downloaded from GitHub releases, always as `spaice.exe` | 18 Dec | Agreed | GitHub refuses files over 100 MB in a repository |
| 77 | Sell the benefits, in plain words that don't sound written by AI | 18 Dec | Owner | |
| 78 | Work with any agent, and name no operating system | 18 Dec | Owner | Agents are named only where it makes a difference |
| 79 | Always dark | 18 Dec | Owner | |
| 80 | No invented quotes, numbers or customers | 18 Dec | Agent | |
| 81 | Section titles of the form "Reuse not Rebuild" | 18 Dec | Owner | The one on commands is "Keys or Clicks", because both are fine |
| 82 | Compare "Merge, then release" with "Pick features, then release", in git-flow diagrams | 18 Dec, redrawn 20 Dec | Owner | The right-hand one shows a buggy feature left out of the next release |
| 83 | Say plainly that Codex and Antigravity support hasn't been proven | 26 Dec | Agent | To come out once each has done a real task |

### 4.8 How spaice is built and released

| # | Decision | Date | Who | Why, and what it replaced |
|---|---|---|---|---|
| 84 | Avalonia, with the interface written in Razor through Blazonia, and MarkView for Markdown | 17 Dec | Owner | |
| 85 | BlazorTextDiff for the diffs, with a renderer of our own | 17 Dec | Owner | It draws web pages, so its comparison was kept and the drawing rewritten |
| 86 | One self-contained program: no installer, no .NET needed | 18 Dec | Agreed | |
| 87 | Tests drive the real window without showing it, with a stand-in for the agent | 17 Dec | Agent | The test with the real Claude Code runs only when asked, since it uses the account |
| 88 | v2.0.0 rather than v1.5.0 for the new ChangeGraph | 28 Dec | Agreed | Older projects can't be opened as they are |
| 89 | Files end their lines with LF in every checkout | 28 Dec | Agreed | Nine tests failed on a Windows checkout |
| 90 | The libraries are in this repository as plain copies with our changes | 28 Dec | Owner | They existed on one computer only, and a fresh clone didn't build |
| 91 | `AGENTS.md` holds the rules; `CLAUDE.md`, `GEMINI.md` and Copilot's file lead to it | 28 Dec | Owner | One place to keep current |
| 92 | README, `AGENTS.md` and the website are brought up to date before every commit | 28 Dec | Owner | |
| 93 | `bin`, `obj` and `dist` are ignored | 28 Dec | Owner | |

---

## 5. Ideas not built, dropped or replaced

| Idea | Date | What became of it |
|---|---|---|
| A feature registry beside git, with task branches and commit trailers | 11 Dec | Not wanted: features are long-lived branches |
| Merging parents into children regularly, with a bot | 11 Dec | Not needed: releases are put together from features |
| An arrow for every merge in the branch view | 10 Dec | Dropped: merges are implied |
| One entry in History for everything a task did | 17 Dec | Dropped for one entry per recording |
| Publishing a feature automatically once its tasks are done | 17 Dec | Built, then removed on 18 Dec |
| A real terminal app; a built-in terminal; opening the agent in your own terminal | 18 to 19 Dec | Not wanted: the app should feel right to terminal users without being a terminal |
| spaice as tools an agent can call (MCP), and a `spaice` command outside the app | 19 Dec | Not built |
| A command palette, tasks grouped by "needs you", notifications, keys you can change | 19 Dec | Not built. The list of commands was made so that a palette could use it |
| Answering the agent's permission questions in the chat | 19 Dec | Not built: what isn't allowed is refused |
| `@` to complete file names in a prompt | 19 Dec | Not built |
| The prompt view: a full-window chat with the blades on a rail | 19 Dec | Shipped as a preview in v1.1.0, removed in v1.2.0 |
| The chat in a dock under the blades, in several versions | 20 Dec | Drawn, not chosen |
| A choice of where the chat docks | 20 Dec | One place is clearer, and half the work to maintain |
| A terminal theme for the whole window | 20 Dec | Only the contents of the blades became text |
| A small model to find links between files by their ids | 20 Dec | Only discussed. The advice was to start with an exact search for shared ids, without a model |
| Rewriting "Pick not Merge" as a fair trade-off | 20 Dec | Not taken up. Releases were changed so that the page's claim became true |
| Building and testing the picked combination before a release | 20 Dec | Suggested, not taken up. The release box checks for conflicts, but it doesn't build |
| One shared protocol (ACP) for many agents | 25 Dec | Replaced by one adapter per agent |
| Local models, through Foundry Local, Ollama or LM Studio | 25 Dec | Put off. The easiest way found was Codex with Ollama or LM Studio |
| An agent per feature or per task | 25 Dec | Not built: it is set per project |
| A second branch per feature with only its own work | 28 Dec | Not needed: the newer ChangeGraph keeps branches that way |
| Converting older projects | 28 Dec | Decided against |
| Forks of the libraries on GitHub | 28 Dec | Plain copies instead |
| A Mac version | 18 Dec | It can be built (`-r osx-arm64`), but it was never run on a Mac, and it would need signing |
| The site on its own domain | 18 Dec | Not set up |

---

## 6. Known limits

**Agents**
- Codex and Antigravity have never been run against the real programs. Their adapters follow the published documentation.
- Codex isn't held to the list of allowed commands. It is only told the list.
- In a long Codex or Antigravity task, the agent isn't told about work recorded or features linked since the task began.
- The brief is cut at 16,000 characters. The rules on where files go and on short replies are at its end, so on a big feature they are lost first.
- An agent is told not to change the copy it reads from; for Claude Code and Antigravity nothing enforces that.
- One agent works in a project at a time, because all its tasks share one folder.

**Features and releases**
- ChangeGraph can miss a link it can't see in the code: reflection, configuration, ids shared between files.
- Two features that work alone can still break each other. Nothing builds or tests the combination before it is released.
- There is no way in spaice to bring in commits that someone else pushed to a feature. The message points to `cg fetch --merge --all`.
- Bringing back a deleted feature needs `cg op undo`.
- A release that wasn't published before spaice was closed can't be published by itself afterwards. It goes along with the next one.
- An SSH key with a passphrase needs `ssh-agent`.

**Working together**
- If someone still on v2.0.0 pushes, task names, replies and descriptions disappear from GitHub until someone on v2.1.0 pushes again.
- In a clone, sub-tasks are ordinary tasks.
- Projects from v1.4.0 or earlier start afresh.

**The program**
- Releases are for 64-bit Windows only, and the program isn't signed, so Windows may warn about it.
- Changes in binary files can't be shown.

---

## 7. Open points

**To decide**
- **Every agent's brief, current and complete.** Fix the two brief limits above. Suggested on 28 Dec, not started.
- **A folder per task**, so that several agents can work at once. It depends on how well ChangeGraph supports it.
- **Fetching others' commits and undoing a deletion inside spaice**, so that nobody needs `cg`. The library can do both.
- **A real task with Codex and with Antigravity**, after which the caution on the website can go.
- **`/peek`** is named after the removed prompt view; `/show` would say better what it does.

**Out of step on 29 December 2026**
- **Licences.** `AGENTS.md` says to keep the libraries' licence files, but the main ones of Blazonia (with its `NOTICE`), BlazorTextDiff and MarkView.Avalonia are missing. The MIT licence asks for them to go along with the code.
- **Pictures.** Ten files in `images` aren't used by the website, most of them from the removed prompt view.
- **Comments in the code.** `WorkspaceStore.Agent.cs` still says that finishing a task pushes it and publishes the feature, and `Workspace.cs` still speaks of the `.cg` folder.

---

## 8. Problems worth remembering

| What happened | Why | What changed |
|---|---|---|
| The slider jumped back while being dragged | The thumb's movements were added up twice | It follows the pointer directly |
| Dragging the slider closed the app | One control was used in two places | The diff's heading is drawn anew each time |
| A feature couldn't be deleted because of "2 changes" nobody could see | They had been recorded with `cg` | Outside recordings appear as tasks |
| Every feature's branch held every file | A task in `main` had pulled in its sub-features' work, and every feature inherits from `main` | Forbidden in v1.3.2; since v2.0.0 nothing is copied between features |
| A feature that had shipped stayed in every later release | Releases were built on the release before | Decision 45 |
| Released pages had no images | ChangeGraph skipped binary files | Decision 48 |
| Black windows flashed during a push | Git, and later the sign-in helper, opened a console each time | Both start without a window. The fix is part of spaice's copy of ChangeGraph and has to be applied again when that is replaced |
| Nine tests failed after switching branches | Git had changed the line endings | Decision 89 |
| A plan seemed to be waiting although its part was finished | It waited for notes to be saved | Decision 55 |
| Three libraries were missing from the repository for ten days | `external` was on the ignore list, so git skipped them without a word | Decision 90 |

---

## 9. Sources

Sessions and forks, by title. The messages in them were read, not every tool result.

| Session | Dates | Covers |
|---|---|---|
| Feature dependency mindmap Web | 10 to 17 Dec | The mind map, the branch tree and the web prototype |
| Feature dependency mindmap Desktop (fork) | 17 Dec | The start of the desktop app |
| ChangeGraphIntegration | 17 to 18 Dec | The desktop app, ChangeGraph, Claude Code, planning, the first website and release |
| Website and prompt forks | 18 to 20 Dec | The website's text, commands, chaining, the pinned chat, v1.1.0 to v1.2.0 |
| Terminal | 18 to 20 Dec | The terminal strategy and the prompt view |
| ChangeGraphInt2, with its forks | 20 to 28 Dec | The text look, releases of ticked features, binary files, folding, the agents, v1.3.0 to v1.4.0 |
| New ChangeGraph (fork) | 28 Dec | Features as git branches, "Build on" |
| This session (fork) | 28 to 29 Dec | v2.0.0, v2.1.0, the agent files and this knowledge base |

Also used: the notes of all eleven releases, pull requests 1 to 7, README, AGENTS.md, the website, and the code and tests of v2.1.0.
