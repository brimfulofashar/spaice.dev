# Working on spaice

This file tells a coding agent (Claude Code, Codex, Antigravity or another) how to work in this repository. [README.md](README.md) explains what the app does and how it is laid out; read it before changing how something behaves.

`CLAUDE.md`, `GEMINI.md` and `.github/copilot-instructions.md` lead to this file, for the agents that look for those names. Codex, Cursor and others read this one by themselves. Rules go here, not there. When one of the rules that Copilot's file repeats changes, change it there too.

spaice is a desktop app for building software feature by feature with a coding agent. It is C# on .NET 10, with an Avalonia window written in Razor through Blazonia. ChangeGraph, which is part of this repository, records each feature as a git branch. Its projects, namespaces and program are called `spaice.dev`; in texts it is spaice.

## Before every commit

Check these five against the change, and update what is no longer true in the same commit:

1. **`README.md`**: what the app does, how to run, test and publish it, the layout, and what was changed in the libraries under `external`.
2. **`AGENTS.md`** (this file) and the files that lead to it: commands, layout, rules and traps.
3. **The website, `index.html` and `site`**: what it says the app does, its commands, its questions and answers, and the pieces of the app that visitors can try.
4. **The user guide, `wiki`**: the steps, the names of buttons, the commands and the messages it quotes.
5. **The knowledge base, `KB.md`**: the features, the decisions with their reasons, and the known limits. It has no version numbers or dates.

If one of them needs no change, leave it alone, and say in your report that you checked it.

## Commands

Run them from the repository's root.

```powershell
dotnet run --project src/spaice.dev
```

```powershell
dotnet run tests/all.cs
```

```powershell
dotnet publish src/spaice.dev -c Release -o <a new folder>
```

- **Try the app on scratch data.** Without `SPAICE_DEV_DATA` it opens the user's real workspace, `%LOCALAPPDATA%\spaice.dev\workspace.json`. Set that variable to a file in a temporary folder first, and open a throwaway project.
- **Run all tests with `dotnet run tests/all.cs`**, which takes a few minutes. It runs each class in a program of its own, and shares ChangeGraph's tests out over some more, several at once. `dotnet test` runs them one after the other, which takes over eight minutes. Before a commit, run them all, once.
- **To see that nothing needs a feature, take it out:** `dotnet run tests/without.cs -- src/Components/Tasks/Plan` copies the repository without that folder and without those of the features that use it, and builds and tests the rest. Names of test classes after it run only those.
- **While you work, run only the classes your change concerns:** `dotnet run tests/all.cs -- NotesTests CheckTests`. For a single test, use the built program: `tests/spaice.dev.App.Tests/bin/Debug/net10.0/spaice.dev.App.Tests.exe -method "*part_of_a_name*"`.
- **When spaice gave you the task, leave building and testing to it.** The user has it do that when you have finished, and gives you what fails.
- **One test is skipped unless `CLAUDE_LIVE=1` is set.** It runs the real Claude Code on the user's account, so ask first.
- **See the window without opening it:** set `SCREENSHOT_DIR` to a folder, and the tests save a PNG of each state there.
- **ChangeGraph has its own tests.** `tests/all.cs` runs them as well. After changing something in `src/spaice.dev.App/VersionControl` or `src/Tools`, run them alone with `dotnet run --project tests/ChangeGraph.Tests`. A name (or part of one) after `--` runs only those tests.

## Where things are

