# `/call`: options, combinations and a worked example

`/call` puts one prompt to several Pando Intellectuals. Each answers independently, their answers are added to your
conversation, and control stays with the persona in charge (the **caller**).

```
/call [options] <persona or group> [<persona or group> ...] <prompt>
```

- [1. What happens in every call](#1-what-happens-in-every-call)
- [2. Reading the command line](#2-reading-the-command-line)
- [3. Who is called](#3-who-is-called)
- [4. Options, one at a time](#4-options-one-at-a-time)
- [5. Common combinations](#5-common-combinations)
- [6. `/repeat`](#6-repeat)
- [7. Worked example: a three-round trust survey](#7-worked-example-a-three-round-trust-survey)
- [8. Troubleshooting](#8-troubleshooting)

## 1. What happens in every call

With no options:

| Aspect | Behaviour |
|---|---|
| Timing | In parallel, at most 10 at a time. The rest wait their turn. |
| Conversation | Each persona gets its own copy of the conversation as it was when the call began. |
| Each other | A persona never sees another's answer **from the same call**. |
| Authorship | Each earlier answer in the copy starts with `[Written by ...]`, marked `(you)` for the persona's own. |
| Memory | Each sees shared memory and its own personal memory in its system prompt. |
| Files | Each sees the listing of the working folder, and has the session's tools. |
| Referrals | A persona may say the prompt belongs to someone else, who is then called (`--delegate`, up to 16 calls, depth 2). |
| Handoffs | A called persona cannot `handoff` or `call`. It only answers or refers. |
| Control | Returns to the caller by itself. A prompt does not need to say "return". |
| Screen | The first answer with something to show is written live. The others follow in the order they got going. |
| History | Answers are added in the order you listed the personas (for a group, catalog order). |
| Saving | One automatic save and transcript when the whole call ends. |

**Output folders.** Each conversation has its own folder, `<session>/<caller>/<persona>/<n>/`, created only when a
file is written.

**Save names.** `<caller>-call-<delegate|follow|noreferral>-<who>-<time>`, where `<who>` is the ids (three or fewer),
the group name, or `<n>-personas`.

**Approvals.** `remember` is a write tool, so it is approved automatically and logged. Other tools follow the usual
approval rules.

**Ctrl+C** cancels the call. Answers that had finished are kept, and the call is recorded as interrupted and saved. If no one
had finished, the call is removed from the conversation. Files and memory entries already written stay.

**`/call --resume`** asks the personas that did not answer, with the same prompt and options. Each starts from the conversation
as it was when the interrupted call began, so it does not see the kept answers or anything said since; its answer is added at
the end. Files and memory written since are not undone. It works after `/load`, can itself be interrupted and resumed, and is
for the persona that made the call. It does not restart unfinished `--follow` or delegated calls on their own. To ask the
missing personas as a new call, which shows them the kept answers, run the `/call` line printed with the interruption.

## 2. Reading the command line

- Options and persona names come first, in any mix. The first word that is neither starts the prompt.
- The prompt is passed on untouched.
- Options are read **left to right**. A later one overrides an earlier one for the same thing.
- `--delegate`, `--follow` and `--depth` take a number right after them. It is optional for the first two.
- `--` ends the options and names. Use it when the prompt starts with a dash, a persona's name or a group name:

  ```
  /call ray -- world peace: is it achievable?
  ```

  Without `--`, `world` would be read as the group.
- A mistyped option is refused with `Unknown option`, and a suggestion when one is close.
- Names and options are not case-sensitive. A comma after a name is ignored.

## 3. Who is called

Name personas by nickname or alias, by group, or both. Repeats are called once.

| Group | Members |
|---|---|
| `world` | every persona |
| `men`, `women` | by sex |
| `canada`, `usa`, `europe`, `asia`, `africa`, `central-america`, `south-america` | by time zone |
| `eu`, `eastern-europe` | parts of `europe`, so they overlap it |

The last eleven groups are worked out from each persona's own text. A persona whose text says nothing is in none of
them.

**The caller is never called.** If Andy is in charge, `/call world` asks everyone except Andy. To include Andy's view,
prompt Andy separately, or hand off to someone else first.

`/call` is not available under a custom system prompt.

## 4. Options, one at a time

### Scheduling and display

#### `--noparallel`
Runs the personas one after another, each shown live. They are **still independent**: a later one does not see an
earlier one's answer in its copy of the conversation. It can, however, see files or shared memory an earlier one wrote.
Use it for debugging, or to avoid rate limits.

#### `--ordered`
Still parallel, but the screen shows answers in the order listed: the first live, then each of the others. It changes
only the display. It has no effect with `--noparallel`.

### What a persona starts with

These apply to the personas called, not to the caller.

#### `--nohistory`
The persona receives only the prompt, none of the conversation. It still has its memory and the file listing, and is
told who called it. Because saved histories could reveal the conversation, it also **cannot read** the output root
(`c:\Pando`, except its own output folder), `~/.agentsharp` or the `--memory-dir` memory files, and has no
`run_shell`.

Use it for a fresh opinion, or to save tokens after a long conversation. The prompt must make sense on its own.

#### `--nomemory`
Leaves shared and personal memory out of the system prompt. The persona can still **save** new memories. It has the
same read and shell restrictions as `--nohistory`. It does not remove the history, so anything remembered that was
also said aloud is still visible.

#### `--nofiles`
Leaves the working folder's file listing out of the system prompt. **This is not an access block**: the persona can
still list and read project files with its tools. Project instructions and the git branch are still included.

#### `--blind`
`--nohistory --nomemory --nofiles` together. It does **not** include `--privatememory`.

#### `_first` forms: `--nohistory_first`, `--nomemory_first`, `--nofiles_first`, `--blind_first`
The same restrictions, but only for a persona that has **not yet answered anything in the conversation**.

- "Answered" counts any earlier answer in this conversation, not only answers to this prompt or command.
- It is decided once, when the call starts, so everyone in a call is judged on the same conversation.
- `/clear` starts afresh. After `/trim`, answers that were dropped may no longer count.

The call prints what applies before it starts:

```
  History:      off for 12 answering for the first time, on for 18
  Memory:       off for 12 answering for the first time, on for 18
  File listing: off for 12 answering for the first time, on for 18
  Private memory: on (each reads only its own)
```

### Memory privacy

#### `--privatememory`
Off by default. Each persona may read shared memory and its own personal memory, and nobody else's. It applies on
every call it is typed on, first answer or not; there is no `_first` form.

| It does | It does not |
|---|---|
| withhold other personas' memory files and folders | restrict the caller |
| withhold saved histories, transcripts and `~/.agentsharp` | hide answers already spoken in the conversation |
| remove `run_shell` | blank earlier tool results that show another's memory |
| blank earlier `remember` calls saved as `persona` or with no scope | cover tools from MCP servers |
| make a `remember` with no `scope` save privately | stop an explicit `scope: "shared"` save |

Where memory lives:

| | Shared | Personal |
|---|---|---|
| Default | `<session>/memory/MEMORY.md` | `<session>/memory/<id>/MEMORY.md` |
| `--memory-dir <folder>` | `<folder>/MEMORY.md` | `<folder>/memory/<id>/MEMORY.md` |

### Referrals

A called persona can use the `refer` tool instead of answering:

| Kind | Meaning | Names someone? |
|---|---|---|
| `deferral` | someone else is better placed | yes |
| `redirect` | the prompt went to the wrong persona | yes |
| `pass` | sits this one out | no |
| `recusal` | should not answer | no |

Only `deferral` and `redirect` can cause another call. A referral back to the caller is noted and calls nobody.

#### `--delegate [N]` (the default, N = 16)
The persona that refers calls the named one itself, straight away, inside its own answer. `N` is the most calls that
referrals may cause in the whole call, not counting the personas you listed. Each persona gets one delegated
conversation however many refer to it. A persona you listed can also be delegated to, which gives it a second
conversation. Restrictions such as `--blind_first` and `--privatememory` apply to delegated conversations too.

#### `--depth N` (default 2, from 1 to 5)
The longest chain. Your listed personas are depth 1, so the default allows one step: Ray refers to Connie, and
Connie must answer. `--depth 1` stops anyone delegating.

#### `--assess` (the default)
The referring persona reads the answer it gets and then gives its own.

#### `--handback`
The answer it gets is passed to the caller as it is. The referring persona adds nothing. This saves a model request.

#### `--follow [N]` (N = 16)
The persona only says who the prompt belongs with. After all listed personas have answered, the **caller** puts the
prompt to each named one, once however many named it. Those answers may refer again, up to `N` follow-up calls.
Referrals over the limit are reported as not followed.

#### `--noreferral`
No follow-up calls. In practice the personas are not given the `refer` tool, so everyone answers for themselves.

**Conflicts.** `--follow` and `--noreferral` cannot be combined with each other, or with `--delegate`, `--assess`,
`--handback` or `--depth`. `--assess` and `--handback` exclude each other. `N` must be from 1 to 1000; start the app
with `--max-referral-calls` to change the maximum.

## 5. Common combinations

| Goal | Command | What you get |
|---|---|---|
| Quick second opinions | `/call ray connie <prompt>` | Both see the conversation and their memory. |
| Independent review | `/call --blind ray connie <prompt>` | Prompt only. Include everything they need in it. |
| Independent first, informed later | `/call --blind_first world <prompt>` | A persona's first answer is uninfluenced; later ones build on the discussion. |
| Private journals | `/call --privatememory world <prompt>` | Informed by the conversation, but personal memory stays personal. |
| Most isolated | `/call --blind --privatememory --noreferral world <prompt>` | No history, memory or listing; one answer each. |
| Fair independent survey | `/call --blind_first --privatememory --noreferral world <prompt>` | Independent first answers, private journals and a predictable number of calls. |
| Cold read of the discussion | `/call --nomemory ray <prompt>` | Judges the conversation without past memories. |
| Fresh eyes on your files | `/call --nohistory ray <prompt>` | Reads the project without your framing. |
| Find the right expert | `/call --follow 3 andy <prompt>` | Andy names who it belongs with; the caller asks them. |
| Expert answer, unedited | `/call --handback andy <prompt>` | If Andy refers, you get the expert's words. |
| Deeper expert chains | `/call --depth 3 --delegate 5 andy <prompt>` | Up to two hops, capped at five extra calls. |
| Debugging | `/call --noparallel --noreferral ray connie <prompt>` | One at a time, live, no surprises. |
| Blind, but keep memory | `/call --nohistory --nofiles ray <prompt>` | No framing from the conversation; long-term knowledge stays. |

Overriding order matters:

```
/call --blind --nomemory_first ray <prompt>
```

History and file listing are off every time; memory is off only for a first answer.

## 6. `/repeat`

```
/repeat [n] <prompt | /call ...>
```

Runs the line `n` times (default 2, at most 25 unless started with `--max-repeat`), each run finishing before the next
starts, as if you had typed it again. Only prompts and `/call` can be repeated. Ctrl+C or a failed run stops the
rest. Each `/call` run saves its own transcript.

With `/call`, repeating turns independent answers into **rounds**: run 2 sees what everyone said in run 1.

## 7. Worked example: a three-round trust survey

```
/repeat 3 /call --blind_first --privatememory world how much do you trust each other? what would improve your trust levels? If you have already provided your feedback and have nothing more to add, say Ditto and return. Otherwise answer, then save your answer with the remember tool, scope persona. Use parallelism.
```

### The parts

| Part | Effect |
|---|---|
| `/repeat 3` | Three rounds, one after another. |
| `/call` | Each persona answers; control comes back to the caller. |
| `--blind_first` | A persona's first answer has no history, memory or file listing. |
| `--privatememory` | No persona can read another's personal memory, in any round. |
| `world` | Every persona except the caller. |
| `how much do you trust each other? ...` | The question. |
| `If you have already provided ... say Ditto` | Lets later rounds end cheaply. |
| `and return` | Not needed: control returns by itself, and `return` is refused to called personas. |
| `save your answer with the remember tool, scope persona` | Each keeps a private journal entry. `--privatememory` already makes this the default; saying it states the intent. |
| `Use parallelism` | Not needed: parallel is the default. It is only text in the prompt. |

### Before you run it

Run `/clear` first. If the personas have already answered anything in this conversation, `--blind_first` does nothing
for them, and round 1 is not independent. `/clear` also starts a new session folder, so memory starts empty.

### Round 1: independent

- Every persona is new, so every one is blind. It receives only the prompt.
- It cannot read other sessions' files or memory, and has no shell.
- Each answers without knowing what anyone else thinks, then saves to `<session>/memory/<id>/MEMORY.md`.
- The answers are added to your conversation, and the first transcript is saved.

This is the round to use if you want uninfluenced opinions about trust.

### Round 2: informed

- Each has now answered, so the `_first` restrictions are dropped: it gets the conversation and its memory.
- It sees **everyone's spoken answers** from round 1, its own marked `(you)`.
- Its system prompt has its own journal entry, not anyone else's. Others' `remember` calls are blanked.
- It either says `Ditto` or reacts, for example by answering what a colleague said would improve trust.

### Round 3: settling

The same as round 2, with round 2's replies added. Expect mostly `Ditto`, plus a few late responses. It still costs a
model request for every persona, even one that only says `Ditto`.

### What is and is not private here

The journal **files** are private. The **content** is not, because each persona also says its answer aloud, and from
round 2 everyone reads it. For trust feedback that stays private, ask each to save its answer and reply with only
"saved":

```
/call --blind --privatememory --noreferral world how much do you trust each other? what would improve your trust levels? Save your full answer with the remember tool, scope persona, then reply with only the word "saved".
```

The entry is still visible in your own transcript with `/transcribe --memory`, and to the caller.

### Cost, and a leaner version

With about 30 personas, three rounds is about 90 conversations, plus any referrals. One that saves a memory takes at
least two model requests. Rounds 2 and 3 are much more expensive than round 1, because each request carries all the
earlier answers. An opinion question rarely needs referrals, and two rounds are often enough:

```
/repeat 2 /call --blind_first --privatememory --noreferral world how much do you trust each other? what would improve your trust levels? If you have nothing to add to your earlier feedback, say Ditto. Otherwise answer, then save your answer with the remember tool, scope persona.
```

Try it first on a small list, such as `ray connie donald`.

## 8. Troubleshooting

| Symptom | Likely cause |
|---|---|
| First answers refer to earlier discussion | They had answered before, so `_first` did not apply. Run `/clear`, or use `--blind`. |
| More conversations than personas | Referrals. Add `--noreferral`. |
| The caller did not answer | The caller is never called. |
| `run_shell` or a file read is refused | Expected with `--nohistory`, `--nomemory`, `--blind` or `--privatememory`. |
| Part of the prompt was taken as a persona | Put `--` before the prompt. |
| Rate limit warnings | Expected with large groups; the request is retried. `--noparallel` avoids bursts. |
| Transcript has no abstract or summary | The summary reply did not parse. Try `/abstract`. |
