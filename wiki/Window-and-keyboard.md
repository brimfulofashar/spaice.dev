# The window and the keyboard

[Guide](README.md) › The window and the keyboard

## The blades

| Blade | What it's for |
|---|---|
| **Chat** | Talking to the agent and typing commands. It stays on the left |
| **Projects** | Your projects |
| **Features** | The picked project's features, with the boxes you tick to ship them |
| **Tasks** | The picked feature's tasks, with the picked task's chat underneath |
| **Changes** | What the picked task changed or, with no task picked, the feature's files |

They work from left to right: pick a project to see its features, a feature to see its tasks, and a task to see its changes. The path at the top of the window shows where you are. Click a part of it to go there.

## What the chat shows

The chat is always somewhere: in a project, a feature or a task. The path in its heading and the start of the chat box say where. What you type is about that place.

| Where you are | What you see |
|---|---|
| In a task | Everything you and the agent said, and each step the agent took |
| In a feature | Its tasks, in the order they were worked on, with your prompts and the agent's answers. Tasks in its sub-features take one line each |
| In `main` | Your questions with their answers, and one line for each task in the project |

- **Go into a task or a feature** by clicking its name in the chat.
- **Go back up** by clicking a part of the path in the heading, or with `/cd ..`
- **Go to the task it was made for** by clicking **part of "…"** or **asked for by "…"** in the heading.
- **See older work** with the button at the top, or `/more`. A feature starts with its latest work.

Commands stay where you typed them, so another feature's chat doesn't show them. If you leave something half typed, it waits for you there. The chat under the tasks only ever shows the picked task.

### Work going on elsewhere

You don't have to wait for the agent. Go somewhere else, [start another task](Tasks.md#several-tasks-at-once) if you like, and a line above the chat box tells you how it's getting on:

```text
[1] working: Add a banner in /Banner
```

A prompt that has to wait for another agent says `waiting for its turn`, and a task that needs another feature says `waiting for a change in /Prices`, or `needs an answer about /Prices` when you have to choose. When it's done, the line says so: `finished`, `answered`, `recorded`, `plan to review` or `problem`.

- **Go there** by clicking the line, or with `/jobs 1`. Once you've been there, the line goes away.
- **See them all** with `/jobs`, if there are several.
- **Drop the ones that ended** with **×**, or `/jobs clear`.

### See all work at once

The top right of the window counts the work in all your projects, for example `2 working · 1 waiting · 1 for you`. Click it to open the list, or type `/jobs open`. It lies over your blades without moving them:

![The list of all work at the right, over the blades, and the same icons beside the features](../images/work-list.png)

- **At work** is what agents are doing now.
- **Waiting** says what each task waits for: its turn, a change in another feature, or the parts of its plan.
- **For you** is what needs you: a plan to review, a question, a problem, or edits you haven't recorded.
- **Ended** is what finished while you were somewhere else.

Click a task to go there. **Stop** stops it, and **Open folder** opens its copy of the files. A line in red says that another task [changes the same places in a file](Tasks.md#when-two-tasks-change-the-same-thing).

The list closes when you go to a task, or with `Esc`, **×** or `/jobs close`. Until then, you can use everything beside it.

The same icons stand beside each feature with work in it, so you can see where something is going on without opening the list. Point at one to see which tasks it's about. A folded feature shows the icons of the features under it.

## Make room

- **Resize a blade** by dragging its right edge.
- **Fold a blade** to a narrow strip with the button at its top right. The button on the strip opens it again.
- **Give the chat the whole window** with the button in its heading, or `/chat full`. `/chat partial` puts it back.
- **Fold the chat under the tasks** with the button in its heading, to see more tasks.

spaice remembers all of this for the next time, along with what you had open.

## Light or dark

spaice starts in the colours your system uses, light or dark.

- **Switch** with the moon or sun at the top right of the window, or `/theme dark` and `/theme light`. spaice remembers your choice.
- **Follow your system again** with `/theme system`.

## Shortcuts

| Keys | What they do |
|---|---|
| `Alt+1` | Go to the chat |
| `Alt+2` to `Alt+5` | Go to Projects, Features, Tasks or Changes |
| `Esc` | In the chat box: stop the agent. In a dialog: cancel. Otherwise: close the list of all work |

**In the chat box**

| Keys | What they do |
|---|---|
| `Enter` | Send |
| `Shift+Enter` | New line |
| `Tab` | Complete |
| `↑` `↓` | Choose from the list, or go through what you typed before |
| `Ctrl+R` | Search what you typed before |

**In the features and tasks**

| Keys | What they do |
|---|---|
| Arrow keys | Move, open and close |
| `Alt` with `↑` `↓` | Move the feature up or down. Among proposed features, `Alt` with `→` `←` moves it into the one above, or out again |
| `F2` | Rename |
| `Delete` | Delete, after asking |
| `Space` | Mark the picked task as done or not done |

**On the edge of a blade or the ends of the Period slider**

| Keys | What they do |
|---|---|
| `←` `→` | Move it a little |
| `Shift` with `←` `→` | Move a blade's edge faster |
| `Page Up`, `Page Down`, `Home`, `End` | Move the slider faster, or to its ends |

## Signs you'll see

| Sign | Meaning |
|---|---|
| `[ ]` `[✔]` `[×]` | On a task: open, done, [rejected](Tasks.md#turn-a-task-down) |
| `[ ]` `[x]` | On a feature: not ticked, ticked |
| `[~]` | Only part of what's under the feature is ticked, or it goes along with one that is |
| **in folder** | The feature whose files are in your project's folder now |
| **checking**, **to check**, **passes**, **fails** | How the feature's [check](Projects.md#have-every-feature-checked) goes. Without a mark, it wasn't checked as it is now |
| **A** **M** **D** | A new, changed or deleted file |
| ↗ ↙ ⇅ | [How features depend on each other](Features.md#see-what-uses-what) |
| A green or red bar at the top | Something worked, or didn't. Press **×** to hide it |