| Path | Holds |
|---|---|
| `src/spaice.dev.App/Model/Workspace.cs` | What the app saves: projects, tasks, messages, recordings |
| `src/spaice.dev.App` | The core: what every feature stands on, and nothing of any one of them. The rows below are its folders |
| `src/spaice.dev.App/Model/Ways.cs` | The three ways to work on a project, with what agents are told of each. `AgentTurns.Ask` adds it to every request |
| `src/spaice.dev.App/Spaice.cs` | An open workspace: finds the parts of the core and of all features and gives them to each other. `MainPage.razor` is the window: the top bar, the message bar, the question before something is deleted, and the places the blades show in |
| `src/spaice.dev` | The program: it starts the window and takes in the core and every feature. No code of the app goes there |
| `src/Components` | The features of spaice, a folder each, in one for each blade or subject. See "Features" below |
| `src/spaice.dev.App/Base` | The saved data (`AppData`), one project's ChangeGraph repository (`Solution*.cs`), the tasks and features as they are (`TaskBook`, `Tree`), what is going on (`Activity`) and the hooks (`Hooks.cs`) |
| `src/spaice.dev.App/Frame` | The window's own: what is picked, the blades, the commands (`SpaiceCommand.cs`), names typed in place, and what the features' pages stand on (`Layout.cs`, `Messages.cs`, `SpaiceComponent.cs`) |
| `src/spaice.dev.App/Agents` | The agents; `ClaudeCode.cs`, `Codex.cs` and `Antigravity.cs` each run one. `Local` is spaice's own agent, called "Local model", for models that Lemonade runs, on Microsoft's agent harness. Lemonade is only the server (`LocalServer` keeps its address), so nothing calls it the agent, and at work the agent goes by the model's name (`Roles.Called`): `AgentFiles` decides what it can reach and `LocalTools` what it can run, so a new tool goes through `LocalTools.Use` and gets a test in `LocalAgentTests`. `Base/CommandShim.cs` finds the program behind a `.cmd` file from npm |
| `src/spaice.dev.App/Controls` | Avalonia controls. Their components in `generated` are generated: don't edit those |
| `src/spaice.dev.App/Assets/signs.js` | Makes the font with the app's own tick, `✔`. Use that one in the app, not `✓`; a sign the monospace font lacks belongs there too. The website has a copy of the font in `index.html` |
| `tests/spaice.dev.App.Tests` | Headless tests that drive the real window: here those of the core and of the features together; a feature's own lie in its folder, in `tests`. `AppHarness.cs` sets a window up, with a stand-in for the agent. `ModuleTests.cs` and `Frame/MissingComponentTests.cs` keep the features apart |
| `src/spaice.dev.App/VersionControl` | ChangeGraph, which records the features. It is in the app's folder but a project of its own, without the window, since the programs in `src/Tools` use it too: it can't use anything of the app, and the app's project leaves the folder out (`DefaultItemExcludes`). It has its own implementation of git in `Git`. The rest of it uses git only through `Git/GitRepo`. `Git` began as other people's source: keep `Git/LICENSE.txt` with it, but change it like any other code here. `docs/changegraph` explains how it all works |
| `src/Tools/ChangeGraph.Cli`, `src/Tools/ChangeGraph.Server` | ChangeGraph's command line, `cg`, and its server: two programs on top of `src/spaice.dev.App/VersionControl`. The app needs neither |
| `external` | Other people's libraries the app is built with, as source |
| `KB.md` | Every feature and every decision with its reason, and what was turned down |
| `wiki` | The user guide, starting at `wiki/README.md`. Its screenshots are in `images` |
| `index.html`, `site` | The website: the page itself, and the pieces of the app that visitors can try on it (`play.js`, with their looks in `play.css`) |

## Features

spaice is built the way it asks of the projects made with it: **one feature, one branch, one folder**. A section of a blade is a feature, and so is what several of them share. Everything of a feature is in its folder in `src/Components`, so a change to it touches nothing else, and only its file is built and shipped.

