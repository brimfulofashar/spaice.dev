# Plan

Before a new task begins, the agent plans where its work belongs among the features. Everything of that is in this folder. [The user guide](../../../../wiki/Plans.md) says how it is used.

## How it works

- **The agent only reads.** It goes by each feature's purpose and files. It reuses a feature that fits, an empty one especially, and checks names and purposes, so that a call to action isn't made again as a "Button". Something others could use goes in a feature of its own. It proposes new features only where none fits, and one named like a feature that is there is mapped onto that one. A part whose code is there already has no work: its feature is made, and nothing runs.
- **When it all fits the task's feature, the task just starts.** When it spreads, the plan shows in the chat, in build order and with when each part begins, with **Go ahead**, **All in <feature>** and **Cancel**. Each part's **Put it in** list moves it to any feature that is there, and the parts that used it follow.
- **Going ahead** makes the new features with their purposes, and a task for each part in its feature ("part of …"). The task itself comes last, and stays open.
- **A part starts once the parts it needs are recorded:** those in features its own uses, as the plan says or already, and those above it. Parts that don't need each other run at the same time, as far as agents may work at once. Each is recorded when the agent finishes it, and a feature that uses another is linked to it (`FeatureDepend`) before it starts.
- **Nothing is copied between features.** Each branch keeps only its own work, so one that uses another may not build on its own. The agent gets a separate copy of the solution with the used features in it, to read.
- **While the plan builds,** its tasks' done boxes are shut, and the task's chat says which parts are being built, with **Stop the plan** (`/stop` there), which stops them all. Each part shows under the task with what was asked, answered and recorded in it.
- **A part that fails, is stopped or is reopened** holds up the parts that need it, and the task itself. The others go on. The chat says so once, with **Open that task**. Marking that part as done records it, and the plan goes on by itself. One that was stopped before its agent began can go on later (**Continue the plan**, `/plan next`).

## What is here

| File | What it holds |
|---|---|
| `PlanData.cs` | What a task keeps of its plan: `t.Plan`, which waits for the user, and `t.Parts`, which was approved |
| `TaskPlans.cs` | What the agent is asked, and how its answer is read |
| `Planning.cs` | Before approval: asks the agent, and acts on the user's answer |
| `Plans.cs` | After approval: which part begins when |
| `PlanCommand.cs` | `/plan` |
| `TasksPlan.razor`, `PlanCard.razor`, `PlanStatusCard.razor` | What shows in the chat |
| `layout.json` | Where it shows |
| `tests` | Its tests, built with the others |

## What it stands on

Nothing outside this folder names it. It takes part through hooks (`src/spaice.dev.App/Base/Hooks.cs`):

- `IStartsTasks`: it has a say in a new task before its agent begins.
- `ISplitsWork`: other tasks do part of a task's work.
- `IFollowsTasks`: it goes on when a part is recorded, stopped or rejected.
- `IKnowsTasks`, `IBriefs` and `ICommands`: what the trees say of its tasks, what it tells the agent, and `/plan`.

It uses four features, named in its project file: `Tasks.Runs` to ask the agent and to begin its tasks, `Tasks.Recording` to record a part, `Tasks.Jobs` for what is going on, and `Changes.Folders` for the folders its tasks work in.

Shared with all features, and so in the core: that a task is part of another (`WorkTask.PartOf`) and that its prompt waits (`Queued`), which features use which (`FeatureMap`), and the looks of the cards (`Styles/Workspace.axaml`).

## Without it

A new task starts at once, in its own feature. The plans of earlier tasks stay saved with them and count again when this is back. Until then, a task whose plan waited for an answer takes no prompts: it can only be rejected or deleted.

See that the app still works without it:

```powershell
dotnet run tests/without.cs -- src/Components/Tasks/Plan
```

Build it alone:

```powershell
dotnet build src/Components/Tasks/Plan -c Release
```

Put the `spaice.dev.Tasks.Plan.dll` that makes in a folder `components` beside `spaice.dev.exe`, and it is used instead of the one inside the program from the next start on.
