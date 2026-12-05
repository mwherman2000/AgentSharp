# Backlog: provider web search as a fallback for `web_search`

| | |
|---|---|
| Status | **Backlogged.** Not built. |
| Date | 2026-12-04 |
| Raised by | Michael W. Herman |
| Affects (when taken up) | `AgentSharpLib/Tools/Implementations/WebSearchTool.cs`, `AgentSharpLib/AgentBuilder.cs`, the LLM clients' `AskWithWebSearchAsync`, `README.md`, Andy's AI-discoverability wording |

## The problem

`web_search` reads DuckDuckGo's HTML results page, chosen because it needs no API key. On 2026-12-04 every search timed out: `duckduckgo.com`, `html.duckduckgo.com` and `lite.duckduckgo.com` did not accept a connection from the development machine, while Google and Bing did. The cause is not known (an IP block after heavy automated searching is one guess).

## The suggestion

Try DuckDuckGo first. Only when it fails, put the query to the configured AI provider's built-in web search, with the same API key, and return its answer with source links. Each result says which source it came from.

## What it implies

* **Cost:** a fallback search is a paid model call, usually with a per-search fee plus tokens. Nothing extra while DuckDuckGo works.
* **Results:** a model's summary with sources, not a list of titles, links and snippets. A source should be fetched with `web_fetch` before it is cited for anything that matters.
* **Privacy:** fallback queries go to the AI provider.
* **Speed:** probably slower than a results page.
* **Provider support:** Anthropic, OpenAI, xAI and Gemini, and Ollama with `OLLAMA_API_KEY`. Custom endpoints have none and stay on DuckDuckGo.
* **AI-discoverability test:** `ask_answer_engine` uses the same mechanism. A report whose research also used it should not present the two as independent evidence.

## Also considered

* **Provider search for every query:** same code, but pays on every search.
* **A search API with its own key (such as Brave):** closest replacement for the current result list; needs a key, possibly paid.
* **Google Custom Search JSON API:** not available to new customers, and ends on 2027-01-01.

Related: [Web-Search-Timeout.md](Web-Search-Timeout.md).
