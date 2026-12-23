# Backlog: Persona Referral (called personas reaching for the handoff tool)

| | |
|---|---|
| Status | **Mostly built (2026-12-23); see section 6 for what is not.** Tried by hand with real personas: delegation, assess, passes and the nested transcript work. Not yet tried: `--follow` and `--handback` with real personas. |
| Name | **Referral**: a called persona says "this one isn't mine, try Ray", and the caller decides what to do. A decline with no name is a referral to nobody. |
| Date | 2026-12-23 |
| Raised by | Michael W. Herman |
| Affects (when taken up) | `AgentSession.CallAsync` (the called persona's `ToolScope`), `HandoffTool`, `CallTool`, the called persona's handoff context text |

---

## 1. What was seen

During `/call world fart`, DevMan Pando (a called persona) answered, said aloud that it would "hand control back to Andy",
and then called the `handoff` tool with `{"persona": "return"}`. The call guard refused it ("You were called to answer one
prompt, and control goes back to the Pando Intellectual that called you by itself when you finish…"), DevMan answered again
in plain text, and the call finished correctly (`Return: DevMan Pando -> Andy Pando`). Control, the handoff stack and
later calls were unaffected. Working as designed.

## 2. The cost, as it is

* A red error line in the output, and the answer given twice (once before the tool call, once after).
* A few wasted tokens per persona that tries it.

## 3. The cheap fix

Hide `handoff` and `call` from called personas altogether, through the same mechanism that hides `remember` under
`--nomemory` (`ToolScope.Denied`). They never see the tools, so there is no error line and no duplicate answer. Keep the
runtime refusal (`HandoffQueue.CallInProgress`) as a backstop.

## 4. Why it may be worth more than a fix

The model reached for a handoff on its own, to say "I'm done, back to the caller". That is a persona using the
handoff/return vocabulary unprompted and correctly. Harnessed, it could become a deliberate signal:

* a called persona that *wants* to pass the prompt on ("this is Ray's question, not mine") could say so, and the caller
  decide what to do with the suggestion (a visible "DevMan suggests Ray");
* a persona could decline a prompt cleanly ("not a code review request") instead of answering around it;
* chains of calls (A calls B, B asks C) with an explicit depth limit, instead of the flat refusal there is now.

Each of these needs a design: who decides, how the suggestion is recorded in the history and transcript, and how loops are
prevented. Until then the refusal stays and the tools stay hidden from called personas.

## 4a. Who performs the referral: the referrer or the caller

**Decision (superseded by 4c): the default is `--delegate 16 --assess`; the caller-follows design below (`--follow`) is the opt-in alternative.** The text below argues for the caller performing the `/call`; it now describes `--follow` mode.

* **Control stays in one place.** A called persona only answers today, which is what keeps `/call` bounded: no chains, no loops,
  no fan-out cost nobody chose. If DevMan could call Ray, Ray could call Erica, and so on; that needs a depth limit and
  approval logic before it is safe.
* **The caller can judge it.** Andy, or the user at the REPL, sees "DevMan refers this to Ray (Redirect: not a code review
  request)" and can decline, pick someone else, or accept. A referrer that calls directly makes that decision for the caller.
* **The history stays readable.** The transcript reads Andy -> DevMan -> referral -> Andy -> Ray, in the order it happened. A nested
  call needs another level of indentation and a record of who called whom.
* **The options carry over.** The follow-up call reuses the original `--blind`, `--nohistory`, `--nomemory` and `--noparallel`. A
  nested call would have to inherit them by a rule of its own.
* **Cost:** one extra step. For a person at the REPL it is one more command; for a model caller (Connie) it is one more turn.

**`--follow` mode (opt-in): the caller follows referrals itself.** When a called persona answers "this isn't mine, try Ray", the caller makes the
follow-up `/call` to Ray without the user typing it.

* **Limit: one number, N, the total follow-up calls in the whole `/call`.** It bounds every shape (a loop, a chain, a group
  fan-out) on its own, so `--follow` has **no loop guard and no depth**: a ping-pong (DevMan refers to Ray, Ray to DevMan) just
  uses up N, and the referral that is left over is shown and not followed. **Default N is 16**, the same as `--delegate`.
* **Coalescing, not a guard:** referrals to the same persona are followed with one call, however many referred to him (12 personas
  in a group call all saying "try Ray" make one call to Ray, not twelve). An optimization; each distinct persona counts once
  toward N.
* **`/call --follow [N]`:** set N (default 16); `--follow` alone is the default. N must be at least 1; `--follow 0` is an error.
* **Off:** `--noreferral` (see 4c) turns referrals off for both modes, so a referral is only shown. `--follow 0` is an error.
* **Syntax:** `/call [--follow [N]] [--blind] [--nohistory] [--nomemory] [--noparallel] <personas> <prompt>`.
  `--follow` with `--delegate`, `--depth`, `--assess` or `--handback` is an error.
* **Still the caller's call:** every follow-up is made by the caller, never by a called persona; it reuses the original
  `--blind`, `--nohistory`, `--nomemory` and `--noparallel`, and each hop is recorded in order in the history and transcript
  (Andy -> DevMan -> referral -> Andy -> Ray).
* **Only a referral that names a persona is followed.** A pass or recusal with no one named ends there and is just shown.
* **Open:** whether the user is asked to confirm each follow-up or it runs unprompted.

**Not the default:** the referrer calling the third persona itself (a nested `/call`). It needs a depth limit, a total-calls
counter, inherited options and nested transcript indentation, and it takes the decision away from the caller. Offered as the
opt-in `--delegate` (see 4b).

## 4b. `--delegate` and `--assess`: the target calls on

The default (see 4c), in the other direction from `--follow`: the called persona itself calls the third persona, and the chain runs without
returning to the caller until it ends. This is the nested call rejected above, taken up as the default mode.

* **`[--delegate [N]]`:** a called persona may call another persona itself. **N is the total number of calls in the whole `/call`,
  delegated ones included, the same meaning as `--follow N`** (default 16, see 4c). **`--depth M`** is the separate depth limit: the
  longest chain (see Limits).
* **Mutually exclusive with `--follow`.** With both on, a referral would be performed twice, once by the persona and once by the
  caller. The parser rejects the combination with a clear message. `--delegate` is the default and `--follow` the opt-in, a choice made
  in 4c; delegating gives up the caller's chance to judge each step.
* **Handback (`--handback`; not the default):** the persona hands the prompt on and the answer of the persona it delegated to is
  the answer for that target. The delegating persona adds nothing. Cheap, and close to a handoff.
* **`--assess` (compose; the default):** the persona calls the third persona, reads the answer and replies with its own (a summary, a comment,
  a correction). Deeper and dearer, because the delegating persona makes another request after the answer comes back.
  `--assess` is a modifier of `--delegate` and is the default, so it only matters to be explicit; with `--follow` it is rejected like
  `--delegate` is.

### Limits

* **No loop guard.** A persona already in the chain *may* be delegated to again (Andy -> DevMan -> Ray -> DevMan is allowed). The
  limits below are the only protection; a ping-pong simply uses up its depth or the total.
* **Both a depth limit and a total count are required for `--delegate`** (unlike `--follow`, which needs only a total):
  * **Depth** bounds how long any one chain is (Andy -> DevMan -> Ray -> ... ), so a chain cannot run on.
  * **Total count** bounds the calls made in the whole `/call`, delegated ones included. Depth alone bounds a chain, not the call:
    if a delegating persona may name several personas or a group, the calls multiply at every level (30 targets, each delegating
    to several, each again). When the count is reached, further delegations are refused with a message the persona can read, and
    it answers itself.
  * **Syntax:** see 4c. `--delegate N` sets the total (default 16); `--depth M` sets the depth (Andy -> DevMan -> Ray is depth 2; proposed default 2, hard maximum 5). `--depth 0` and `--delegate 0` are errors (`--noreferral` turns it all off). Both limits are checked on every
    delegation; whichever is reached first refuses it.
* **Inherited options:** `--blind`, `--nohistory`, `--nomemory` and `--noparallel` carry down the chain.
* **Transcript:** each level of the chain is indented one step further than the one that called it (the half-inch indent of a
  called conversation, extended by depth).
* **Tools:** a called persona gets the `call` tool back only under `--delegate`, in a delegate-only form that does not offer
  `handoff` or `return`.

## 4c. Defaults and modes (the current decision)

**With no option, `/call` runs as if `--delegate 16 --assess` were given:** a called persona that thinks the prompt is not its own
may call the persona it has in mind itself, reads that persona's answer, and replies with its own (compose mode). The decision
rests with the persona, within the limits.

| You type | Behavior |
|---|---|
| nothing | delegate and assess: total 16, depth 2 (proposed), compose |
| `--delegate N` | the same, with your total |
| `--handback` | delegate, but hand back: the delegated persona's answer goes straight back to the caller as the answer, the delegating persona adds nothing |
| `--depth M` | the longest chain (proposed default 2, hard maximum 5) |
| `--follow [N]` | the caller-follows mode instead (default N 16); delegation is off |
| `--noreferral` | no referrals acted on, whichever mode: a referral is shown and nothing is called (replaces `--nofollow`) |

Syntax: `/call [--delegate [N] | --follow [N] | --noreferral] [--assess | --handback] [--depth M] [--blind] [--nohistory] [--nomemory] [--noparallel] <personas> <prompt>`.
`--follow` or `--noreferral` with `--delegate`, `--depth`, `--assess` or `--handback` is an error; `--assess` is the default, so it is only
there to be explicit.

**What N counts.** A group call already makes up to 30 calls (`world`), which is more than 16, so N cannot count those. N counts
the **extra** calls a referral causes (delegated or followed), not the targets themselves. A `/call world` with N = 16 is the 30
targets plus at most 16 more.

**Cost to keep in mind.** Compose is the dearer mode (the delegating persona makes another request after the answer comes back),
and it is now the default: a referral costs the delegated persona's call plus the delegating persona's second request, so up to 16
extra calls can mean up to about 32 requests beyond the targets'. If the cost is too high in use, the default can move to `--handback`
(half the requests) without changing the syntax.

## 5. Names considered

* **Referral** (chosen): familiar, sits beside handoff, return and call, and says the persona suggests and does not act.
* Deferral: accurate, but it also suggests postponing.
* Redirect: clear, but it sounds as if the persona takes control, and here the caller decides.
* Pass: short and easy to confuse with ordinary words, hard to search for.
* Recusal: covers declining a prompt, not suggesting another persona.

### The other names as reasons

The names that lost as the feature's name fit well as the *reason* a persona gives with a referral, each a different kind of "not mine":

* **Deferral:** "this is Ray's area, I defer to him"; the persona has a view but another is better placed.
* **Redirect:** "this belongs with Donald"; the prompt was put to the wrong persona.
* **Pass:** "I'll sit this one out"; a plain decline, with no one named.
* **Recusal:** "I should not answer this"; a conflict or a boundary (a persona that cannot opine on a living politician, a code reviewer asked for a joke).

A referral would carry one of these as a small fixed set (reason kinds) plus the persona's own words, so the caller and the
transcript can tell "wrong persona" from "declined" from "conflict" at a glance, and a summary of a `/call` can count them
(for example, 4 answered, 3 deferred, 2 passed, 1 recused). To decide when this is taken up: whether the set is closed (the
four above) or open, and whether the kind is chosen by the persona or inferred from its words.

## 6. Built, and still not built (2026-12-23)

**Built** (commits 5994a3b, 197072a, b7f554d, 086e252, a43b368 and 4db4701)

* The `refer` tool (deferral, redirect, pass, recusal, with a reason), always available to a called persona, even one with a `tools:` list. A referral to the caller is recorded as `-> Andy Pando (the caller)`.
* `--delegate [N]` (default 16, shared conversation per persona, counted once), `--assess` (default), `--handback`, `--depth M` (default 2, at most 5),
  `--follow [N]` (default 16, coalesced, in rounds), `--noreferral`; the same fields on the model's `call` tool.
* Hard maximum for N of 1000, `--max-referral-calls` / `AGENT_MAX_REFERRAL_CALLS` / `max_referral_calls`.
* `handoff` and `call` hidden from called personas (the refusal stays as a backstop).
* Unknown dash words in `/call` rejected with a did-you-mean; `--` ends the options.
* Screen order by arrival: the first answer with content holds the screen and streams live, the rest wait their turn (the history keeps the order given); `--ordered` shows them in the order given instead.
* The call summariser is told that `Call:` is a parallel fan-out and `Referral:` a persona saying a prompt is not its own.
* `/status`: **Calls** (calls, conversations, delegated or followed, referrals by kind, "follow-ups N of M used, K not followed", "delegated calls N of M allowed") and **Call referrals**
  rows; the same "calls:" clause in the transcript header; `Referral:` and `Not followed:` records; nested conversations indented one step further in the `.docx` and block-quoted in the Markdown transcript.
* `/call --nofiles` leaves the working folder's file listing out of the called personas' system prompts; `--blind` is now `--nohistory`, `--nomemory` and `--nofiles` together
  (the call tool has `nofiles`).
* The persona's name on the approval prompt (`Agent: main (Andy Pando)`) and on the tool header (`run_shell (Andy Pando)`), for the current persona and for called ones.
* **Referral Graph** section in the transcript, after the Question List (`.docx` picture embedded; Markdown links a `.png` beside it): boxes and arrows for who called whom and who
  referred to whom, coloured by referral kind, solid when the conversation was held and dashed when not, passes and recusals shown in the persona's box. Drawn with SkiaSharp.
* The typed `/call` line is recorded as the caller's prompt exactly as typed (options where the user put them); the `Call:` record shows the settings it ran with when they differ from the defaults.
* "Handoff stack" is now "PI stack" in records, `/status`, the usage lines, the system prompt and the docs; records saved with the old wording are still read.
* Tried live with real personas (2026-12-23): delegation, assess, passes, a restricted persona (DevMan) and a 30-persona world call with 49 referrals.

**Not built**

1. **Confirming each follow-up.** `--follow` runs its follow-up calls unprompted.
2. **Answered-versus-referred counts.** `/status` counts referrals by kind, but not how many personas answered ("4 answered, 3 deferred, 2 passed"). The usage note counts calls, not answers.
3. **Per-call figures.** `/status` and the header add up the whole session; there is no per-`/call` breakdown.
4. **A setting for the 10-at-a-time limit** (`MaxParallelCalls`, tied to the sub-agent cap). A 30-persona call starts personas 11 to 30 only as slots free.
5. **Real-model tuning, partly done.** `--follow` and `--handback` have not been tried with real personas. `--assess` is the default and costs about two requests per referral; a
   30-persona call (94 conversations) took 11m41s and 2.75M tokens over three calls, so the default may need to move to `--handback`. Personas also sometimes answer and refer in the
   same turn (Ray corrected DevMan's answer after redirecting; Keeper redirected twice); whether to discourage that is open.
6. **Documentation.** `HANDOFFDESIGN.md` and `superpromptguide.md` do not mention `refer`, referral modes or the call options.
7. **Persona-level control.** No way for a persona file to say it should or should not be referred to, or to opt out of `refer`.
8. **Tests of nested approvals.** A delegated persona that asks for a tool needing approval inside a parallel call is covered by the existing approval lock, but has no test of its own.
9. **Referral Graph, checked only in tests.** The picture has not been opened in Word, only checked as well-formed Open XML with the image in the package; and it is built from the
   whole session, so `/save --start` or `--chain` does not narrow it. Two personas with the same display name (the two Ericas) are one box. "Followed" is judged by whether the
   named persona was reached at all, not by which referrer started that conversation. A graph for a very large call (more than about 60 personas) has not been looked at.
10. **Default settings not shown in the `Call:` record.** A call with no option runs as `--delegate 16 --assess` (depth 2), but its `Call:` record says nothing about referrals; only a
    non-default mode is written (`follow referrals (up to N)`, `no referrals`, a changed delegate limit). The settings are visible only in the `/status` rows and the header's "delegated
    calls N of M allowed". Printing the active mode in every record would make an old transcript self-explanatory.
11. **Summariser check.** The summariser prompt now explains `Call:` and `Referral:`, but it has not been run against a real model to see the "one at a time" wording is gone.

## 7. Related

* `/call` and the call tool; the `--nohistory`, `--nomemory` and `--blind` options (what a called persona knows).
* [Handoff-REPL-Command.md](Handoff-REPL-Command.md), [HANDOFFDESIGN.md](../HANDOFFDESIGN.md).
