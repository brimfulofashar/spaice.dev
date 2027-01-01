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
- **While you work, run only the classes your change concerns:** `dotnet run tests/all.cs -- NotesTests CheckTests`. For a single test, use the built program: `tests/spaice.dev.App.Tests/bin/Debug/net10.0/spaice.dev.App.Tests.exe -method "*part_of_a_name*"`.
- **When spaice gave you the task, leave building and testing to it.** The user has it do that when you have finished, and gives you what fails.
- **One test is skipped unless `CLAUDE_LIVE=1` is set.** It runs the real Claude Code on the user's account, so ask first.
- **See the window without opening it:** set `SCREENSHOT_DIR` to a folder, and the tests save a PNG of each state there.
- **ChangeGraph has its own tests.** `tests/all.cs` runs them as well. After changing something in `src/spaice.dev.App/VersionControl` or `src/Tools`, run them alone with `dotnet run --project tests/ChangeGraph.Tests`. A name (or part of one) after `--` runs only those tests.

## Where things are

| Path | Holds |
|---|---|
| `src/spaice.dev.App/Model/Workspace.cs` | What the app saves: projects, tasks, messages, recordings |
| `src/spaice.dev.App/Spaice.cs` | An open workspace: finds the parts of all modules and gives them to each other. `MainPage.razor` is the window: the top bar, the message bar, the question before something is deleted, and the places the blades show in |
| `src/spaice.dev` | The program: it starts the window and takes in the core (`src/spaice.dev.App`) and every component. No code of the app goes there |
| `src/Components` | The components: pieces of the window with a project each, in a folder for each blade or module. `layout.json` says which shows where. See "Components" below |
| `src/spaice.dev.App/Base` | What every module stands on: the saved data (`AppData`), one project's ChangeGraph repository (`Solution*.cs`), the tasks and features as they are (`TaskBook`, `Tree`), what is going on (`Activity`) and the hooks (`Hooks.cs`) |
| `src/spaice.dev.App/Frame` | The window's own: what is picked, the blades, the commands (`SpaiceCommand.cs`), names typed in place, and what the components stand on (`Layout.cs`, `Messages.cs`, `SpaiceComponent.cs`) |
| `src/spaice.dev.App/Agents` | The agents; `ClaudeCode.cs`, `Codex.cs` and `Antigravity.cs` each run one. `Local` is spaice's own agent, called "Local model", for models that Lemonade runs, on Microsoft's agent harness. Lemonade is only the server (`LocalServer` keeps its address), so nothing calls it the agent, and at work the agent goes by the model's name (`Roles.Called`): `AgentFiles` decides what it can reach and `LocalTools` what it can run, so a new tool goes through `LocalTools.Use` and gets a test in `LocalAgentTests`. `Base/CommandShim.cs` finds the program behind a `.cmd` file from npm |
| `src/spaice.dev.App/Changes`, `Tasks`, `Checks`, `Shipping`, `Features`, `Projects`, `Chat` | The other modules, each with its logic and its commands. What shows of them is in `src/Components` |
| `src/spaice.dev.App/Controls` | Avalonia controls. Their components in `generated` are generated: don't edit those |
| `src/spaice.dev.App/Assets/signs.js` | Makes the font with the app's own tick, `✔`. Use that one in the app, not `✓`; a sign the monospace font lacks belongs there too. The website has a copy of the font in `index.html` |
| `tests/spaice.dev.App.Tests` | Headless tests that drive the real window, in a folder for each module. `AppHarness.cs` sets one up, with a stand-in for the agent. `ModuleTests.cs` keeps the modules apart, and `Frame/ComponentTests.cs` and `MissingComponentTests.cs` the components |
| `src/spaice.dev.App/VersionControl` | ChangeGraph, which records the features. It is in the app's folder but a project of its own, without the window, since the programs in `src/Tools` use it too: it can't use anything of the app, and the app's project leaves the folder out (`DefaultItemExcludes`). It has its own implementation of git in `Git`. The rest of it uses git only through `Git/GitRepo`. `Git` began as other people's source: keep `Git/LICENSE.txt` with it, but change it like any other code here. `docs/changegraph` explains how it all works |
| `src/Tools/ChangeGraph.Cli`, `src/Tools/ChangeGraph.Server` | ChangeGraph's command line, `cg`, and its server: two programs on top of `src/spaice.dev.App/VersionControl`. The app needs neither |
| `external` | Other people's libraries the app is built with, as source |
| `KB.md` | Every feature and every decision with its reason, and what was turned down |
| `wiki` | The user guide, starting at `wiki/README.md`. Its screenshots are in `images` |
| `index.html`, `site` | The website: the page itself, and the pieces of the app that visitors can try on it (`play.js`, with their looks in `play.css`) |

