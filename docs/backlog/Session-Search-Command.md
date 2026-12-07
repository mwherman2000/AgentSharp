# Backlog: a `/search` or `/find` command for saved sessions

| | |
|---|---|
| Status | **Backlogged.** Not designed or built. |
| Date | 2026-12-07 |
| Raised by | Michael W. Herman |
| Affects (when taken up) | `AgentSharpLib/Memory/SessionManager.cs`, `AgentSharpApp/Ui` (command parser, `ReplHost`, help), `AgentLucyApp`, `README.md` |

## The idea

A `/search` or `/find` command to look for text in conversations.

## Why the compaction chain may help

Since `/compact` began chaining saved sessions, a compacted conversation records `previous_session_id`, the session saved before its latest compact, and that session records the one before it (see "Automatic saves" in [HANDOFFDESIGN.md](../HANDOFFDESIGN.md)). A search could follow the chain to:

* find text in turns that `/compact` has removed from the current conversation;
* limit a search to one conversation's own history instead of every saved session;
* report one match once, although several saved sessions repeat the same turns.

## To decide

* **Name:** `/search`, `/find` or both.
* **Scope:** the current conversation and its chain, all saved sessions, or either.
* **Results:** what to show for a match, and how to open it (for example, with `/load <id>`).
* **Broken chains:** a deleted or renamed session file ends the chain there, and sessions compacted before the chaining have no pointer.
