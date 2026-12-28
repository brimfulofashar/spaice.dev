# Working with others

[Guide](README.md) › Working with others

Features are ordinary git branches and releases are ordinary tags, so people who don't use spaice can work with your repository as they always do.

## Share a project

1. [Connect the project to GitHub](Publishing-and-releasing.md#connect-github-first).
2. Push or publish your features.
3. Give your teammates access to the repository on GitHub.
4. They press **Clone** in spaice, with the repository's address and an empty folder.

They get the features, the finished tasks and the reason for every change.

## What others can see

| | Goes to GitHub |
|---|---|
| Your code, features and releases | When you push, publish or release |
| Task names, the agent's last reply for each recording, and what files are for | With every push, publish or release |
| Your chats | Only the ones you share |
| Your settings, allowed commands and the layout of your window | Never |

**Check what you call your tasks** if the repository is public: the names go along.

## Share a chat

A chat holds everything you and the agent said, so it stays on your computer unless you decide otherwise.

1. Open the task.
2. Press the arrow beside **Chat** in the Tasks blade, or type `/share`.
3. Look through the chat for passwords, keys and private things, then press **Share**.
4. The next push takes it along.

**You can't take it back.** Everyone who can read the repository can then read the chat. What you say after sharing isn't shared until you share it again.

## Working at the same time

- **Work in different features.** spaice can't bring other people's commits into a feature branch yet. If GitHub has commits in a feature that you don't have, sending that feature is refused, and nothing is overwritten.
- **Leave `main` to releases.** Commits made there by hand are replaced by the next release, after a question.
- **Use the same version.** If someone still uses v2.0.0, their push takes the task names, reasons and file descriptions off GitHub until someone with a newer version pushes.
- In a clone, sub-tasks show as ordinary tasks.
