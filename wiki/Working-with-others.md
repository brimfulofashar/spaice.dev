# Working with others

[Guide](README.md) › Working with others

Features are ordinary git branches and releases are ordinary tags, so people who don't use spaice can work with your repository as they always do.

## Share a project

1. [Connect the project to GitHub](Publishing-and-releasing.md#connect-github-first).
2. Push or publish your features.
3. Give your teammates access to the repository on GitHub.
4. They press **Clone** in spaice, with the repository's address and an empty folder.

They get the features, the finished tasks and the reason for every change.

## Get what others have sent

spaice looks for it by itself when you open it and while you work, at most every ten minutes. A line at the top says what came: new features, more work in features you already have, releases, and the tasks that go with them.

To look right away, press **Get** on `main` in the Features blade, or type `/get`.

This only reads from GitHub. Nothing of yours is sent. A project that you have never pushed isn't looked up.

## What others can see

| | Goes to GitHub |
|---|---|
| Your code, features and releases | When you push, publish or release |
| The short names of tasks that are done or that you [rejected](Tasks.md#turn-a-task-down) | With every push, publish or release |
| The agent's last reply for each recording, and what files are for | With every push, publish or release |
| Questions, and tasks that nothing is recorded for yet | Never |
| Your chats | Only the ones you share |
| Your settings, allowed commands and the layout of your window | Never |

**What you type stays here.** Others see a task by the short name the agent gave it. The agent is told to leave out names of people and customers, passwords and the like, but if the repository is public, look at the name before you mark the task as done, and rename it if you need to: the names it had before are never sent. If the agent gave no name, others see *Task in /Banner*, and you see your own first line. Marking it as done writes the name into the commit, where it stays, and a name that is on GitHub can't be taken back.

## Share a chat

A chat holds everything you and the agent said, so it stays on your computer unless you decide otherwise.

1. Open the task.
2. Press the arrow beside **Chat** in the Tasks blade, or type `/share`.
3. Look through the chat for passwords, keys and private things, then press **Share**.
4. The next push takes it along.

**You can't take it back.** Everyone who can read the repository can then read the chat. What you say after sharing isn't shared until you share it again.

## Working at the same time

- **You can work in the same feature.** When you push and a teammate has sent work to it, spaice puts both together and sends the result.
- **If you both changed the same place,** nothing is sent and both versions are kept. Press **Bring both together**, then start a task in that feature and ask the agent to make one version of them. Push again when it's done.
- **Releases follow each other.** If a teammate has released since you last looked, yours isn't sent and theirs stays. The release box opens again with yours on top of theirs, for you to look at and release.
- **Leave `main` to releases.** Commits made there by hand are replaced by the next release, after a question. Releases never are.
- **Use the same version.** If someone still uses v2.0.0, their push takes the task names, reasons and file descriptions off GitHub until someone with a newer version pushes. Versions before the one with short names send the first line of each task as it was typed, and don't show the tasks that others rejected.
- In a clone, sub-tasks show as ordinary tasks.