| Folder in `src/Components` | Features (those in italics show nothing and work for others) |
|---|---|
| `Chat` | `Blade`, `Path` (where the chat is), `Box` with `Conversation`, `Jobs` (work elsewhere) and `Prompt`, and `Running` (a `!` command). The box shows in the Chat blade and under the tasks |
| `Projects` | `Blade`, `Menu`, `List`, `Dialog`, `Plan` (to propose features from a question), *`Setup`* (the form, and the commands found for a project), *`Mapping`* (the features an agent proposes), `Arranging` (moving existing code into a folder for each feature) |
| `Features` | `Blade`, `Menu`, `Tree`, `Period`, `Role` (a dialog), *`Edits`* (making, naming, moving and deleting one), *`Picks`* (what is ticked), *`Brief`* (what an agent is told of one) |
| `Tasks` | `Blade`, `Menu`, `Tree`, `Chat` (the heading over the chat box), `Counts` (in the top bar), `Work` (the drawer with all work), `Rejecting`, the cards `Working`, `Plan`, `HandOver` and `Strays`, *`Jobs`* (what is going on, and how each task is doing), *`Runs`* (an agent's run, from the prompt to what follows), *`Recording`* (marking as done, and opening again), *`Notes`* (what goes with the repository) |
| `Changes` | `Blade`, `Menu`, `Files`, and for the picked file `History`, `Diff` and `Notes` (why it changed, and what it is for), *`Folders`* (the folders tasks work in), *`Versions`* (what each task changed), *`Overlaps`* (tasks that change the same places) |
| `Checks` | `Test` (a button for a task), `Task` and `Feature` (the cards about tests), *`Builds`* (with what, and one after the other) |
| `Shipping` | `Push` (a button for a task), `Share` (one for its chat), `Teammates` (Get), and under the tree of features `Ticked` with `Publish`, `Releases`, `Together` (building them together) and `Folders` (a release in a folder) |

- **A feature's folder holds all of it:** its page if it has one, its logic, data, slash commands and messages, its `layout.json`, its tests (`tests`, built with the others) and, where it takes explaining, a `README.md`, as `Tasks/Plan` has. Its namespace is `spaice.dev.` with the name of the folder above it.
- **It is a project:** `spaice.dev.Tasks.Plan.csproj`, which everything calls `Tasks.Plan`. The project file says only what the feature uses; the rest is in `src/Components/Directory.Build.props`. A new one is a folder there and a line in `spaice.dev.slnx`, which only Visual Studio needs. Nothing else lists it.
- **A feature may use others, and says which:** `<Uses>Tasks.Runs;Changes.Folders</Uses>` in its project file. It can name nothing of any other, and nothing in a circle: the build stops it. It isn't there when one that it uses isn't. Say only what is needed (`ModuleTests`), and use one that is made to be used rather than another's page: what two features need is a feature of its own, which both use.
- **When you change a feature that others use, keep what they call.** Then only its own file is new. When a name or a parameter they use changes, they have to be built and shipped with it.
- **The core names no feature**, and is changed only for what all of them stand on. Within it, a folder uses only those below: `Model`, `Base`, `Frame`, `Agents` (`ModuleTests`).
- **A class marked `[Part]` is found when the app starts.** There is one of it, and it names the parts it uses as parameters of its constructor.
- **What a feature doesn't use, it takes part in through hooks** (`Base/Hooks.cs`), without either knowing of the other:
  - `ICommands`: its slash commands. `ITyped`: a line that begins with a sign of its own, such as `!`.
  - `IBriefs`: its section of what the agent is told.
  - `IKnowsTasks`: how a task is doing, and notes on it. `IKnowsFeatures`: the same for a feature in the tree.
  - `IStartsTasks`: a say in a new task before its agent begins. `ISplitsWork`: other tasks do part of a task's work. `IHoldsWork`: why no prompt can be sent in a project for now.
  - `IBeforeRecording`: a say in whether a task may be recorded now.
  - `IFollowsTasks`: what a run, an edit, a recording, a rejection or a deletion leads to. `IFollowsProjects`, `IFollowsUser`: the same for a project, and for where the user goes.
  - `IStops`: what it has running that can be stopped. `IEscapes`: what Esc does.
  - `INames`: names typed in the trees.
- **A feature can have a hook of its own** for those that use it: `IAlsoReleases` of `Shipping.Releases` is how `Shipping.Folders` puts a release into a folder, and `IDoubtsReleases` how `Shipping.Together` has the user asked before what failed its build is released. `Order` says who comes first where that matters.
- **A method of a hook with another signature is never called**, and nothing says so, since the methods have a body of their own. Test that it is.
- **What only one feature keeps of a task is its own:** `t.Extra<T>(name)` and `t.SetExtra(name, value)` in the feature, behind properties as in `PlanData.cs`. It is saved with the task, also by a spaice without that feature, so don't change its name.
- **A task changes its own state** (`WorkTask.Complete`, `Reject`, `Reopen` and the others in `Workspace.cs`). Tell it what happened, rather than setting its fields from outside.
- **Don't add an interface for one class**, nor a container. Two features that always change together are one. No file is longer than 600 lines (`ModuleTests`).

### What a feature shows

- **Its page inherits `SpaiceComponent`**, and there is one in a feature. Others in its folder are pieces of that one.
- **It says itself where it shows,** in the `layout.json` in its folder: `{ "cards": [{ "component": "Tasks.Plan", "at": 40 }] }`. `at` says where among the others. A place is one of the window's (one for each blade, `top`, `cards` at the end of every chat, `drawer`, `dialogs`) or one of another feature's: `Features.Blade/tree`. A page makes a place with `ComponentPlace` and `Of="Places"`, and doesn't know what comes there. Put one that can hold several in a `StackPanel`: a `Border` shows only one of them, and nothing says so.
- **One that shows in two places** and differs between them is told so there, as `"with": { "show": "button" }`, and reads it from `With`.
- **Pages tell each other something only with a message** (`Frame/Messages.cs`), named `blade.component.thing.action`: `feature.menu.subfeature.add` is sent by the menu and acted on by the tree, which knows what is picked. Whoever acts on it listens for it with `On`. One that only holds others, such as the blade, doesn't pass it on or know of it. The names are constants, in a list with the blade (`Features/Blade/FeatureMessages.cs`), and a test sees that something acts on each.
- **A message a command sends** has `command` as its second word: `project.command.settings.edit`. When nothing acts on a message, the user is told, so a command or button that only opens something needs no check of its own.
- **A message is for what another page does.** What a feature does that isn't used is asked with its slash command (`CommandList.Click`), and what everyone needs to know, such as the picked feature, is in `AppData`, not in a message: a page that comes later couldn't have heard it.
- **None may count on another being there,** unless it uses it. `MissingComponentTests` takes out each in turn and uses the rest of the window. It finds a new one by itself; one that acts on messages goes in its list `Asked`.
- **Each feature is a file inside the program** (`Frame/ComponentFiles.cs`), and one of the same name in `components` beside the program is taken instead. A package that only a feature uses isn't put inside: reference it in the core.
- **An error in a page stays there** (`Frame/ComponentBox.razor`): it says that it stopped, with Try again. That holds for drawing, clicks and messages, but not for what a page posts to the dispatcher or runs in the background, so catch what can go wrong there.

## Rules of the product

These are about the app and the projects people make with it, not about this repository. Keep to them unless the user decides otherwise. Folders named without more are in `src/Components`, and `Agents`, `Base` and `Frame` in `src/spaice.dev.App`.

- **ChangeGraph is the source of truth** for features, recordings, tasks, replies and file descriptions. The app's own file holds only what ChangeGraph has no place for.
- **A top-level feature branches off `main` as the project started (`r0`)**, whatever has been released since. When `main` has moved on by commits of its own and no feature has work yet, the user can have them start from there: a tag `r1`, `r2`… on that commit (`Solution.Start.cs`). Ask `StartName` or `StartCommit`, never for `r0` by name. A sub-feature branches off its parent. A feature's branch holds only its own work.
- **`main` holds only releases.** A release holds the ticked features and what they build on, and nothing from earlier releases unless the user picks one to build on. What only a feature's tests use (`TestCode`) doesn't come along, and the release box says so. It also names features that are left out although all they build on is in it (`FeatureMap.LeftOut`).
- **`main` takes questions, not work.** The agent only reads there. A question is kept as a task on `main`, and records nothing. There are two exceptions, whose tasks on `main` have `Works` set: a project that carries on as it is, and the one task that moves a project's code into feature folders (`Projects/Arranging`). Ask `TaskBook.IsQuestion` of a task and `TaskBook.TakesQuestions` of a place, not `IsTrunk`.
- **What becomes of a project that is there already is the user's to say** (`Project.Way`, `Model/Ways.cs`): it carries on as it is, without feature branches; or has features for new work; or is rebuilt the way spaice is built. Nothing is picked for them, and a new project has the last. Ask `Ways.Of(project).HasFeatures` before you make, plan, publish or release features.
- **Every request to an agent says how the project is worked on** (`AgentRequest.Rules`), also one in a session that carries on. Requests go through `AgentTurns.Ask`; one that can't has to set `Rules` itself, as `Projects/Mapping` does. Rules on how the code is laid out belong in `Ways.cs` and nowhere else, since they differ from way to way.
- **Which files belong to a feature is a label** (`Project.Files`, `FileOwners`). It tells the agent and the user where to look, and gives the links between features that are shown. It never changes a branch, and those links never bring a feature along in a release.
- **A feature that is made stays under its parent.** Dragging changes only the order shown. Before it is made, it can go anywhere.
- **Each task works in a folder of its own** (`TaskFolder`), so tasks run side by side. Only between a task and those above or below it does one at a time work or have edits not recorded yet (`BusyInChain`). So a sub-task can't be added or reopened while a task above it has them. A task begun before there were such folders (`Own` is false) goes on in the solution folder.
- **Never open a task's folder with ChangeGraph's `Repository`**: it would take the folder's commit for the project's. Record from it through the project's `Solution` (`RecordFrom`).
- **A rejected task is closed, and none of its edits are recorded** (`Tasks/Rejecting`). ChangeGraph is told of it (`Note.RejectedIn`), so that others have it as a log; the reason isn't, since it is the user's own words. It is `Done` as well as `Rejected`, so that nothing waits for it: check `Rejected` before you take `Done` for "it is in the feature". Its edits are kept as `KeptEdits`, beside the app's data, and are never among those not recorded yet (`PendingOf`); `EditsOf` has both, to show. What waits for a task has to be let go of when it is rejected (`LetGo`), just as when it is deleted. An agent sees nothing of a rejection by itself: `RejectedFor` keeps the reason for the brief and the prompts of the plan's other parts, and for the first prompt after the task is taken up again (`WithRejection`), when it is cleared. Never tell an agent of a rejected part as work that is there or that others build.
- **When tasks clash, the user sees the result before it is recorded.** The task's agent puts both versions together in its folder, and the task stays open.
- **An agent only edits; spaice builds and tests, and only when the user asks** (`Checks/Task`). Nothing is built or tested by itself: not when an agent has finished, not when a task is recorded, and not when a fix is done. A task is tested in the feature's folder for checks and never in its own, where what a build leaves would be taken for the task's work. The commands come from `Checks/Builds/BuildsWith.cs`, which also takes them off the agent's list. `Projects/Setup/FoundCommands.cs` suggests them from the project's files; it only names commands and never runs one. An agent is asked to fix what fails only when the user says so. While its tests run a task counts as running (`Activity.IsRunning`), so it can be stopped and nothing changes its files; `Activity.IsTesting` tells the two apart, for what the user reads.
- **A check never undoes or holds up a recording** (`Checks/Feature`, and the queue in `Checks/Builds/CheckQueue.cs`). It runs in the background, in a folder of its own, on what is recorded only, and one at a time. Its commands come only from the user's settings on this computer, never from an agent or from what the repository says to run: spaice only suggests the usual ones for the kinds of project it finds there. Building the ticked features together (`Shipping/Together`) goes through the same queue under the same rules; its result counts only for exactly what was built, and it never stops a release, except one that is to put what the build makes into a folder. The user is asked before features that failed it are released (`IDoubtsReleases`). When they fail together, an agent asked to fix it (`TogetherFix.cs` there) first only reads, and says which feature should change. Once the user agrees, it is fixed by ordinary tasks in the features themselves, never in the combined folder.
- **Noting what tests show never decides how they went** (`Checks/Builds/TestNotes.cs`). What fails with it is run again without it, and only that counts. Kinds of values are noted, never values, and nothing of it leaves the computer.
- **A release's folder never replaces anything** (`Shipping/Folders`). Each release gets a new folder, outside the project's, and only where nothing is yet.
- **A change is recorded in the feature its code belongs to** (`Tasks/HandOver`). An agent that needs one elsewhere asks for it, and it becomes a task there (`AskedBy`, and `Handing` on the task that asked). An agent at work is never interrupted for it, edits that aren't recorded are never gone ahead beside without the user's word, and nothing that waited starts by itself after a restart. Every way a run or a recording can end has to let the asker go on (`Completed`) or say that it needs the user (`Stuck`).
- **A plan's part begins when all it needs is done** (`Tasks/Plan/Plans.cs`): `Needs` says what that is, and counts only parts before it in the plan's order, so that two that use each other can't both wait. Several parts can be in hand at once (`Activity.IsInHand`), so never go by "the next part". Every way a part can end has to let the plan look again (`LookAgain`, `Settled`), and one that is left off (`LeftOff`) must stay usable while the others are built.
- **A feature's agent is a role, not a running agent** (`Agents/Roles.cs`). For who works in a feature, use `AgentOf(project, feature)` and `SetupOf`, not the project's own settings.
- **Nothing goes to GitHub on its own**, and nothing there is replaced without asking. A release there is never replaced, asked or not (`PublishRelease`). What others sent is got without asking (`Shipping/Teammates`), but that only reads, stays silent when it fails, and never mixes two versions of the same place without the user's word.
- **Final replies and file descriptions go along with every push, and so do the names of tasks that recorded something or were rejected.** Questions and other tasks stay here (`NoteTable.Held`), and so do chats, unless the user shares one. Never send a prompt or a chat along without that.
- **A task's title isn't always its name.** Until its agent or the user has named it (`WorkTask.Unnamed`, `Tasks/Runs/TaskNames.cs`), it is the first line of the prompt. Whatever can leave this computer, commit messages too, takes `PublicName`. Name a task with `Call`.
- **Everything the user can click has a slash command.**
- **Everything in the chat belongs to a place:** a project, a feature or a task (`Chat/Conversation`). A command that acts on "this feature" uses `Here`, not `U.Node`: the open task can be in a feature below the one picked in the tree. What takes the user elsewhere calls `Arrived`. Work that can go on while they are elsewhere is a job (`Tasks/Jobs/JobList.cs`): `JobStarts` when it begins, and `JobEnds` on every way it can end. The list of all work (`Tasks/Jobs/AllWork.cs`) is worked out anew each time from how the tasks are, so a new way to be busy, to wait or to need the user is told by `StatesOf` (`IKnowsTasks`), which the chat and the tree of tasks show too.
- **That two tasks change the same places is a warning** (`Changes/Overlaps`): it stops and holds up nobody. While an agent works, its folder is read with `TaskFolder.Peek`, which keeps nothing and changes nothing there.
- **Colours come from the theme.** Use the brushes in `App.axaml` (`{DynamicResource WsInk}` and the others), never a fixed colour, and give a new one a light and a dark value. Neither is pure white or pure black, and text keeps 4.5:1 on what is behind it. `ThemeTests` checks both, so add a new pair of text and background there. A library's colours are changed by key in `App.axaml`, not in `external`.
- **The window never waits for slow work.** Git, ChangeGraph and the agent run in the background, and an agent's run doesn't wait for bookkeeping. A project can have thousands of files, so gather what is needed about them in one pass and never search the history file by file. A feature can have hundreds of tasks: `TaskTree` and `TaskRow` are drawn again only when `TaskRow.Shown` differs, so whatever a row shows has to be in it. For what an agent sends while it works, use `CommitSoon`, not `Commit`.
- **What is in use is left alone.** Before anything that changes the solution folder, ask `InUse`; before anything that changes or removes features or tasks, ask `AtWork`: an agent may be working there, or a task being recorded in the background. For a task's own edits, use `PendingOf`, not the solution folder's.
- **The solution folder is the user's.** Their edits there are never overwritten or recorded for a task that didn't take them along, and a file that git ignores there must never end up in a recording.
- **Work with any of the agents.** What only one of them can do belongs in its adapter.

## Conventions

- Match the code around you: file-scoped namespaces, nullable reference types, a short `<summary>` on what isn't obvious, comments that say why.
- Text for the user is short and plain: what happened, and what to do about it.
- A behaviour change comes with a test through `AppHarness`, named as a sentence: `A_deleted_task_does_not_come_back_from_the_repository`.
- Package versions are in `Directory.Packages.props`, not in the project files.
- A tag Razor can't resolve fails the build (`RZ10012`): a `@using` is missing.
- Two things build in Razor and then stop a drawing halfway, which leaves old text on screen: `@key` on rows that can change places, and `DockPanel.Dock` (or another attached property) on a component of ours. Leave the key out, and put a `Border` round the component.
- Files end their lines with LF (`.gitattributes`).

## The libraries in `external`

- **They are plain copies of other repositories, with changes of our own**, kept here so that a fresh clone builds. The README lists, for each, the version it came from and what was changed.
- **Don't replace one with a newer version as it is:** our changes would be lost. Apply them again on top, run the library's own tests, and update the README's version and list.
- **Keep their licence files.** Blazonia, MarkView.Avalonia and BlazorTextDiff are other people's work under the MIT licence.

## Git, GitHub and releases

- Commit, push, open a pull request, merge or release only when the user asks.
- **Test once, before the commit:** test, commit, pull request, merge. Don't test again before the pull request, the merge or a release.
- Work on a new branch from an up-to-date `main`, and open pull requests into `main`. Don't push to a branch whose pull request is merged, and don't force-push.
- **Add files by name, never `git add -A`.** Some of the user's own files may lie here, untracked but not ignored. `bin`, `obj` and `dist` are ignored.
- **The repository is public.** Nothing private goes in: no names or addresses, no paths from someone's computer, no keys. Check screenshots too.
- **The website is live as soon as `main` changes** (GitHub Pages, from the root). Its Download button gives the latest release, so don't leave it describing something no release has: say so when a release should follow.
- A release is a tag such as `v2.1.0` on `main`, with the published `spaice.dev.exe` attached as `spaice.exe`: the website links to that name. The notes say what is new, and what to know before updating.
- Leave the `dist` folder alone: it may hold the copy the user runs.

## Writing for the website

- It speaks to users of any agent and any operating system: name an agent only where it makes a difference.
- No made-up numbers, quotes or users.
- It looks like the app: its colours (`App.axaml`), Cascadia Mono for everything, blades, the tree, `[buttons]`, `(•)` and `›`. What is added is made of the same things.
- It is light or dark, and so is every piece of the app on it, with one switch: `.night` on the page's root is dark. The colours are variables at the top of `index.html`. Use those and nothing else, so that both keep working.
- Its sections have no screenshots but pieces of the app that work (`site/play.js`), one for each section, by the section's id. They are written for the page, so keep them in step by hand: when the app behaves or says something differently, change it there too. They share one made-up project, a bakery's website. Every click runs a command of the app's, which the page's prompt takes as well while that section is on screen. Their class names must not be ones that `index.html` styles by themselves (such as `.out`), or a piece gets those styles too. The drawings about worktrees stand still, and are in `index.html` itself.
- The prompt at the bottom takes a few commands, listed in `commands` in `index.html`. One that has a name of the app's does what it does there. A new section goes into `places` beside it, for `/ls`, `/cd` and the path in the top bar.
- The window in the banner is not a screenshot but HTML made to match the app (`.app` in `index.html`), so that dragging the line over it can fold the blades. When the app's look changes, change it there too, and compare it with a screenshot of the app at 1700 by 1000, in light and in dark.
- Look at it on a wide and a phone-sized window, in light and in dark, and try the pieces, before committing.
