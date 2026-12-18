# Oversized tool results and the one-turn dead end — backlog

**Status: not implemented.** Raised 2026-12-17 when a session became unrecoverable: turn 32 had `read_file`
read two saved web pages (a LinkedIn profile and an "About Us" page, as `.html`), the request reached 1.89M
tokens against a 1,000,000-token window, `/compact 50` dropped the 27 older turns but could not drop the newest
one ("there is only one turn, and the newest turn is always kept"), and `/save` and every later request failed
with a 400.

Already done from this incident (not backlog): `read_file` converts browser-saved `.html`/`.htm` pages to
Markdown (detected by the Chrome/Edge `saved from url` comment, the SingleFile banner, or a sibling
`Name_files`-style folder; `raw=true` bypasses), and the `/sessions -chains` and `/find` labels show each
session's token count, with a `*` when it is an estimate.

## Design constraint: no truncation

**Do not cut content off to make it fit.** A truncated result skews the information the model works from, and so
its understanding, and it does so without the model or the user seeing what was lost. Every item below must
instead keep the content complete and reachable: offload it, page it, or refuse loudly with the size and how to
read it in pieces. A size limit may *decline* to deliver a result; it may not deliver a clipped one that looks
whole.

## 1. `read_file`: a size limit that refuses or pages, never clips

`ReadFileTool` limits by lines (2,000) but not characters, so a few huge minified lines pass any limit.

- Over a character limit (about 100k), return an error that states the file's size in characters and estimated
  tokens, and says how to read it in pieces, not a partial read.
- Add a character-based window (for example `char_offset` + `char_limit`) so a one-line megabyte file can be read
  completely in several calls; today `offset`/`limit` are lines only and cannot split a long line.
- Always say what part was returned ("characters 100,000-200,000 of 1,430,221").

## 3. `/compact` when only one oversized turn is left: offload, don't elide

`HistoryCompactor` always keeps the newest turn, so a single turn bigger than the window cannot be compacted.

- Replace each large tool result in that turn with a pointer: it is written in full to a file (session folder)
  and the history keeps its path, size and the tool call that produced it. Nothing is lost; the model can
  re-read it in pieces (see item 1).
- Same for `/save` and `/load` of such a session: the saved file must stay sendable.
- Needs care with `tool_use`/`tool_result` pairing (see `docs/history-compaction-backlog.md`) and with prompt
  caching, since it rewrites history.

## 4. A guard on any single tool result: spill to a file, or refuse

Other tools (`run_shell`, crawl, future ones) can produce the same oversized result.

- Above a share of the context window (about 25%), do not put the result in history. Spill it to a file and
  return the path, size and a short description of how to read it in pieces, or refuse with the same message.
- Applies in one place (the loop or tool registry), so every tool is covered, in both the streaming and
  non-streaming loops (`docs/streaming-vs-sync.md`).
- May make item 1's limit mostly redundant; decide after item 1 is in use.

## Order

1, then 3, then 4. Item 3 is the recovery path; 4 only adds protection against tools other than `read_file`.
Related: `docs/history-compaction-backlog.md` (the general input-side problem).
