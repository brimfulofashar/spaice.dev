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
5. If you like, press **Build together** to [run your build and tests on them](#build-the-features-together-first), or give [a folder](#put-the-release-in-a-folder) to put the release in.
6. Press **Release**.

![The release box: the name v1.1, built on v1.0, the message that it all fits together, the result of building it, and a folder for the release](images/release-box.png)

In the chat: `/tick /Banner; /release v1.0`. This makes the release right away, unless the features failed when you built them together: then spaice asks first.

A release is one commit on `main` with a tag of that name. If the project has a GitHub repository, it goes there too.

### What goes along

You don't have to remember what belongs together. When you tick a feature, its parent and the features it uses come along. They show as half ticked, `[~]`, and are named under the tree.

What only a feature's tests use doesn't come along. The release box tells you, since those tests can't be built without it.

Add-ons don't come along either, because nothing in the release needs them. If you leave one out although everything it builds on is in the release, the box names it. Tick it if you want it.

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

This says that the code fits together, not that it works. For that, build the features together.

### Build the features together first

Two features can each work alone and still break each other. **Build together**, under the tree and in the release box, finds that before you release. In the chat it's `/build`, or `/build on v1.0` to build on an earlier release.

spaice puts the ticked features and what they need into a separate folder, just as the release would have them, and runs the commands your project is [built and tested with](Projects.md#choose-how-to-build-and-test) there, such as `dotnet test` or `npm run build`. Nothing is released, and your project's folder isn't touched.

If you haven't set any, spaice uses those of the [commands the agent may run](Projects.md#decide-what-the-agent-may-run) that build or test, such as `dotnet build` or `npm test`. If you allow `npm install` or `dotnet restore`, that runs first. Others, such as `dotnet run`, are left out, since they might never end. If none is left, spaice tells you where to set them.

- **If it passes,** the box says so. Press **Open** to look at the folder and try what was built.
- **If it fails,** press **Show** to see the end of what the command said, and have it fixed as described below. You can still release them: spaice asks first.

The result is for exactly those features as they were. Tick another one or record something new, and it's time to build again.

#### Have an agent fix it

When features fail together, it isn't always clear which one should change. Press **Ask … to fix it**, which names your project's agent, or type `/build fix`.

1. The agent reads the features together, with the error, and changes nothing. Then the box says why they fail and what it would change, in which feature.
2. Pick another feature under **Fix it in** if you'd rather have it fixed there. Then press **Go ahead**, or **Drop it** to change nothing.
3. The fix becomes a normal task in that feature, or one in each if several have to change. Look at the result and mark it as done, like any other task.
4. Once they're all done, press **Build together** again to see whether they pass now.

If the box says that one feature **would use** another from then on, the two will always be released together. If you don't want that, drop it and say in a task of your own how you'd like it fixed.

If the problem isn't in the code, such as a program that isn't installed, the box says what to do and no task is made.

### Put the release in a folder

To have a release somewhere other than GitHub, write a folder under **Also into a folder** in the release box, or choose one with **…**. It can be on your computer, a USB stick or a network drive. In the chat: `/release v1.0 to D:\releases`.

Each release gets a new folder there with its name, such as `D:\releases\v1.0`. spaice never replaces what is already there.

What goes into it is up to you:

- **The release's own files:** leave the second box empty.
- **What your build makes:** name it there by its path in the project, such as `dist`, with commas between several. In the chat: `/release v1.0 to D:\releases with dist`. Only that goes into the folder. Then press **Build together**: the features have to pass a build made after you named it, so that you never hand out an old or broken one.

spaice remembers both for the next release. Empty the box, or type `to none`, to stop. A GitHub repository isn't needed for this. If the project has one, the release goes to both.

### If someone committed to `main` on GitHub

spaice shows you their commits and asks before it replaces them. If you want to keep one, cancel, and make a branch of it on GitHub first. Until you decide, your release stays in the project's folder.

This is only about commits made by hand. A teammate's release is never replaced: see [Working at the same time](Working-with-others.md#working-at-the-same-time).
