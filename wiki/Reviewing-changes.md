# Reviewing changes

[Guide](README.md) › Reviewing changes

The **Changes** blade shows what the picked task did. It works the same for a task the agent has just worked on and for one from months ago. With no task picked, it shows [the files of the feature](Features.md#see-which-files-belong-to-a-feature).

![The Changes blade: files on the left, and the history, diff and reason of the picked file on the right](../images/file-history.png)

## See which files changed

The files are on the left, with the lines added and removed. **A** is a new file, **M** a changed one and **D** a deleted one. They appear while the agent is still working.

- **List** shows only the changed files. **Tree** shows the whole project with the changed files marked.
- In the chat, `/log` lists them with numbers, and `/diff 2` opens the second one.

## See what changed in a file

Click a file. On the right, from top to bottom:

| Part | What it tells you |
|---|---|
| **History** | Every version of the file, newest first, from any task in any feature |
| **Diff** | What the picked version changed |
| **Why it changed** | The request behind it, the agent's reply, and what was changed in the file |
| **About this file** | What the file is for, as of that version |

Click a version in **History** to see that one. If another task made it, **Open task** takes you to that task and its chat.

## Change how the diff looks

| You want | Press | Or type |
|---|---|---|
| Old and new next to each other | **Side by side** | `/diffview side` |
| One column | **Inline** | `/diffview inline` |
| Only what changed | **Changes** | `/diffview changes` |
| The whole file | **Whole file** | `/diffview whole` |
| To compare with another version | The list above the diff | `/compare 3` |
| To compare with the version before again | The same list | `/compare before` |

For more room, fold the list of files with the button beside **Files**, or type `/fold files`.

## Find out why something is the way it is

1. Open the task that changed the file. If you don't know which one, click the feature with no task picked (`/new` clears it) and click the file there.
2. Read **Why it changed**, or type `/why`.
3. Step back through **History** until you find the change you're after.

## Good to know

- **Images and other binary files** are recorded and released like any other file. The diff shows their size instead of lines.
- **"Not described yet"** under **About this file** means that no finished task has changed the file so far.
- **Something missing?** The [Period slider](Features.md#look-at-a-few-days-only) may be hiding it. The blade says how much is hidden.
