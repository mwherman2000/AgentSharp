# Backlog: Persona Referral (called personas reaching for the handoff tool)

| | |
|---|---|
| Status | **Backlogged.** Harmless as it is (the refusal works); worth harnessing. |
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

**Decision (leaning, to confirm when taken up): the referrer returns the referral; the caller performs the `/call`.**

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

**Middle path for later:** an opt-in on the caller, for example `/call --follow 1 ...`, where the caller itself performs the
follow-up call, with a fixed depth limit and the same isolation options. The decision stays with the caller, set once for the
whole call.

**Rejected for now:** the referrer calling the third persona itself (a nested `/call`). It needs the depth limit, the
inherited options, nested transcript indentation and a loop guard, and it takes the decision away from the caller.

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

## 6. Related

* `/call` and the call tool; the `--nohistory`, `--nomemory` and `--blind` options (what a called persona knows).
* [Handoff-REPL-Command.md](Handoff-REPL-Command.md), [HANDOFFDESIGN.md](../HANDOFFDESIGN.md).
