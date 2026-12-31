# For GitHub Copilot

Read `AGENTS.md` in the repository's root before you change anything: it holds the rules for this repository. Put new rules there, so that every agent has them. This file repeats only what matters most, for the editors that don't read `AGENTS.md`.

- spaice is a desktop app in C# on .NET 10, with an Avalonia window written in Razor through Blazonia. Its projects, namespaces and program are called `spaice.dev`.
- Test with `dotnet run tests/all.cs`, which runs the test classes side by side. A behaviour change comes with a test.
- Before every commit, check that `README.md`, `AGENTS.md`, the website (`index.html`, `site`), the user guide (`wiki`) and `KB.md` are still true, and update them in the same commit.
- Set `SPAICE_DEV_DATA` to a scratch file before running the app: without it, it opens the user's real workspace.
- The window never waits for slow work: git, ChangeGraph and the agent run in the background.
- The repository is public: no names, addresses, keys or paths from someone's computer.
- Commit, push, merge or release only when the user asks.
