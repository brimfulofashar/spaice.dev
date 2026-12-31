# Plans

[Guide](README.md) › Plans

Some requests belong in more than one feature. *Create a hero with an image, a title and a button* needs a hero, but the button is something other pages will want too. So before a new task changes anything, the agent checks where the work should go.

- **It all fits the feature you're in:** the task just starts. You won't notice the check, apart from a short wait.
- **It spreads:** the chat shows a plan. Nothing is made until you answer.

![A plan with four parts, each in its own feature, and the buttons Cancel, All in Hero and Go ahead](../images/task-plan.png)

## Read the plan

The parts are listed in the order they will be built. Each one says which feature it goes in, what will be done, which other parts it uses, and when it begins. **new feature** marks a feature that doesn't exist yet, and **this task** is the one you started.

## Answer it

| You want | Press | Or type |
|---|---|---|
| To do it this way | **Go ahead** | `/plan go` |
| A part to go in another feature | Choose it under **Put it in** | `/plan move 2 /Components/Button` |
| Everything in the feature you're in | **All in …** | `/plan here` |
| To drop the task | **Cancel** | `/plan cancel` |

**Tip:** check the parts marked **new feature**. If you already have something that does the same job, move the part there.

A part without a description of work only makes the feature: what it's about is in your code already, so nobody is sent to build it again.

## While it builds

Each part becomes a task in its own feature, and is marked as done when the agent has finished it. The task you started comes last and stays open, so you can look at the result and carry on.

**Parts that don't need each other are built at the same time,** each by its own agent in its own copy of the files. A part that uses another one waits until that one is done, and then builds on it. In the picture above, the icon and the image begin right away, and the button follows as soon as the icon is there.

![Two parts being built at the same time: the chat lists them, and the icons beside the features show where the agents are](../images/plan-building.png)

[Three agents work at once](Tasks.md#several-tasks-at-once) unless you change that, and more parts than that wait for their turn. To build one part after the other, type `/jobs most 1`.

The chat of the task you started shows all the parts, with the agent's answer and what was recorded in each. Click a part to go to its own task. To get back, click **part of "…"** under the part in the task list, or in the chat's heading.

You can go and do something else in the meantime. [A line above the chat box](Window-and-keyboard.md#work-going-on-elsewhere) says which parts are being built.

**To stop all of it,** press **Stop the plan**, or type `/stop` in the task you started. What the agents already changed stays in the parts' own copies. You can also stop a single part, and the others go on.

**To leave a part out,** open its task and [reject it](Tasks.md#turn-a-task-down) once nothing is being built. Then press **Continue the plan**. The agents that go on are told that this part isn't there, and not to build it in another way. Say why when you reject it (`/reject We don't want to press people`): they are told that too.

You can't mark the plan's tasks as done or not done yourself while they are being built.

## If it gets stuck

When a part fails, when you stop it, or when you reopen it, the parts that need it wait, and so does your task. Parts that don't need it are still built. The chat of your task says which part it is.

1. Press **Open that task**, or type `/plan open`.
2. Sort it out there, with another prompt if needed.
3. Mark that part as done. The plan carries on by itself, even while other parts are still being built.

If you see **Continue the plan**, press it or type `/plan next`: there are parts that nobody has begun yet.

Only new tasks get a plan. Later prompts in a task, and sub-tasks, don't.
