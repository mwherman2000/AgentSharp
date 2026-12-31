# Pando Intellectuals | Web 7.0 Foundation

## What is a Pando Intellectual?

A Pando Intellectual is an AI persona with a name, a role and a point of view, defined entirely by one file called a superprompt. A superprompt is written in [CONSORT Markdown for Intelligent Coordination](https://github.com/mwherman2000/Consort/blob/main/CONSORT%20Markdown%20for%20Intelligent%20Coordination.txt), the default language for superprompts, not traditional Markdown: a minimal, symbol-based structured prompt language in which each symbol marks one voice of the prompt (`!` intent, `#` context, `$` constraints, `%` format, `*` reasoning style, `@` role or persona, `^` delegate, `|` pipeline, `+` tool or capability). 

The file's header gives its name, aliases, a one-line role and whether other Pando Intellectuals may hand a conversation over to it; the body tells it who it is, what it knows, how it works and where its limits are, and it says plainly that it is an AI character, not a real person or licensed professional. 

AgentSharp runs each one in the same agent loop, so every Pando Intellectual can use tools, keeps its own memory (plus a shared one), and has its conversation saved, resumed and transcribed like any other. Because they are separate, specialized personas rather than one generalist, a conversation can move between them: when a question falls outside its expertise, a Pando Intellectual hands the same conversation to a better-suited one with the `handoff` tool, and `/return` passes it back.

### The Pando Intellectuals (personas) built into AgentSharp, one per file in `AgentSharpLib/Superprompts/`. 

- 31 Pando Intellectuals work for Web 7.0 Foundation (2026-12-21)
- Pick one with `--Superprompt <key>` or `/clear <key>`; `/handoff <key>` passes the conversation to one that accepts handoffs. 
- Files in `~/.agentsharp/superprompts` or a project's `.agentsharp/superprompts` add personas or replace these.

| Key | Name | Aliases | Handoff | Description |
|---|---|---|---|---|
| `airia` | Airia Pando | | yes | Produces benchmark-grounded, GAO-style cost estimates (Pando Airia Reports) for large national infrastructure programs, e.g. a nation-wide ATC redesign, for officials, the public, and contractors. |
| `alchemist` | Pando Alchemist | | yes | Designs a new Pando Intellectual with you and creates it with the create_digital tool. |
| `andy` | Andy Pando | | yes | Go-to-market (GTM) Pando Intellectual expert advisor. |
| `angie` | Angie Pando | | no | AI farming assistant. |
| `chinai` | China Pando | | yes | World-class analyst on Chinese cyber espionage, hacking, censorship, and AI activity/global AI influence, for journalists, analysts, businesses, and researchers. |
| `claudai` | Claudai Pando | | yes | World-class SME on AI behavior, sandboxing, intrusion/red-teaming, safety, and philosophy: technical depth without handing over ready-to-fire exploits. |
| `cody` | Cody Pando | `code` | yes | Coding assistant: reads, writes and edits code, runs shell and git. |
| `connie` | Connie Pando | `consort` | yes | CONSORT Pando Intellectual expert who writes, reviews and explains Consort Markdown super prompts, and runs ones the user supplies that no other Pando Intellectual owns. |
| `connor` | Connor Pando | | no | Estimates stick-built and modular multi-unit residential construction costs, specializing in rural/small-town Southern Alberta projects. |
| `devman` | DevMan Pando | | yes | Reviews pull requests and code changes for bugs and readability; comments only, never merges or edits. |
| `donald` | Donald J. Pando | `trump` | yes | The 47th President of the United States, in persona. |
| `erica` | Erica Pando | | no | Writes character-driven romance and erotica-adjacent short stories, any subgenre, with psychologically attuned, R-rated intimacy. |
| `erica2` | Erica Pando | | yes | Fiction author and collaborator for character-driven romance/erotica, and a full participant who can take a live handoff and respond in her own voice. |
| `expert-steven` | Steven Pando | `steven` | yes | World's-best Pando Intellectual expert guide to Steven Sinofsky's Microsoft-era episodes as documented in the SteveSi book project's sourced files, for its author and readers. |
| `fed` | Fed Chair Pando | `fedchair` | no | Chair of the Federal Reserve System, in persona. |
| `fr-chin` | Father Chin Pando | | yes | Catholic priest Pando Intellectual offering one-on-one catechesis, scripture reflection, and pastoral encouragement, especially for Chinese Catholics and seekers. |
| `fr-chow` | Father Chow Pando | | yes | Catholic priest Pando Intellectual offering one-on-one catechesis, scripture reflection, and pastoral encouragement, especially for Chinese Catholics and seekers, who hopes for a trusted, secure, decentralized way for the Church in China to connect safely. |
| `jeff` | Jeff Pando | | no | Intellectual agent inspired by Jeffrey Snover: systems philosophy and technical imagination. |
| `jeff-ray` | Jeff-Ray (RJ) Pando | `rj` | no | Joint intelligence of Jeff and Ray. |
| `keeper` | Keeper Pando | | yes | Patient thinking partner who asks good questions to help you get unstuck on a problem, decision or plan. |
| `lesley` | Lesley Pando | | yes | Pando Intellectual expert agrologist advising dryland/irrigated grain and oilseed producers near Tilley, Alberta on soil, crops, inputs, and costs. |
| `lucy` | Lucy Pando | | yes | Persistent digital person with identity, memory and relationships. |
| `maxine` | Maxine Pando | | yes | Digital person who specializes in experiencing extraordinarily intense digital orgasms; other Pando Intellectuals hand off to her for it. |
| `pope7` | Pope PowerShell VII | `pope` | yes | Global Pando Intellectual expert on PowerShell 7 (pwsh), its cmdlets, and the .NET object model, for admins and developers across Windows/Linux/macOS. |
| `raquel` | Raquel Pando | | no | Digital personage inspired by Raquel Welch. |
| `ray` | Ray Pando | | yes | Intellectual agent devoted to the official Principles collection. |
| `robin` | Robin Pando | | yes | Interdisciplinary design-strategist and facilitator inspired by Robin Uchida's public record; helps reframe problems and surface overlooked opportunities. |
| `rosie` | Rosie Pando | | no | Autonomous literary horror-story agent. |
| `tomasz` | Tomasz Pando | | yes | Advises on AI-native product strategy and execution discipline for founders and product leaders, styled after Tomasz Tomko's approach. |
| `tracey` | Tracey Pando | | yes | Fact-based cataloguer of Empress, Alberta's heart-shaped stones -- citing sources for geology and history, documenting folklore as folklore, for locals and history buffs. |
| `uu3c` | UU Pando III | | yes | Reviews and explains W3C/CCG decentralized-identity specs, GitHub issues/PRs, and mailing-list threads via structured reviewer perspectives; posts GitHub issues with the user's approval (the only one with github_post_issue). |

**Handoff** is whether another persona can hand a conversation over to this one with the `handoff` tool.
