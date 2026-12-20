# ChangeGraph

A prototype version-control system in C# built around **changes instead of snapshots**:

- Every edit is recorded as an immutable **change** with a stable id, an intent, and
  dependency edges to the changes it relies on.
- Code is understood as **units** (namespaces, classes, methods, fields, ...) found by a
  **language-agnostic parser** driven by one formal grammar per language, written in the
  W3C EBNF notation of the [Railroad Diagram Generator](https://www.bottlecaps.de/rr/ui)
  (20 languages are included). Changes are per symbol, not per file. Pure .NET: no native
  code and no packages.
- A **feature** is a long-lived, never-closing set of changes on top of a release.
  Features nest (`FeatureA/SubFeature1`); a sub-feature builds on its parent, live.
- A **release** is a chosen combination of features, computed and stored as one
  snapshot with a hash. Trunk is something you compute, not something you work on.

It stores its own data in `.cg/`. Teams share it through any git remote, such as GitHub,
where releases also appear as ordinary commits on `main` (see
[Sharing through git](#sharing-through-git-and-github)).

## What it does

| Idea | How it works here |
|---|---|
| Stable identity | Change ids never change, whatever feature or release they end up in. Combining features never duplicates work. |
| Semantic diff | Each file is split into units by the outline parser. One recording creates one change per affected unit, all sharing a group id and intent. |
| Dependency graph | Edges come from structure (parent, previous edit), from symbols (a change uses a name another change introduced), and from conflict resolutions. |
| Renames as intent | A rename is stored as an operation. When combined with a feature that still calls the old name, the call is rewritten (identifiers only, using the grammar). |
| Partial pull | `cg pull A --symbol RoundTax` brings the changes behind one symbol plus only what they need. |
| Scoped (forward) undo | `cg withdraw` removes a change from one feature. Features that pulled it keep it and one of them becomes its owner. |
| Undo with a reason | `revoke` (it is wrong) and `supersede` (use this fix) notify every holder without removing anything silently. |
| Changed under you | Editing a symbol notifies other features that carry or use it. |
| Conflicts | Stored, not blocking. A resolution is recorded for the pair of changes and reused automatically in every later combination that contains both. |
| Concurrent members | Two features adding members at the same spot both land; no conflict. |
| Same symbol, created twice | When two features each create the same file, namespace or class independently, combining them links the two into one symbol instead of duplicating or replacing it. Members such as methods link only when their text is identical, so overloads stay separate. `pull` shows linked changes as "already there". |
| Nested features | `FeatureA/SubFeature1` sees everything in `FeatureA` plus its own work, with no rebase when the parent moves on. `cg feature land` moves its changes up into the parent. If the parent withdraws a change the sub-feature's work depends on, the sub-feature adopts it instead of breaking. Releasing a sub-feature brings its parents. |
| Operation log | Every command is logged. `op undo` (itself undoable), `op restore`, and `op revert`, which reverses one past operation and keeps everything after it. The log is shared through the remote, so operations can be reverted or restored to from any computer. |

## Build and run

Needs only the .NET 10 SDK, on any OS. There are no NuGet packages and no native libraries.

```sh
dotnet build
dotnet run --project tests/ChangeGraph.Tests        # 46 tests, incl. randomized ones (the 6 sharing tests need git)
scripts/demo.sh                                       # walkthrough with the CLI
```

The CLI is `src/ChangeGraph.Cli/bin/Debug/net10.0/cg` (`cg.exe` on Windows; add the
folder to your PATH). Keep your projects in their own folders: `cg init` in the folder `cg`
is built into would record cg's own files.

**One file.** Publishing for a platform gives a single `cg.exe` (or `cg`) with the .NET
runtime and all the grammars inside, so nothing else needs to be installed or copied:

```sh
dotnet publish src/ChangeGraph.Cli -c Release -r win-x64 -o publish                         # about 35 MB
dotnet publish src/ChangeGraph.Cli -c Release -r win-x64 -o publish -p:SelfContained=false  # under 1 MB, needs .NET 10 installed
```

Use `linux-x64`, `osx-arm64` and so on for other platforms. The grammars are built into
ChangeGraph.Core.dll. To change them or add languages, `cg grammar export` writes them to a
`grammars` folder: one next to `cg` replaces the built-in set, and so does a folder named
by `CG_GRAMMAR_DIR`. `cg grammar check` says which set is in use. `CG_SEEDS=150 dotnet run --project tests/ChangeGraph.Tests -- Random`
runs the randomized tests harder. `CG_CORPUS=<folder>` adds a smoke test over real code:
every file in the folder must parse into well-nested units and survive removing and
restoring its top-level units with no drift.

### Parsing: one engine, one EBNF grammar per language

Every language goes through the same engine (`Syntax/Grammar`). Everything
language-specific lives in `grammars/<language>/outline.ebnf`, a formal grammar in the W3C
EBNF notation used by the [Railroad Diagram Generator](https://www.bottlecaps.de/rr/ui)
(rr, source at [github.com/GuntherRademacher/rr](https://github.com/GuntherRademacher/rr)):
paste a grammar there to see it as railroad diagrams. Each grammar follows its language's
current specification (table below) at declaration level: declarations are written out in
full (modifiers, names, parameter lists, type parameters, bases, bodies), while expressions
and statement bodies are matched as balanced bracket groups, because version control needs
the declarations, not the expressions.

The engine:

1. **Lexes** with one DFA. The grammar's token productions (after `<?TOKENS?>`) and every
   literal the syntax uses are compiled to deterministic automata (no regular expressions
   and no backtracking), and the longest match wins. Comments and strings are tokens, so
   braces, `;` and names inside them are never seen as code.
2. **Matches brackets** declared by `<?brackets ( ) [ ] { }?>`, so a body can be skipped in
   one step.
3. **Parses** the token stream with the grammar's syntax productions. The parser is a
   memoized recognizer that computes, for every rule and position, the set of positions where
   it can end (so ambiguity and backtracking cost nothing extra), pruned by FIRST sets, then
   derives one parse, preferring earlier alternatives. Left recursion is rejected when the
   grammar loads.
4. **Builds units** from productions annotated in their doc comments, attaches comment lines
   above them, and lists identifier tokens for references and renames.

Text that is not a declaration is matched by rules marked `@water` and skipped. If a file
still cannot be derived (a syntax error, or a construct the grammar does not know), the
engine parses the longest valid prefix, skips one token and continues, so one bad line
costs at most the unit around it. `cg outline <file> --trace` shows every unit, every
skipped region and every recovery.

**Annotations** go in a production's doc comment (`/** … */`). Doc comments follow rr's
rules exactly: a `/** … */` is a doc comment wherever a production may start next (between
productions, or where the current one may end), and then a production must follow it;
anywhere else (inside parentheses, between a name and `::=`, right after `-`) it is an
ordinary comment. Several doc comments in a row are fine: rr shows the first, and their
annotations are merged, the nearest one winning. An annotation in a `/** … */` that rr reads
as an ordinary comment is ignored, and `cg grammar check` warns about it. An annotation is
an `@` at the start of a word, so `user@host` and `'@interface'` are plain text.

| Annotation | Meaning |
|---|---|
| `@unit kind` | the production is a unit (`class`, `method`, …) |
| `@name rule` / `@name "text"` | its name is the text of the first `rule` (or token) inside it, or fixed text |
| `@container` | its members are units of their own |
| `@kind-if-named-like-parent constructor` | another kind when its name equals its parent's |
| `@unquote`, `@trim $`, `@strip-qualifier :`, `@until =` | clean the name: `"Order"` → `Order`, `$count` → `count`, `$env:PATH` → `PATH`, `VERSION=` → `VERSION` |
| `@water` | skipped text, never a unit; matches as much as it can |
| `@builtin group` / `any` / `closer` | one token or a whole bracket group / any token / a stray closing bracket |
| `@identifier`, `@comment` (on tokens) | identifier tokens; comments that attach to the unit below |

**Processing instructions**, which rr shows but ignores: `<?brackets …?>`,
`<?case-insensitive?>` (SQL, PowerShell), `<?layout offside?>` (indentation that makes
INDENT/DEDENT/NEWLINE tokens: Python, Scala 3, and `braces=open` for Scala's `{` regions),
`<?layout semicolons?>` (Go's automatic semicolons), and in syntax `<?eol?>`,
`<?sameline?>`, `<?adjacent?>` (line-sensitive grammars such as Ruby, R, Bash, Swift).

A few lexical constructs are not regular, so no EBNF can define them: nested comments,
raw strings with counted delimiters (`r#"…"#`, `R"x(…)x"`, `#"…"#`), here-documents, strings
with code inside (`"${a + "b"}"`), PostgreSQL `$tag$` bodies, regex literals that depend on
the previous token, shell case patterns. A token production names a built-in scanner for
them, e.g. `RawString ::= 'r' '#'* '"' … <?scanner raw-string?>`; its EBNF body is an
approximation that keeps the diagram readable.

#### Included languages

| Language | Specification followed | Extensions | Units |
|---|---|---|---|
| C# | C# 15 (.NET 11) | .cs .csx | namespace, class, record, struct, interface, enum, union, extension, delegate, event, indexer, operator, constructor, finalizer, method, property, field |
| JavaScript | ECMAScript 2026 | .js .mjs .cjs .jsx | class, function, method, field, variable |
| TypeScript | TypeScript 7 (language of 6.0) | .ts .tsx .mts .cts | namespace, class, interface, enum, type, function, method, property, variable |
| Python | Python 3.15 | .py .pyi | class, function, type, variable |
| Java | Java SE 27 | .java | module, class, interface, enum, record, annotation, constructor, method, field |
| Go | Go 1.27 | .go | function, method, struct, interface, type, const, var, field |
| Rust | Rust 1.100, 2024 edition | .rs | mod, impl, trait, struct, enum, union, fn, const, static, type, macro, item macros such as `test!(name, ...)` |
| C | C23 (ISO/IEC 9899:2024) | .c .h | struct, union, enum, typedef, function, prototype, variable |
| C++ | C++26 (N5050) | .cpp .cc .hpp ... | namespace, class, struct, union, enum, concept, alias, typedef, constructor, destructor, method, operator, field, function, prototype, variable |
| PHP | PHP 8.6 | .php .phtml | namespace, class, interface, trait, enum, function, method, property, const, case |
| Kotlin | Kotlin 2.4 | .kt .kts | class, object, interface, enum, typealias, constructor, function, property |
| Swift | Swift 6.4 | .swift | class, struct, enum, protocol, actor, extension, macro, init, deinit, subscript, function, typealias, associatedtype, case, property, variable |
| Ruby | Ruby 4.0 | .rb .rake .gemspec .ru | module, class, method, constant |
| Lua | Lua 5.5 | .lua | function, variable |
| Dart | Dart 3.14 | .dart | class, mixin, extension, enum, typedef, constructor, getter, setter, operator, method, field, function, variable |
| Scala | Scala 3.9 | .scala .sc | class, object, trait, enum, given, extension, type, def, val, var |
| R | R 4.6 | .r .R | function, variable, R6 and S4 classes, generics, methods |
| Bash | Bash 5.3 / POSIX.1-2024 | .sh .bash .zsh .ksh | function, variable |
| PowerShell | PowerShell 7 (Language Specification 3.0 + 5.0 classes) | .ps1 .psm1 .psd1 | function, filter, class, enum, constructor, method, property, variable |
| SQL | SQL:2023 + PostgreSQL, MySQL, T-SQL, SQLite, Oracle forms | .sql .ddl .pgsql | schema, table, view, index, function, procedure, trigger, type, sequence, domain, aggregate, package, ... |

`cg grammar check` loads every grammar and reports errors and unused rules; `cg languages`
shows whether each loads. A test checks that every grammar is valid rr notation: rr's grammar of its notation
(`Parser.ebnf` from the [rr sources](https://github.com/GuntherRademacher/rr), in
`tests/ChangeGraph.Tests/RrNotation`) must parse each grammar completely and find the same
productions as ChangeGraph's reader. `tests/ChangeGraph.Tests/Samples` has one sample per language with a
hand-checked expected outline, which the tests compare. The grammars were also run over about
500 real files (standard libraries and well-known open-source projects, 25 per language):
every file parses completely into well-nested units and survives removing and restoring its
top-level units with no drift. On one core it parses
70,000–300,000 lines per second depending on the language. The regex engine it replaced was
up to twice as fast on most languages, but it needed hand-tuned heuristics per language and
misread more declarations (comparing the two over the same files is how most grammar bugs and
most old-engine errors were found).

## CLI

Run `cg` with no arguments for an interactive shell. The prompt shows the current feature,
`*` when there are unrecorded edits, and unread notices. Type commands without the `cg`
prefix. `cd <dir>` changes folder, `!<command>` runs a system command (for example
`!code Invoice.cs`), `cls` (or `clear`) clears the screen, and `exit` quits.

```text
cg [/FeatureA] MyApp> feature list
* /FeatureA   (base r0, 1 change)
    SubFeature1/                 2 changes
    SubFeature2                  0 changes
cg [/FeatureA] MyApp> feature switch SubFeature1
cg [/FeatureA/SubFeature1*] MyApp> record -m "raise rate"
cg [/FeatureA/SubFeature1] MyApp> feature switch ../SubFeature2
```

**Features are paths, like folders.** `Sub1` is a child of the current feature, `..` its
parent, `/FeatureB` a top-level feature, `/` the root above them. `feature new Sub1`
creates a child of the current feature (like `mkdir`); use `/Name` for a new top-level one.
When you name an existing feature with a path that is not found under the current feature,
it is looked up from the top level, so `feature switch main` from anywhere and
`feature switch Feature2/Feature2.1` from `Feature1` work without climbing up first. A child wins over
a top-level feature of the same name. Paths starting with `/`, `.` or `..` never fall back.

`feature rename /main/Feature1 F1` changes the last part of a feature's name; its sub-features,
the current feature, pulls from it and its published branch follow (the branch is renamed on
the remote at the next push). `feature delete <path>` refuses for the current feature and the
ones it sits in, for a feature with sub-features unless `-r`, and when it would leave recorded
work in no release and no other feature unless `--force`. The changes themselves are never
deleted, and `cg op undo` brings the feature back. Teammates see renames and deletions at their
next fetch; its published branch is removed at the next `cg remote push`.

Every command also works one-shot from your normal shell:

```text
cg help [<command>]                          all commands with what they do, or one group: cg help remote
cg init                                      import this folder's files as release r0, start feature /main

cg status | record -m <intent> | discard
cg log [--feature <path>] | show <change> | deps <change> | symbols [<file>]

cg feature list [<path>] [-r] [--all]        children of the current feature (or <path>); -r subtree, --all everything
cg feature new <path> [--base <release>] [--switch]   Sub1 = child, /Name = top level
cg feature switch <path>                     Sub1, .., /FeatureB, Feature2/Sub1
cg feature land [<path>]                     move a sub-feature's changes into its parent
cg feature rename <path> <new name>          sub-features, current feature and published branch follow
cg feature delete <path> [-r] [--force]      -r with sub-features; --force even if work would be left nowhere
cg feature rebase [<path>] --onto <release>
cg feature publish [<path>] [--remote <name>] [--allow-conflicts] [--own]

cg pull <from> --symbol <name> [--into <path>] [--dry-run]
cg pull <from> --change <id> ...
cg withdraw <change|group> [--from <path>] [-m <reason>] [--with-dependents]
cg revoke <change> -m <reason>
cg supersede <old> --by <new> -m <reason>
cg notices [--feature <path>] [--ack]

cg release trial --features a,b [--base <release>]
cg release create <name> --features a,b [--base <release>] [--allow-conflicts] [--publish]
cg release list | show <name> | export <name> <dir>
cg release publish <name> [--remote <name>] [--branch main] [--force]

cg remote add <name> <url> | list | remove <name>
cg remote clone <url> [<dir>] [--name <name>]
cg remote fetch [<name>] | push [<name>]
cg remote import <branch|tag|commit> --into <path> [--remote <name>]

cg op log [--team] [--user <name>] [--all] | undo | restore <op> | revert <op>

cg languages | outline <file> | grammar check | grammar export [<dir>]
```

Ids accept unique prefixes; a group id selects every change of one recording.

## Sharing through git and GitHub

A remote is any git repository: one on GitHub, or a bare repository in a shared folder.
ChangeGraph uses your installed `git` (with your credentials and settings) through a bare
repository of its own under `.cg/remotes/`, so a git checkout of yours in the same folder is
never touched. Each kind of thing goes to its own branch:

| What | Branch on the remote | Written by | Holds |
|---|---|---|---|
| Shared ChangeGraph data | `cg-data` | `cg remote push` | changes, features, releases, change status (not a source tree) |
| Releases | `main` + a tag per release | `cg release publish` | exactly the release's files, one commit per release |
| Features | `cg/<feature path>/_`, e.g. `cg/main/Feature1/_` | `cg feature publish`, then every `cg remote push` | the feature's files, for CI and pull requests |

```text
# the first person shares the repository
cg remote add origin https://github.com/acme/shop.git
cg remote push

# teammates start from it (not with cg init)
cg remote clone https://github.com/acme/shop.git

# day to day
cg record -m "Add retry to fetch"
cg remote push                           # fetch + merge, then send yours to cg-data
cg feature publish                       # cg/<feature>: CI runs, a pull request can show it
cg release create r4 --features FeatureA,FeatureB --publish
                                         # create r4, then one commit on main, tagged r4
```

**The cg-data branch.** It shares no history with `main` (its first commit has no parent), so
GitHub cannot open a pull request between them; its "Compare & pull request" banner after a
push leads to "nothing to compare". Nobody checks it out: a plain `git clone` shows it as
`origin/cg-data`. A short-lived version kept the data at the hidden ref `refs/cg/data`;
ChangeGraph still reads that, and the next `cg remote push` moves it back to `cg-data`.

**The first push.** GitHub makes the first branch pushed to a repository its default branch,
the one people see and clone. So that this is `main` with the code, the first `cg remote push`
or `cg feature publish` to a remote with no branches publishes your newest release to `main`
first. If a remote's default branch is `cg-data` anyway, `cg remote push` says so; change it on
GitHub under Settings > General > Default branch.

**Fetch and push.** `cg remote fetch` merges what teammates pushed into your repository. Changes
never change, so they are simply copied. A feature is a set of changes, so two people
recording into the same feature at the same time just combine. A change withdrawn
(or landed elsewhere) on one side since the last sync stays removed: the merge is three-way
against what you last synced. When both of you edited the same method, that is an ordinary
ChangeGraph conflict in the feature: resolve it, record, and the resolution reaches everyone
on their next fetch. `cg remote push` fetches first, then sends the result; if someone pushed in
between, it merges again. Fetch refuses to overwrite unrecorded edits, and `cg op undo` undoes
a fetch locally (the next fetch brings it back). Two different releases with the same name
are not merged: yours is renamed to `<name>-local`. Whether you have read a notice stays
yours. Repositories made by separate `cg init`s cannot be combined. The second person uses
`cg remote clone`.

**Publishing releases.** `cg remote push` shares ChangeGraph's data, not readable code: the code
reaches `main` when a release is published, with `cg release publish r4` or
`cg release create r4 … --publish`. Publishing makes one commit on `main` whose files
are exactly release r4's, with the features and their intents in the message and
`ChangeGraph-Release: r4` as a trailer, tags it `r4`, and pushes both. Files ChangeGraph does
not manage (ignored paths, links, submodules, and binary files no change has ever held) are kept as they are on `main`.
Publishing again does nothing, and a tag `r4` with other contents is refused. You could
protect `main` on GitHub so only the release step writes to it.

**Commits made with plain git.** If `main` has commits that did not come from ChangeGraph
(a hotfix pushed directly, or a pull request merged on GitHub), `release publish` refuses,
because the new commit would silently replace their files. `cg remote import origin/main
--into /hotfix` turns them into recorded changes, one recording per commit, with the commit's
message as intent and its author. The import walks back to the last published release and
records each later commit against it (creating the feature on that release if needed). After
that, releasing that feature publishes normally. A release that leaves the imported changes
out is refused, because it would undo them. `--force` publishes anyway in both cases.

**Feature branches.** `cg feature publish` writes the current feature's files to
`cg/<feature>`. Its first commit sits on the commit of the feature's base release, so a pull
request into `main` shows just the feature's work. Later ones go on top, and each `cg remote push`
updates the branches you publish. Nobody commits there: approval on GitHub means you then run
`cg release create`. For a GitHub remote, the command prints the pull request link. Branches are named after the feature's path plus a last `_`: `/main` is `cg/main/_` and
`/main/Feature1` is `cg/main/Feature1/_`. Git stores branch names like folders, so `cg/main` and
`cg/main/Feature1` could not both exist; with the `_`, no feature's branch is ever the folder of
another's, so a feature and its sub-features can all be published. `--branch <name>` publishes
under a name of your choosing (remembered). `--own` publishes only the feature's own work: the base release's
files, with the latest version of each file the feature's own changes touch, and nothing from its parents or from what it
pulled in (those are on their own branches). An `--own` branch isn't remembered, so `cg remote push` leaves it be. Branches published by earlier versions
(`cg/main--Feature1`, `cg/main/Feature1`) are renamed on the next publish, keeping their history.

**The operation log is shared too.** `cg remote push` also sends your operation log (all of it
but fetches and pushes, which only record syncing), with
the states it records, one file per operation under `oplog/<person>/` on `cg-data`, and lists
the operations that changed features, releases or status in the push's commit message, so the
`cg-data` history on GitHub reads as who did what. On any computer (after `cg remote fetch` or
`cg remote clone`):

```text
cg op log --team                 # what everyone did that changed features, releases or status
cg op log --user ash             # everything ash did, switches included, from any computer
cg op revert <op>                # reverse just that operation (yours or anyone's), keep the rest
cg op restore <op>               # go back to right after it: everything later is undone
```

So a lost computer loses only what was not pushed: your log up to the last push can still be
reverted or restored to from a new one. `cg op undo` steps back through this computer's log.

**Undo.** `cg op undo`, `restore` and `revert` change your repository, never the remote
directly; a later `cg remote push` shares the result like any other edit.

## Using cg from AI agents

`docs/ai/AGENTS.md` is a guide written for AI agents that drive `cg` from a shell and know
nothing about it: the rules that matter (never run bare `cg`, never touch `.cg/`, record with
an intent, check exit codes), the mental model, every command with its options, a decision
guide, recipes (new repository, task in a feature, release and publish, sync, conflicts,
undoing a teammate's work, plain-git commits, lost computer) and an error table. The same text
is built into `cg` as `cg help ai`, so an agent with only the `cg` binary can read it. To have
agents in a project pick it up automatically, copy it there as `AGENTS.md` (or `CLAUDE.md`,
`.github/copilot-instructions.md`, ...).

## Adding a language

Add an entry to `grammars/languages.json` (name and extensions) and write
`grammars/<name>/outline.ebnf`, with no code changes: in the source tree (they are built into
cg), or in a folder from `cg grammar export` (used instead of the built-in ones). A minimal grammar:

```ebnf
<?brackets ( ) { }?>

/** The start rule: units, or skipped text. */
file     ::= ( function | other )* EOF

/** @unit function @name Name */
function ::= 'func' Name '(' Group* ')' '{' Group* '}'

/** @water */
other    ::= Group

/** @builtin group */
Group    ::= '(' Group* ')' | '{' Group* '}' | Token

<?TOKENS?>

/** @identifier */
Name     ::= [A-Za-z_] [A-Za-z0-9_]*
Token    ::= Name | [^#x20#x9#xA#xD]
Whitespace ::= [#x20#x9#xD#xA]+ | Comment
          /* ws: definition */
/** @comment */
Comment  ::= '//' [^#xA]*
EOF      ::= $
```

Then: paste the grammar into https://www.bottlecaps.de/rr/ui to look at its diagrams,
`cg grammar check <name>` (errors, unused rules, ignored annotations), `cg outline <file>` (the units),
`cg outline <file> --tokens` (what the lexer saw), `--trace` (units, skipped text,
recoveries) and `--time`. The included grammars show the range: C# and Java (full
declaration syntax), Python and Scala (`<?layout offside?>`), Go (automatic semicolons),
Ruby, R and Bash (line-sensitive, keyword blocks, heredocs), SQL (case-insensitive,
`$$` bodies, `GO` batches).

## How it works

```text
src/ChangeGraph.Core
  Syntax/   Grammar/ (EBNF reader, DFA lexer, scanners, layouts, parser), Languages, UnitExtractor
  Text/     Lines + member markers, Myers diff, three-way merge
  Model/    Change, Op, Feature, Release, Operation, ...
  Storage/  ObjectStore (compressed, content-addressed), RepoStore (.cg layout)
  Engine/   Recorder (disk -> changes), Materializer (changes -> snapshot), Repository (API;
            Repository.Remote: clone, fetch, push, publish, import)
  Remote/   git plumbing (ls-remote, fetch, push, fast-import), three-way merge of shared state
src/ChangeGraph.Cli    the cg command
tests/ChangeGraph.Tests  scenario and randomized tests (plain console runner)
```

- **Units and markers.** A unit's own text is its lines, with each member replaced by a
  marker line. A method body edit therefore touches only that method's unit, and adding
  a member is a marker insertion in the parent.
- **Recording.** Parse the file, match units to the previous snapshot (kind + name;
  same-named siblings such as re-opened Ruby classes or Swift extensions are paired by
  content in order; then body similarity for renames; then same-file moves), and emit, per
  unit: removals, then its own edit, then member placements, each built on the previous
  one. Replaying a feature therefore reproduces its files byte for byte. The randomized
  tests check this after every recording.
- **Materializing.** Close the set over stored resolutions, check that every
  dependency is present, order by dependencies (ties by time, then id), apply each edit
  with a three-way merge against the unit's current text, then replay renames onto
  identifiers written by changes that did not know about them.

## Limits of this prototype

- **Sharing is through git, not live.** Teammates see each other's work when they fetch.
  There is no locking and no push notification, and every push sends the full shared data
  (git only stores what is new). Merging a pull request on GitHub does not release anything.
  Commits made there must be imported (`cg remote import`).
- **Dependencies can be missed.** They are text, structure and symbol names. Links
  through reflection, dependency-injection config, SQL or strings are invisible, and
  name-based symbol resolution can over- or under-match (e.g. overloads, same names in
  different classes). Exact resolution would need a full compiler front end per language.
- **Rename replay is name-based.** It is skipped when another symbol still has the old
  name.
- **Outline grammars stop at declarations.** Expressions and statement bodies are
  matched as balanced groups, not parsed. Code the grammar does not cover (e.g. a
  preprocessor `#if` splitting a declaration, or macros that hide a declaration) is
  skipped as water and stays inside its parent unit, so nothing is lost.
- **Moves.** Cross-file moves are recorded as remove + add. Reordering members is an
  edit of the parent unit.
- **Body edits merge line by line.** Two features editing the same method body can
  conflict like they would in git.
- **Performance.** Snapshots are recomputed from changes on every command, with no
  caching. Fine for small repos, not for large ones.
- **No continuous trial-release runner yet.** `cg release trial` is the building block for
  one, for example in CI on the `cg/<feature>` branches.
- **Binary files are recorded whole.** An image or a font is one unit: a new version replaces it, and it can't
  conflict line by line or be pulled in part. Inside ChangeGraph it is kept as one line of text, a zero byte then
  base64. Repositories made before binary files were recorded adopt the ones in their folder once, as original files
  of the top feature, when next opened. `.cgignore` supports simple patterns (`dir/`, `*.ext`, names).
