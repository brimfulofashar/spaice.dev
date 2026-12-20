# ChangeGraph (`cg`) — guide for AI agents

This file tells an AI agent how to drive `cg`, the ChangeGraph version-control CLI, from a
shell. It assumes you know nothing about the tool. Read it once before the first `cg` command.
The same text is printed by `cg help ai`. Copy this file into a project as `AGENTS.md` (or
`CLAUDE.md`, `.github/copilot-instructions.md`, ...) so agents working there find it.

---

## 1. Rules that matter most

1. **Never run bare `cg`.** With no arguments it starts an interactive shell and waits for
   input. Always pass a command: `cg status`, `cg record -m "..."`, etc.
2. **Run `cg` from inside the project folder** (any subfolder works; `cg` looks upward for `.cg/`).
3. **Never edit, move or delete anything inside `.cg/`.** It is the repository. Use commands.
4. **Edit files normally, then record.** `cg` sees edits only when you run `cg record -m "<why>"`.
   Unrecorded edits are not part of any feature and are not shared.
5. **Before `feature switch`, `remote fetch`, `remote push` or an undo, make sure there are no
   unrecorded edits** (`cg status` says "No unrecorded edits."). Record or `cg discard` first;
   these commands refuse otherwise, so nothing is overwritten.
6. **Check the exit code.** `0` = success. `1` = error (message on stderr starting `error:`; nothing
   was changed). `2` = `release trial` found conflicts (or `release create --allow-conflicts` created a
   release with conflicts).
7. **Don't use git on ChangeGraph's own data.** Never commit to, merge into or open pull requests
   for the `cg-data` branch or `cg/.../_` branches. `cg` writes them. Plain git on `main` is
   allowed but must be brought in with `cg remote import` (section 6.8).
8. **Write a real intent** with every record (`-m`): one sentence saying *why*, e.g.
   `"Apply 10% discount to cart total"`. One logical change per record.
9. **Ids accept unique prefixes.** `cnx98p29j` can be given as `cnx98`. Ids starting with `c` are
   changes, `g` are recording groups (all changes of one record), `o` are operations, `u` are units.
10. **When unsure of a command's options, run `cg help <command>`** (e.g. `cg help release`).
    It never changes anything.

---

## 2. Mental model

| Concept | What it is |
|---|---|
| **Unit** | A piece of code: file, namespace, class, method, field, function, ... (found by a grammar per language, 20 languages). Changes are per unit, not per file. |
| **Change** | One immutable edit to one unit, with a permanent id (`c...`), an intent, an author and dependencies on the changes it builds on. |
| **Recording / group** | One `cg record` makes one change per edited unit, all sharing a group id (`g...`) and the intent. |
| **Release** | A fixed, named set of changes (`r0`, `r1`, ...) with a snapshot of all files. `cg init` imports existing files as `r0`. Releases never change. |
| **Feature** | A long-lived set of changes on top of a release (top-level features) or on top of a parent feature (nested ones). Features are **paths like folders**: `/main`, `/main/Feature1`, `/Discount/Rounding`. A nested feature sees everything its parent has, live. |
| **Current feature** | The working folder always holds the files of exactly one feature. `cg status` names it. Recording adds changes to it. |
| **Remote** | A git repository (GitHub, GitLab, a bare folder, ...). Shared data lives on its `cg-data` branch; published release code on `main` (one commit per release, tagged with the release name); published features on `cg/<feature path>/_`. |
| **Operation log** | Every command that changes the repository is logged and can be undone, restored to or reverted, also from another computer once pushed. |

Feature path rules (for every `<path>` argument):
- `Sub1` = child of the current feature; `..` = parent; `../Sibling`; `/Name` = top level.
- A path without a leading `/`, `.` or `..` that is not a child of the current feature is looked
  up from the top level. So `main` and `Feature2/Sub` work from anywhere. **Prefer absolute paths
  (`/main/Feature1`) in automation**: they always mean the same thing.
- `/` is the root above all features; it is not a feature.
- Names: letters, digits, `-`, `_`, `.`.

---

## 3. Reading state (safe: these never change anything)

