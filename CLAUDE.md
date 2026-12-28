@AGENTS.md

# For Claude Code

- `AGENTS.md`, brought in above, holds the rules for this repository. Put new rules there, so that every agent has them. Only what concerns Claude Code alone belongs here.
- **The live test needs its own sign-in.** With `CLAUDE_LIVE=1`, and when trying the app with a real agent, spaice starts Claude Code as a separate program, which can't use your session's sign-in. If it says the sign-in has expired, ask the user to run `claude auth login` in a terminal.
- **Several test programs can run in one command**, each with its own classes, and the whole suite is then done in about a minute.
