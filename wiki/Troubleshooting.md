# Troubleshooting

[Guide](README.md) › Troubleshooting

When something goes wrong, a red bar at the top says what. Some messages have a button that helps, such as **Try again** or **Open that task**.

## The agent

### The agent was not found

Install it, run it once in a terminal to sign in, then close spaice and open it again: programs you install while spaice is running may not be seen. [Getting started](Getting-started.md#sign-in-your-agent) lists what to run.

### The agent isn't signed in

Run it in a terminal and sign in, then send your prompt again. Being signed in to the Claude desktop app isn't enough for Claude Code: the message shows the exact program to run. Type `/login` there.

### "… is a script that spaice doesn't know"

On Windows, spaice found a `.cmd` file for the agent that wasn't made by npm, such as one you or your company wrote. Windows would cut off part of what the agent has to be told, so spaice doesn't start it. Install the agent with its own installer or with npm, and make sure that copy comes first on PATH. Then close spaice and open it again.

### The agent couldn't run a command

The command isn't on the project's list. If you want to allow it, add it in the project's **Settings** or with `/project allow <command>`, then ask again.

### Codex can't download packages

Its sandbox has no network. Download them yourself in a terminal or, if the command is on the project's list, with `!`, for example `!npm install`.

### "Lemonade isn't running", or "What answers there isn't Lemonade"

Start Lemonade, then send the prompt again. If it runs on another computer or with another port, correct **Local model's address** in the project's settings: the line under it says what was found. See [Use a model on your own computer](Choosing-an-agent.md#use-a-model-on-your-own-computer).

### A local model stops, or does the same thing over and over

Small models lose their way sooner. Send **Go on**, or ask for a smaller step and name the file. If it keeps happening, try a larger model or a larger context size in Lemonade.

## Tasks

### "… has edits not recorded yet"

A task and its sub-tasks take turns, because they build on each other. Finish the task the message names, or throw its edits away. If you were adding or reopening a sub-task, press **Mark it as done** in the bar. [More on sub-tasks](Tasks.md#split-a-task-up).

If the message is about the solution folder, you have changed files in it yourself. Start a task in the feature it shows, which takes your changes along, or press **Discard** in the message if it offers that.

### "… sub-task is not done yet"

A task can't be finished while it has open sub-tasks. Finish them first. One you don't want can be [rejected](Tasks.md#turn-a-task-down), or deleted.

### "Not recorded yet: other work … changed the same places"

Two tasks changed the same thing. The agent is putting them together. Look at the result, then mark the task as done again. [More on this](Tasks.md#when-two-tasks-change-the-same-thing).

### "Both versions are still marked in …"

The agent didn't finish putting two versions together. Press the button in the message to ask it again, or open the task's folder and settle it yourself: keep what you want and remove the lines with `<<<<<<<`, `=======` and `>>>>>>>`.

### The agent says that files or packages are missing

The task's folder has only what is recorded. [Say what else it needs](Projects.md#get-each-tasks-folder-ready) in the project's settings, or run a command there with `!`, for example `!npm install`, while the task is open.

### "… doesn't pass in /…"

The feature's build or tests failed with everything that is recorded in it. Your work is safe. [Here's what you can do](Tasks.md#check-a-feature).

### "… doesn't pass with … together"

The features each work alone, but not with each other. Nothing is lost, and nothing was released. Press **Ask … to fix it** to [have an agent find out which one should change](Publishing-and-releasing.md#have-an-agent-fix-it).

### "… can't be run in /…"

spaice couldn't start one of the commands the project is built and tested with. Look for a typing mistake in the project's settings, and try the command in a terminal. If you installed the program just now, restart spaice.

### A test or check never ends

It may be waiting for something, such as a program that keeps running until you close it. Type `/test stop` for a task or `/check stop` for a feature, and use a command that ends by itself.

### "Build these features together first"

The release is to put what your build makes into a folder, and these features haven't passed a build as they are now, or only one from before you named what goes there. Press **Build together**. To release without that, empty the box that names what goes into the folder.

### "There is something in … already"

spaice doesn't replace what is in a release's folder. Give the release another name, choose another folder, or delete that one yourself if you don't need it.

### "The agent is working on this task"

Wait until it's finished, or type `/stop`. To start something else meanwhile, type `/new`.

### The agent takes very long

Click the task: the Changes blade lists what it has changed so far, and the last lines of its chat say what is going on. If the files are done, you can type `/stop` and mark the task as done: its changes are kept.

If the agent runs tests itself, which spaice tells it not to, look at your project's own instructions for agents, such as `AGENTS.md`: they may ask for that.

### The tests take very long

Set a quicker command under **Build and test with** in the [project's settings](Projects.md#choose-how-to-build-and-test).

### "This isn't tested: … can't be run"

spaice couldn't start one of the commands the project is built and tested with. Look for a typing mistake in the project's settings, and try the command in a terminal. Nothing waits for this: you can finish the task.

### The agent answers but changes nothing

You're in `main`, where you can only [ask about the project](Projects.md#ask-about-the-project). Click a feature and send your prompt there.

### Files I committed to main are missing from my features

Features start from the code there was when you first opened the project. See [When main has moved on](Projects.md#when-main-has-moved-on).

### I can't type in a task

It's done. Type `/reopen` to carry on with it, or `/new` to start another one. If it waits for an answer to a plan, [answer that first](Plans.md#answer-it). If it waits for a change in another feature, `/handover` says how far that is, and `/handover drop` goes on without it.

### A task waits for another feature and nothing happens

Type `/handover` in it. If the change there is waiting for you, the text says why: the agent was stopped or had a problem, or two versions had to be put together. Type `/handover open`, look at that task and mark it as done. The first task then goes on by itself. After you've closed and opened spaice, nothing that waited starts again until you press **Go ahead**.

### "… is another file in /… by now"

Somebody has changed the file in the other feature since your task began, so your edits can't be moved there as they are. Type `/done here` to record them with your task, or ask the agent for the change in that feature.

### A file lists more changes than were made

After an update, spaice may read the parts of a file better than before. The first time a task changes such a file, **Why it changed** can also list parts that were there already. Nothing is lost, and it happens once per file in a feature. If two features do it with the same file, their release may show a conflict.

### "Features.Tree stopped working", or another part of the window

Something went wrong in that part only, and the rest of the window goes on. The message says what. Press **Try again** to show the part again. While it is away, the commands still work, for example `/feature new <name>`, `/cd <feature>` and `/project open <folder>`. If it is the prompt itself (`Chat.Prompt`), the buttons still work. A dialog says it in the middle of the window, at the top: type `/project cancel` to drop what it was open for, then press **Try again**.

If it keeps happening, you can leave the blade out until it is fixed. Close spaice, put a file named `layout.json` with this in it beside the program, and open spaice again:

```json
{ "features": [] }
```

For another blade, write `chat`, `projects`, `tasks` or `changes` instead of `features`. To leave out only a part of a blade, name its place there: `{ "Features.Blade/tree": [] }` leaves out the tree. Delete the file to have everything back.

### Something "isn't here", or "isn't in this copy of spaice"

Your copy of spaice was made without that part, or has one made for another version. Everything that doesn't need it works. If there is a folder `components` beside the program, take it away and open spaice again. Otherwise, download spaice again to have all of it.

### The window stops for a few seconds

In a project with thousands of files, opening it and starting a task can take a few seconds each. Wait a moment: nothing is lost.

### "… is being recorded"

You've marked a task as done, and its changes are being saved in its feature. In a project with thousands of files that takes a few seconds. You can look around meanwhile, but the project takes no prompts until it's finished. If you close the window, it stays open until then.

### Tasks are grey, or changes are missing

The Period slider is set to a few days. Press **All time**, or type `/period all`.

## Projects

### "… is inside the git repository …"

A project has to be the top folder of its own repository. Open that folder, or choose a place outside it for a new project.

### A project can't be opened

Point at it in the Projects blade to see why. If the folder was moved, press **Remove**, then **Open** it in its new place. Its recorded tasks come back. Chats that were only in spaice may not.

### A project from an older version

Projects made with v1.4.0 or earlier have to be started afresh, because features are kept in a new way. Press **Remove**, then **Open** the folder again. Your files stay as they are, but the old tasks, chats and recorded history don't come along. Use a new GitHub repository too, since the old one has branches of the earlier kind.

## GitHub

### Pushing says you aren't let in

spaice uses the sign-in that git has on your computer. Push something once in a terminal, so that git asks you to sign in, then try again.

If the repository's address starts with `git@` or `ssh://`, your key must work without asking for a passphrase, or be loaded in `ssh-agent`. An address that starts with `https://` avoids this.

### "Someone else changed the same places as you"

You and a teammate changed the same lines of a feature. Nothing was sent or overwritten: your version is here, theirs is on GitHub.

1. Press **Bring both together**. Both versions are now in the file, one after the other.
2. Start a task in that feature and ask the agent to make one version of them.
3. Mark it as done and push.

### "Not released yet: … has released … meanwhile"

A teammate's release came first, and it stays. Yours now builds on theirs. Check it in the release box, then press **Release** again.

### A release wasn't published

It's still in your project's folder. Press **Try again** in the bar. If you've closed spaice since, it goes along with the next release you publish.

## Releases

### "Two features changed the same thing"

[What to do about it](Publishing-and-releasing.md#if-two-features-dont-fit-together).

### Something is missing from a release

A release holds only what you ticked and what that needs. Tick the missing feature too and release again under a new name. If the feature was needed by one you ticked, spaice couldn't see the link in the code: keep ticking both.

### "The tests of … also use …, which is not in it"

The release works without that feature, but some of its tests don't build. Tick the feature too if you want to run them.

### "Release … as it is?"

These features failed when you last [built them together](Publishing-and-releasing.md#build-the-features-together-first). Press **Cancel** and then **Show** to see why, or **Release anyway**.

## Start clean, or keep a copy

spaice keeps its list of projects, your open tasks and the layout of the window in `%LOCALAPPDATA%\spaice.dev\workspace.json`. Your code and everything recorded is in the projects' own folders. To make a copy, close spaice first.

## Still stuck?

[Open an issue](https://github.com/brimfulofashar/spaice.dev/issues) and say what you did, what you expected and what the message says. Issues are public, so leave out private code, names and keys.
