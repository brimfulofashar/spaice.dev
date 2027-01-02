# Getting started

[Guide](README.md) › Getting started

By the end of this page you'll have a project in spaice and one finished task in it.

## 1. What you need

- **A 64-bit Windows computer.** That is what the download is made for.
- **A coding agent, signed in.** Claude Code, Codex or Antigravity. spaice runs the agent's own program, so the work counts against your own account with it. Or, without any account, [a model on your own computer](Choosing-an-agent.md#use-a-model-on-your-own-computer).
- **A GitHub sign-in**, only if you want to push to GitHub. You can add that later.

### Sign in your agent

Install the agent, then run it once in a terminal and follow its steps.

| Agent | Run this once | Good to know |
|---|---|---|
| Claude Code | `claude` | If you have the Claude desktop app, spaice can use the copy that comes with it. It still has to be signed in once: run it in a terminal and type `/login` |
| Codex | `codex` | Support is new and hasn't been proven on real projects yet |
| Antigravity | `agy` | Support is new and hasn't been proven on real projects yet |

If you try Codex or Antigravity, start with something small. [Choosing an agent](Choosing-an-agent.md) explains how they differ.

## 2. Install spaice

1. [Download spaice.exe](https://github.com/brimfulofashar/spaice.dev/releases/latest/download/spaice.exe).
2. Put it in a folder of your choice and open it. There is no installer.

Windows may warn you the first time, because the program isn't signed. Choose **More info**, then **Run anyway**, if you got it from the link above.

![The window on first start: the chat, and empty blades for projects, features and tasks](images/first-window.png)

**To update later,** close spaice and replace the file with the new one. Your projects and tasks stay. When you update from v2.10.1 or earlier, the list of projects starts empty once: press **Open** and choose each project's folder again. What was recorded there is still in it, but tasks that were open are not carried over. Projects made with v1.4.0 or earlier are the exception: see [Troubleshooting](Troubleshooting.md#a-project-from-an-older-version).

## 3. Make a project

1. In the **Projects** blade, press **New**. To use code you already have, press **Open** instead.
2. For a new project, give it a name and choose where its folder goes. For existing code, choose the folder.
3. Pick your **Coding agent**.
4. Under **Popular commands**, tick the commands to use, such as `dotnet build` or `npm test`. spaice uses those to build and test when you ask it to, and the agent may run the others. You can change this at any time.
5. Press **Next** (or **Open**). For existing code, choose [how you want to work on it](Projects.md#choose-how-to-work-on-existing-code). If you're not sure, take **Feature branches for new work**: your code stays as it is, and you can change this later. With **Carry on as it is** there are no features, and you can start your first task right away.
6. Describe the project in a few sentences, then press **Suggest features**. The agent reads the folder, changes nothing, and proposes features.

   ![The proposed features, each with a tick box, one line on what it's for, its files and what it uses](../images/proposed-features.png)


7. Untick the ones you don't want, drag the others where they belong, then press **Create with … features**.

You'd rather start empty? Press **Create without features** and add your own later.

## 4. Finish your first task

1. In the **Features** blade, click a feature.
2. In the chat, type what you want, for example *Add a banner to the home page*, and press **Enter**.
3. The agent works, and what it's doing shows in the chat. If your request belongs in more than one feature, spaice first shows you [a plan](Plans.md).
4. When it has finished, look at the **Changes** blade: it lists the files, and shows what changed in the one you click.
5. Not right yet? Type what should be different. It goes to the same task.
6. Happy with it? Click the box in front of the task, or type `/done`. The change is now recorded in the feature, and the agent notes what each file is for.

That's the whole round. Next: [A day with spaice](A-day-with-spaice.md).