## Modules

A module is a folder of `src/spaice.dev.App` with everything of one subject. (`VersionControl` there isn't one: it lies under all of them.) Features of spaice are built side by side, so a new one should be new files, with no line changed in a file that others change too.

- **A module uses only those below it**, from the bottom up: `Model`, `Base`, `Frame`, `Agents`, `Changes`, `Tasks`, `Checks`, `Shipping`, `Features`, `Projects`, `Chat`. A new one comes on top and needs to be listed nowhere. `ModuleTests` fails when one uses what it shouldn't, or when a file is longer than 600 lines.
- **A class marked `[Part]` is found when the app starts.** There is one of it, and it names the parts it uses as parameters of its constructor. Two can't need each other: let the lower one offer a hook.
- **A module takes part through hooks**, not by being named in another: `ICommands` for its slash commands, `IBriefs` for its section of what the agent is told, `IKnowsTasks` for how a task is doing, `IFollowsTasks` for what a run, a recording or a rejection leads to, `IFollowsProjects` and `IFollowsUser`, and `INames` for names typed in the trees. A card in the chat or a button for a task is a component: `layout.json` says where it shows. `Order` says who comes first where that matters.
- **A method of a hook with another signature is never called**, and nothing says so, since the methods have a body of their own. Test that it is.
- **A task changes its own state** (`WorkTask.Complete`, `Reject`, `Reopen` and the others in `Workspace.cs`). Tell it what happened, rather than setting its fields from outside.
- **Don't add an interface for one class**, nor a container. What gets a project of its own is a component.

## Components

Every blade is made of components, so that each can be built, left out or fail on its own. `src/spaice.dev.App` is the core: the data, the engine, the commands and the window they show in. It has no pages but the window's (`MainPage.razor`) and the shared ones in `Frame` (`ModuleTests`).

| Folder in `src/Components` | Components |
|---|---|
| `Chat` | `Blade`, `Path` (where the chat is), `Running` (a `!` command), and the chat itself: `Box` with `Conversation`, `Jobs` (work elsewhere) and `Prompt`. The box shows in the Chat blade and under the tasks |
| `Projects` | `Blade`, `Menu`, `List`, `Dialog`, `Plan` (to propose features from a question) |
| `Features` | `Blade`, `Menu`, `Tree`, `Footer`, `Role` (a dialog) |
| `Tasks` | `Blade`, `Menu`, `Tree`, `Chat` (the heading over the chat box), the cards `Working`, `Plan`, `HandOver` and `Strays`, and `Work` (the drawer with all work) |
| `Changes` | `Blade`, `Menu`, `Files`, and for the picked file `History`, `Diff` and `Notes` (why it changed, and what it is for) |
| `Checks`, `Shipping` | `Test` and `Push`, buttons for a task; `Share`, a button for its chat; `Task` and `Feature`, the cards about tests |

- **A component is a project** with one page that inherits `SpaiceComponent`. `spaice.dev.Features.Menu.csproj` is `Features.Menu` in `src/Components/layout.json`. Its project file is one line; the rest is in `src/Components/Directory.Build.props`. A new one is a folder there, a line in `layout.json` and one in `spaice.dev.slnx`.
- **`layout.json` says what shows where.** A component can have places of its own (`ComponentPlace` with `Of="Places"`); the others are the window's: one for each blade, `cards` (at the end of every chat), `drawer` and `dialogs`. One that shows in two places and differs between them is told so there, as `"with": { "only": "task" }`, and reads it from `With`.
- **It refers only to the core.** One that refers to another component isn't built. It may use the logic of the module its folder is named after and of those below it (`ModuleTests`).
- **Components tell each other something only with a message** (`Frame/Messages.cs`), named `blade.component.thing.action`: `feature.menu.subfeature.add` is sent by the menu and acted on by the tree, which knows what is picked. Whoever acts on it listens for it with `On`. One that only holds others, such as the blade, doesn't pass it on or know of it. The names are constants, in a list for each blade (`Features/FeatureMessages.cs`), and a test sees that something acts on each.
- **A message a command sends** has `command` as its second word: `project.command.settings.edit`. When no component acts on a message, the user is told, so a command or button that only opens something needs no check of its own.
- **A message is for what another component does.** What the core does is asked of the core, with a slash command (`CommandList.Click`) or its class, and what everyone needs to know, such as the picked feature, is in `AppData`, not in a message: a component that comes later couldn't have heard it.
- **Nothing in the core names a component**, and none may count on another being there. `MissingComponentTests` takes out each in turn and uses the rest of the window. It finds a new one by itself; one that acts on messages goes in its list `Asked`. Commands stay in the core, so that they work without the blade.
- **An error in a component stays there** (`Frame/ComponentBox.razor`): it says that it stopped, with Try again. That holds for drawing, clicks and messages, but not for what a component posts to the dispatcher or runs in the background, so catch what can go wrong there.
- **Don't make them too small.** Two that always change together are one.

## Rules of the product

These are about the app and the projects people make with it, not about this repository. Keep to them unless the user decides otherwise.

- **ChangeGraph is the source of truth** for features, recordings, tasks, replies and file descriptions. The app's own file holds only what ChangeGraph has no place for.
- **A top-level feature branches off `main` as the project started (`r0`)**, whatever has been released since. When `main` has moved on by commits of its own and no feature has work yet, the user can have them start from there: a tag `r1`, `r2`… on that commit (`Solution.Start.cs`). Ask `StartName` or `StartCommit`, never for `r0` by name. A sub-feature branches off its parent. A feature's branch holds only its own work.
- **`main` holds only releases.** A release holds the ticked features and what they build on, and nothing from earlier releases unless the user picks one to build on.
- **`main` takes questions, not work.** The agent only reads there. A question is kept as a task on `main`, and records nothing.
- **Which files belong to a feature is a label** (`Project.Files`, `FileOwners`). It tells the agent and the user where to look, and gives the links between features that are shown. It never changes a branch, and those links never bring a feature along in a release.
- **A feature that is made stays under its parent.** Dragging changes only the order shown. Before it is made, it can go anywhere.
- **Each task works in a folder of its own** (`TaskFolder`), so tasks run side by side. Only between a task and those above or below it does one at a time work or have edits not recorded yet (`BusyInChain`). So a sub-task can't be added or reopened while a task above it has them. A task begun before there were such folders (`Own` is false) goes on in the solution folder.
- **Never open a task's folder with ChangeGraph's `Repository`**: it would take the folder's commit for the project's. Record from it through the project's `Solution` (`RecordFrom`).
- **A rejected task is closed, and none of its edits are recorded** (`Tasks/Rejecting.cs`). ChangeGraph is told of it (`Note.RejectedIn`), so that others have it as a log; the reason isn't, since it is the user's own words. It is `Done` as well as `Rejected`, so that nothing waits for it: check `Rejected` before you take `Done` for "it is in the feature". Its edits are kept as `KeptEdits`, beside the app's data, and are never among those not recorded yet (`PendingOf`); `EditsOf` has both, to show. What waits for a task has to be let go of when it is rejected (`LetGo`), just as when it is deleted. An agent sees nothing of a rejection by itself: `RejectedFor` keeps the reason for the brief and the prompts of the plan's other parts, and for the first prompt after the task is taken up again (`WithRejection`), when it is cleared. Never tell an agent of a rejected part as work that is there or that others build.
- **When tasks clash, the user sees the result before it is recorded.** The task's agent puts both versions together in its folder, and the task stays open.
- **An agent only edits; spaice builds and tests, and only when the user asks** (`Checks/TaskChecks.cs`). Nothing is built or tested by itself: not when an agent has finished, not when a task is recorded, and not when a fix is done. A task is tested in the feature's folder for checks and never in its own, where what a build leaves would be taken for the task's work. The commands come from `Tasks/BuildsWith.cs`, which also takes them off the agent's list. `Projects/FoundCommands.cs` suggests them from the project's files; it only names commands and never runs one. An agent is asked to fix what fails only when the user says so. While its tests run a task counts as running (`Activity.IsRunning`), so it can be stopped and nothing changes its files; `Activity.IsTesting` tells the two apart, for what the user reads.
- **A check never undoes or holds up a recording** (`Checks/FeatureChecks.cs`). It runs in the background, in a folder of its own, on what is recorded only, and one at a time. Its commands come only from the user's settings on this computer, never from an agent or from what the repository says to run: spaice only suggests the usual ones for the kinds of project it finds there. Building the ticked features together (`Shipping/Together.cs`) goes through the same queue under the same rules; its result counts only for exactly what was built, and it never stops a release, except one that is to put what the build makes into a folder. When they fail together, an agent asked to fix it (`Shipping/TogetherFix.cs`) first only reads, and says which feature should change. Once the user agrees, it is fixed by ordinary tasks in the features themselves, never in the combined folder.
- **A release's folder never replaces anything** (`Shipping/ReleaseFolders.cs`). Each release gets a new folder, outside the project's, and only where nothing is yet.
- **A change is recorded in the feature its code belongs to** (`Tasks/HandOvers.cs`). An agent that needs one elsewhere asks for it, and it becomes a task there (`AskedBy`, and `Handing` on the task that asked). An agent at work is never interrupted for it, edits that aren't recorded are never gone ahead beside without the user's word, and nothing that waited starts by itself after a restart. Every way a run or a recording can end has to let the asker go on (`Completed`) or say that it needs the user (`Stuck`).
- **A plan's part begins when all it needs is done** (`Tasks/Plans.cs`): `Needs` says what that is, and counts only parts before it in the plan's order, so that two that use each other can't both wait. Several parts can be in hand at once (`Activity.IsInHand`), so never go by "the next part". Every way a part can end has to let the plan look again (`LookAgain`, `Settled`), and one that is left off (`LeftOff`) must stay usable while the others are built.
- **A feature's agent is a role, not a running agent** (`Agents/Roles.cs`). For who works in a feature, use `AgentOf(project, feature)` and `SetupOf`, not the project's own settings.
- **Nothing goes to GitHub on its own**, and nothing there is replaced without asking. A release there is never replaced, asked or not (`PublishRelease`). What others sent is got without asking (`Shipping/Teammates.cs`), but that only reads, stays silent when it fails, and never mixes two versions of the same place without the user's word.
- **Final replies and file descriptions go along with every push, and so do the names of tasks that recorded something or were rejected.** Questions and other tasks stay here (`NoteTable.Held`), and so do chats, unless the user shares one. Never send a prompt or a chat along without that.
- **A task's title isn't always its name.** Until its agent or the user has named it (`WorkTask.Unnamed`, `Tasks/TaskNames.cs`), it is the first line of the prompt. Whatever can leave this computer, commit messages too, takes `PublicName`. Name a task with `Call`.
- **Everything the user can click has a slash command.**
- **Everything in the chat belongs to a place:** a project, a feature or a task (`Chat/Conversation.cs`). A command that acts on "this feature" uses `Here`, not `U.Node`: the open task can be in a feature below the one picked in the tree. What takes the user elsewhere calls `Arrived`. Work that can go on while they are elsewhere is a job (`Tasks/JobList.cs`): `JobStarts` when it begins, and `JobEnds` on every way it can end. The list of all work (`Tasks/AllWork.cs`) is worked out anew each time from how the tasks are, so a new way to be busy, to wait or to need the user is told by `StatesOf` (`IKnowsTasks`), which the chat and the tree of tasks show too.
- **That two tasks change the same places is a warning** (`Changes/Overlaps.cs`): it stops and holds up nobody. While an agent works, its folder is read with `TaskFolder.Peek`, which keeps nothing and changes nothing there.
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
- Its sections have no screenshots but pieces of the app that work (`site/play.js`), one for each section, by the section's id. They are written for the page, so keep them in step by hand: when the app behaves or says something differently, change it there too. They share one made-up project, a bakery's website. Every click runs a command of the app's, which the page's prompt takes as well while that section is on screen. Their class names must not be ones that `index.html` styles by themselves (such as `.out`), or a piece gets those styles too.
- The prompt at the bottom takes a few commands, listed in `commands` in `index.html`. One that has a name of the app's does what it does there. A new section goes into `places` beside it, for `/ls`, `/cd` and the path in the top bar.
- The window in the banner is not a screenshot but HTML made to match the app (`.app` in `index.html`), so that dragging the line over it can fold the blades. When the app's look changes, change it there too, and compare it with a screenshot of the app at 1700 by 1000, in light and in dark.
- Look at it on a wide and a phone-sized window, in light and in dark, and try the pieces, before committing.
