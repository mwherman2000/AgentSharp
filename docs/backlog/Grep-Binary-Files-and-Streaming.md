# Backlog: binary-file support and streaming reads for `grep`

| | |
|---|---|
| Status | **Partly built (2026-12-18):** binary detection by content (NUL byte in the first 64 KB, `binary_files` = binary/text/skip) and streaming reads are done. **Still backlogged:** searching inside containers (.docx/.xlsx/.pptx/.pdf), encoding detection, and showing the matching strings of a binary file. |
| Date | 2026-12-18 |
| Raised by | Michael W. Herman |
| Affects (when taken up) | `AgentSharpLib/Tools/Implementations/GrepTool.cs` and its tests; possibly `ReadFileTool.cs` |
| Related | `Grep-POSIX-Compliance.md`, `Oversized-Tool-Results.md` |

## The problem (items 1 and 2 are fixed; see Status)

1. **Binary files are decided by extension.** `IsBinaryFile` skips `.exe .dll .png .pdf .docx ...` and nothing else. A binary file with another name (`.dat`, `.bin`, no extension) is searched as text and can fill a result with garbage; a text file named `.doc` is never searched. Skipped binaries are now counted in the "[not searched: ...]" line, but they cannot be searched at all.
2. **The whole file is read into memory.** `File.ReadAllLines` loads every line before matching. A multi-GB log exhausts memory; since the never-silent change the file is reported as unreadable, but it still cannot be searched.
3. **Text in binary containers is unreachable.** A `.docx`/`.xlsx`/`.pptx` is a zip of XML, a `.pdf` holds text in compressed streams, and a binary file can still hold readable strings. Today none of that is searched, so "never miss a match" does not cover them.
4. **Encoding.** A file that is not UTF-8 (UTF-16 without a BOM, Latin-1, Shift-JIS) is decoded as UTF-8; undecodable bytes become U+FFFD, and a non-ASCII pattern can miss. The result now says so, but cannot search the file correctly.

## What GNU grep does (read from grep 3.11, `src/grep.c`)

- **Streaming.** One buffer, `INITIAL_BUFSIZE = 96 KiB` (page-aligned), refilled by `fillbuf(save, st)`. Before each refill the unfinished last line (the residue) and the lines needed as before-context are carried to the front of the buffer (`save = residue + lim - beg`). The buffer grows (`xpalloc`) only when one line plus a page will not fit, and not beyond what the file's size says is left to read. Memory stays flat on any file size; there is no line-length limit.
- **Search the buffer, not each line.** `grepbuf(beg, lim)` runs the matcher over the whole buffer and then finds the line around a hit.
- **Binary detection by content, on every buffer.** `buf_has_nulls` (a NUL byte), plus `file_must_have_nulls` (a sparse file with a hole, via `SEEK_HOLE`). Encoding errors are checked later, on a line about to be printed (`buf_has_encoding_errors`).
- **Three modes** (`--binary-files`): `binary` (default), `text` (`-a`: treat as text), `without-match` (`-I`: skip). In the default mode a match before the first NUL is printed normally; once a NUL is seen, line output stops, the search stops at the first match, and it reports `<file>: binary file matches` (to stderr, since 3.5). With `-c` it still counts.
- **NUL bytes** in a binary file are turned into line ends for matching (`zap_nuls`), so a pattern cannot run across them.

## The suggestion

- Decide binary by content (a NUL byte in the data, as grep does), not by extension; keep the extension list only as a shortcut. Report a binary file that matches as a match with a clear "binary file" label, not as a silent skip or a garbled line, and give a `binary_files` parameter (`binary` default, `text`, `skip`) mirroring grep's three modes.
- Read through a bounded buffer, carrying the partial last line and before-context across refills, so a file of any size can be searched with flat memory. Keep paging by `skip` and the "never miss a match" contract (paging must stay stable across refills).
- Search inside the common containers as text, each labelled by member: the XML parts of `.docx/.xlsx/.pptx`, and (maybe) text extracted from PDFs, with the same line and segment labels. Say in the result when a container could not be opened.
- Detect the encoding (BOM, then UTF-16 heuristics, then UTF-8 validity) and decode correctly; add an `encoding` parameter; keep the current "not valid UTF-8" note for what cannot be decoded.
- For binary files that match, optionally show the matching strings with offsets (like `strings` plus `-b`), as `file:offset: text`.

## Open questions

- Is PDF text extraction worth a dependency, or is "this container was not searched" (listed, per the never-silent rule) enough?
- How `skip` stays stable when a file changes between pages (today it counts matches in a sorted file order).
- Whether `read_file` should get the same binary and streaming treatment (it also reads whole files).
