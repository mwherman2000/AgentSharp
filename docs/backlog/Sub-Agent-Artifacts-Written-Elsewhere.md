# Backlog: a temp agent that writes outside its own folder gets no credit

| | |
|---|---|
| Status | Not built |
| Date | 2026-12-23 |
| Raised by | Michael W. Herman |
| Affects | `SubAgent` (its folder note and how it decides what it made), the Referral Graph's `*` and language suffix |

---

## 1. What was seen

In a `/call world`, Pope PowerShell VII's temp agent `fart-sound-builder #1f844bef` shows no `*` and no language in the
Referral Graph. The persona's instructions told it to use the persona's folder (`...\andy\pope7-2`) "for everything", so it
wrote `fart.js` and two `.wav` files there. Its own folder, `pope7-2\fart-sound-builder\`, is empty.

## 2. Why

What a temp agent made is decided by looking only in its own folder. The history therefore records
`Sub-agent: Pope PowerShell VII -> fart-sound-builder #1f844bef`, without `(artifacts)` or `[js]`. The files are credited
to the persona (`Artifacts: Pope PowerShell VII [js]`).

## 3. Proposed fix (both)

1. In the sub-agent's folder note, say to create files in its own folder even if the task names the caller's. Cheap, but a
   model may still ignore it.
2. Credit a temp agent with what it writes with `write_file`, wherever that is. More reliable, but misses files made by
   shell commands.

For the session where this was seen, the agent's record can also be filled in once (`(artifacts) [js]`) in a new history
file.
