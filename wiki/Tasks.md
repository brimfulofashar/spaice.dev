# Tasks

[Guide](README.md) › Tasks

A task is one piece of work in a feature. It holds what you asked, what the agent answered and what changed.

## Start a task

1. Click a feature.
2. Make sure no task is picked: press **Task**, or type `/new`.
3. Type what you want and press **Enter**. `Shift+Enter` makes a new line.

The first line becomes the task's title. The agent already knows what the feature is for, what earlier tasks did in it and what its files are for, so you don't have to explain that again.

If the work belongs in more than one feature, you get [a plan](Plans.md) to look at first.

## Keep going

While the task is picked, everything you type goes to it, and the agent remembers what was said before. To go back to an earlier task, click it, or type `/ls` and then `/task 2`. To leave the task and see the whole feature's work in the chat, type `/cd ..`

**To stop the agent,** press `Esc` in the chat, press **Stop**, or type `/stop`. What it had already changed stays in the folder.

## Finish a task

Click the box in front of it, press `Space`, or type `/done`. This:

- records the changes in the feature, with the task's title and the agent's last reply as the reason,
- has the agent write what each new file is for, and update that for files that now do something else.

It doesn't send anything to GitHub.

**Need to change something after all?** Click the box again or type `/reopen`, then carry on. When you finish it a second time, that becomes a second recording.

## One task at a time

Only one task in a project can have edits that aren't recorded yet, and one agent works in a project at a time. If you send a prompt to another task, spaice tells you which one is in the way. Then either:

- **finish it**, with `/done`, or
- **throw its edits away**, with **Discard edits** in the Changes blade or `/discard`. The files go back to how they were. This can't be undone.

If you changed files yourself, those changes are recorded with the task you're working on.

## Split a task up

Press **Sub-task** or type `/task sub Make it gold`. A sub-task has its own chat and records its own changes. A task can't be finished while one of its sub-tasks is open.

**Split a task up before the agent starts on it.** While a task has edits that aren't recorded yet, you can't add a sub-task to it or reopen one. The bar at the top says so, and **Mark it as done** there records the edits. After that you can add sub-tasks, also to the finished task.

**Finish the sub-tasks before you go back to the main task.** If you prompt the main task while some are open, they have to wait for it, and it can't be finished until each of them is marked as done. You can do that even if nothing has happened in them yet, and reopen them once the main task is done.

## Rename or delete a task

| To | Do this | Or type |
|---|---|---|
| Rename it | **Rename** or `F2` | `/task rename Add a gold banner` |
| Delete it | **Delete** or `Delete` | `/task delete` |

Deleting a task takes it and its sub-tasks off the list. What they recorded stays in the feature. Edits that weren't recorded yet are thrown away.

## What the notes under a task mean

| Note | Meaning |
|---|---|
| edits not recorded yet | This is the task with unfinished edits |
| not pushed | It's recorded here, but not on GitHub yet |
| 2 recordings | It was reopened and finished again |
| 1/3 sub-tasks done | Two sub-tasks are still open |
| plan to review | It waits for your answer to [its plan](Plans.md) |
| waits for its turn in the plan | It is part of a plan, and starts by itself |
| part of "…" | It was made by the plan of that task |
