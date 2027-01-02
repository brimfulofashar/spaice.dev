# Tasks

[Guide](README.md) › Tasks

A task is one piece of work in a feature. It holds what you asked, what the agent answered and what changed.

## Start a task

1. Click a feature.
2. Make sure no task is picked: press **Task**, or type `/new`.
3. Type what you want and press **Enter**. `Shift+Enter` makes a new line.

The first line is the task's title until the agent gives it a short name, such as *Add a gold banner*. To choose your own, [rename it](#rename-or-delete-a-task): the agent leaves that one alone.

The agent already knows what the feature is for, what earlier tasks did in it and what its files are for, so you don't have to explain that again.

If the work belongs in more than one feature, you get [a plan](Plans.md) to look at first.

## Keep going

While the task is picked, everything you type goes to it, and the agent remembers what was said before. To go back to an earlier task, click it, or type `/ls` and then `/task 2`. To leave the task and see the whole feature's work in the chat, type `/cd ..`

**To stop the agent,** press `Esc` in the chat, press **Stop**, or type `/stop`. What it had already changed stays in the task's folder. If several agents are at work and none of their tasks is open, stop one from [the list of all work](Window-and-keyboard.md#see-all-work-at-once), or all of them with `/stop all`.

## Test a task

When the agent has finished, press **Test** above the tasks, or type `/test`. spaice builds and tests what the task changed, with [your project's commands](Projects.md#choose-how-to-build-and-test). The chat shows which command is running and for how long, and you can look at the changes meanwhile. To stop it, press `Esc` or type `/stop`.

- **It passes:** the chat says so.
- **It fails:** the chat shows the end of what the command said. Press **Ask … to fix it**, or type `/test fix`, and the agent gets to read it. When it has finished, press **Test** again.

Testing is up to you. You can finish a task without it, or with tests that fail.

In a Node project, tests also show spaice what your functions are given, so it knows better which features use which. Only kinds of values are noted, such as "text" or "a `Bill`", and only on this computer.

## Finish a task

Click the box in front of it, press `Space`, or type `/done`. This:

- records the changes in the feature, with the task's title and the agent's last reply as the reason,
- has the agent write what each new file is for, and update that for files that now do something else.

It doesn't send anything to GitHub.

**Need to change something after all?** Click the box again or type `/reopen`, then carry on. When you finish it a second time, that becomes a second recording.

## Several tasks at once

You don't have to wait for the agent. Press **Task**, or go to another feature, and send the next prompt: both agents work side by side, even in the same feature.

Each task has its own copy of the files, away from your project's folder. You see its edits in spaice, and they reach your folder once the task is done, if your folder [shows that feature](Features.md#which-feature-is-in-my-folder).

![Tasks in one feature: three being worked on, one waiting for its turn, and one whose agent has put two versions together](../images/agents-together.png)

- **To see what an agent has changed so far,** click its task. The Changes blade lists the files while it works.
- **To try a task's edits before you finish it,** press **Open folder** in the Changes blade, or type `/folder open`.
- **To throw them away,** press **Discard edits** or type `/discard`. This can't be undone. To close the task but keep them to look at, [reject it](#turn-a-task-down).
- **To see what every agent is doing,** and what waits for what, click the count at the top right of the window. [More on the list](Window-and-keyboard.md#see-all-work-at-once).
- **Three agents work at once.** Further prompts wait for their turn. `/jobs most 5` changes the number. Every agent uses your account, so more of them use it up faster.
- **Closing spaice stops the agents.** What they changed stays with their tasks. Send a prompt to go on.
- **If the agent needs files that git ignores,** such as `.env` or `node_modules`, [tell the project so](Projects.md#get-each-tasks-folder-ready).

If you changed files in your project's folder yourself, the next task you start in that feature takes your changes along and records them with its own.

A task you started with an older version of spaice still works in your project's folder until you finish it.

### When an agent needs another feature

Say the agent working on the basket needs the prices rounded, and that code belongs to **Prices**. It doesn't change it on the side. It asks, and the change becomes a small task in **Prices**, recorded there. What happens next depends on **Prices**:

| In the other feature | What happens |
|---|---|
| Nobody is working there | The same agent makes the change itself, in a copy of that feature's files, then goes on with its own task |
| An agent is working there | The request waits until that agent has finished. The change is then made there, and the first agent goes on by itself |
| There are edits you haven't recorded, and nobody is working | You choose: **Go ahead** beside them, or **Wait** until you've marked that task as done |

![A task that needs a change in another feature, with the buttons Go ahead, Wait, Do it here and Leave it](../images/agents-handover.png)

You can also press **Do it here** to have the change made in the task's own feature, or **Leave it** and say yourself how to go on. The same answers work as commands: `/handover go`, `wait`, `here` and `drop`. `/handover` alone says what the task is waiting for.

The basket then uses **Prices**, so **Prices** comes along when you release it. You still mark the basket's own task as done yourself.

If agents keep asking for more, or two tasks would wait for each other, spaice stops and asks you.

### When a task changed another feature's files

An agent can forget to ask. If a task changed files that mainly [belong to another feature](Features.md#see-which-files-belong-to-a-feature), spaice tells you when you mark it as done, and records nothing yet:

- **Move to /Prices** records those edits in that feature, and the rest here. Or type `/done move`.
- **Record them here** keeps everything in this feature. Or type `/done here`.

### When two tasks change the same thing

Say one task made the banner blue and another made it red. The first one you finish is recorded. When you finish the second, spaice sees the clash and records nothing yet. That task's agent gets both versions and puts them together. Look at the result in **Changes**, ask for something else if you don't like it, then mark the task as done again.

You don't have to wait for that to find out. While the agents are still working, spaice compares their changes. When two tasks change the same lines, both chats say so, and the top of the window says **same places**. You can let both carry on, or stop one and discard its edits. If the tasks are in different features, settle it before you put both in a release.

Changes in different places of the same file are put together without asking. That doesn't prove they work together, so [check the feature](#check-a-feature) once both are done, or try the feature yourself.

### Check a feature

Two tasks can each be fine and still not work together. One renames something, say, while the other starts using it under its old name. To find out, pick the feature and press the **Check** button above the features, or type `/check`. It builds and tests everything recorded there. You can carry on meanwhile. The feature is marked **checking**, then **passes** or **fails**.

When it fails, the feature's chat gives you a choice:

- **Ask the agent to fix it,** with the button or `/check fix`. The last task you finished opens again, and its agent gets what the command said. Look at what it did, mark the task as done again, and check the feature once more.
- **Check again,** or type `/check`, if the cause was outside the code, such as a server that wasn't running.
- **Leave it for now.** Nothing is held up. The mark stays until you check the feature again.

A long check can be stopped with `/check stop`.

## Split a task up

Press **Sub-task** or type `/task sub Make it gold`. A sub-task has its own chat and records its own changes. A task can't be finished while one of its sub-tasks is open.

**Split a task up before the agent starts on it.** While a task has edits that aren't recorded yet, you can't add a sub-task to it or reopen one. The bar at the top says so, and **Mark it as done** there records the edits. After that you can add sub-tasks, also to the finished task.

**Finish the sub-tasks before you go back to the main task.** If you prompt the main task while some are open, they have to wait for it, and it can't be finished until each of them is marked as done. You can do that even if nothing has happened in them yet, and reopen them once the main task is done.

## Turn a task down

When you don't want what a task did, press **Reject** or type `/reject`. You can say why: `/reject Too loud for the shop`.

- **Nothing of it is recorded.** Your feature stays as it was.
- **The task stays in the list,** marked `[×]`. Click it to read its chat, and to see in **Changes** what it had changed.
- **Its open sub-tasks are rejected with it.** Those that are done stay done.
- **It goes on the project's log.** With the next push, [your teammates see](Working-with-others.md#what-others-can-see) that it was tried and turned down, and by whom. They don't see your reason, its chat or what it had changed.
- **Nothing waits for it any more.** If it was part of a [plan](Plans.md), press **Continue the plan** to go on without it.

Changed your mind? Click the task's box, or type `/reopen`. Its changes and its conversation come back, and you can go on where it stopped. With your next prompt the agent is told that you had turned the task down, and the reason if you gave one.

You can't reject a task that is done, since its changes are in the feature already. Start a new task to change them.

## Rename or delete a task

| To | Do this | Or type |
|---|---|---|
| Rename it | **Rename** or `F2` | `/task rename Add a gold banner` |
| Delete it | **Delete** or `Delete` | `/task delete` |

Deleting a task takes it and its sub-tasks off the list. What they recorded stays in the feature. Edits that weren't recorded yet are thrown away, and its chat is gone from spaice. To keep those, [reject the task](#turn-a-task-down) instead.

Renaming or deleting a task doesn't change what is on GitHub already: an old name stays in the history there.

## What the notes under a task mean

| Note | Meaning |
|---|---|
| edits not recorded yet | It has edits that aren't finished |
| its folder is being made | Its copy of the files is being made ready |
| waits for its turn | As many agents as may are at work. It starts by itself |
| rejected | You [turned it down](#turn-a-task-down). Nothing of it was recorded |
| not pushed | It's recorded here, but not on GitHub yet |
| 2 recordings | It was reopened and finished again |
| 1/3 sub-tasks done | Two sub-tasks are still open |
| plan to review | It waits for your answer to [its plan](Plans.md) |
| waits for its turn in the plan | It is part of a plan, and starts by itself |
| part of "…" | It was made by the plan of that task. Click it to go there |
| asked for by "…" | The agent at work on that task needed this change. Click it to go there |
