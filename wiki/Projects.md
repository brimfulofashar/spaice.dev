# Projects

[Guide](README.md) › Projects

A project is a folder with your code. It needs a git repository of its own. If there is none, spaice makes one.

## Add a project

| You have | Press | Or type |
|---|---|---|
| Nothing yet | **New** | `/project new Bakery in D:\Projects` |
| Code on this computer | **Open** | `/project open D:\Projects\Bakery` |
| A project on GitHub | **Clone** | `/project clone https://github.com/owner/bakery.git D:\Projects\Bakery` |

- **New** makes a folder named after the project.
- **Open** starts from the code on the folder's `main` branch (or `master`). That code becomes `r0`, the starting point of all your features. If `main` moves on before you begin, they can [start from the newer code](#when-main-has-moved-on). The folder has to be the top folder of its repository, not one inside it.
- **Clone** needs a new or empty folder. If the project was made with spaice, its features and finished tasks come along.

## Get the first features

Whenever you add a project that has no features yet, you're asked to describe it.

1. Write a few sentences on what it is and what it should do, or name a file that says so, such as `README.md`.
2. Press **Suggest features**. spaice lists the files that are there, and the agent proposes features from that: each with one line on what it's for, how many files belong to it, and which features it uses.
3. Untick what you don't want. Unticking a feature also leaves out those under it.
4. Put the rest where it makes sense. Drag a feature onto another to put it inside, or between two to change the order. With the keyboard: `Alt` with the arrow keys.
5. Not what you had in mind? **Suggest again** asks for another proposal, and **Back** lets you change the description.
6. Press **Create with … features**. Nothing is made before that.

Take a moment for step 4: once a feature is made, it stays under its parent. You can still change its order.

Or press **Create without features** and [add them yourself](Features.md).

In the chat it goes like this:

```text
/project new Bakery in D:\Projects
/project describe An online bakery. Customers order bread and pay by card.
/project drop Admin
/project move Payment under Checkout
/project create
```

## Plan more features later

Click `main` and press **Plan features…**, or type `/project plan`. The agent looks at the project again and proposes what's missing. The features you have stay as they are and are marked **there already**. This also helps when you opened a project without describing it: the files that belong to each feature are filled in.

## Ask about the project

Click `main` and type a question in the chat, such as *How do orders reach the kitchen?* or *Which features are missing?* The agent reads the code and answers. It changes nothing. Your questions are listed in the Tasks blade, so you can go on with one later.

If an answer gives you ideas for features, press **Plan features…** under it. The agent goes on from that conversation.

## When main has moved on

Features start from `r0`, the code there was when you first opened the project. When `main` has newer commits and none of your features has work yet, spaice offers **Start from main** above the features (or type `/project start main`). All features then get the newer code, and the new starting point is called `r1`. The history of `main` stays as it is.

Once a feature has work, the starting point stays where it is. spaice tells you so when you click `main`.

## Change the settings

Pick the project, then press **Settings** or type `/project settings`.

| Setting | What it's for | Or type |
|---|---|---|
| Name | What the project is called in spaice. The folder keeps its name | `/project rename Bakery` |
| GitHub repository | Where your work is pushed and released to. Leave it empty to keep everything on your computer | `/project remote https://github.com/owner/bakery.git` |
| Coding agent, Model, Effort | Who does the work, and how hard it thinks. See [Choosing an agent](Choosing-an-agent.md) | `/project agent codex` |
| Commands the agent may run | One per line. See below | `/project allow npm test` |
| Copy into each task's folder | Files that git ignores and the agent needs, such as `.env`. See below | `/project copy .env` |
| Run in each new folder | Commands that get a new folder ready, such as `npm install` | `/project prepare npm install` |
| Check a feature after each task recorded in it | The build or test commands that have to pass. See below | `/project check npm test` |

## Decide what the agent may run

The agent may always change files in the project's folder. For anything it wants to *run*, such as a build or the tests, you decide.

1. Open the project's settings.
2. Press **Popular commands** and tick the ones you want. Point at one to see what allowing it means.
3. For any other command, type it in the box, one per line. spaice suggests known commands as you type.

![The list of popular commands, grouped by tool, with three of them ticked](../images/commands.png)

Each line allows that command with anything after it: `npm test` also allows `npm test -- --watch`. Be careful with broad ones such as `python`, `node` or `npx`, since they can run any code.

How firmly the list holds depends on the agent. [Choosing an agent](Choosing-an-agent.md#what-the-agent-may-run) explains it.

You can run the allowed commands yourself too: type `!npm test` in the chat.

## Get each task's folder ready

Each task works in [its own copy of your files](Tasks.md#several-tasks-at-once). That copy has everything that is recorded, but not what git ignores: settings with passwords in `.env`, or downloaded packages in `node_modules`. If your project can't be built or tested without them, say so in its settings:

- **Copy into each task's folder**: files or folders to copy from your project's folder, one per line. The agent can read them.
- **Run in each new folder**: commands to run before the agent starts, one per line. They run on your computer as if you had typed them.

If one of them doesn't work, the task's chat says why, and the agent carries on.

## Have every feature checked

Two tasks can each be fine and still not work together. One renames something, say, while the other starts using it under its old name. A build or a test run finds that, so let spaice run yours.

In the project's settings, write the commands under **Check a feature after each task recorded in it**, one per line, such as `dotnet build` or `npm test`. From then on they run each time you mark a task as done. [What happens when one fails](Tasks.md#when-the-check-fails) is up to you.

- **They run in order, and all have to pass.** The first one that fails ends the check.
- **They run in a separate copy** with everything recorded in the feature and in the features it uses. Edits that aren't recorded yet aren't in it.
- **They run on your computer as if you had typed them,** on code an agent wrote. A test that deletes files really deletes them.
- **If they need more than what is recorded,** [say so](#get-each-tasks-folder-ready): what you set there is done before each check too.

The same commands run when you [build several features together](Publishing-and-releasing.md#build-the-features-together-first) before a release.

## Remove a project

Press **Remove** or type `/project remove`. This only takes it off spaice's list: the folder and everything in it stay. Open the folder again and its recorded tasks come back.
