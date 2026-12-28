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
- **Open** starts from the code on the folder's `main` branch (or `master`). That code becomes `r0`, the starting point of all your features. The folder has to be the top folder of its repository, not one inside it.
- **Clone** needs a new or empty folder. If the project was made with spaice, its features and finished tasks come along.

## Get the first features

After **New**, or **Open** on a folder that is new to spaice, you're asked to describe the project.

1. Write a few sentences on what it is and what it should do.
2. Press **Suggest features**. The agent reads the folder and proposes features, each with one line on what it's for.
3. Untick what you don't want. Unticking a feature also leaves out those under it.
4. Not what you had in mind? **Suggest again** asks for another proposal, and **Back** lets you change the description.
5. Press **Create with … features**. Nothing is made before that.

Or press **Create without features** and [add them yourself](Features.md).

In the chat it goes like this:

```text
/project new Bakery in D:\Projects
/project describe An online bakery. Customers order bread and pay by card.
/project drop Admin
/project create
```

## Change the settings

Pick the project, then press **Settings** or type `/project settings`.

| Setting | What it's for | Or type |
|---|---|---|
| Name | What the project is called in spaice. The folder keeps its name | `/project rename Bakery` |
| GitHub repository | Where your work is pushed and released to. Leave it empty to keep everything on your computer | `/project remote https://github.com/owner/bakery.git` |
| Coding agent, Model, Effort | Who does the work, and how hard it thinks. See [Choosing an agent](Choosing-an-agent.md) | `/project agent codex` |
| Commands the agent may run | One per line. See below | `/project allow npm test` |

## Decide what the agent may run

The agent may always change files in the project's folder. For anything it wants to *run*, such as a build or the tests, you decide.

1. Open the project's settings.
2. Press **Popular commands** and tick the ones you want. Point at one to see what allowing it means.
3. For any other command, type it in the box, one per line. spaice suggests known commands as you type.

![The list of popular commands, grouped by tool, with three of them ticked](../images/commands.png)

Each line allows that command with anything after it: `npm test` also allows `npm test -- --watch`. Be careful with broad ones such as `python`, `node` or `npx`, since they can run any code.

How firmly the list holds depends on the agent. [Choosing an agent](Choosing-an-agent.md#what-the-agent-may-run) explains it.

You can run the allowed commands yourself too: type `!npm test` in the chat.

## Remove a project

Press **Remove** or type `/project remove`. This only takes it off spaice's list: the folder and everything in it stay. Open the folder again and its recorded tasks come back.
