# Backlog: POSIX/GNU grep compatibility for `grep`

| | |
|---|---|
| Status | **Backlogged.** Not built. |
| Date | 2026-12-18 |
| Raised by | Michael W. Herman |
| Affects (when taken up) | `AgentSharpLib/Tools/Implementations/GrepTool.cs` and its tests |

## The problem

`grep` uses the .NET regex engine (`System.Text.RegularExpressions`), matched one line at a time. It is not POSIX or GNU grep, so patterns and habits from those do not carry over, and a model (or a headless agent) that writes a POSIX pattern gets either an error or, worse, a silently different match:

- POSIX classes (`[[:alpha:]]`, `[[:space:]]`) and GNU word anchors (`\<`, `\>`) are not supported.
- No `-F` (fixed string): every metacharacter in a literal search must be escaped.
- No `-v` (invert), `-w` (whole word), `-o` (only the matching part), `-l` (files with matches), `-c` (count), `-r`/`--include`/`--exclude` as flags.
- Basic-regex escaping rules (`\|`, `\(`, `\{`) differ from .NET's.
- A pattern cannot match across a line break; there is no `-z`/`-P` multiline mode.

## The suggestion

- Say in the tool description that the pattern is .NET regex, one line at a time, and list the common POSIX forms that differ.
- Add the parameters that cover the missing flags: `fixed_string`, `invert`, `whole_word`, `only_matching`, `files_only`, `count`.
- Translate POSIX bracket classes to their .NET equivalents before compiling, and report any other POSIX-only construct as an error that names the .NET form to use, rather than matching something different.
- Keep every result complete and pageable (the `cursor`, `max_chars` and `[grep status: ...]` contract): none of the new modes may hide a match.

## Open questions

- Whether to accept GNU/POSIX flag syntax in `pattern` itself, or only the named parameters.
- Whether basic-regex (BRE) and extended-regex (ERE) dialects are worth translating, or .NET regex plus the translations above is enough.
- A multiline mode (patterns spanning lines) and how it pages.
