# Publishing and releasing

[Guide](README.md) › Publishing and releasing

Finishing a task records it on your computer. There are three ways to send your work on, and none of them happens by itself.

| | What it does | When to use it |
|---|---|---|
| **Push** | Sends one task's feature | To back up your work or show it, as you go |
| **Publish** | Sends the features you tick, each as its own branch | To have features reviewed on GitHub |
| **Release** | Puts the features you tick together under a name, on `main` | To ship |

## Connect GitHub first

1. Make an empty repository on GitHub.
2. Put its address in the project's **Settings**, under **GitHub repository**. In the chat: `/project remote https://github.com/owner/repo.git`

spaice uses the GitHub sign-in that git already has on your computer. If you have never pushed to GitHub from it, install [Git](https://git-scm.com/downloads), and push or clone something once in a terminal to sign in.

You can release without GitHub too. The release then stays in the project's folder.

## Push a task

Press **Push** in the Tasks blade, or type `/push`. The task has to be recorded first.

## Publish features

1. Tick the features in the **Features** blade.
2. Press **Publish**. A list shows what will be sent.
3. Press **Publish** in it.

In the chat: `/tick /Banner; /publish`, then `/yes`.

Each feature becomes a branch with its name. A sub-feature's branch joins the names with a plus sign: `Banner/Close` becomes `Banner+Close`.

## Make a release

1. Tick the features you want in it.
2. Press **Release…**
3. Type a name, such as `v1.0`.
4. Wait a moment while spaice checks that the features fit together.
5. Press **Release**.

![The release box: the name v1.1, built on v1.0, and the message that it all fits together](images/release-box.png)

In the chat: `/tick /Banner; /release v1.0`. This makes the release right away, without another question.

A release is one commit on `main` with a tag of that name. If the project has a GitHub repository, it goes there too.

### What goes along

You don't have to remember what belongs together. When you tick a feature, its parent and the features it uses come along. They show as half ticked, `[~]`, and are named under the tree.

### What is in it, and what isn't

A release holds the features you ticked and what they need. **Nothing is carried over from the release before.** That makes it easy to leave something out: if a feature turns out to be buggy, don't tick it next time.

It also means you tick everything you want, every time. The ticks are remembered, so usually you only change what's different.

**One exception:** if the latest release was made by a teammate, yours builds on it, so that their work isn't dropped by accident. To start from the original code anyway, choose `r0` under **Build on**. The box then says what is left out.

### Add to an earlier release

To keep everything from a release and add to it, choose it under **Build on**, or type `/release v1.1 on v1.0`. Use this for a fix or a small addition.

### If two features don't fit together

When two features changed the same thing, the release box names the file and both features, and **Release** stays off. Either:

- untick one of them, or
- open one of the features and ask the agent to change that part, so that only one of them does.

The box may also list things that are worth checking. Those don't stop you.

spaice checks that the code fits together, not that it works. Build and test the release before you give it to anyone: it's on `main`.

### If someone committed to `main` on GitHub

spaice shows you their commits and asks before it replaces them. If you want to keep one, cancel, and make a branch of it on GitHub first. Until you decide, your release stays in the project's folder.

This is only about commits made by hand. A teammate's release is never replaced: see [Working at the same time](Working-with-others.md#working-at-the-same-time).
