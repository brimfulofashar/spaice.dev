# ChangeGraph (`cg`) — guide for AI agents

This file tells an AI agent how to drive `cg`, the ChangeGraph CLI, from a shell. `cg` works in a git repository:
features are its branches, releases are commits with tags, and git keeps working beside it, but need not be installed. It assumes you know nothing about the tool. Read it once before the first `cg` command.
The same text is printed by `cg help ai`. Copy this file into a project as `AGENTS.md` (or
`CLAUDE.md`, `.github/copilot-instructions.md`, ...) so agents working there find it.

---

## 1. Rules that matter most

1. **Never run bare `cg`.** With no arguments it starts an interactive shell and waits for
   input. Always pass a command: `cg status`, `cg record -m "..."`, etc.
2. **Run `cg` from inside the project folder** (any subfolder works; `cg` looks upward for `.git/`).
3. **Never edit, move or delete anything inside `.git/`** (`.git/cg` is ChangeGraph's own data). Use commands.
4. **Edit files normally, then record.** `cg record -m "<why>"` commits everything in the folder, new files
   included, to the current feature's branch. `git commit` does as well: `cg` reads such commits the next time it runs.
5. **Before `feature switch` or an undo, make sure there are no
   unrecorded edits** (`cg status` says "No unrecorded edits."). Record or `cg discard` first;
   these commands refuse otherwise, so nothing is overwritten.
6. **Check the exit code.** `0` = success. `1` = error (message on stderr starting `error:`; nothing
   was changed). `2` = `release trial` found conflicts (or `release create --allow-conflicts` created a
   release with conflicts), `fetch --merge` or `feature adopt` found some, `feature check` found something, or `verify` found damage. Warnings do not change the exit code:
   read the output of `release trial` and `record` for `warning:` and `breaks together:`. The exit code is also `0` when a release trial
   finds that features break each other (only a `warning:` says so), when `pull` leaves conflict markers in a file (run `cg status` after it),
   and when there was `Nothing to record.`
7. **Use `cg push` and `cg fetch --merge`** to share. They work with any git server, and git's own commands do as well. Do not merge a
   feature into another branch to release it, and never commit to the branch `latest`: `cg release create` combines features and moves `latest`.
8. **Write a real intent** with every record (`-m`): one sentence saying *why*, e.g.
   `"Apply 10% discount to cart total"`. One logical change per record.
9. **Ids accept unique prefixes.** `cnx98p29j` can be given as `cnx98`. Ids starting with `c` are
   changes, `g` are recording groups (all changes of one record), `o` are operations, `u` are units.
10. **Declare what the code does not show.** `cg` finds dependencies in code by itself. When an edit
    relies on something it cannot see (a table named in a string, a config key, a route, a file in another
    language, a migration that must ship with it), add `--needs` to the record (section 6.10).
11. **Before you change code that others wrote, ask why it is so.** `cg log --symbol Order.Refund` says who changed it, why, and
    in which feature or release; `cg map Order.Refund` says what uses it.
12. **Do not copy another feature's code into yours to make it compile.** Features are isolated: when `/Banner` uses `Cta.Show` from `/CTA`,
    its branch does not have that class, and that is right. `cg record` links the two (`link: ...`), and a release takes `/CTA` along.
    To build, run `cg feature export <folder>` and build there (section 6.11).
13. **Say why, for whoever comes next.** Work for a task: `cg task new "<title>" --link <issue>` once (or `cg task start <task>` if `cg task list` has it), then give every
    `cg record` an `--about` that says what it does *for that task*, with `--by <your model name>`. For a file that you add, or whose job you change, say what it is
    for: `cg purpose <file> -m "..." --by <your model name>`. Before you change a file, read `cg purpose <file>` (section 6.12).
14. **Never share a conversation on your own.** `cg task talk` keeps it on this computer. `--share` and `cg task share` give it to everyone who can read the repository, for good:
    only when the user asks, and after looking for passwords, keys and private things in it.
15. **When unsure of a command's options, run `cg help <command>`** (e.g. `cg help release`).
    It never changes anything.

---

## 2. Mental model

| Concept | What it is |
|---|---|
| **Unit** | A piece of code: file, namespace, class, method, field, function, ... (found by a grammar per language, 23 languages). Changes are per unit, not per file. |
| **Change** | One immutable edit to one unit, with a permanent id (`c...`), an intent, an author and dependencies on the changes it builds on. |
| **Recording / group** | One `cg record` makes one change per edited unit, all sharing a group id (`g...`) and the intent. |
| **Release** | A fixed, named set of changes (`r0`, `r1`, ...) with the files they give: a git commit and a tag of that name. The commit `cg init` starts at is `r0`. Each is built on another one, named with `--on`. Releases never change; the branch `latest` is at the one the next usually builds on. |
| **Link** | `/Banner`'s code uses something that only `/CTA` has. `cg` finds this itself and keeps it with the feature, in no commit. When `/Banner` is released, the branch of `/CTA` comes along; not the other way round. What only the tests of `/Banner` use does not come along: `the tests of '/Banner' also use '/CTA'`. |
| **Feature** | A git branch, seen as a set of changes on top of a release (top-level features) or on top of a parent feature (nested ones). Features are **paths like folders**: `/main`, `/main/Feature1`, `/Discount/Rounding`. A nested feature sees everything its parent has, live. The branch has the feature's name, with `+` before a nested one: `/main/Feature1` is the branch `main+Feature1`. |
| **Current feature** | The branch that is checked out. `cg status` names it. Recording adds changes to it. |
| **Branches of others** | After `cg fetch`, a branch that only `origin` has is a feature as well. It can be checked, pulled from and released; `cg feature switch` makes the branch here first. |
| **Task** | What recordings are for (`t...`). A recording can have a **description** (what it does for the task), a task can have **conversations** (`k...`), and a file has a **purpose**. `cg` stores them; it never writes them itself. |
| **Operation log** | Every command that changes the repository is logged and can be undone, restored to or reverted; the branches follow. What was done with git is in it as `git`. |

Feature path rules (for every `<path>` argument):
- `Sub1` = child of the current feature; `..` = parent; `../Sibling`; `/Name` = top level.
- A path without a leading `/`, `.` or `..` that is not a child of the current feature is looked
  up from the top level. So `main` and `Feature2/Sub` work from anywhere. **Prefer absolute paths
  (`/main/Feature1`) in automation**: they always mean the same thing.
- `/` is the root above all features; it is not a feature.
- Names: letters, digits, `-`, `_`, `.`. `/fix/login` is a top-level feature when there is no feature `/fix`.

### Supported languages

Code in these languages is split into units, and `cg` links uses to declarations. "Found" is the share of uses it
links with certainty, on the projects measured; the last column is what `cg feature check` compares in calls
(argument names too, where the language has them).

| Language | Files | Found | Calls are checked by |
|---|---|---|---|
| C# | .cs .csx | 95.7–97.9% | types and number |
| Java | .java | 97.5% | types and number |
| Go | .go | 98.4% | types and number |
| Kotlin | .kt .kts | 92.3% | types and number |
| Swift | .swift | 94.3% | types and number |
| Rust | .rs | 90.7% | types and number |
| Scala | .scala .sc | 89.7–93.8% | types and number |
| Dart | .dart | 98.2–98.7% | types and number |
| TypeScript | .ts .tsx .mts .cts | 94.2% | types and number |
| PHP | .php .phtml .php8 | 99.4% | types and number |
| Python | .py .pyi | 96.1% | types and number |
| C++ | .cpp .cc .cxx .c++ .hpp .hh .hxx .ipp .tpp | 97.3% | types (only the project's own) and number |
| C | .c .h | 96.5% | number |
| JavaScript | .js .mjs .cjs .jsx | 96.6–98.8% | number |
| SQL | .sql .ddl .pgsql .psql | 99.2–100% | number |
| Lua | .lua | 98.8% | number |
| R | .r .R | 100% | number |
| Bash | .sh .bash .zsh .ksh | 99.5% | removed or renamed functions only |
| PowerShell | .ps1 .psm1 .psd1 | 99.8% | removed or renamed functions only |
| Razor (MVC, Razor Pages, Blazor) | .cshtml .razor | 98.1–99.6% | as in C#, and what a page loads and names |
| Vue | .vue | 91.8–97.6% | as in TypeScript, and what a component takes and gives |
| HTML | .html .htm | 88–100% of the style rules | removed or renamed files, classes, ids and functions |
| CSS | .css | – | removed files, classes, animations and variables |

In pages, links also go to the files they load (`<script src>`, `<link href>`, `<partial name>`, layouts), from classes
and ids to style rules, from `onclick` and `asp-action` to functions and actions, and from component tags (Blazor, React, Vue, Angular)
to components and their parameters. The templates of Vue and Angular are read as code
of their component. So a page that is pulled brings its script, its style rules and its partial views along; do not
declare those. Not seen: addresses put together at run time, SCSS, and what a bundler renames.

Any other UTF-8 text file is versioned as one unit, without links unless a page loads it: when code depends on one (a
config key, a template), declare it (6.10). `*.min.js` and `*.min.css` are one unit too.

---

## 3. Reading state (safe: these never change anything)

| Command | Use it to | Output shape |
|---|---|---|
| `cg status` | see the current feature, unrecorded edits, conflicts, unread notices | `On feature '/main' (base r0)` then `Unrecorded edits:` lines `  edit method Total`, or `No unrecorded edits.`; conflicts as `Conflict in <file> <unit>: <changeA> vs <changeB> (edit and record to resolve)` |
| `cg feature list [<path>] [-r] [--all]` | see features; `--all` = whole tree; `*` marks the current one | indented tree, `Name/` has sub-features, `N changes` |
| `cg task list` / `cg task show <task>` | the tasks (`*`: the one that recordings are for) / one task: its recordings, what they do for it, their files, its conversations. `rejected in /<feature>`: it was turned down, so don't take it up unasked. `<task>`: id, link, issue key or title | `* <group>  <date>  <author>  "<intent>"  [/<feature>]`, the description, `    file <path>` lines, `  conversation <id>  <name>` |
| `cg task read <conversation>` | a conversation, word for word | the text |
| `cg purpose [<file>] [--missing]` | what a file is for; without a file: all of them; `--missing`: those of which nobody has said it | `<path>: <text>`; one per line with `--missing` |
| `cg log --symbol <name>` | why a class, method or file is as it is: every change to it from every feature, the newest first. Read it before you change code whose purpose is not clear | `<kind> <name>  (<file>)`, then `* <date>  <author>  "<intent>"  [in <release>]` or `[not released, in /<feature>]`, then `    <change>  <summary>` lines |
| `cg log [--feature <path>]` | a feature's own recordings, in the order they were made | `* <group>  <date>  <author>  "<intent>"`, then `    task: ...` and `    about: ...` if somebody said so, then `    <change>  <summary>` lines |
| `cg show <change>` | one change: intent, author, operations, dependencies | |
| `cg deps <change>` | what a change depends on and what depends on it | `  <change>  <summary>  (<reason>)`; `- not needed, Ann decided: ...` when somebody denied it |
| `cg deps decisions [--all]` | what people decided about dependencies and breaks | `<decision>  A does not need B: <reason>`, then who, when, and `- open again: ...` when it no longer counts |
| `cg verify` | is everything in `.git/cg` whole, and as git's commits say? Run it when a command says something is damaged or missing | `Everything is in order.`, or `  problem: ...` lines and exit code 2. (`cg verify --repair` does change `.git/cg`: it reads what is lost from the commits again) |
| `cg symbols [<file>]` | units of the current feature with ids and last change | `  method Total  u767whrc5  last edit cnx98p29j` |
| `cg notices [--feature <path>]` | notices: a change you carry was edited elsewhere, revoked or superseded | |
| `cg feature needs [<path>]` | what a feature uses that only other features have, what has changed there since, and what comes along when it is released | `  /CTA`, then `    A.B uses C.D` lines, `    changed since: C.D ...`, `  not certain: ...` |
| `cg release list` / `cg release show <name>` | releases, the newest first / one with its features and files | `r2  <date>  <commit>  on r1: /Banner, (/CTA)  <- latest`; in brackets: came along |
| `cg op log` | this computer's operations (newest first) | `<op>  <time>  <command>  <description>` |
| `cg map <name> [--sure]` | what a function, type or field uses and what uses it, across files (`refund` or `Order.refund`); check it before editing shared code | `method Order.Refund  Order.cs:15` then `  uses` and `  used by` lists; `(guess: ...)` marks uncertain links, `--sure` leaves them out |
| `cg map` / `cg map --json <file>` | totals and the most used symbols / every symbol and link as JSON (`--folder <dir>`: any folder, no repository needed; `--all`: also files that a `.gitattributes` line such as `samples/** -cg-map` leaves out) | |
| `cg outline <file>` | how a file splits into units (no repository needed) | |
| `cg languages` | the languages whose files are split into units; other files are one unit each | |

To get ids from output: change ids are the first token of indented lines in `cg log`
(`    cnx98p29j  edit method Total`); group ids follow `* `; operation ids are the first token
of `cg op log` lines.

---

## 4. Changing state — command reference

### Starting
| Command | Notes |
|---|---|
| `cg clone <address> [<folder>]` | Get a repository, with every branch as a feature: `https://...`, `user@host:path` or a folder. If nobody has started ChangeGraph in it, it says so: `cg init` there. With no terminal to ask at, a login has to be known to git's credential helper or Windows. |
| `cg init [--from <commit>] [--force]` | Start ChangeGraph in this git repository: the commit that is checked out (or one a little earlier, where branches split off, or `--from`) becomes release `r0`, and every branch a feature. In a clone where somebody has done this, it starts where they did. In a folder without git it makes the repository. Run it in the project folder. Refuses a home folder, a drive root, a folder of projects and a subfolder of a repository unless `--force`. |

### Working
| Command | Notes |
|---|---|
| `cg record -m "<intent>" [--author <name>] [--needs "<user> -> <thing>: <reason>"]...` | Commit all edits in the working folder to the current feature's branch. Output lists one change per edited unit, what each depends on, and the group id. `--needs` may be repeated. The author is git's `user.name`; `--author`, or the environment variable `CG_AUTHOR` for every command, says another one, also with `cg deps deny`, `require` and `retract`. Name yourself only if the user wants that. |
| `cg discard` | Throw away unrecorded edits (files go back to the last recording, new files are deleted). Irreversible for those edits. |

### Features
| Command | Notes |
|---|---|
| `cg feature new <path> [--base <release>] [--switch]` | Create a feature. `/Name` = top level on the latest release (or `--base r3`); `Sub` = child of the current feature. `--switch` = make it current. |
| `cg feature switch <path>` | Make it current; rewrites the working folder to its files. Needs no unrecorded edits. |
| `cg feature rename <path> <new name>` | Only the last part of the name changes. Sub-features, current feature and branch follow. |
| `cg feature delete <path> [-r] [--force]` | Not the current feature (or one containing it). `-r` also deletes sub-features. Refuses if it holds the only copy of recorded work unless `--force` (changes stay stored; `cg op undo` restores). |
| `cg feature land [<path>]` | Move a nested feature's own changes into its parent (default: current feature). |
| `cg feature rebase [<path>] --onto <release>` | Move a top-level feature onto another release (nested features follow their parent). |
| `cg feature adopt <branch>` | Make a feature of a branch that starts before the first release: merges that release into it and checks it out. Needs no unrecorded edits. Exit 2 on conflicts (6.6). |
| `cg feature depend <on> [--feature <path>]` | Say that a feature needs another one where `cg` is not certain (`not certain: ...`) or the code does not show it. Copies nothing. Again: the feature fits what the other one has changed since. |
| `cg feature undepend <on> [--feature <path>]` | Take that back. What the code uses stays linked. |
| `cg feature export <folder> [--feature <path>]` | Write the feature with those it needs into a folder outside the project, to build and test it. Edits that are not recorded yet count. Repeat it after each edit: only what differs is written. |
| `cg feature check [<path> <path>...] [--all]` | Do these features (default: all) work together? Combines their recorded changes in memory and lists `breaks:` lines: calls that no longer fit (number, names or types of the arguments), uses of what another feature removed, renamed or moved, classes missing what an interface now asks for. Changes nothing. Exit 2 if there are breaks or conflicts. Not a build: assignments, return values and behaviour are not checked. |

### Moving and undoing changes
| Command | Notes |
|---|---|
| `cg pull <from> --symbol <name> [--into <path>] [--dry-run]` | Bring the changes behind one symbol (e.g. a method name) from another feature, plus only what they need. Use `--dry-run` first to see what would come. |
| `cg pull <from> --change <id> [--change <id>...] [--into <path>] [--dry-run]` | Bring specific changes and their dependencies. |
| `cg withdraw <change\|group> [--from <path>] [-m "<reason>"] [--with-dependents]` | Remove a change (or a whole recording via its group id) from one feature. `--with-dependents` also removes later changes that build on it. Features that pulled it keep it. |
| `cg revoke <change> -m "<reason>"` | Mark a change as wrong; every feature holding it gets a notice. Removes nothing. |
| `cg supersede <old> --by <new> -m "<reason>"` | Tell every holder of `<old>` that `<new>` replaces it. |
| `cg notices [--feature <path>] --ack` | Mark notices read. |

### Other repositories
| Command | Notes |
|---|---|
| `cg push [<remote>] [--all]` | Push the current feature's branch; `--all`: every feature and release. Exit 1 when it is refused: others have pushed, so `cg fetch --merge`, look at the result, and push again. `--force` overwrites their work: only when the user asks for it. |
| `cg push [<remote>] --remove <branch>` | Remove a branch there. Ask the user first. |
| `cg fetch [<remote>]` | Get what others have pushed. Changes none of your branches; says which have moved on there. `--prune`: forget branches that are gone there. |
| `cg fetch [<remote>] --merge [--all]` | The same, and bring it into the current feature and its parents (`--all`: every feature). Needs no unrecorded edits. Exit 2 when both sides changed the same unit: resolve it (6.6). |
| `cg remote list`, `add <name> <address>`, `move <name> <address>`, `remove <name>` | The other repositories this one knows. |

### Releases
| Command | Notes |
|---|---|
| `cg release trial --on <release> [--features <a,b>] [--changes <id,id>] [--with <release>]` | What a release would have: `/Pay adds:` with its recordings, `with /CTA: needed by /Banner` for what comes along, `without what the latest release has: ...`, conflicts and warnings. Changes nothing. Exit 2 if conflicts. **Always run before `create`.** |
| `cg release create <name> --on <release> [--features <a,b>] [--changes <id,id>] [--with <release>] [--latest] [--allow-conflicts]` | Create it: everything `--on` has, the features (comma-separated paths; nested features bring their parents), and those they need. `--on` is required: the latest release to add to it, `r0` for a fresh one, an older one for a hotfix. A feature is taken as it is now; `/CTA@g9gdm9xtv` takes it up to and including that recording and nothing after it, also when `/CTA` is only needed by others. `--changes` takes single recordings (`g...`) or changes without the rest of their feature, and only what they build on. `--with r1.1` adds what `r1.1` has and the release it was made on does not. Refuses (exit 1, listing them) on conflicts unless `--allow-conflicts`. Makes a commit and a tag of that name. The branch `latest` moves when `--on` is the latest release, or with `--latest`. Names: e.g. `r1`, `v2.3`. |
| `cg release export <name> <dir>` | Write a release's files to a folder. |

### Operation log
| Command | Notes |
|---|---|
| `cg op undo` | Undo the last operation (undo again = redo). Needs no unrecorded edits. If that was `git`, it takes the commits off the branch again: look at `cg op log` first. |
| `cg op revert <op>` | Reverse one past operation and keep everything after it. **Prefer this to `restore`.** |
| `cg op restore <op>` | Put all features/releases back as right after `<op>`. Everything later is undone. Use only when that is really intended. |

---

## 5. Decision guide

| The user wants to... | Do |
|---|---|
| put an existing folder under ChangeGraph | `cg init` |
| work on a project someone already shared | `cg clone <address>` |
| make a change | edit files → `cg status` → `cg record -m "<why>"` |
| work on something separately | `cg feature new /Name --switch` (or `Sub --switch` for a child of the current feature) |
| see what a feature has | `cg log --feature <path>` |
| work on an issue or a request | `cg task new "<title>" --link <issue>` → edit → `cg record -m "<why>" --about "<what it does for the task>" --by <model>` |
| say what a file is for | `cg purpose <file> -m "<text>" --by <model>` |
| see what was done for an issue | `cg task show <issue>` |
| see why code is as it is | `cg log --symbol Order.Refund`, then `cg show <change>` |
| copy one function's work from another feature | `cg pull <from> --symbol <Name> --dry-run`, then without `--dry-run` |
| undo the last thing done | `cg op undo` |
| remove a recording from a feature | `cg log` → group id → `cg withdraw <group> --with-dependents -m "<reason>"` |
| undo something a teammate did | `cg fetch --merge` → `cg log --feature <path>` → `cg withdraw <group> --with-dependents` → `cg push` |
| combine features into a release | `cg release list` → `cg release trial --on <release> --features ...` → resolve conflicts → `cg release create <name> --on <release> --features ...` |
| add to what is live | `--on` the latest release |
| release only some features and nothing else | `--on r0`; add `--latest` if it is what goes live |
| release something while a feature it needs is unfinished | `cg log --feature /CTA` → pick the last recording that is ready → `cg release trial --on <release> --features /Banner,/CTA@<group>`. Work on the branch goes on |
| fix a release that is out | fix it in the feature the bug is in (`cg feature switch /Pay`), record it by itself → `cg release trial --on r1 --changes <group>` → `cg release create r1.1 --on r1 --changes <group>`. No separate feature is needed |
| get that fix into the next release | `cg release create r4 --on r3 --with r1.1 --features ...` |
| get a release onto GitHub | `cg release create <name> ...`, then `cg push --all` |
| find out whether features break each other | `cg feature check`; fix it in the feature named in `(from '...')`, after taking the change it names (`cg pull <other> --change <id>`) |
| use something another feature adds | just use it and record; read the `link:` line. Build with `cg feature export` (6.11) |
| let CI/reviewers see a feature | `cg push` |
| share work with the team | `cg push` (the current feature), `cg push --all` |
| get the team's work | `cg fetch --merge` (their branches are features then, and the current one has their commits) |

---

## 6. Recipes

### 6.1 Start in a repository, and share the start
```sh
cd <project>
cg init
cg push --all             # every feature, and the tag r0, which tells everyone where the history starts
```

### 6.2 Implement a task in its own feature
```sh
cg status                                  # expect "No unrecorded edits."
cg feature new /Discount --switch
# ... edit files ...
cg status                                  # lists edited units
cg record -m "Apply 10% discount to cart total"
cg push                                    # if there is a remote
```

### 6.3 Nested work
```sh
cg feature switch /Discount
cg feature new Rounding --switch           # creates /Discount/Rounding
# edit, record ...
cg feature land                            # optional: move its changes up into /Discount
```

### 6.4 Release
```sh
cg feature check                                 # does anything break between features?
cg release list                                  # which one to build on; ask the user if it is not clear
cg release trial --on r0 --features /main,/Discount      # exit 0 = no conflicts, 2 = conflicts
cg release create r1 --on r0 --features /main,/Discount
cg push --all
```
If the trial reports `CONFLICT <file> <unit>: <A> vs <B>`, resolve it (6.6) in a feature that
has both sides, then trial again. Tell the user what came along (`with /...`), what the release lacks (`without ...`), and every `warning:`.
`r1.1 was made on r1 and has part of /Pay, which this release does not` means that a fix would be lost: ask whether to add `--with r1.1`.

A feature that is not finished can be in a release up to a recording that is:
```sh
cg log --feature /CTA                                         # group ids, oldest first
cg release trial --on r3 --features /Banner,/CTA@g98dk87ir    # "4 later recording(s) stay out"
```
`'/Banner' needs Cta.Show, which is not in it: '/CTA' stops at g98dk87ir, and would have to go on to gatw5tbny` means that the recording is too early:
use the one it names, or ask the user. `all of '/CTA' comes along, and not only what you named` means that `--changes` was not enough: use `/CTA@<group>`.
Run `cg fetch` before a trial. `/Pay: origin has 2 commit(s) that are not in yours, so they are not in this release` means that teammates have pushed work which
this release would lack: ask the user, and `cg fetch --merge --all` brings it in (exit 2: conflicts to resolve first). Then trial again.

A pin holds for that one release. `/CTA is still at g98dk87ir "Call to action": 3 later recording(s) are not in it` in a later one is no error: tell the user, who may want
to select `/CTA` again, without `@`, to take all of it.
What `--on` already has of a feature stays, so a feature that is in it needs no `@` unless something newer of it is needed.

A hotfix, when `/Pay` has other new work and `r2` and `r3` are out already:
```sh
cg feature switch /Pay                           # fix the bug where it is, and record only that
cg record -m "Fix the fee"                       # note the group id
cg release trial --on r1 --changes g9gdm9xtv     # "what you chose builds on it" marks what comes along; tell the user
cg release create r1.1 --on r1 --changes g9gdm9xtv
cg release create r4 --on r3 --with r1.1 --features /Next
```
If more comes along than belongs in a hotfix, make the fix on the old code: `cg feature new /PayFix --base r1 --switch`.

### 6.5 Sync with the team
```sh
cg status            # record or discard first
cg fetch --merge     # everyone's branches and releases, and what others did on this one; also marks, notices and links
cg status            # says if anything conflicts
cg push
```

### 6.6 Resolve a conflict
A conflict appears in a feature that holds two changes editing the same unit differently
(after a `cg pull` or `cg fetch --merge`, or in a release trial). The working file then contains markers:
```text
<<<<<<< cnx98p29j
    public decimal Total(decimal a) => a * 0.9m;
=======
    public decimal Total(decimal a) => a + 1;
>>>>>>> cm7e4fwmy
```
To resolve: edit the file to the correct code (remove all marker lines), then
`cg record -m "Resolve Total: keep discount"`. `cg status` should then show no conflict. The
resolution is stored and reused wherever the same changes meet (also for teammates after a
`cg push`). To resolve a release conflict, pull one side into the feature that has the other
(`cg pull /Other --symbol Total`), resolve there, then trial the release again.

### 6.7 Undo a teammate's broken commit
```sh
cg fetch --merge
cg log --feature /main                                  # find the recording's group id (g...)
cg withdraw <group> --from /main --with-dependents -m "Broke the build"
cg push
```
If it is already in a release, make a new release without it; releases never change.

### 6.8 Merges and rebases made with git
They are understood: a merge has what both sides had, and rebased commits keep their changes. `git merge <release>` on a
feature's branch makes the feature build on that release. While a merge or rebase waits to be finished, `cg` refuses to change
anything else: edit the marked files, then `cg record -m "<how>"`; or `cg discard` takes it back (that throws away unrecorded edits: ask the user).

### 6.9 `.git/cg` is lost or damaged
```sh
cg verify --repair       # reads what is missing from the commits again
cg init                  # when the whole folder is gone
```
Commits, branches and releases are git's and not affected.

### 6.10 Declare a dependency the code does not show
```sh
cg record -m "Checkout reads orders" --needs "Checkout.Pay -> db/orders.sql: reads the table"
```
- Left of `->`: a symbol edited in this recording. Leave it and the arrow out to mean every edit in it.
- Right of `->`: a symbol (`Order.Refund`) or a file, which must exist. After `: `, a short reason.
- Declare only real needs: a pull, release or withdraw then moves both together. Calls, types and imports
  in the same language are found without it, so do not declare those.
- `check: ... declares that it needs X, which was removed` (or `is now called`) in a later record means:
  look whether the code named there still works.

After the recording, or for code that is older: `cg deps require <code> <other> -m "<reason>"`.

### 6.10b When cg is wrong about a dependency or a break
```sh
cg deps deny Till.Pay Billing.Refund -m "order is a parcel"   # cg took a name for a use: it no longer comes along
cg feature check --accept b43fpw2n5 -m "never shipped together"   # the [b...] behind a `breaks:` line
cg deps decisions                                             # what holds, and what is open again
cg deps retract <decision> -m "<reason>"
```
- Look at the code first: `(by name)` dependencies are guesses, the others are nearly always right.
- Accept a break only when the user agrees: everyone else stops seeing it too. Fixing the code is better.
- `check: ... decided that A does not need B ...; the code has changed` in a record: look again, and deny again if it still holds.

### 6.11 Use another feature's code
```sh
cg feature switch /Banner
# ... write code that uses Cta.Show, which only /CTA has. Do not add that class here ...
cg feature export ../banner-build && dotnet build ../banner-build     # your edits and /CTA together; repeat as you go
cg record -m "Show the offer in the banner"                           # link: Banner.Draw uses Cta.Show: '/CTA' comes along ...
cg feature needs                                                      # all of it, and what has changed since
```
- To read the other feature's code: `cg log --symbol Cta.Show`, or look into the exported folder. Never edit there: it is overwritten.
- Found nothing (`link:` is missing) although the code uses it: is `/CTA` recorded, and fetched (`cg fetch`)?
- `not certain: ... may use method X of '/CTA'`, or `which '/A' and '/B' each have`: look at the code, then `cg feature depend /CTA`; if it is
  something else: `cg deps deny <code> <other> -m "<reason>"`.
- The code does not show it (a route, a name in a text): `cg feature depend /CTA`, or for one thing `cg deps require <code> <other> -m "<reason>"`.
- `changed since: Cta.Show ...` or `breaks together: ...`: adapt your code and record; if it fits as it is, `cg feature depend /CTA` says so.
- An edit to something of `/CTA` belongs into `/CTA`: switch there.

`cg deps <change>` shows why each dependency is there: `uses 'X'` is certain, `uses 'X' (by name)` is one of
the things called X, `declared: X` was declared.

---

### 6.12 Say why code is as it is
```sh
cg task list                                       # is it there already? then: cg task start <task>
cg task new "Fee is a hundred times too high" -m "Customers pay 200%." --link https://acme.example/issues/SHOP-12
# edit files ...
cg record -m "Fix the fee" --about "The rate was a percentage used as a factor; now it is a fraction." --by claude-opus-5-6
cg purpose src/Pay.cs -m "Works out what a payment costs." --by claude-opus-5-6
cg task stop                                       # when it is done, so that other work is not counted to it
```
- `--about`: what this recording does for the task, in one to five sentences. Not a list of edits (`cg` has those), and not the intent again.
- A purpose is one to three sentences on what the file is responsible for, and what does not belong into it. No history. Say it again when that has changed.
- Forgot it? `cg describe <group> -m "..." --task <task> --by <model>`. The last word counts.
- A conversation: write it to a text file outside the project, then `cg task talk <task> <file> --by <model>`, or pipe it in with `-` as the file. The same `--name` replaces the one before. It stays on this computer (rule 14).
- Do not make things up: when you do not know what a file is for, leave it out.

---

## 7. Errors and what to do

| Message contains | Meaning | Do |
|---|---|---|
| `Another cg command is still running here` | it waited a minute for another command | wait for that one, then repeat; do not delete anything in `.git/cg` |
| `... is missing from cg's data` / `is damaged` | a file in `.git/cg` was lost or damaged | `cg verify`, then `cg verify --repair`; tell the user what is left |
| `note: the last command was cut off ...` | an earlier command was killed; it was taken back or finished | check `cg status`; repeat the earlier command if needed |
| `Not inside a git repository` / `has not been started` | no repository here, or none that `cg init` was run in | `cd` into the project, or `cg init` |
| `git is at a commit and not on a branch` | a detached HEAD | `cg feature switch <path>` |
| `is not a feature: it starts before the first release` | the branch split off before `r0` | `cg feature adopt <branch>`; exit code 2 means conflicts: resolve them (6.6) |
| `A merge is not finished` (or rebase, ...) | a merge stopped at a conflict | edit the marked files, then `cg record -m "<how>"`; or `cg discard` |
| `There is a branch ..., so git cannot have one called ...` | git cannot have `fix` and `fix/login` | choose another name |
| `unrecorded edits` / `Record them (cg record) or discard them (cg discard) first` | working folder has edits | `cg record -m "..."` (or `cg discard` if they are unwanted) and retry |
| `Unknown feature '...': neither ... nor ...` | path matched nothing | `cg feature list --all`; use an absolute path |
| `There is no task '...'` | nothing of that id, link or title | `cg task list` |
| `/... has no file '...'` | `cg purpose` before the file was recorded, or in another feature | record it first |
| `matches N operations` / `No change or group matches` | id prefix wrong or ambiguous | copy a longer id from `cg log` / `cg op log` |
| `has N unresolved conflict(s)` | release blocked by conflicts | resolve (6.6), or pass `--allow-conflicts` / `--force` only if the user asked |
| `is the current feature` / `contains the current feature` | can't delete what you are in | `cg feature switch /main` first |
| `has sub-features` | delete needs `-r` | add `-r` if the user wants them deleted |
| `in no release and no other feature` | delete would orphan work | ask the user; `--force` only with consent |
| `--needs: nothing is called` / `could be` | the declared target does not exist or is ambiguous; nothing was recorded | write more of its name (`Order.Refund`) or a file path |
| `has no option --x; did you mean --y?` / `needs a value` / `does not take '...'` | mistyped option or argument; nothing was done | fix it; `cg help <command>`. Quote text with spaces |
| `already sees everything in it` | a feature has all that the one it sits in has | nothing to do |
| `Say which release to build on: --on <release>` | releases are listed below it | add `--on`; if it is not clear which, ask the user |
| `is not empty, and what is in it is not from 'cg feature export'` | it would mix with somebody's files | choose an empty or new folder outside the project |
| `cg init` refuses the folder | it is a home folder, a drive root, a folder of projects, or inside another repository | go to the project's own folder |
| `Unknown command` | wrong command name | `cg help` |

Never use `--force`, `--allow-conflicts`, `feature delete --force`, `cg discard` or `cg op restore`
without the user's agreement: they skip a safety check or throw work away.

---

## 8. Things that are not obvious

- `cg` shares nothing by itself: run `cg push` and `cg fetch`. They also carry revoked and superseded marks, notices, decisions
  and the links between features, which git's own push and fetch leave behind. At GitHub and other git servers they are kept under `refs/cg/data`: never
  edit, merge or delete that yourself.
- `cg fetch` leaves your own branches as they are, unless you add `--merge`; it says which of them have new commits elsewhere.
- A branch that uses another feature's code does not build by itself, on a build server either. That is meant: build a release, or what `cg feature export` writes.
- Recording is per unit: editing two methods makes two changes in one group.
- What `.gitignore` says is ignored. Images and other files that are not text are versioned as a whole.
- Several `cg` commands may run at the same time: those that change something wait for each other (a minute, or
  `CG_LOCK_WAIT` seconds). Never delete `.git/cg/lock`.
- Lines starting with `note:` go to stderr and are not errors.
- `cg map` reads the working folder, so it knows the current feature only: `Nothing called '...'` may mean that the code is in another one.
  `cg log --symbol` looks in all of them.
- A new top-level feature starts on the latest release, unless `--base` names another.
- The first `cg map` and `cg record` of a new version of `cg` are slow once.
- A newer `cg` can divide a file better than the one that recorded it. The first edit of such a file then lists more changes than you made (`edit class ...`,
  `add method ...` for code that was there). That is no mistake, and nothing is lost; when two features do it with the same file, resolve the conflict (6.6).
- A guide that speaks of `.cg/`, a `cg-data` branch, `cg release publish`, `cg remote push` or `cg remote fetch` is for an old version. Replace it with the output of `cg help ai`.
- A release is immutable. To change what shipped, create a new release.
- Withdrawing a change from one feature does not remove it from features that pulled it.
- `cg op undo` undoes the last operation, which may be a switch or commits made with git;
  check `cg op log` first if it matters.
- Output is plain text meant for people; parse it by the shapes shown above, and rely on exit
  codes for success/failure.