| Command | Use it to | Output shape |
|---|---|---|
| `cg status` | see the current feature, unrecorded edits, conflicts, unread notices | `On feature '/main' (base r0)` then `Unrecorded edits:` lines `  edit method Total`, or `No unrecorded edits.`; conflicts as `Conflict in <file> <unit>: <changeA> vs <changeB> (edit and record to resolve)` |
| `cg feature list [<path>] [-r] [--all]` | see features; `--all` = whole tree; `*` marks the current one | indented tree, `Name/` has sub-features, `N changes` |
| `cg log [--feature <path>]` | a feature's own recordings, in the order they were made | `* <group>  <date>  <author>  "<intent>"` then `    <change>  <summary>` lines |
| `cg show <change>` | one change: intent, author, operations, dependencies | |
| `cg deps <change>` | what a change depends on and what depends on it | |
| `cg symbols [<file>]` | units of the current feature with ids and last change | `  method Total  u767whrc5  last edit cnx98p29j` |
| `cg notices [--feature <path>]` | notices: a change you carry was edited elsewhere, revoked or superseded | |
| `cg release list` / `cg release show <name>` | releases and their files | |
| `cg remote list` | remotes, last sync, published branches | |
| `cg op log` | this computer's operations (newest first) | `<op>  <time>  <command>  <description>` |
| `cg op log --team` / `--user <name>` | everyone's operations that changed shared state / one person's full log (needs a fetch) | |
| `cg outline <file>` | how a file splits into units (no repository needed) | |

To get ids from output: change ids are the first token of indented lines in `cg log`
(`    cnx98p29j  edit method Total`); group ids follow `* `; operation ids are the first token
of `cg op log` lines.

---

## 4. Changing state — command reference

### Starting
| Command | Notes |
|---|---|
| `cg init` | Start a repository in the current folder: its text files become release `r0`, feature `/main` is created and made current. **Only for a brand-new repository.** Run it in the project folder, never in the folder containing `cg` itself. |
| `cg remote clone <url> [<dir>] [--name <remote>]` | Start from a shared repository (a teammate already pushed). Use this instead of `init` when the project is already shared. Remote is named `origin` unless `--name`. |

