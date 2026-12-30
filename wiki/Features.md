# Features

[Guide](README.md) › Features

A feature is a part of your project that you can build, review and release on its own: a banner, the checkout, the sign-in page. Features can have sub-features. They stay for as long as the project does, so you come back to a feature whenever it needs more work.

## Work with features

| To | Do this | Or type |
|---|---|---|
| Go to a feature | Click it | `/cd /Checkout/Payment` |
| Add a feature | Click `main`, then **Sub-feature** | `/cd /; /feature new Checkout` |
| Add a sub-feature | Click the feature, then **Sub-feature** | `/feature new Payment` |
| Change the order | Drag it between two others, or `Alt` with `↑` `↓` | `/feature move up`, `/feature move before Checkout` |
| Rename it | **Rename** or `F2` | `/feature rename Card-payment` |
| Delete it | **Delete** or `Delete` | `/feature delete` |
| See what it's for | Point at its name | `/feature` |
| Say who works in it, and what they should know | [**Role…**](#give-a-feature-a-role) | `/feature role` |

Names can have letters, digits, `-`, `_` and `.`, but no spaces.

**`main` is different.** It's the root of the tree and holds your releases. You can't start a task in it, rename it or delete it, but you can [ask about the project](Projects.md#ask-about-the-project) there and [plan more features](Projects.md#plan-more-features-later).

Dragging changes only the order you see. A feature stays under its parent, because its work builds on it.

## Give a feature a role

Click a feature and press **Role…**, or type `/feature role`. There you set, for all new work in it:

- **the agent, its model and its effort**, if they should differ from the project's. A demanding feature can have a stronger model and a simple one a quicker one,
- **what the feature is for**, so that agents put work where it belongs,
- **notes** for whoever works there next, such as "Prices are kept in pence".

![The role of a feature: agent, model, effort, what it is for and notes](../images/feature-role.png)

Features under it follow it, unless they have a role of their own. A task you've already started keeps its agent.

When you finish a task, its agent may add a note itself, if it found something that the code doesn't show. The task's chat tells you. `/feature note` lists the notes, and `/feature note not 2` takes the second one away.

## See which files belong to a feature

Click a feature with no task picked: the **Changes** blade lists its files and those of the features under it. That's the code you started with that is mainly about this feature, and what its own tasks made. Click `main` to see the files that belong to no feature.

The agent fills this in when it [plans the features](Projects.md#get-the-first-features). To correct it, click a file and choose another feature under **Belongs to**, or type `/assign src/Till.cs Checkout`. For a whole folder, end it with a slash: `/assign src/Shop/ Shop`.

This is only a label. Every feature still starts with all the code there is. The label tells the agent where to look first, and spaice which features use each other.

## Before you delete a feature

Deleting a feature also deletes its sub-features and their tasks. spaice asks first, and names the work that is in no release and no other feature, because that goes too. There is no button to bring a feature back. If it's on GitHub, its branch there stays.

## See what uses what

When one feature uses the code of another, spaice notices: in the files that belong to them, and as you record your work. Click a feature to see its links:

| Mark | Meaning |
|---|---|
| ↗ | The feature you picked depends on this one |
| ↙ | This one depends on the feature you picked |
| ⇅ | Both |

![The feature tree with Hero picked: arrows mark the features it depends on](../images/feature-uses.png)

This matters when you ship: the work a feature depends on [goes along with it](Publishing-and-releasing.md#what-goes-along). Links that come only from the code you started with don't count there, since every release has that code.

spaice finds these links by reading the code itself, on your computer. No agent is involved, so it costs you nothing. If you [give a file to another feature](#see-which-files-belong-to-a-feature), the links are worked out again. In a project with more than 6,000 files, the code you started with isn't read this way: only the work you record is linked.

It can miss one that isn't visible there, for example a setting in a file that names a class. If you know of such a link, tick both features when you release.

## Which feature is in my folder?

Your project's folder shows one feature at a time, marked **in folder**. Agents don't work in it: each task has [a folder of its own](Tasks.md#several-tasks-at-once). When you finish a task and nothing else is going on in the project, your folder goes to that task's feature. To put another feature there, click it and press the folder button above the features, or type `/folder show`. If you have changed files there yourself, it stays as it is.

While a feature is in the folder, the folder has only that feature's work, on top of the original code and its parent's. So a feature that uses another may not build on its own. That's expected: the pieces come together in a release.

## Look at a few days only

Under the tree is the **Period** slider, with a bar for each day's activity. Drag its ends to see only the work of those days. Tasks outside it turn grey, and changes outside it are hidden. **All time** shows everything again.

In the chat: `/period 7d`, `/period yesterday`, `/period 18 Dec..20 Dec`, or `/period all`.
