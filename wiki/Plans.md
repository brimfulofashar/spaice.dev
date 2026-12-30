# Plans

[Guide](README.md) › Plans

Some requests belong in more than one feature. *Create a hero with an image, a title and a button* needs a hero, but the button is something other pages will want too. So before a new task changes anything, the agent checks where the work should go.

- **It all fits the feature you're in:** the task just starts. You won't notice the check, apart from a short wait.
- **It spreads:** the chat shows a plan. Nothing is made until you answer.

![A plan with three parts, each in its own feature, and the buttons Cancel, All in Hero and Go ahead](../images/task-plan.png)

## Read the plan

The parts are listed in the order they will be built. Each one says which feature it goes in, what will be done, and which other parts it uses. **new feature** marks a feature that doesn't exist yet, and **this task** is the one you started.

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

Each part becomes a task in its own feature. They run one after the other, and each is marked as done when the agent has finished it. The task you started comes last and stays open, so you can look at the result and carry on.

The chat of the task you started shows all the parts, with the agent's answer and what was recorded in each. Click a part to go to its own task.

You can go and do something else in the meantime. [A line above the chat box](Window-and-keyboard.md#work-going-on-elsewhere) says which part is being built.

You can't mark the plan's tasks as done or not done yourself while it builds.

## If it gets stuck

The plan waits when a part fails, when you stop it, or when you reopen it. The chat of your task says which part it is.

1. Press **Open that task**, or type `/plan open`.
2. Sort it out there, with another prompt if needed.
3. Mark that part as done. The plan carries on by itself.

If you see **Continue the plan**, press it or type `/plan next`.

Only new tasks get a plan. Later prompts in a task, and sub-tasks, don't.
