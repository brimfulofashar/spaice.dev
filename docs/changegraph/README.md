# ChangeGraph

ChangeGraph is the part of spaice that records features. It is also a command-line program (`cg`) and a small server, which
this document describes. Paths and commands below are from the root of the spaice repository.

It is a prototype in C# that lets long-lived **git branches be released in any combination, without merging them to `main`**.
It works in an ordinary git repository, and sees each branch as a set of **changes** to classes and methods instead of
snapshots of files:

- Every commit, made with `cg` or with git, is read as immutable **changes**: one per class, method or other unit it
  touched, with a stable id, an intent, and dependency edges to the changes it relies on.
- Code is understood as **units** (namespaces, classes, methods, fields, ...) found by a
  **language-agnostic parser** driven by one formal grammar per language, written in the
  W3C EBNF notation of the [Railroad Diagram Generator](https://www.bottlecaps.de/rr/ui)
  (23 languages are included). Changes are per symbol, not per file. Pure .NET: no native
  code and no packages.
- A **feature** is a git branch that never has to close, on top of a release.
  Features nest (`FeatureA/SubFeature1`); a sub-feature builds on its parent, live.
- Branches stay **isolated**: a feature may use code that only another feature has. A release takes that one along; the branch never holds it.
- A **release** is a chosen combination of features on top of a release you name, worked out method by method and stored as a commit with a tag.
  Trunk is something you compute, not something you work on.

Files, commits, branches and tags are git's own, so IDEs, GitHub and build servers work as before, and people who do not
use `cg` can work on the same branches. Git itself need not be installed. What ChangeGraph knows besides is kept in `.git/cg` and can be worked out again
from the commits (see [Git and ChangeGraph](#git-and-changegraph)). [A small server](#the-server) takes pushes from any
git client and shows which features fit together.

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
| Conflicts | Stored, not blocking. A resolution is recorded for the changes that conflicted there and reused automatically in every later combination that contains them. |
| Concurrent members | Two features adding members at the same spot both land; no conflict. |
| Same symbol, created twice | When two features each create the same file, namespace or class independently, combining them links the two into one symbol instead of duplicating or replacing it. Members such as methods link only when their text is identical, so overloads stay separate. `pull` shows linked changes as "already there". |
| Nested features | `FeatureA/SubFeature1` sees everything in `FeatureA` plus its own work, with no rebase when the parent moves on. `cg feature land` moves its changes up into the parent. If the parent withdraws a change the sub-feature's work depends on, the sub-feature adopts it instead of breaking. Releasing a sub-feature brings its parents. |
| Operation log | Every command is logged. `op undo` (itself undoable), `op restore`, and `op revert`, which reverses one past operation and keeps everything after it. Git's branches follow. |
| Safety | Commands wait for each other, one that is cut off is taken back or finished by the next, and `cg verify --repair` checks all stored data and gets back what is damaged ([more](#how-it-is-stored-and-what-happens-when-things-go-wrong)). |

## Supported languages

| Language | Files | Links right | Links found | Found at first sight | Arguments in the feature check |
|---|---|---|---|---|---|
| C# | .cs .csx | 99.6–99.9% | 95.7–97.9% | – | types and number |
| Java | .java | 100% | 97.5% | 97.4% | types and number |
| Go | .go | 100% | 98.4% | 98.3% | types and number |
| Kotlin | .kt .kts | 99.7% | 92.3% | – | types and number |
| Swift | .swift | 99.2% | 94.3% | 91.1–94.3% | types and number |
| Rust | .rs | 99.8% | 90.7% | 83.6% | types and number |
| Scala | .scala .sc | 99.7–100% | 89.7–93.8% | – | types and number |
| Dart | .dart | 99.4–100% | 98.2–98.7% | – | types and number |
| TypeScript | .ts .tsx .mts .cts | 100% | 94.2% | – | types and number |
| PHP | .php .phtml .php8 | 100% | 99.4% | 94.7–95.8% | types and number |
| Python | .py .pyi | 99.6% | 96.1% | 87.2–94.4% | types and number |
| C++ | .cpp .cc .cxx .c++ .hpp .hh .hxx .ipp .tpp | 99% | 97.3% | – | types (only the project's own) and number |
| C | .c .h | 99.1% | 96.5% | 99.8% | number |
| JavaScript | .js .mjs .cjs .jsx | 98–100% | 96.6–98.8% | 88.1–99.7% | number |
| SQL | .sql .ddl .pgsql .psql | 99.5–100% | 99.2–100% | – | number |
| Lua | .lua | 99.2% | 98.8% | – | number |
| R | .r .R | 100% | 100% | 100% | number |
| Bash | .sh .bash .zsh .ksh | 100% | 99.5% | – | removed or renamed functions only |
| PowerShell | .ps1 .psm1 .psd1 | 98.6% | 99.8% | 100% | removed or renamed functions only |
| Razor (MVC, Razor Pages, Blazor) | .cshtml .razor | 99.9–100% | 98.1–99.6% | 92.8–99.6% | as in C#, and what a page loads and names |
| Vue | .vue | 96.7–99.8% | 91.8–97.6% | 86.6–94.3% | as in TypeScript, and what a component takes and gives |
| HTML | .html .htm | 91–95% | 88–100% | 100% | removed or renamed files, classes, ids and functions |
| CSS | .css | – | – | – | removed files, classes, animations and variables |

- **Links** say which code uses which. *Right*: how many of the links `cg` is sure of are correct; *found*: how many of
  the uses that the language's own tools see have a sure link. Ranges are over the projects measured. *At first sight*
  is the first score on projects that `cg` had not been improved on (– : none measured), so expect your own code to be
  nearer to that. Links were less often right there as well: 94.5% in one Swift project and 89.5% in one R project,
  97% or more in the others. [All projects and what they were checked against](#code-map-which-code-uses-which).
- **Arguments in the feature check**: what is compared when one feature changes a function that another one calls, and
  the names of arguments as well where the language has them. Types are only compared when `cg` is certain of them.
  How much that finds was measured in C#, Java, Go, TypeScript and Python; in the other languages type checks were only
  tried on small samples. In every language it also finds uses of what was removed or renamed.
  [How it works](#do-the-features-work-together).
- Recording, merging by unit, releases and sharing work the same in all of them, and so do renames, except that calls
  in Bash scripts are not renamed along.
  [Versions and units per language](#included-languages).
- **HTML and CSS** are linked by what a page loads and names, not by calls. For HTML the scores are about style rules:
  *found* are the rules that apply to an element of the page, and the links that are not *right* go to rules that do
  name a class of the page but also need something around it that is not there (`.search.active .btn`). All scripts and
  style sheets that the pages load were found. [What is linked](#pages-style-sheets-and-razor).
- **Front-end frameworks** are part of the languages above: components, their props and the code in templates of
  [React and Next.js](#react-and-nextjs), [Vue and Nuxt](#vue) and [Angular](#angular). Svelte and others are not read.
- Any other UTF-8 text file (JSON, Markdown, SCSS, ...) is versioned as well, as one piece: edits
  are merged line by line, and there are no links into it unless you declare them (`--needs`) or a page loads it.
- JavaScript, TypeScript and CSS files that a tool has written in a few very long lines (`*.min.js`) are kept as one
  piece as well.

## Build and run

Needs only the .NET 10 SDK, on any OS. ChangeGraph uses no NuGet packages and no native libraries, and git need not be installed.

```sh
dotnet build src/Tools/ChangeGraph.Cli
dotnet run --project tests/ChangeGraph.Tests        # 193 tests, incl. randomized ones (25 of them compare with git, and are skipped without it)
src/Tools/ChangeGraph.Cli/demo.sh                           # walkthrough with the CLI
```

**The whole way, on your computer.** Two people clone, change, merge, release and push through one repository elsewhere, with the real
`cg` and with git off the path. Give it an empty repository, for example a new private one at GitHub without a README:

```sh
dotnet run --project tests/ChangeGraph.Tests -- end-to-end https://github.com/you/cg-test.git
```

It asks for a login if none is known, prints `ok` or `FAIL` for each step, and says where its report is. Your own repositories and
settings stay as they are; a login that you type is kept by Windows.

The CLI is `src/Tools/ChangeGraph.Cli/bin/Debug/net10.0/cg` (`cg.exe` on Windows; add the
folder to your PATH). Keep your projects in their own folders: `cg init` in the folder `cg`
is built into would record cg's own files.

**One file.** Publishing for a platform gives a single `cg.exe` (or `cg`) with the .NET
runtime and all the grammars inside, so nothing else needs to be installed or copied:

```sh
dotnet publish src/Tools/ChangeGraph.Cli -c Release -r win-x64 -o publish                         # about 35 MB
dotnet publish src/Tools/ChangeGraph.Cli -c Release -r win-x64 -o publish -p:SelfContained=false  # about 3 MB, needs .NET 10 installed
```

Use `linux-x64`, `osx-arm64` and so on for other platforms. The grammars are built into
VersionControl.dll. To change them or add languages, `cg grammar export` writes them to a
`grammars` folder: one next to `cg` replaces the built-in set, and so does a folder named
by `CG_GRAMMAR_DIR`. `cg grammar check` says which set is in use. `CG_SEEDS=150 dotnet run --project tests/ChangeGraph.Tests -- Random`
runs the randomized tests harder. `CG_CORPUS=<folder>` adds a smoke test over real code:
every file in the folder must parse into well-nested units and survive removing and
restoring its top-level units with no drift.

### Parsing: one engine, one EBNF grammar per language

Every language goes through the same engine (`Syntax/Grammar`). Everything
language-specific lives in `src/spaice.dev.App/VersionControl/grammars/<language>/outline.ebnf`, a formal grammar in the W3C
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
`<?sameline?>`, `<?adjacent?>` (line-sensitive grammars such as R, Bash, Swift). `<?minified 300?>` keeps a file
whose lines are longer than that on average in one piece (JavaScript, TypeScript, CSS).

`<?template html?>`, `<?template razor?>` and `<?template vue?>` stand for a reader written in C# (`Syntax/Markup`), since a page changes
language in the middle and where a piece ends depends on the one around it; the EBNF of those two describes what it
reads. `<?embed script javascript?>`, `<?embed style css?>` and `<?embed code csharp?>` say which grammars take the
pieces. `cg outline <page> --tokens` shows them.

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
| C++ | C++26 (N5050) | .cpp .cc .cxx .c++ .hpp .hh .hxx .ipp .tpp | namespace, class, struct, union, enum, concept, alias, typedef, constructor, destructor, method, operator, field, function, prototype, variable |
| PHP | PHP 8.6 | .php .phtml .php8 | namespace, class, interface, trait, enum, function, method, property, const, case |
| Kotlin | Kotlin 2.4 | .kt .kts | class, object, interface, enum, typealias, constructor, function, property |
| Swift | Swift 6.4 | .swift | class, struct, enum, protocol, actor, extension, macro, init, deinit, subscript, function, typealias, associatedtype, case, property, variable |
| Lua | Lua 5.5 | .lua | function, variable |
| Dart | Dart 3.14 | .dart | class, mixin, extension, enum, typedef, constructor, getter, setter, operator, method, field, function, variable |
| Scala | Scala 3.9 | .scala .sc | class, object, trait, enum, given, extension, type, def, val, var |
| R | R 4.6 | .r .R | function, variable, R6 and S4 classes, generics, methods |
| Bash | Bash 5.3 / POSIX.1-2024 | .sh .bash .zsh .ksh | function, variable |
| PowerShell | PowerShell 7 (Language Specification 3.0 + 5.0 classes) | .ps1 .psm1 .psd1 | function, filter, class, enum, constructor, method, property, variable |
| HTML | HTML Living Standard, templates of Angular (tried with 12 to 21) | .html .htm | functions, classes and variables in `<script>`, rules in `<style>`; the elements are the file's own text |
| CSS | CSS Snapshot 2026 | .css | rule, block (`@media`, `@layer`, ...), definition (`@keyframes`, `@font-face`, ...) |
| Razor | Razor for ASP.NET Core 10 | .cshtml .razor | members in `@code` and `@functions`, and those of HTML; the markup is the file's own text |
| Vue | Vue 3.5, and Vue 2 | .vue | those of JavaScript or TypeScript in `<script>` and `<script setup>`, rules in `<style>`; the template is the file's own text |
| SQL | SQL:2023 + PostgreSQL, MySQL, T-SQL, SQLite, Oracle forms | .sql .ddl .pgsql .psql | schema, table, view, index, function, procedure, trigger, type, sequence, domain, aggregate, package, ... |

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

### Code map: which code uses which

`cg map` links every use of a class, method, field or function to its declaration, across files, in
all 23 languages, with one engine (`Resolve/`) and no compiler, language server or build. The engine
goes over each unit's tokens from left to right and keeps the type of every variable. It learns
types from declarations, `new` and constructor calls, what functions return, assignments to fields
(`self.store = Store()`), loops and lambdas over collections, generic arguments
(`Repository<Order>.Load()` gives an `Order`), tests (`isinstance(x, Order)`), doc comments
(`@param {Order} order`), imports and, for parameters without types, from callers. It goes over the code
until nothing more follows from it, then writes the links.

What it must know about a language is in `<?resolve …?>` lines at the top of its `outline.ebnf`:
how members are reached, where types are written, what `self` is called, how imports look (all of
them are listed in `Resolve/ResolveRules.cs`). A grammar without these lines still gives units; its
files are left out of the map.

A link is *sure* only when the code says so. In C# and PHP a type of a namespace that the file does not
open is a guess, even when it is the only one with its name: `User` in a controller is far more often
ASP.NET's. What opens a namespace is `using`, `global using`, `<Using Include>` and `<ImplicitUsings>` in the
project file or a `Directory.Build.props`, and `_Imports.razor`. `[Name]` in C# is only linked to a class that is an
attribute. What a library or the code itself accounts for is left alone: the parts of a tuple, a name declared in a pattern or taken
apart, a member of a library's type, text in a page. This goes for all languages, each with its own way to write it:
`const [order, ticket] = both()`, `for key, value in pairs(all)`, `case Bill(order=held)`, `if let Some(bill) = found`.

Where a parameter has no declared type, the calls say what it is. That is *sure* when every call is known, also for a
function inside another and one that calls itself. It is a guess as soon as one call gives it something unknown, when the
function is handed on as a value, or when it may also be called from outside: a method that a base class promises, or one
with a decorator. In Bash a function of another script only counts when something sources that script.

Node loads code by a name that is put together, too: `require('./commands/' + name + '.js')`. That can be any file that fits,
so the value is one of what these export, and a member that several of them have is linked in each. What a base class
makes with `new this.constructor()` is of the class it was called on.

### What the tests show

Some types are nowhere in the code: what a framework hands in, what was read from a file. Running it shows them.
`TestRecorder` (`Resolve/Seen`) has Node load `recorder.cjs` first, with `NODE_OPTIONS`. As the project's JavaScript and
TypeScript files are loaded, that adds a call to each function, and a class says which one it is. What is noted is the kind of
thing each parameter was given and each field held: text, a number, an object of `Bill`, a list of those. Of an object without a class, that is its
fields' names and the kind of each. Values are never noted, and the files on disk stay as they are. `seen.json` in `.git/cg` keeps it, on this computer only, by function; a later run
replaces what it saw anew. The map takes it as *sure*: in place of a guess, and beside what the code says itself. The
saved map, and what features need, are worked out again when it has changed.

spaice does this when the user has the tests run. `cg` only uses what is there. What runs under a coverage tool or a
debugger is left alone. Code that is compiled before it runs, by a bundler or a test runner with a loader of its own such as Jest or
Vitest, isn't noted, and neither is a process that is killed. It takes Node 18 or newer; with an older one the tests just run.

On npm's own code (without its packages), 71% of the places where a name of the project is used were certain before this, 87% with folders
followed and calls read better, and 89% after 42 of its commands were run offline, since its tests aren't shipped. Where those
commands came by it was 94%, against 81% elsewhere: what is noted is only as good as what runs.

A namespace that several languages declare means each one's own; Java, Kotlin and Scala, which
compile together, also see each other's.

Example programs, test data and copied code would only blur the picture. A line in `.gitattributes`
leaves them out of `cg map` (they are recorded like everything else; `cg map --all` takes them in):

```gitattributes
tests/samples/** -cg-map
```

The map is kept in `.git/cg/cache` and used again as long as no file has changed. After an edit it is brought up to date:

- **Only the inside of functions differs.** The links of the edited files are found again; all others stay.
- **Something that other code can see differs:** a name, a member, a parameter, a type, a base class, or a file
  that came or went. cg compares what is declared with what was, follows it to everything whose type or base has to do
  with it, and looks again only at the code that says one of those names. The name of something new counts too: code that
  said it before may mean it now. For pages and style sheets the same goes for components and their parameters, `@model`,
  `_Imports.razor`, classes and ids.
- **All of it is worked out from the start** when the edit is to code in which the inside of a function says what the
  types elsewhere are (JavaScript, TypeScript, Python, PHP, Lua, R, PowerShell and Bash, also in a page, and
  Kotlin, Swift, Dart, Go or SQL where much is written without types), when a project file or another file with settings
  changed, or when more than about half of the files did.

The tests make random edits in every language, to lines, names and whole files, and compare the graph with one that is
worked out from the start.

#### Pages, style sheets and Razor

A page holds several languages. `Syntax/Markup` takes it apart; the scripts, styles and C# in it are then read like any
other file of those languages. Besides the links within each of them there are these:

| From | To |
|---|---|
| `<script src>`, `<link href>`, `<img src>`, `<a href>`, `srcset`, CSS `@import` and `url()`, `import './site.css'` | the file, also from the site's root (`~/`, `/`, `@Assets[...]`) and for `x.min.js` the project's `x.js` |
| `class="card"`, `id="menu"`, `classList.add('card')`, `className`, `styles.card` | the rules with `.card` or `#menu` |
| `var(--accent)`, `animation: spin` | the rule that sets it, the `@keyframes` |
| `onclick="save()"`, code in `<script>` | the function, in this page or in a script loaded with it |
| `getElementById('menu')`, `querySelector('.card')` | the element of the pages that load the script |
| C# in a view or component, `@model`, `@inject`, `asp-for`, `@bind`, `@onclick` | the class, property or method, as in any C# file |
| `<OrderCard Total="5"/>` | the component and its parameters; a value is code or text by the parameter's type |
| `return View()`, `<partial name>`, `Layout`, `_ViewStart`, `_ViewImports`, `_Imports`, view components | the view |
| `asp-controller`/`asp-action`, `RedirectToAction`, `asp-page`, `@page` routes in `href` and `NavigateTo` | the action, page or component |
| `JS.InvokeAsync("shop.ask")` | the script's function |

They are **sure** when the page loads the file that declares the name, by itself or through its layout (for Blazor, the
page the app runs in). In a part of a page that nothing in the project loads, a class is a guess, and only when a single
style sheet has it. Addresses that are put together at run time, SCSS and what a
bundler renames are not seen.

Razor was checked against Microsoft's Razor compiler, and HTML against a selector engine (Soup Sieve), which said to
which elements of a page each rule applies:

| Files | Project | Right | Found |
|---|---|---|---|
| Razor | Oqtane | 99.9% | 99.5% |
| Razor | SimplCommerce (first sight) | 99.9% | 99.6% |
| Razor | Piranha CMS | 100% | 99.2% |
| Razor | eShopOnWeb | 99.9% | 98.9% |
| Razor | eShop | 100% | 99.0% |
| Razor | Blazor samples, Web App | 100% | 98.1% |
| Razor | Blazored Modal (first sight) | 99.9% | 99.6% |
| Razor | Blazored Toast (first sight) | 100% | 92.8% |
| HTML, CSS | MDN CSS examples (first sight) | 94.8% | 100% |
| HTML, CSS | 50 Projects 50 Days (first sight) | 95.2% | 100% |
| HTML, CSS | MDN learning area | 90.9% | 100% |
| HTML, CSS | TodoMVC | 91.4% | 88.4% |

TodoMVC has built pages with all rules in one line, whose classes are linked to the style sheet as a whole. The Razor
figures are about C# names, with overloads of a method taken as one; the compiler does not say which line a
component's tag is on, so those links were only looked through. Packages that could not be fetched were missing, and
names from them were left out. The other links in the table above were tried on samples and looked through in ten
projects, not measured.

#### React and Next.js

They are part of JavaScript and TypeScript (`.jsx`, `.tsx`):

| From | To |
|---|---|
| `<Card total={5}>`, `<Tabs.List>` | the component and its props: from the type of its parameter, the names it takes out of it, `FC<Props>`, `forwardRef`, `memo` or `Component<Props>` |
| `from '@/components/card'` | the file, by `paths` and `baseUrl` of `tsconfig.json` or `jsconfig.json`, or by the name of another package of the repository |
| `href="/orders/5"`, `router.push`, `redirect`, `fetch('/api/orders')` | the page or route file of Next.js with that address (`app/` and `pages/`) |
| a page | the `layout.tsx` or `_app.tsx` around it |

`cg feature check` also tells when a component asks for a prop now that a use in another feature does not give.
Checked against the TypeScript compiler (names in `.ts`, `.tsx`, `.js` and `.jsx`, props included):

| Project | Right | Found | First sight |
|---|---|---|---|
| Taxonomy | 99.6% | 98.7% | 98.4%, 96.2% |
| Next.js Commerce | 99.7% | 86.5% | 98.8%, 72.4% |
| Precedent | 100% | 95.5% | |
| Next SaaS Stripe Starter | 99.8% | 95.6% | 98.7%, 90.1% |
| Bulletproof React | 99.2% | 96.6% | 99.5%, 91.3% |
| Excalidraw | 98.7% | 79.3% | |

Most of what is missing has a type that comes from a library, or in Excalidraw from its test tools. The addresses and
layouts were looked through, not measured.

#### Vue

A `.vue` file is a component. Its template is read as code in the language of its script, so what it names is linked
like any other code:

| From | To |
|---|---|
| `{{ total }}`, `:total`, `@pay`, `v-if`, `v-for`, `v-model`, `#item="{ order }"`, `v-bind()` in a style | what `<script setup>` declares or imports; else a member of the component: its props, `data`, `computed`, `methods`, what `setup` returns, its mixins |
| `<OrderCard :total="5" @pay="...">`, `<order-card>` | the component, its props (`defineProps` with a type or an object, `defineModel`, `props`) and its events (`defineEmits`, `emits`) |
| `ref`, `computed`, `reactive`, `toRefs`, `inject`, `.value` | the type of what they hold |
| `useCart().clear()` | what the function gives back, also a store of Pinia |
| `class`, `:class` | the rules in its own style and in the style sheets of the app |

In Nuxt, and with `unplugin-auto-import`, components and what `composables`, `utils` and `stores` declare are found without
an import; `to="/orders/5"` and `navigateTo` lead to the page, and a page to its layout. A prop that a component needs
now and another feature does not give is told, as in React.

Checked against Vue's own type checker (Volar):

| Project | Right | Found | Found at first sight |
|---|---|---|---|
| Directus (612 components) | 98.2% | 97.0% | 94.3% |
| Vuestic Admin | 99.3% | 96.4% | 90.9% |
| Elk (Nuxt) | 96.7% | 94.3% | 86.6% |
| RealWorld app | 99.5% | 97.6% | 89.2% |
| RealWorld app of 2020 (Vue 2, options) | 99.8% | 91.8% | 91.8% |

Many of the links that do not count as right are props the checker loses sight of; those looked at were right. In Elk
it could not judge names that come without an import. Not seen: templates in Pug, `lang="scss"` and the like, routes of
Vue Router, Vuex by name (`mapState`, `$store`), and slots.

#### Angular

A template belongs to the class whose `@Component` names it (`templateUrl`) or holds it (`template`), and is read as code
of that class:

| From | To |
|---|---|
| `{{ total }}`, `[total]`, `(click)`, `[(open)]`, `*ngIf`, `*ngFor`, `@if`, `@for`, `@switch`, `@let`, `#card` | the members of the class, and those of what they hold, also through signals, `async` and RxJS's `pipe` |
| `<app-card>`, `appTip`, `*appHas` | the component or directive whose selector fits, its inputs and outputs (`@Input`, `input()`, `model()`, `@Output`, `output()`) |
| `total \| money` | the pipe and its `transform` |
| `inject(OrderService)`, constructor parameters | the service |
| `class`, `[class.on]`, `[ngClass]` | the rules in the style sheets the component names |

A property that is renamed is renamed in template files as well, not in templates inside a string: there the feature
check tells. An input that is required now and that another feature does not give is told, too.

Checked against Angular's own language server (templates) and the TypeScript compiler (the rest):

| Project | Right | Found | Found at first sight | Templates alone, right and found |
|---|---|---|---|---|
| RealWorld app (Angular 21) | 100% | 98.4% | 91.1% | 100%, 100% |
| Jira clone (Angular 20) | 100% | 99.3% | 98.9% | 100%, 99.6% |
| ngx-admin (Angular 15) | 100% | 98.7% | 98.6% | 99.8%, 100% |
| Angular NgRx Material Starter (Angular 12) | 100% | 93.4% | 92.4% | 100%, 100% |

Not seen: which module or `imports` brings a component in (its selector is enough), addresses of the router, and
templates of AngularJS.

A link is **sure** when the code says what it refers to, or when every caller is known and says so. It is a **guess**
when a caller is not known, or when all that speaks for it is that no other member has that name.

Checked against each language's own tools on real projects (the first row is
ChangeGraph itself). "Right" is the share of sure links that the tool agrees with; "found" is the
share of the uses the tool sees that have a sure link. The tools were only used to check; ChangeGraph needs none of them.

| Language | Project | Lines | Checked against | Right | Found |
|---|---|---|---|---|---|
| C# | ChangeGraph | 13,864 | Roslyn | 99.9% | 97.9% |
| C# | System.CommandLine | 9,027 | Roslyn | 99.6% | 95.7% |
| C# and Razor | spaice.dev, without ChangeGraph | 37,130 | Roslyn, with the code that Razor makes | 99.9% | 99.9% |
| Java | Gson | 20,209 | javac | 100.0% | 97.5% |
| Go | Go's own `go/…` packages | 50,182 | go/types | 100.0% | 98.4% |
| Python | Click | 12,491 | Pyright | 99.6% | 96.1% |
| JavaScript | ESLint | 82,955 | TypeScript compiler | 99.5% | 96.6% |
| JavaScript | Mocha | 12,721 | TypeScript compiler | 99.0% | 96.6% |
| JavaScript | Commander | 3,648 | TypeScript compiler | 99.9% | 98.4% |
| JavaScript | Express | 4,141 | TypeScript compiler | 100.0% | 98.8% |
| TypeScript | scip-typescript | 4,572 | TypeScript compiler | 100.0% | 94.2% |
| PHP | Slim | 16,809 | Intelephense | 100.0% | 99.4% |
| C | Lua | 34,365 | clangd | 99.1% | 96.5% |
| C++ | TinyXML-2 | 8,386 | clangd | 99.0% | 97.3% |
| Rust | fd | 5,747 | rust-analyzer | 99.8% | 90.7% |
| Kotlin | Koin core | 6,185 | kotlin-language-server | 99.7% | 92.3% |
| Lua | Penlight | 14,310 | LuaLS | 99.2% | 98.8% |
| Swift | swift-argument-parser | 13,588 | the Swift compiler's index | 99.2% | 94.3% |
| Dart | args | 6,219 | Dart language server | 99.4% | 98.2% |
| Dart | path | 5,833 | Dart language server | 100.0% | 98.7% |
| Scala | scopt | 1,701 | scalac | 100.0% | 91.3% |
| Scala | scala-parser-combinators | 3,220 | scalac | 99.7% | 89.7% |
| Scala | scala-xml | 8,202 | scalac | 99.7% | 93.8% |
| R | usethis | 16,788 | R's codetools | 100.0% | 100.0% |
| SQL | Pagila | 1,842 | PostgreSQL's dependency catalog | 99.5% | 100.0% |
| SQL | AdventureWorks | 3,316 | PostgreSQL's dependency catalog | 100.0% | 99.2% |
| Bash | bashunit | 86,306 | calls made while its tests ran | 100.0% | 99.5% |
| PowerShell | Pester | 22,838 | calls made while its tests ran | 98.6% | 99.8% |

A few notes on what was compared: for Bash and PowerShell only calls of functions, for R only plain names (not
`x$member`), and for SQL which view, index, trigger or PL/pgSQL function uses which table, view, type, function
and (for views) column. Pester's wrong links are calls that its own tests replace with a mock.
For C, places where clangd only guessed by name were left out.

Mistakes found on those projects were fixed, so they flatter the engine. These are
first scores, on projects not looked at before:

| Language | Project | Lines | Right | Found |
|---|---|---|---|---|
| Java | Commons CLI | 9,856 | 100.0% | 97.4% |
| Python | Jinja | 14,351 | 99.9% | 87.2% |
| Rust | hexyl | 3,380 | 99.9% | 83.6% |
| JavaScript | Fastify | 7,264 | 99.9% | 88.1% |
| JavaScript | Winston | 3,274 | 99.5% | 96.2% |
| JavaScript | Async | 9,772 | 100.0% | 99.7% |
| JavaScript | Knex | 22,801 | 98.4% | 98.8% |
| PHP | Monolog | 16,616 | 99.5% | 94.7% |
| C | cJSON | 5,085 | 99.5% | 99.8% |
| Swift | swift-log | 2,009 | 94.5% | 94.3% |
| Swift | swift-http-types | 2,421 | 97.5% | 91.1% |
| Swift | Rainbow | 2,064 | 99.9% | 91.5% |
| R | stringr | 3,960 | 98.3% | 100.0% |
| R | purrr | 7,171 | 89.5% | 100.0% |
| PowerShell | psake | 7,494 | 100.0% | 100.0% |
| Python | Flask | 9,566 | 99.0% | 88.6% |
| Python | HTTPX | 8,827 | 99.1% | 94.4% |
| JavaScript | Koa | 2,347 | 98.6% | 94.0% |
| JavaScript | Pino | 2,021 | 99.2% | 98.9% |
| PHP | PSR-7 | 10,943 | 98.8% | 95.8% |
| Go | Cobra | 6,955 | 100.0% | 98.3% |

Most were scored again after what they showed was fixed: Fastify now has 99.8% found, Winston 98.7%, Monolog 98.7%, the three Swift projects 93–97%; Knex is 99.4% right, and stringr and purrr 100%. In swift-log
most of the links counted as wrong are in code for another operating system, which the compiler skips.

Guesses are much less reliable, from nearly always right (C#) to nearly always wrong
(TypeScript, Lua, some JavaScript); `--sure` leaves them out. They are left for what nobody can tell from the code alone:
of those in npm with the packages it comes with, the TypeScript compiler knows 1 in 50.

The tables were made before functions were read by all their callers in every language. Since then this was measured
again on C#, Razor and npm, and on PowerShell, Python, Lua and Bash code for how much is left open. The other languages
were checked with the programs in `tests/ChangeGraph.Tests/SettledSamples`: nothing in them may be a guess, and
none of the names in `alike` files may be linked.

It reads roughly 10,000 to 25,000 lines per second. It does not see code reached by reflection, dependency
injection by name, names built at run time, or macro expansions, and it does not list parameters or
local variables.

### What a recording depends on

`cg record` resolves the languages of the edited files and gives each change its dependencies:

- **Sure links** become exact dependencies, on whoever named the thing used and on its **latest edit**: code
  that calls `Render(text, style)` needs the change that added `style`.
- **Names no sure link explains** fall back on everything of that name the code could mean, marked `(by name)`.
  Very common members (`x.Count`, `x.Name`) only count for types the code comes near. Names of the language or
  its library are left out (see below).
- **Import lines** the code relies on: `using System.Text;` added by another change comes along.
- **What makes a type whole**, when recorded together: its constructors and the members its base types ask for.
- **Declared needs**, for what the code cannot show:
  `cg record -m "Pay reads orders" --needs "Checkout.Pay -> orders.sql: reads the table"`.
  The target must exist; `cg record` says so when a later recording removes or renames it.

`cg deps <change>` shows each dependency with its reason. The share of real uses that end up as a dependency,
exact or by name, against matching names alone (as before), on the projects above:

| | C# | Java | Go | Python | JS | TS | PHP | C | C++ | Rust |
|---|---|---|---|---|---|---|---|---|---|---|
| Names alone | 88.3% | 94.4% | 98.6% | 56.3% | 72.1% | 76.1% | 95.8% | 76.9% | 93.2% | 54.6% |
| Now | 100.0% | 99.2% | 99.9% | 98.3% | 99.2% | 96.4% | 99.8% | 96.6% | 99.2% | 96.2% |

| | Kotlin | Lua | Swift | Dart | Scala | R | SQL | Bash | PowerShell |
|---|---|---|---|---|---|---|---|---|---|
| Names alone | 88.9% | 89.5% | 98.1% | 99.6% | 90.9% | 100% | – | 0% | 100% |
| Now | 97.6% | 99.6% | 99.9% | 99.5% | 98.2% | 100% | 99.5% | 99.6% | 99.9% |

(Names alone never tied Bash code together. SQL was not measured that way.)

There are also far fewer ties to unrelated code: in ChangeGraph's own source 6,874 pairs of units instead of
15,623. As a check, single symbols were pulled from ChangeGraph and from System.CommandLine into an empty
feature and compiled: all 34 had everything they needed.

**Names that are not the project's.** `len(orders)`, `JSON.stringify(x)`, `strings.Builder` and `sys.stdout` mean
nothing of the project, even when it has a `stringify` or a `stdout` of its own. Each grammar lists them:

```
<?resolve built-in len open print?>          usable without an import
<?resolve library os sys json?>              modules that come with the language
<?resolve gives string.split=string[]?>      what a library member gives back
```

A built-in counts only where no declaration of the project is in sight. An imported package that is not in the
library list counts as outside only when nothing in the project is called like any part of its name, since
`@/orders/pay` may be a short form for a folder. After code tests a value for one of the project's types
(`if (e instanceof OrderError)`), names stay open as before. Over the 47 projects scored this left 1,765 of 4,728 false
names, and no real use that was tied before was lost.

Names are matched within a language (JavaScript and TypeScript count as one, as do C and C++). For links
across languages, declare a need. The whole project is read for a recording, but links are only looked for in the
edited files, and files that have not changed are not parsed again (see "How it is stored").

### When cg is wrong about a dependency

cg can take something for a use that is none, or miss one that no code shows. You decide, and say why:

```text
cg deps deny Till.Pay Billing.Refund -m "order is a parcel, not a bill"
cg deps require Till.Pay pays.sql -m "writes to it"
cg feature check --accept b43fpw2n5 -m "never shipped together"      the name of a break stands behind it
cg deps decisions                                                    who decided what, why, and does it still hold?
cg deps retract dv8x7sf8i -m "it does after all"
```

A decision is an object of its own, on top of what cg worked out, which stays as it is:

- **It counts** in `pull`, `withdraw`, `rebase`, `check`, in links between features and in releases. A pull says what it left out, and
  who decided so.
- **It is about code**, not about one change: a method, a class with all that is in it, or a file. It holds after later edits, and when
  that code gets another name. Moving code to another file makes it new code.
- **A "no" can open again**, because it could hide a real use one day: when the lines that say the other name change, or the other
  thing's name, parameters or type. `cg record` tells you. An accepted break opens in the same way. A `require` stays.
- **What a change edits or sits in cannot be denied**, since it could not be applied without it.
- **Nothing is erased.** Another decision replaces it, and `cg deps decisions --all` shows both. If two people decide opposite things without knowing
  of each other, the dependency stays until one of them decides again.
- **Others get it** with `cg push` and `cg fetch`; the page of a [`cg-server`](#the-server) has a button for breaks as well. Your next `cg record` also
  puts your own decisions into the commit's message, one line each.

Reading commits never asks for decisions, so everyone gets the same changes from the same commits, whatever has been decided.
The name on a decision is what git's `user.name` says; nobody checks it.

### Features that use each other's code

A branch holds only its own feature's code. When `/Banner` uses something that only `/CTA` has, nothing of `/CTA` goes into
Banner's branch, not even a commit. `cg` keeps a **link** instead, and a release of `/Banner` takes the branch of `/CTA` along.

```text
cg record -m "Add banner"
  link: Shop.Banner.Draw uses Shop.Cta, Shop.Banner.Draw uses Shop.Cta.Show: '/CTA' comes along when '/Banner' is released

cg release trial --on r3 --features /Banner
Trial: r3 + /Banner -> 21 change(s), 6 file(s)
  /Banner adds:
    g4k2mh7qw  2026-12-28  Ash  "Add banner"
  with /CTA: needed by /Banner
    g8xn3v5ts  2026-12-28  Ash  "Add CTA"
  with /Theme: needed by /CTA
    g2p9c6rfd  2026-12-28  Ash  "Theme"
```

- **Links are found, not written down.** After a recording `cg` looks at what the feature's code uses and does not have itself, in all
  languages and in every feature it knows: something new, or something that everyone has and that the other feature has changed to what is used here. A
  release looks again, so it does not matter which of the two was written first.
- **It works one way.** Releasing `/CTA` does not take `/Banner` along.
- **What only tests use stays where it is.** A test of `/Banner` that calls `/CTA` is no reason to release `/CTA`. The release says that those tests use
  something it does not have. Tests are known by their place (`tests`, `__tests__`, `Shop.Tests`) and name (`cart.test.js`, `test_cart.py`, `CartTests.cs`).
  `cg feature export` has what they use, so that they can be run there.
- **A link is about the code, not about one version of it.** What comes along is the whole branch as it is at that moment, with what it needs in turn. The
  release then says which commit of each feature it was made from.
- **`cg feature needs`** lists what a feature uses of others, what has changed there since, and what comes along. When `/CTA` gives `Show()` another
  parameter, whoever records that is told that `/Banner` calls it without; `/Banner` gets a notice, and `cg feature check` and releases say it, too.
- **A guess is looked at twice.** What a name means can depend on a third feature: one has the cart, another what is in it. So what is not certain is
  looked at again with all that the feature needs there, and only what is open then is told.
- **Only what is certain is linked.** For a name that may be something else, and for a class that two features each have, `cg` says so and you decide:
  `cg feature depend /CTA`. That also is the way to say it where the code does not show it, as with a route or a table named in a text. `cg deps require` does
  the same for one method or file, `cg deps deny` says that a link is wrong, and `cg feature undepend` takes back what you declared.

**To build and try it**, the branch alone is not enough: the compiler misses what `/CTA` has. `cg feature export` puts all of it into a folder of its own:

```text
cg feature export ../banner-build           Banner with /CTA and /Theme, and with your edits that are not recorded yet
dotnet build ../banner-build                again and again: only files that differ are written, and build output stays
```

An IDE that is open on the branch itself marks what it cannot find. A build server that builds the branch fails for the same reason: let it build a
release, or what `cg feature export` writes. If you want the other feature's code in your branch after all, `cg pull` still copies single changes.

**Where links are.** With the feature in `.git/cg`, and for others in what [`cg push` keeps at GitHub](#what-cg-keeps-at-github). They are in no commit, so people
who only use git do not have them. If they are lost, `cg` finds them again from the code; what somebody declared is lost then.

### Do the features work together?

Two features can fit together line by line and still break each other: Tracking gives `Html()` an argument, while
Banner, on its own branch, goes on calling it without one. No line conflicts, and each feature is right by itself.

```text
cg feature check                            all features; or name some: cg feature check /main/Banner /main/Tracking

Checked 4 feature(s) together, 5 file(s): /main/Banner, /main/CTA, /main/Carousel, /main/Tracking
  breaks: Banner.cs:8 method Shop.Banner.Render (from '/main/Banner') calls Link.Html with no arguments,
          but it is Html(campaign) now: cscnfcqhz in '/main/Tracking', "Track links by campaign"  [b43fpw2n5]
```

Nothing is switched or written: the features' recorded changes are combined in memory (unrecorded edits are not in it).
Each feature's code is resolved by itself, and then all of it together. What was certain in a feature and no longer
holds in the combined code is a break:

- a call whose arguments no longer fit, by number, by name or by type
- a function handed over that takes other arguments now
- a use of something that was removed, renamed or moved elsewhere
- in pages: a script, style sheet, partial view or component that is gone, a class that no style rule names any more, an
  id that a script looks for and no page has any more
- a class without a member that its interface or abstract base now asks for, or with other parameters

It also lists methods that several features edit and that were combined without a conflict (`both edit`).

`cg release trial` and `cg release create` run the same check and print what they find as warnings; they do not stop.
`cg record` looks as well, when another feature has changed what the new code uses or uses what the new code changes,
and says `breaks together`. It makes no difference which of the two was recorded first.

**Types.** A parameter takes a value of its own type, of a type that builds on it, and of a type that carries out the
interface it asks for; a parameter of type `object` takes anything. A call is fine when one of the overloads takes it.
Beyond that, each language has its own rules, which its grammar lists:

```
<?resolve numbers int long double?>          its own types; also reals, texts, chars, bools
<?resolve any-type object?>                  takes anything
<?resolve fits int=long,double List=IEnumerable?>    what a value is taken for besides its own type
<?resolve structural interface?>             Go, TypeScript: what has the members is one
<?resolve narrows?>                          after "if (x is Order)" x is an Order
```

C# `implicit operator`s and C++ constructors with one parameter count as conversions. Types are compared in C#, Java,
Kotlin, Scala, Go, Rust, Swift, Dart, TypeScript, PHP, Python and (for the project's own types) C++. A break is told
only when both types are certain: a library type that is not in the lists, a union, a type parameter or the result of
a library method says nothing.

A break that is none can be [accepted](#when-cg-is-wrong-about-a-dependency).

It does not replace a build. It looks at arguments, not at what is assigned or returned; it sees no change in what a
method does; and it says nothing about code where the resolver is not certain. JavaScript, Lua, R, C and SQL calls are checked by
number (and name, where the language names arguments) only, PowerShell and Bash calls for removed functions only. A mistake that a feature has by itself is not told either.

How well it does, against the compilers. On ChangeGraph's own code, after another parameter was added to 60 methods at a
time (six times), it found 1,368 of the 1,396 lines the C# compiler rejected (98%). After the type of 40 parameters at a
time was changed (eight times), it found 1,031 of 1,295 lines (80%). After 25 methods at a time were removed (three
times), the links pointed at 272 of 282 lines (96%). It also names some lines that the compiler leaves out because
something else on the line is wrong already.

The other languages know fewer types for certain. Of the wrong arguments after 15 parameter types were changed at a
time in an open-source project (three times), it found 70% in Java, 46% in Go, 35% in TypeScript and 31% in Python. The other languages
with types were tried on small samples only.

In 63 projects that compile, with about 290,000 links, it complains about the type of an argument in three places. Two
of them are wrong (one Scala test file); one is a real mismatch with an annotation in Jinja's tests.

To see how often it warns for nothing, 449 real merges from 27 projects were replayed as pairs of features. 368 of them
combined without a conflict, and it reported something in two, both real: scopt's merge `308454ad`, which did break the
project's tests and was repaired in the next commit to that file, "Fix tests"; and okio's `ffc28d67`, merged with two uses
of a `SegmentPool.INSTANCE` that was gone, which the next commit removed.

The same with 146 merges from eight web projects (Razor, HTML, CSS and scripts) gave one report, also real:
html5-boilerplate's `a1050389` moved `modernizr-1.5.min.js` to another folder while the other side added a page that loads
it from the old one. Another 290 merges in the other languages gave nothing new.

And with 331 merges from 13 front-end projects (React and Next.js, Vue, Angular) it reported something in five, all real
when checked by hand: Vuestic Admin's `3e4a5fda`, for one, where `VaIcon` had its prop `icon` renamed to `name` on one side
and was given an `icon` on the other.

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
the current feature, pulls from it and its branch follow. `feature delete <path>` deletes the branch. It refuses for the
current feature and the ones it sits in, for a feature with sub-features unless `-r`, and when it would leave recorded
work in no release and no other feature unless `--force`. `cg op undo` brings the feature and its branch back.

Every command also works one-shot from your normal shell:

```text
cg help [<command>]                          all commands with what they do, or one group: cg help release
cg clone <address> [<folder>]                get a repository with all its features
cg init [--from <commit>] [--force]          start in this git repository (or make one): its commit becomes release r0, its branches features

cg status | record -m <intent> | discard
cg map [<name>] [--sure] [--all] [--json <file>] [--folder <dir>]   # what uses what
cg log --symbol <name>                       why something is as it is: every change to it, from every feature, with who, why and which release
cg log [--feature <path>] | show <change> | deps <change> | symbols [<file>]

cg feature list [<path>] [-r] [--all]        children of the current feature (or <path>); -r subtree, --all everything
cg feature new <path> [--base <release>] [--switch]   Sub1 = child, /Name = top level
cg feature switch <path>                     Sub1, .., /FeatureB, Feature2/Sub1
cg feature land [<path>]                     move a sub-feature's changes into its parent
cg feature rename <path> <new name>          sub-features, current feature and branch follow
cg feature delete <path> [-r] [--force]      -r with sub-features; --force even if work would be left nowhere
cg feature rebase [<path>] --onto <release>
cg feature adopt <branch>                     make a feature of a branch that starts before r0
cg feature needs [<path>]                    what it uses that only other features have, and what comes along in a release
cg feature depend <on> | undepend <on>       say that it needs another feature, also where the code does not show it
cg feature export <folder> [--feature <path>]     the feature with those it needs, to build and try it
cg feature check [<path> <path>...] [--all]  do the features' changes work together? (all of them when none are named)

cg deps <change> | decisions [--all]         what a change needs; what people have decided about that
cg deps deny|require <code> <other> -m <reason>     it does not need that; it does
cg deps retract <decision> -m <reason>
cg feature check --accept <break> -m <reason>       one that is none

cg pull <from> --symbol <name> [--into <path>] [--dry-run]
cg pull <from> --change <id> ...
cg withdraw <change|group> [--from <path>] [-m <reason>] [--with-dependents]
cg revoke <change> -m <reason>
cg supersede <old> --by <new> -m <reason>
cg notices [--feature <path>] [--ack]

cg push [<remote>] [--all] [--force]         send the current feature, or all of them with the releases; with it goes what cg has worked out, and marks
cg push [<remote>] --remove <branch>
cg fetch [<remote>] [--merge] [--all] [--prune]   get what others have pushed; --merge: into your features
cg remote list | add <name> <address> | move <name> <address> | remove <name>

cg release trial --on <release> [--features a,b@<recording>] [--changes <id,id>] [--with <release>]
cg release create <name> --on <release> [--features a,b@<recording>] [--changes <id,id>] [--with <release>] [--latest] [--allow-conflicts]
cg release list | show <name> | export <name> <dir>

cg op log | undo | restore <op> | revert <op>

cg languages | outline <file> | grammar check | grammar export [<dir>]
```

Ids accept unique prefixes; a group id selects every change of one recording. `--help` after any command explains it.

**Mistakes stop before anything happens.** An option that does not exist, an option without its value or an argument too many is
an error, with a suggestion (`--symbl`: did you mean `--symbol`?), instead of being ignored. `cg init` refuses places
that are almost certainly wrong (your home folder, a drive's root, a folder of projects, a folder inside a git repository) unless you add `--force`.

## Git and ChangeGraph

ChangeGraph has no storage of its own for your code. Every command first reads what was done with git since the last one,
and ends by writing what git does not have yet:

| In ChangeGraph | In git |
|---|---|
| feature `/checkout` | branch `checkout` |
| nested feature `/checkout/address` | branch `checkout+address` (git cannot have `checkout` and `checkout/address`) |
| `/fix/login`, with no feature `/fix` | branch `fix/login` |
| `cg record -m "..."` | a commit of everything in the folder |
| a commit made with git, an IDE or on GitHub | changes, the next time `cg` runs |
| `cg feature switch`, `rename`, `delete` | the same with the branch |
| `cg pull`, `withdraw`, `feature land`, `rebase` | a commit on the feature's branch that says which changes it moves |
| a parent that moved on | a merge of the parent into the sub-feature's branch |
| `cg release create v2 --on v1` | a commit with the combined files that follows `v1`, the tag `v2`, and the branch `latest` moved to it if `v1` was the latest |
| a link from `/Banner` to `/CTA` | nothing: it is in no commit |

```text
cg clone https://github.com/acme/shop.git && cd shop    # starts where the others did; 'cg init' if nobody has yet
cg feature new /checkout --switch               # or: git switch -c checkout r0
... edit ...
cg record -m "Ask for the address once"         # or: git commit -am "Ask for the address once"
cg push                                         # or: git push origin checkout
cg fetch --merge                                # or: git pull

cg feature check                                # do all branches, everyone's included, work together?
cg release create v1 --on r0 --features /checkout,/search
cg push --all                                   # share the release, and every feature
```

**Starting.** `cg init` makes the commit that is checked out the first release, `r0`, and marks it with a tag. If other
branches split off a little earlier (up to 200 commits), it starts there instead, so that they are features as well.
`--from <commit>` says where. The tag tells everyone else where the history starts: `cg push` sends it along. In a folder
without git, `cg init` makes the repository, with a `.gitignore` for `bin`, `obj`, `node_modules`, `.venv` and the like.

**Everyone reads the same.** Ids of changes and units are worked out from the commit: who made it, when, its message and
what it does and builds on. Two computers that read the same commit get the same changes, so nothing has to be sent besides the
commits; it is [sent all the same](#what-cg-keeps-at-github), to save everyone the work. A commit that is rebased or cherry-picked keeps its author, date and message, and so its changes stay the same
ones, unless the code around made them different or what they build on came about in another way. Branches of other repositories (`origin/search`) are features too, as of the last
`cg fetch`; `cg feature switch /search` makes the branch here.

**Merges.** `cg fetch --merge` puts together what you and others did on the same feature, change by change: what one of you has withdrawn
stays out, and only a method that you both changed is a conflict. `git merge` merges line by line, and ChangeGraph reads the result as what both sides had plus what the merge
itself changed. Merging a release into a feature (`git merge v2`) makes the feature build on that release, as
`cg feature rebase --onto v2` does.

**Every release builds on one that you name.** It has everything that one has, the features you select, and the branches they need:

| | Command | It has |
|---|---|---|
| Add to what is live | `cg release create r4 --on r3 --features /Banner` | all of `r3`, and Banner |
| Start fresh | `cg release create r4 --on r0 --features /Banner` | only Banner |
| Stop a feature at a recording | `cg release create r4 --on r3 --features /Banner,/CTA@<recording>` | all of `r3`, Banner, and `/CTA` up to that recording |
| Fix an older one | `cg release create r1.1 --on r1 --changes <recording>` | `r1` and that fix, nothing of `r2` or `r3` |
| Take the fix into the next one | `cg release create r4 --on r3 --with r1.1 --features /Banner` | all of `r3`, what `r1.1` adds to `r1`, and Banner |

- **What the named release has stays as it is**, also when a feature you select uses it: a hotfix does not bring new work of `/CTA` in. Only when the feature was
  written for a newer `/CTA` than the release has, that comes along; or select `/CTA` as well.
- **`latest`** is the release that the next one usually builds on, and a git branch. It moves when a release is built on it. A hotfix for an older
  release or a fresh one stands beside it, unless you add `--latest`.
- **Nothing gets lost unnoticed.** A release says what the latest one has and it does not, and every one on the latest is told of a fix that
  went out beside it, until one has it.

**Branches go on.** A release is a fixed state: nobody has to finish or stop a branch for it.

```text
/Feature1  ------x-1--------x-2--     x      a recording
/Feature2  --xxx-12---x-xxx-x---x     1, 2   how far release r1 or r2 has it
/Feature3  -------x-1-----x---2--
```

- What `r1` has of `/Feature2` stays in `r2` as it is: `cg release create r2 --on r1 --features /Feature1,/Feature3`.
- A feature that you select, or that comes along, is taken as it is now. **`/Feature2@<recording>`** takes it as it was at that recording
  instead: with it, and nothing that came after. `cg log --feature /Feature2` lists the recordings.

```text
cg release trial --on r1 --features /Feature1,/Feature2@g98dk87ir
  /Feature2 adds nothing, up to g98dk87ir (4 later recording(s) stay out): r1 has all of it
  warning: '/Feature1' needs Two.D, which is not in it: '/Feature2' stops at g98dk87ir, and would have to go on to gatw5tbny "Add D"
```

- **It always holds.** What others need of later recordings does not come along quietly: the trial says what is missing, and which recording would be far enough.
- The release keeps it: `cg release show` says where each feature stopped, for everyone.
- **It holds for one release.** The next one keeps what this one has until you select the feature again: `--features /Feature2` takes all of it, `/Feature2@<recording>`
  a part of the way. So that nobody forgets, a release on the latest one says "/Feature2 is still at g98dk87ir "Add C": 3 later recording(s) are not in it".
- What the release underneath already has is not taken back. To leave something out again, build on an older release.
- A sub-feature comes with what it sits in: stop `/Pay/Card` at a recording, not `/Pay`, when both are in it.
- `--changes` is something else: it takes the recordings that you name, and not those before them.

**Work of others.** A release is made from the branches as you have them. After a `cg fetch`, the trial and the release say what is still waiting:

```text
warning: /Pay: origin has 2 commit(s) that are not in yours, so they are not in this release; 'cg fetch --merge --all' brings them in
```

It knows what the last fetch brought, so fetch before you release. A feature that stops at a recording is left out of this, and so are single recordings taken with `--changes`.

**Hotfixes.** Fix the bug in the feature it is in. It does not matter what else that has got since, or which releases came after:

```sh
cg feature switch /Pay
... fix ...
cg record -m "Fix the fee"                               # prints the id of the recording, and so does cg log
cg release create r1.1 --on r1 --changes g9gdm9xtv       # r1 and the fix
cg release create r4 --on r3 --with r1.1 --features /Next   # r3, the fix and /Next
```

- **`--changes`** takes the recordings that you name, and of the rest of their feature only what they build on: an earlier edit of
  the same method, or something new that they call. The trial marks those with "what you chose builds on it". When that is
  more than you want in the hotfix, make the fix on the old code instead: `cg feature new /PayFix --base r1 --switch`.
- **`--with r1.1`** adds what `r1.1` has and `r1`, on which it was made, does not. Selecting `/Pay` does that as well, with everything else that is new in `/Pay`.
- When a later release has changed the same method, the trial shows a conflict: `cg pull` the one into the feature that has the
  other, settle it there, and select that feature too.
- When the fix is not needed any more, because something else took its place, say so: `cg supersede <fix> --by <change> -m "<why>"`.
  A release that has the other one is not told of the fix any more.

**Releases are not merges.** A release's commit follows the one it is built on, and names its features in the message; it does
not have their branches as parents. If it did, git would count the features as merged, and a later release without one
of them would take its code away from its own branch at the next merge. With `--latest` it follows the one that was the latest, too, so that branch only ever goes forward.

**Without git.** `cg` and `cg-server` speak git's own language themselves, to and from any git server, over `https`, `http` and `ssh`
and between folders. Nothing in them starts `git`.

- **Logins** for `https` come from the helper that git's settings name (`credential.helper`), when that program is there; then
  from the Windows Credential Manager, under the names that Git for Windows uses; then `cg` asks, and has Windows keep what
  was right. On Linux and macOS without a helper it asks every time. GitHub wants an access token in place of the password.
- **`ssh`** addresses need the `ssh` program, which Windows, macOS and Linux bring along: it has your keys.
- **Packs.** Every push and recording adds files under `.git/objects`. When there are many, `cg` puts them into one, as `git gc` does.
  It throws nothing away, and finds no new differences to save space with: `git gc` packs tighter.

**Merges that wait.** When a merge, cherry-pick or revert stopped at a conflict, in an IDE or with git, edit the marked files:
`cg record` finishes it, `cg discard` takes it back. A rebase that stopped can be taken back. A branch that starts before `r0` becomes
a feature with `cg feature adopt <branch>`, which merges `r0` into it.

**Instead of blame.** `cg log --symbol Order.Refund` lists the changes to a class, method or file, the newest first: who, why, in which
features, and the first release that has each. It follows renames, and finds what is gone. What came before `r0` is one entry.

**What there is no command for.** `cg` has no bisect or stash, does not look into submodules, and does not sign commits or run hooks. For the rest: `cg pull` takes single changes where git cherry-picks,
`cg withdraw` takes them out where git reverts, and `cg feature rebase --onto` moves a feature to another release.

## What cg keeps at GitHub

GitHub and other git servers store commits, branches and tags, and know nothing of changes. So `cg push` also stores its own data there, as
plain files in commits that only the name `refs/cg/data` leads to:

- **What the commits stand for**, so that nobody has to work it out again. In a clone of Flask with 78 commits to read, `cg clone`
  and `cg init` took under 4 seconds together, instead of 12 for `cg init` alone.
- **What no commit says**: changes marked as revoked or superseded, notices, what was pulled, decisions, and what features use of each other.

- **Why code is as it is**: [tasks, descriptions, what files are for](#why-code-is-as-it-is), and the conversations that somebody has shared.

It is not a branch: a plain `git clone` or `git fetch` does not get it, and it is no part of your history. `cg clone`, `cg init` and
`cg fetch` read it. Only what is new travels, and when two people push at the same moment, the second one's `cg` puts both together.

- **It is checked, not believed**, as with [the server](#the-server): what does not give exactly the commit's files is not used. If the data cannot be
  read, `cg` says so and works everything out itself; a fetch or push of commits never fails because of it. Like there, the list
  of what a change uses is taken on trust from whoever may push.
- **It takes room.** In 13 open-source projects, between a quarter and twice as much as the git data, for 60 to 150 commits. Whoever can read the repository
  can read it, and it holds the text of the methods that were changed: also of commits that are only on a branch that was removed later.
- **To be rid of it:** `git push origin :refs/cg/data`. Nothing is lost but marks that nobody has fetched. To never send or read it, write `[cg]` and `share = false`
  into `.git/config`.
- **A server can refuse it**, for example by a rule about names. `cg push` says so; the commits are pushed all the same.

## The server

`cg-server` serves one repository. Any git client can clone, fetch and push; nobody needs `cg`, and the server does not need git. On every push it reads the
new commits, checks the features against each other, and shows the result on a page, where releases are made as well.

```text
dotnet run --project src/Tools/ChangeGraph.Server -c Release -- D:\repos\shop.git --port 5080

  page   http://127.0.0.1:5080/
  clone  cg clone http://127.0.0.1:5080/shop.git
```

The folder is a bare repository; it is made if it is not there. If somebody has run `cg init` before pushing, push with `cg push --all`, or push the tags too;
otherwise the page offers to start the history. The branch `latest` moves only when a release is made that is the latest, and pushes to it are refused.

**Work is done once, by whoever pushes.** `cg push` sends what `cg` has worked out along with the commits, and the server takes it over.
`cg fetch`, and `cg init` in a clone, get it from there. With plain `git push` it is missing, and the server works it out. On
NUnit (160,000 lines):

| | sent along | worked out |
|---|---|---|
| the server reads the first push (the whole project and 12 commits) | 5.4 s | 25.7 s |
| the server reads one more commit | 0.2 s | 1.0 s |
| `cg init` in a clone, with those 12 commits | 7.3 s | 30.1 s |

- **What comes along is checked, not believed.** The changes must have the ids that this commit gives them, every text must match its hash, and
  together they must give exactly the commit's files. If anything is off, the commit is read as if nothing had come. What is not
  checked is the list of what a change uses and depends on: the server trusts whoever may push with that.
- **What no commit says is shared as well**, by `cg push` and `cg fetch`: changes marked as revoked or superseded, the notices about them, what was pulled, [tasks and what was said about them](#why-code-is-as-it-is),
  what was decided about dependencies and breaks,
  and what features use of each other. If two people say something at the same time, both count. `cg op revert` takes a mark
  back for everyone, with the next `cg push`. A release that would hold a revoked change says so.
- **Other places have no page** and compare nothing; they only [keep the data](#what-cg-keeps-at-github).
- **A push is all or nothing.** What arrives is kept apart until every object has been read and nothing that it speaks of is missing. Then
  the branches move. Clones of a part of the history (`--depth`) work; `--shallow-since`, `--filter` and git's old `git://` do not.
- **Comparing features is the server's work.** What several people have pushed meets there first. It is done after the push, so
  nobody waits for it.
- **Only what changed is read.** A push of three files parses those three; everything else is known by its hash.
- **Only what has to do with each other is compared.** Two features do when both changed the same thing, or when code that
  one changed mentions something whose outside the other one changed (its name, parameters or type; another body does not count).
- **It listens to its own computer only.** For others, set `CG_SERVER_PASSWORD` and give `--listen 0.0.0.0`; `cg`, git and the
  browser ask for it. There is one password for everybody, and no HTTPS: put it behind something that has both.

## Why code is as it is

A commit says what was changed. `cg` can keep four more things with it:

| | What it is | Command |
|---|---|---|
| **Task** | what recordings, and so the files in them, are for: a title, details, and a link to an issue | `cg task new` |
| **Conversation** | what was said with a language model about a task, word for word | `cg task talk` |
| **Description** | what one recording does for its task | `cg record --about`, `cg describe` |
| **Purpose** | what a file is for | `cg purpose` |

```sh
cg task new "Fee is a hundred times too high" --link https://acme.example/issues/SHOP-12
... fix ...
cg record -m "Fix the fee" --about "The rate was a percentage used as a factor." --by claude-opus-5-6
cg purpose src/Pay.cs -m "Works out what a payment costs." --by claude-opus-5-6
cg task talk SHOP-12 session.md --by claude-opus-5-6
```

```text
cg task show SHOP-12
task txi5syu3a9k3sjkwi  "Fee is a hundred times too high"
  2026-12-28 17:52  Ash  https://acme.example/issues/SHOP-12
  recordings are for it in /Pay
* gnptwktm2  2026-12-28 17:52  Ash  "Fix the fee"  [/Pay]
    The rate was a percentage used as a factor. (by claude-opus-5-6)
    file src/Pay.cs
  conversation kgt7td2b3  session.md (by claude-opus-5-6)  14 KB  only on this computer
```

- **`cg` writes none of it.** It calls no model. Whoever writes the code hands the texts over: you, or the agent, which the [guide for agents](#using-cg-from-ai-agents) tells to. `--by` says which model wrote one.
- **After `cg task new`** the recordings of the current feature are for that task, until `cg task start <other>` or `cg task stop`. `--task` names one for a single recording. Commits
  made with plain git have none; `cg describe <recording> --task <task>` says it later. A task may have recordings in several features.
- **Conversations stay on your computer** unless you say `--share` or `cg task share`. Then the next `cg push` gives them to everyone who can read the repository, and that cannot be taken
  back. Passwords and keys are easily pasted into one, so look through it first. Descriptions and purposes always go along with a push, and so do tasks, each with its latest title and details only: an earlier title that was never
  pushed stays on your computer.
- **An app on top of `cg` can hold a task back** (`Repository.TaskHold`) until something is recorded for it, a conversation about it is shared, or it is turned down (`TaskReject`). One that was turned down says so in
  `cg task list` and `cg task show`, with the feature it was in.
- **The last word counts.** Nothing is edited: saying it again adds another one, which everyone sees instead.
- **A purpose stays with its file** when that is renamed, and `cg purpose <file>` says how many recordings have changed the file since it was written.
- `cg log` and `cg show` have the task and the description of each recording. None of it is in a commit.

## Using cg from AI agents

[`docs/changegraph/AGENTS.md`](AGENTS.md) is a guide written for AI agents that drive `cg` from a shell and know
nothing about it: the rules that matter (never run bare `cg`, never touch `.git/cg`, record with
an intent, check exit codes), the mental model, every command with its options, a decision
guide, recipes (new repository, task in a feature, release, sync, conflicts,
undoing work, lost data) and an error table. The same text
is built into `cg` as `cg help ai`, so an agent with only the `cg` binary can read it. To have
agents in a project pick it up automatically, copy it there as `AGENTS.md` (or `CLAUDE.md`,
`.github/copilot-instructions.md`, ...).

## Adding a language

Add an entry to `src/spaice.dev.App/VersionControl/grammars/languages.json` (name and extensions) and write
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
R and Bash (line-sensitive, keyword blocks, heredocs), SQL (case-insensitive,
`$$` bodies, `GO` batches).

## How it works

```text
src/spaice.dev.App/VersionControl
  Resolve/  the code map: tokens, symbols and lookup, declared types, the walker that follows expressions; CodeGraph,
            Project.Shown and Project.Reach: the map that is kept, and which code an edit can be of concern to; Pages and
            Project.Pages/.Web: the code in pages, and links between pages, style sheets, scripts and C#; Folders: files that
            are loaded by a name put together; Seen/: what functions are given while tests run
  Syntax/   Grammar/ (EBNF reader, DFA lexer, scanners, layouts, parser), Markup/ (HTML, Razor, Vue, Angular), Languages,
            UnitExtractor
  Text/     Lines + member markers, Myers diff, three-way merge
  Model/    Change, Op, Feature, Release, Operation, ...
  Git/      GitRepo (all that is done with a repository; .Remotes: fetch, push and clone; .Tidy: packs; .Hidden: refs/cg/data; .Unfinished: merges that wait), GitFiles, GitSettings,
            CommitIndex (git's commit-graph file, and searching history with it). The rest of ChangeGraph uses git only through these
  Git/Store/, Objects/, References/, Storage/, Worktrees/, Integration/  behind GitRepo: one repository as git keeps it (GitStore), its
            objects, its branches and settings, its files on disk, the working folder, and merging. Much of it comes from
            https://github.com/Lokad/Git (MIT, see Git/LICENSE.txt), cut down to what ChangeGraph uses
  Git/Transfer/  GitClient and GitService (the two sides of git's protocol), Connections (http, ssh, folders), Selection (what
            the other side lacks), Packing (packs, out and in)
  Storage/  RepoStore (.git/cg, taking back what was cut off), Pack and DataPacks (texts and changes, many to
            a file), RepoLock (one command at a time), Files (replacing files as a whole)
  Share/    CgServer (talking to a cg-server), HiddenData (what cg keeps in other repositories), Exchange (what cg
            push and cg fetch do besides what git's do), Logins
  Engine/   Recorder (files -> changes), Materializer and Stage (changes -> snapshot), SnapshotCache, BreakFinder
            (feature check), Repository (API; .Git: reads commits as changes and writes changes as commits; .Check:
            which features have to do with each other; .Verify: verify and repair; .Share: what
            commits stand for, given and taken; .Marks: what no commit says; .History: the changes to a symbol; .Join: what others
            did on the same feature; .Decide: what people know better; .Depend, .FeatureEdit)
src/Tools/ChangeGraph.Cli      the cg command
src/Tools/ChangeGraph.Server   cg-server: git over HTTP, and the page that shows features and makes releases
tests/ChangeGraph.Tests  scenario and randomized tests (plain console runner)
```

- **Units and markers.** A unit's own text is its lines, with each member replaced by a
  marker line. A method body edit therefore touches only that method's unit, and adding
  a member is a marker insertion in the parent.
- **Recording.** Parse the file, match units to the previous snapshot (kind + name;
  same-named siblings such as partial classes or Swift extensions are paired by
  content in order; then body similarity for renames; then same-file moves), and emit, per
  unit: removals, then its own edit, then member placements, each built on the previous
  one. Replaying a feature therefore reproduces its files byte for byte. The randomized
  tests check this after every recording.
- **Materializing.** Close the set over stored resolutions, check that every
  dependency is present, order by dependencies (ties by time, then id), apply each edit
  with a three-way merge against the unit's current text, then replay renames onto
  identifiers written by changes that did not know about them. When a known snapshot holds part of the set
  and all other changes are later, only those are applied to it: the release under a feature is worked out once.

### How it is stored, and what happens when things go wrong

Your code is in git's commits. `.git/cg` holds the changes read from them, what each commit stands for, what people decided and what they said about tasks and files, in a few pack
files that are written once and never changed; the features and releases as small JSON files; and the operation log.
Nothing in git refers to it: without that folder there is still a whole git repository, and `cg init` starts again.

- **One command at a time.** A command that changes something holds a lock from its first look to its last write;
  another one waits for it, up to a minute (`CG_LOCK_WAIT=<seconds>`). The lock is an open file, so it is gone when the
  program is, however it ended. Commands that only look need no lock. This is for commands on one computer (or a shared
  folder that supports file locks); between computers, use `cg push` and `cg fetch`.
- **All or nothing.** What a command writes is flushed to the disk before anything refers to it, and every file is
  replaced as a whole. A command that is cut off, by a crash or a power cut, is taken back by the next one; if it was
  putting files into the working folder, the next one finishes that. A file you save while cg is switching features is
  left as you saved it, and cg says so.
- **`cg verify`** reads everything, checks it against its checksums, works out every feature and release from its
  changes and compares that with git's commits and the cache. It changes nothing (apart from taking back or finishing a command that was
  cut off, as any command does); the exit code is 2 when something is wrong.
  **`cg verify --repair`** takes what is damaged or missing from other packs, or reads the commits again: they give the
  same changes with the same ids every time. Earlier states in the operation log are in no commit; if those are lost, the
  log starts anew.
- **The cache** (`.git/cg/cache`, safe to delete) keeps worked-out snapshots, parsed files and the code graph.
- **What tests showed** (`.git/cg/seen.json`, safe to delete) is there again after the next run of the tests.

How long commands take, on two cores of a cloud machine:

| | NUnit, 160,000 lines | Humanizer, 157,000 lines |
|---|---|---|
| `cg status`, one file edited | 0.6 s | 0.7 s |
| `cg record`, one method | 2.9 s | 2.9 s |
| the same, when another feature changed the same code | 6 s | 7 s |
| `cg feature switch` | 0.5 s | 0.6 s |
| `cg feature check`, 2 features that have nothing to do with each other | 3.5 s | |
| the same with 20 | 3.7 s | |
| `cg init` | 17 s | 13 s |
| size of `.git/cg` after `init` | 39 MB | 30 MB |

Features that do have to do with each other are read as a whole, about two seconds for each at this size. The result is kept, so
that a check costs that again only for a group in which something has moved.

## Limits of this prototype

- **What stays on one computer.** The operation log. A push with git instead of `cg` takes the commits only.
- **Reading many commits takes a while.** Each commit is looked at with the whole project in mind: about a second for
  160,000 lines. A branch with a hundred new commits takes minutes the first time, and nothing after that. What somebody
  has pushed with `cg` takes a fifth of that.
- **Not yet supported in git repositories:** Git LFS and other filters, sparse checkouts, partial clones, SHA-256 repositories.
  Submodules are versioned but not looked into. Files that are not UTF-8 text, or over 4 MB, are versioned as a whole.
- **The server is a first version.** One repository, one password, no users, reviews or builds.
- **Its git is new.** Neither the part that comes from Lokad/Git nor the transfers have been in use for long. The tests compare both
  with the real git. Tried so far: everything with GitHub from Windows,
  with git's own server side and with our own. Not tried: Azure DevOps, and
  sign-ins that are not a name with a password or token.
- **Dependencies can be missed.** Links through reflection, dependency-injection config, SQL
  in strings or another language are invisible unless declared (`--needs`, `cg deps require`), and where the
  resolver is not certain it falls back on names, which can tie a change to more than it uses (`cg deps deny`).
- **Rename replay is name-based.** It reaches code written by someone who had not seen the
  rename. It is skipped when another symbol still has the old name, and it does not rewrite calls in Bash scripts, where any word could be the name.
- **Outline grammars stop at declarations.** Expressions and statement bodies are
  matched as balanced groups, not parsed. Code the grammar does not cover (e.g. a
  preprocessor `#if` splitting a declaration, or macros that hide a declaration) is
  skipped as water and stays inside its parent unit, so nothing is lost.
- **When a newer cg reads a file better.** A repository keeps what the older one made of it. Files that it took for one piece, or
  for fewer, are divided anew with the next edit; if two features do that with the same file, it is a conflict. Nothing is lost, and `cg verify`
  finds nothing wrong. To avoid it, have everything read again before you go on: move `.git/cg` out of the repository,
  `git config cg.share false`, `cg init`, `git config --unset cg.share`, `cg fetch`. Ids of the changes in those files are others
  then, the operation log starts anew, and conversations that were not shared are only in the folder that you moved.
- **Moves.** Cross-file moves are recorded as remove + add. Reordering members is an
  edit of the parent unit.
- **Body edits merge line by line.** Two features editing the same method body can
  conflict like they would in git.