### Working
| Command | Notes |
|---|---|
| `cg record -m "<intent>"` | Record all edits in the working folder into the current feature. Output lists one change per edited unit and the group id. |
| `cg discard` | Throw away unrecorded edits (files go back to the current feature's snapshot). Irreversible for those edits. |

### Features
| Command | Notes |
|---|---|
| `cg feature new <path> [--base <release>] [--switch]` | Create a feature. `/Name` = top level on the latest release (or `--base r3`); `Sub` = child of the current feature. `--switch` = make it current. |
| `cg feature switch <path>` | Make it current; rewrites the working folder to its files. Needs no unrecorded edits. |
| `cg feature rename <path> <new name>` | Only the last part of the name changes. Sub-features, current feature and published branch follow. |
| `cg feature delete <path> [-r] [--force]` | Not the current feature (or one containing it). `-r` also deletes sub-features. Refuses if it holds the only copy of recorded work unless `--force` (changes stay stored; `cg op undo` restores). |
| `cg feature land [<path>]` | Move a nested feature's own changes into its parent (default: current feature). |
| `cg feature rebase [<path>] --onto <release>` | Move a top-level feature onto another release (nested features follow their parent). |
| `cg feature publish [<path>] [--remote <r>] [--branch <b>] [--allow-conflicts] [--own]` | Put the feature's files on branch `cg/<path>/_` of the remote (for CI and pull-request review). Later `cg remote push` keeps it updated. With `--own`, only the files the feature's own changes touch, on its base release (not kept up by push). |

### Moving and undoing changes
| Command | Notes |
|---|---|
| `cg pull <from> --symbol <name> [--into <path>] [--dry-run]` | Bring the changes behind one symbol (e.g. a method name) from another feature, plus only what they need. Use `--dry-run` first to see what would come. |
| `cg pull <from> --change <id> [--change <id>...] [--into <path>] [--dry-run]` | Bring specific changes and their dependencies. |
| `cg withdraw <change\|group> [--from <path>] [-m "<reason>"] [--with-dependents]` | Remove a change (or a whole recording via its group id) from one feature. `--with-dependents` also removes later changes that build on it. Features that pulled it keep it. |
| `cg revoke <change> -m "<reason>"` | Mark a change as wrong; every feature holding it gets a notice. Removes nothing. |
| `cg supersede <old> --by <new> -m "<reason>"` | Tell every holder of `<old>` that `<new>` replaces it. |
| `cg notices [--feature <path>] --ack` | Mark notices read. |

### Releases
| Command | Notes |
|---|---|
| `cg release trial --features <a,b> [--base <release>]` | What a release would contain and its conflicts. Changes nothing. Exit 2 if conflicts. **Always run before `create`.** |
| `cg release create <name> --features <a,b> [--base <release>] [--allow-conflicts] [--publish [--remote <r>] [--branch <b>]]` | Create a release from the base (default: latest release) plus the features (comma-separated paths; nested features bring their parents). Refuses (exit 1, listing them) on conflicts unless `--allow-conflicts`. `--publish` also publishes it. Names: e.g. `r1`, `v2.3`. |
| `cg release publish <name> [--remote <r>] [--branch main] [--force]` | One commit on the remote's `main` with exactly the release's files, tagged `<name>`. This is how code becomes visible on GitHub. Refused if `main` has commits not made by ChangeGraph (import them first, 6.8) or if it would undo imported changes; `--force` overrides. |
| `cg release export <name> <dir>` | Write a release's files to a folder. |

### Sharing (remotes)
| Command | Notes |
|---|---|
| `cg remote add <name> <url>` | Connect to a git remote (usually `origin`). Uses the installed `git` and its credentials. |
| `cg remote push [<name>]` | Fetch and merge first, then send your changes, features, releases and operation log to `cg-data`. Does **not** put code on `main` (use `release publish`). |
| `cg remote fetch [<name>]` | Get teammates' work and merge it in. Concurrent recordings into the same feature combine; edits to the same method become a normal conflict (6.6). |
| `cg remote import <branch\|tag\|commit> --into <path> [--remote <r>]` | Turn commits made with plain git (e.g. on `origin/main`) into recorded changes in a feature (created if missing). |
| `cg remote list` / `cg remote remove <name>` | |

### Operation log
| Command | Notes |
|---|---|
| `cg op undo` | Undo this computer's last operation (undo again = redo). Needs no unrecorded edits. |
| `cg op revert <op>` | Reverse one past operation and keep everything after it. Works on operations from the remote too (anyone's). **Prefer this to `restore`.** |
| `cg op restore <op>` | Put all features/releases back as right after `<op>`. Everything later is undone, teammates' work included. Use only when that is really intended. |

None of these change the remote directly; a later `cg remote push` shares the result.

---

## 5. Decision guide

| The user wants to... | Do |
|---|---|
| put an existing folder under ChangeGraph | `cg init` |
| work on a project someone already shared | `cg remote clone <url>` |
| make a change | edit files → `cg status` → `cg record -m "<why>"` |
| work on something separately | `cg feature new /Name --switch` (or `Sub --switch` for a child of the current feature) |
| see what a feature has | `cg log --feature <path>` |
| copy one function's work from another feature | `cg pull <from> --symbol <Name> --dry-run`, then without `--dry-run` |
| undo the last thing done | `cg op undo` |
| remove a recording from a feature | `cg log` → group id → `cg withdraw <group> --with-dependents -m "<reason>"` |
| undo something a teammate did | `cg remote fetch` → `cg op log --team --user <name>` / `cg log --feature <path>` → `cg withdraw <group> --with-dependents` (or `cg op revert <op>`) → `cg remote push` |
| combine features into a release | `cg release trial --features ...` → resolve conflicts → `cg release create <name> --features ...` |
| get code onto GitHub's `main` | `cg release publish <name>` (or `release create ... --publish`) |
| let CI/reviewers see a feature | `cg feature publish <path>` |
| share work with the team | `cg remote push` |
| get the team's work | `cg remote fetch` |

---

## 6. Recipes

### 6.1 New repository, shared on GitHub
```sh
cd <project>
cg init
cg remote add origin https://github.com/<owner>/<repo>.git   # an empty GitHub repository
cg remote push            # the first push to an empty remote also publishes the newest release (r0) to main
```

### 6.2 Implement a task in its own feature
```sh
cg status                                  # expect "No unrecorded edits."
cg feature new /Discount --switch
# ... edit files ...
cg status                                  # lists edited units
cg record -m "Apply 10% discount to cart total"
cg remote push                             # if a remote exists
```

### 6.3 Nested work
```sh
cg feature switch /Discount
cg feature new Rounding --switch           # creates /Discount/Rounding
# edit, record ...
cg feature land                            # optional: move its changes up into /Discount
```

### 6.4 Release and publish
```sh
cg release trial --features /main,/Discount      # exit 0 = no conflicts, 2 = conflicts
cg release create r1 --features /main,/Discount --publish
```
If the trial reports `CONFLICT <file> <unit>: <A> vs <B>`, resolve it (6.6) in a feature that
has both sides, then trial again.

### 6.5 Sync with the team
```sh
cg status                       # record or discard first
cg remote fetch                 # prints what came in, and any conflicts
cg remote push
```

### 6.6 Resolve a conflict
A conflict appears in a feature that holds two changes editing the same unit differently
(after a pull, a fetch, or in a release trial). The working file then contains markers:
```text
<<<<<<< cnx98p29j
    public decimal Total(decimal a) => a * 0.9m;
=======
    public decimal Total(decimal a) => a + 1;
>>>>>>> cm7e4fwmy
```
To resolve: edit the file to the correct code (remove all marker lines), then
`cg record -m "Resolve Total: keep discount"`. `cg status` should then show no conflict. The
resolution is stored and reused wherever the same two changes meet (also for teammates after a
push). To resolve a release conflict, pull one side into the feature that has the other
(`cg pull /Other --symbol Total`), resolve there, then trial the release again.

### 6.7 Undo a teammate's broken recording
```sh
cg remote fetch
cg log --feature /main                                  # find the recording's group id (g...)
cg withdraw <group> --from /main --with-dependents -m "Broke the build"
cg remote push
```
If it is already in a release, make a new release without it and publish that; releases never change.

### 6.8 Commits made with plain git on `main`
`cg release publish` refuses while `main` has commits ChangeGraph does not know.
```sh
cg remote import origin/main --into /hotfix     # one recording per git commit
cg release create r5 --features /main,/hotfix --publish
```

### 6.9 Lost computer
```sh
cg remote clone <url>
cg op log --user <name>          # your operations up to your last push
cg op revert <op>                # or: cg op restore <op>
```
Recordings never pushed are lost; pushed work is all on the remote.

---

## 7. Errors and what to do

| Message contains | Meaning | Do |
|---|---|---|
| `Not inside a ChangeGraph repository` | no `.cg/` in this folder or above | `cd` into the project, or `cg init` / `cg remote clone` |
| `unrecorded edits` / `Record them (cg record) or discard them (cg discard) first` | working folder has edits | `cg record -m "..."` (or `cg discard` if they are unwanted) and retry |
| `Unknown feature '...': neither ... nor ...` | path matched nothing | `cg feature list --all`; use an absolute path |
| `matches N operations` / `No change or group matches` | id prefix wrong or ambiguous | copy a longer id from `cg log` / `cg op log` |
| `has N unresolved conflict(s)` | release/publish blocked by conflicts | resolve (6.6), or pass `--allow-conflicts` / `--force` only if the user asked |
| `did not come from ChangeGraph` | `main` has plain-git commits | `cg remote import origin/main --into /<feature>` (6.8) |
| `would undo them` | release lacks imported changes | include the feature holding them in the release |
| `were started separately` | two independent `cg init`s | use `cg remote clone <url>` instead of `init` |
| `is the current feature` / `contains the current feature` | can't delete what you are in | `cg feature switch /main` first |
| `has sub-features` | delete needs `-r` | add `-r` if the user wants them deleted |
| `in no release and no other feature` | delete would orphan work | ask the user; `--force` only with consent |
| `cannot reach` / `git push ... failed` | network or credentials | check the URL and `git` credentials; nothing local was changed |
| `This needs git` | `git` not installed or not on PATH | install git |
| `Unknown command` | wrong command name | `cg help` |

Never use `--force`, `--allow-conflicts`, `feature delete --force`, `cg discard` or `cg op restore`
without the user's agreement: they skip a safety check or throw work away.

---

## 8. Things that are not obvious

- `cg remote push` shares ChangeGraph's data, **not readable code**. Code appears on `main`
  only through `cg release publish`.
- Recording is per unit: editing two methods makes two changes in one group.
- Binary files (images, fonts) are recorded whole: a new version replaces the file. The folders `.git/`, `bin/`,
  `obj/`, `node_modules/`, `.vs/`, `.idea/` are ignored. Extra
  patterns go in `.cgignore` (`dir/`, `*.ext`, names).
- A release is immutable. To change what shipped, create a new release.
- Withdrawing a change from one feature does not remove it from features that pulled it.
- `cg op undo` undoes the last operation of *this computer*, which may be a switch or a fetch;
  check `cg op log` first if it matters.
- Output is plain text meant for people; parse it by the shapes shown above, and rely on exit
  codes for success/failure.
