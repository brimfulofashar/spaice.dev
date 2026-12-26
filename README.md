# AI Workspace

A desktop app for building solutions feature by feature with a coding agent: Claude Code, Codex or Antigravity. Each project is a solution folder holding a [ChangeGraph](https://github.com/brimfulofashar/ChangeGraph) repository; a task is a set of prompts to the agent within one feature, and marking it as done records the files it changed into that feature and pushes them to GitHub.

It started as the feature workspace prototype, rebuilt as an Avalonia desktop app. Its UI is written in Razor with [Blazonia](https://github.com/Blazonia/Blazonia), Markdown is shown with [MarkView.Avalonia](https://github.com/Kryptos-FR/MarkView.Avalonia), and diffs with [BlazorTextDiff](https://github.com/lzinga/BlazorTextDiff). Everything targets Avalonia 12.2.2, the newest release.

The window is a row of blades, each in the context of the one to its left:

Every blade folds to a narrow strip and opens again (its own button, `/fold` and `/unfold`, or going to it with Alt+1–5, a breadcrumb or `/peek`). The last open blade fills what the others leave of the window.

| Blade | Shows |
|---|---|
| Chat | The conversation with Claude Code and the prompt, pinned at the far left while the other blades scroll beside it. It has three sizes (`/chat strip`, `partial` or `full`): a strip, its own width beside the other blades, or across the window with Projects, Features, Tasks and Changes folded to strips. Leaving full width opens the blades that were open before |
| Projects | Solution folders. **New**, **Open**, **Clone** and **Settings** open a dialog over the window. **New** starts a project from scratch: its name and where to put it (beside the last project, else `source\repos` or Documents) make a new folder named after it, and it goes on to "Describe the project" below; the folder is made on Next (Claude Code plans in it) and taken away again on Back or Cancel while it's still empty. **Open** adds a folder on this computer; one with no ChangeGraph repository goes on to "Describe the project": describe it and Claude Code (reading the folder, changing nothing) proposes a tree of features under `main`, each with a one-line purpose, to review (untick what you don't want, go back, or ask again) before the repository and the ticked features are created; or create it without features. The purposes show as hints on the features and go into Claude Code's brief. **Clone** clones a shared one from GitHub into a new folder; **Settings** holds the name, the GitHub repository, the coding agent with its model and effort (see "Agents" below) and the commands it may run: popular ones (`dotnet build`, `npm test`, `git status`…) sit behind a "Popular commands ▾" button beside the label (it counts the ticked ones), which opens a flyout with a tree: a node per tool, ticked when all its commands are and half ticked when some are, with its commands under it, each with a hint on what allowing it means (tools with ticked commands open unfolded; Esc or a click elsewhere closes it), and the field below takes any others, one per line, suggesting known commands for the line being typed (arrow keys and Enter, or the mouse); **Remove** takes it off the list and leaves the folder alone |
| Features | The repository's features in a tree view: add a sub-feature under the picked one, rename, delete, fold. The root is ChangeGraph's `main` (it can't be renamed or deleted). Tick boxes choose features to publish or release: ticking a feature ticks every feature under it, and a feature is half ticked when only some of its features are ticked, or when the ticked ones use it (see below). Under the tree: how many are ticked and what they use, with Publish, Release… and Clear. Names follow ChangeGraph's rule (letters, digits, `-` `_` `.`, with `/` only between levels), checked as they are typed. "in folder" marks the feature the solution folder holds. ↗ ↙ ⇅ mark features whose changes depend on the picked one's, or the other way round, and features that took in another's recorded work (a pull, as a task's plan does): they use it, even when ChangeGraph can't follow the code (a web component used by its tag name). Below: the period filter, a histogram of each day's activity over a range slider |
| Tasks | The feature's tasks with their sub-tasks in a tree view (done, fold, rename, delete), and under them the same chat as the Chat blade's, with a prompt of its own; it folds down to its heading (`/fold task-chat`), to give the tasks the height. A prompt starts a task (its first line is the title) or adds to the picked one; What Claude Code says along the way and the tools it uses appear small as it works, its final reply as the answer, with Stop to end it. A done task's chat is locked until it is marked as not done |
| Changes / History | The files the task and its sub-tasks created (A), edited (M) or deleted (D), recorded or not yet; as a list, or as the solution in a tree view; **Discard edits** throws away edits not recorded yet (after asking). History: the picked file's edits not recorded yet, then one entry per recording that changed it (a task's, in any feature, or the original file), newest first, each compared with the file as the recording before it left it, with "Open task" for other tasks' |
| Context | Three cards that fold: "About this file" as of the picked version (see below), the diff (BlazorTextDiff: side by side or inline, changed words and characters highlighted; changes only or the whole file; compared with any version; the line counts in its heading (drawn by the `Expander.diff` style's template from a `DiffHeading` record), and the file, the version compared with and the view switches on one row), "Why it changed" (the task, Claude Code's final reply when it was recorded, and what the recording changed in the file: "Add method GoodbyeWorld") |

## How tasks, ChangeGraph and the agent fit together

- **What Claude Code knows.** Each prompt carries a brief, added to Claude Code's system prompt: the task's feature, the work already recorded in it and in the features it builds on (each task's title, final reply and files), and what the feature's files are for. So a new task starts from what earlier tasks did instead of exploring the solution again. The brief also asks for short replies.
- **About this file.** When a task is done, Claude Code (reading only, in a copy of the task's session, so it knows what it changed) describes each file the recording created, and each it changed whose purpose or behaviour changed; a file changed without doing anything new keeps its description. The descriptions are kept with the recording, so each version shows what the file was for then. Files that came with the folder are described the first time a task changes them.
- **Agents.** A project's settings choose its agent (Claude Code unless another is picked), the model and the effort; `/project agent`, `/project model` and `/project effort` do the same. "Its default" leaves the model or effort to the agent's own settings, and "Other…" takes any model name. Each agent's model and effort are kept when another is picked. New tasks use the project's agent; a task that has started keeps the one it began with, since no other can continue its session. Where this file says Claude Code, the project's agent does the same unless noted here:
  - **Codex** runs as `codex exec --json`, with the brief at the start of a session's first prompt. It never asks for approval, and its own sandbox limits it: commands can change files only in the solution's folder and can't use the network (so restoring packages may fail). Codex has no list of allowed commands for a run: it is told the project's list, but nothing enforces it.
  - **Antigravity** runs as `agy` with streaming JSON in and out, accepting edits, with a settings file made for the run that allows the project's commands and keeps the deny and ask rules of the user's own. On Windows an allowed command takes plain arguments only: nothing that could start a second command. It can't copy a session, so it describes a done task's files in a new one, without having seen the task's prompts.
  - Each has to be installed and signed in by the user: `codex` or `agy` on PATH, or where its installer puts it. 
  - **Slash commands.** Claude Code's go to it from the chat; it lists them itself. Antigravity doesn't, so its commands that are work for a task (`/goal`, `/boost`, `/compact`…) are suggested, and any other `/command` that spaice doesn't have is sent to it as well, since it may be a skill. Those that only work in its own screen (`/resume`, `/permissions`, `/usage`…) are answered with what to do instead, and `/plan` is spaice's. Codex has slash commands only in its interactive screen, so none are sent to it.
- **Prompts.** Claude Code's command-line program runs in the solution folder (`claude -p --output-format stream-json`), the prompt on standard input. Nobody can answer a permission question there, so it runs with `--permission-mode acceptEdits`: it may edit the solution's files and run the project's listed commands (each line, such as `dotnet build`, allows that command with any arguments); anything else is refused. Each task keeps its Claude Code session, so its next prompt (`--resume`) sees the earlier ones. The program is `claude` on PATH, else the newest copy the Claude desktop app keeps under `%LOCALAPPDATA%\Claude-Data`. That copy has to be signed in once for use outside the desktop app: run it in a terminal and type `/login`.
- **The folder follows the task.** The folder holds one feature at a time. A prompt switches it to the task's feature first, which needs it clean: only one task at a time may have edits not recorded yet. Another task's prompt is refused until those are recorded or discarded.
- **Done records.** Marking a task as done records its edits into its feature (`Record`, with the task's title as the intent). A task can't be done while one of its sub-tasks is open; a sub-task records on its own.
- **Pushing.** A task's Push button pushes to the project's GitHub repository (`Push`). ChangeGraph pushes the repository's data as a whole, so everything recorded so far goes with it; tasks with recordings not pushed yet say "not pushed".
- **Planning a new task.** Before anything is made, Claude Code (reading only) plans where a new task's work belongs among the features: each feature's purpose and the files it has, reusing one that fits (an empty one especially, and checking names and purposes so a call to action isn't made again as a "Button"), putting something others could use in its own feature, and proposing new features or sub-features only where none fits; a proposed new feature named like one that's there is mapped onto it. When it all fits the task's feature, the task just starts. When it spreads, the plan shows in the chat, in build order, with **Go ahead**, **All in <feature>** and **Cancel**; each part's **Put it in** drop-down moves it to any feature that's there (the parts that used it follow). Going ahead makes the new features (with their purposes) and a task for each part in its feature ("part of …"); they run in order, each recorded (marked done) when Claude Code finishes it, and a feature that uses another first takes in its recorded work (a ChangeGraph pull), so it builds on it and depends on it. The task itself comes last and stays open. While the plan builds, its tasks' done boxes are shut and the task's chat shows which part is being built. A part that fails, is stopped or is reopened holds the plan up: the chat says so once, with **Open that task**; marking that part as done records it and the plan goes on by itself.
- **Files and features.** Claude Code is told that feature names aren't folder names: files go where the solution's own layout puts them.
- **Recorded outside the app.** Recordings in the repository that no task here made (with the `cg` command line, or on another computer and pulled) become done tasks when the app opens, in the feature they were recorded in, titled with their intent: their files show in Changes and History like any other. Each is taken in once, so deleting its task keeps it out.
- **Deleting a feature.** ChangeGraph refuses to drop work that would be left in no release and no other feature; the confirmation names those recordings, and Delete goes ahead (ChangeGraph keeps the data; `cg op undo` brings the feature back).
- **What a feature uses.** The features its changes build on (a change that edits a method another feature added), its parent (a sub-feature builds on it), and what those use in turn, all the way down.
- **Publishing.** Publish sends the ticked features and the features they use to GitHub, each as its own branch `cg/<feature path>/_` (`FeaturePublish` with `ownWork`), after asking. A branch holds only its feature's own work: the original code, with the latest version of each file the feature's own recordings touch. What it pulled in from the features it uses, and its parents' work, is on their branches, and the commit message counts only its own recordings. Nothing is published on its own any more.
- **Releasing.** Release… asks for a name (a valid git tag, not used yet), then creates a release of the ticked features and those they use on the project's original code, `r0` (`ReleaseCreate` with that as its base), and nothing from earlier releases, so a feature that shipped before is left out by not ticking it and, with a GitHub repository, publishes it as a commit on `main` tagged with that name (`ReleasePublish`). ChangeGraph refuses when the features conflict; the app shows why and forces nothing. `main` only ever holds releases, so when it has commits that didn't come from ChangeGraph (`OutsideChangesException`), the app lists them and asks before publishing over them (`ReleasePublish` with `force`); until then the release stays in the folder. Binary files (images, fonts) are recorded whole and travel with their feature into releases like any other file; the Changes blade shows their size in place of a line diff. A project made before binary files were recorded adopts the ones in its folder once, as original files of `/main`, so no task claims them.
- **Reopening.** A done task marked as not done takes more prompts; completing it again adds a second recording.
- **The app's own data** (projects, tasks, prompts, descriptions) is kept in its data file, never in `.cg/`. The features and the file changes live in the repository.

Drag the handle on a blade's right edge to resize it (or focus it and press Left / Right; Shift for bigger steps). Widths, folded cards and the folded Projects blade are kept in the saved workspace. Every button has an icon (from Microsoft's [Fluent UI System Icons](https://github.com/microsoft/fluentui-system-icons), MIT, see `src/AIWorkspace.App/Assets/FluentIcons-LICENSE.txt`) and a hint; the few that show only an icon also have a name for screen readers.

Outside the period, tasks and messages are greyed out, and changes and versions are hidden with a count. Sending a prompt stretches the period to today. What goes wrong (a refused prompt, a push that failed) shows in a bar under the top bar, sometimes with something to do about it.

The three trees are Avalonia `TreeView`s fed hierarchical data, like a `TreeDataTemplate` in XAML. They keep their open and closed folders in the saved workspace, and work from the keyboard: arrows move and open or close, F2 renames the picked feature or task, Delete removes it (after asking), and Space ticks a task done. Double-clicking a row opens or closes it, as in any tree view; it no longer renames.

The period's range slider (`src/AIWorkspace.App/Controls/RangeSlider.cs`) has two thumbs that can't pass each other. Drag one, click the track to move the nearer one, or use the keyboard on a focused thumb: arrows move a day, Page Up / Page Down a tenth of the span, Home / End to the ends.

## Run

```powershell
dotnet run --project src/AIWorkspace.App
```

The workspace is saved to `%LOCALAPPDATA%\AIWorkspace\workspace.json`, or to the file named by the `AIWORKSPACE_DATA` environment variable. It starts empty: open a solution folder or clone one. The prototype's data (simulated changes) is not read; it is copied to `workspace.v1.json` beside the file before the first save.

## Publish

```powershell
dotnet publish src/AIWorkspace.App -c Release -o dist
```

This makes one `AIWorkspace.exe` (about 104 MB) that runs without .NET installed: it holds the .NET runtime and Avalonia's native Skia and HarfBuzz libraries. Only `Assets\FluentIcons-LICENSE.txt`, the icon font's licence, is beside it. It's for 64-bit Windows; add `-r win-arm64` for ARM. Without `-o` it goes to `src\AIWorkspace.App\bin\Release\net10.0\win-x64\publish`. The project file sets this up for publishing only, since the tests reference the app, and drops the debug symbols SkiaSharp and HarfBuzzSharp ship (`DropPackagePdbs`).

## Test

```powershell
dotnet test --project tests/AIWorkspace.App.Tests
```

The tests open the real window headless, drawn by Skia, and drive it on a small web site in a temporary folder with a real ChangeGraph repository, with a stand-in for Claude Code that edits the files: opening a folder in the dialog (and creating its repository, with `main` as the root), planning a new project's features from its description, command tick boxes and suggestions, feature names, ticking features (and what they use), the brief, prompts (Enter and Shift+Enter), recording on done, the one-task-at-a-time rule, sub-tasks, reopening, pushing a task, publishing and releasing to a local bare git repository, History per recording and "Open task", "About this file" written on done and kept when nothing changed, renaming and deleting, the tree views, the range slider, the diff, and saving. Set `SCREENSHOT_DIR` to a folder to get a PNG of each state.

The Codex and Antigravity adapters are tested on their command lines, settings and documented output, not on the real programs. One test runs the real Claude Code (it creates a file in a temporary folder, then is refused a command that isn't allowed). It is skipped unless `CLAUDE_LIVE=1` is set, since it uses the account.

The clones have tests of their own for what was added to them:

```powershell
dotnet test --project external/Blazonia/tests/Blazonia.Tests
```

```powershell
dotnet test external/BlazorTextDiff/tests/BlazorTextDiff.Blazonia.Tests
```

## Layout

| Path | Holds |
|---|---|
| `src/AIWorkspace.App/Model` | The app's own data: projects, tasks with their prompts and recordings, file descriptions, where the user left off |
| `src/AIWorkspace.App/Services` | `Solution`: one project's ChangeGraph repository, with what the blades read cached. `Agents`: the coding agents and `CliAgent`, which runs one's command-line program; `ClaudeCode`, `Codex` and `Antigravity`: the adapter for each. `WorkspaceStore`: queries, views, period filter, actions, the task workflow (`.Agent.cs`), saving |
| `src/AIWorkspace.App/Pages` | The Razor components: one per blade, plus the frame, inline name box, timeline and badge. `TreeItems.cs` holds the trees' items |
| `src/AIWorkspace.App/Controls` | `RangeSlider`, `BladeGrip` (a blade's resize handle) and `BladeRow` (blades side by side, one of them filling the width), Avalonia controls; their Blazonia components are generated into `src/AIWorkspace.App/generated` |
| `src/AIWorkspace.App/Styles/Workspace.axaml` | The style classes the pages use; the colours (light and dark) are in `App.axaml` |
| `external/ChangeGraph` | ChangeGraph's source (one change, below); the app uses `ChangeGraph.Core` as a library |
| `external/Blazonia` | Clone of Blazonia, upgraded to Avalonia 12.2.2, with hierarchical data for `TreeView` |
| `external/MarkView.Avalonia` | Clone of MarkView.Avalonia, upgraded to Avalonia 12.2.2, with a new `MarkView.Avalonia.Blazonia` package |
| `external/BlazorTextDiff` | Clone of BlazorTextDiff, with a new `BlazorTextDiff.Blazonia` package |
| `external/global.json`, `external/Directory.Packages.props` | Keep the workspace's own settings out of the clones: BlazorTextDiff has neither file, so without these it would pick up the workspace's |

The app references ChangeGraph, Blazonia, MarkView and BlazorTextDiff as projects, because none of them (or of these changes) is on NuGet. ChangeGraph talks to GitHub through the git command line, so pushing needs git and the user's own git credentials.

## What changed in the clones

**Blazonia** (`external/Blazonia`, from `main` at c1830349):
- `Directory.Packages.props`: Avalonia 12.1.4 → 12.2.2, and Semi.Avalonia 12.1.0.1 → 12.2.0 for the samples.
- `src/Blazonia/generated`: regenerated with Blazonia's own generator against 12.2.2. It adds `FlexPanel`, `InputPaneAwareDecorator` and new 12.2 properties, and updates 16 components. No hand-written code needed changing.
- New `src/Blazonia/Components/TreeView.cs`: `TreeView<T>` takes hierarchical data, as Avalonia's `TreeDataTemplate` does in XAML. `ItemChildren` gives an item's children and turns `ItemTemplate` into a tree template used at every level; `IsItemExpanded` says which nodes are open and is applied when a node is created and after every render; `OnItemExpandedChanged` reports the user opening or closing one.
- Fixed: replacing the element in a content property (for example a `ScrollViewer`'s content switching from a `StackPanel` to a `Grid`) threw `ArgumentOutOfRangeException` from the text-span bookkeeping, which treated the removed element as text (`Core/TextSpanContainer.cs`, `Components/Internal/ContentPropertyComponent.cs`).
- New `src/Blazonia/Components/AttachedPropertyAliases.cs`: Razor can write `ToolTip.Tip="..."` and `AutomationProperties.Name="..."`, as XAML does. The generator registered the tooltip only as `ToolTip.ChildContent`, and not `AutomationProperties` at all.
- Fixed: `Expander`'s `IsExpandedChanged` reported expanding but never collapsing, because the generator ties IsExpanded to the Expanded event alone (`Components/Expander.cs`).
- New `tests/Blazonia.Tests` (6 headless tests: the tree template at every level, expansion both ways, the user's toggles, the content-property fix, the two attribute aliases, and the Expander fix; the two fixes' tests fail without them). It is in `Blazonia.sln`; `global.json` now selects the Microsoft Testing Platform runner, and `Directory.Packages.props` has the test packages (`Microsoft.NET.Test.Sdk` 17.9.0 → 18.12.0).
- The library, the generator, HelloWorld, and the desktop and browser demos build.

**MarkView.Avalonia** (`external/MarkView.Avalonia`, from `main` at 6ccf784):
- `Directory.Packages.props`: Avalonia 12.2.1 → 12.2.2, with the NuGet lock files regenerated. All 3,986 existing tests pass.
- New `src/MarkView.Avalonia.Blazonia`: a `<MarkdownViewer>` Blazonia component (namespace `Blazonia.Components.MarkView`), generated by Blazonia's generator from a `[GenerateComponent(typeof(MarkdownViewer))]` attribute. Every property and event of the viewer is a parameter. It builds against the Blazonia clone next to it (`-p:BlazoniaProject=` to point elsewhere).
- New `tests/MarkView.Avalonia.Blazonia.Tests`: the component creates the viewer, updates it, and passes its events on (3 tests). Both new projects are in the solution, and the package is listed in `docs/packages.md`.
- `global.json`: the SDK pin is lowered from 10.0.405 to 10.0.100 (still `latestFeature`), only because this machine has SDK 10.0.301. Because of the older SDK, the lock files also record `Microsoft.NET.ILLink.Tasks` 10.0.9 instead of 10.0.16. Revert both before sending the upgrade upstream.

**BlazorTextDiff** (`external/BlazorTextDiff`, from `main` at 053f0ae):
- The comparison, the folding of unchanged lines and the word and character highlighting moved out of `TextDiff.razor` and `TextDiffLine.razor` into `DiffComputation.cs` and `LineHighlighter.cs`, unchanged, so another renderer can share them. All 111 existing tests pass.
- New `src/BlazorTextDiff.Blazonia`: `TextDiff`, `TextDiffRow` and `TextDiffLine` drawn with Avalonia controls, compiling BlazorTextDiff's own diff files. `TextDiff` has the same parameters as the web one (`OldText`, `NewText`, `IgnoreCase`, `IgnoreWhiteSpace`, `HideUnchangedLines`, `ContextLines`, `WrapLines`, `Virtualize`, `CollapseContent`, `MaxHeight`, `DeferDiff`, `Header`), with `Classes` for `Class`, plus `View="DiffView.Inline"` for an inline view the web component doesn't have: one column, each change's removed lines (−) before its added ones (+), both line numbers, the same highlights. Without wrapping, each side scrolls sideways in its own pane and the other follows; with `Virtualize`, rows are items of a `ListBox` and the two sides scroll together. `Themes/TextDiffTheme.axaml` has BlazorDiff.css's colours, light and dark.
- New `tests/BlazorTextDiff.Blazonia.Tests` (7 headless tests). Neither new project is in `BlazorTextDiff.sln`: its CI builds the solution with .NET 9 and has no Blazonia, which the new projects need.

**ChangeGraph** (`external/ChangeGraph`, copied from `D:\Projects\ChangeGraph`):
- `src/ChangeGraph.Core/Remote/Git.cs`: git starts with `CreateNoWindow`. A push or fetch runs git a dozen or more times (asking the remote what it has, writing the data commit, pushing it); from a windowed app each run opened its own console window (a whole Windows Terminal window on Windows 11).
