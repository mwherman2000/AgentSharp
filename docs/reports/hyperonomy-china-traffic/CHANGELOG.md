# Changelog: hyperonomy.com China Traffic & Chinese-LLM-Censorship Analysis

## v0.3 — 2026-12-12 (page-number footer added, captured in the reference template)

Adds a page-number footer ("Page N | M", using Word's standard `PAGE`/`NUMPAGES` field codes, right-aligned) that the user applied directly in Word to v0.2. Unlike the font-size and page-break fixes in earlier versions, this change could not be expressed via Pandoc markdown syntax or a raw-OpenXML inline block at all — a footer is a separate document part (`word/footer1.xml`) wired in through `[Content_Types].xml`, a relationship in `word/_rels/document.xml.rels`, and a `footerReference` inside the document's `sectPr`, none of which have a body-content equivalent.

- Extracted the footer part and its wiring from the user's edited v0.2 `.docx`.
- Transplanted it into `hyperonomy_reference_11pt.docx` (the Pandoc reference template introduced in v0.2): copied `footer1.xml` in, added the Content_Types override, added the relationship entry, and inserted a matching `footerReference` into the reference template's own `sectPr`. **This file was overwritten in place** (same filename, so the existing "always pass `--reference-doc=hyperonomy_reference_11pt.docx`" guidance from the v0.2 entry still holds without any command-line changes) — it is no longer font-only, it is now font-size-and-footer combined; treat any reference to "the 11pt reference template" in this changelog from v0.2 onward as including the footer too.
- Verified with a throwaway test build before touching the live master: confirmed the footer part, its PAGE/NUMPAGES field codes, and the `sectPr` footerReference all appear correctly, and that the font size, page break, and embedded images were unaffected by the change.
- Regenerated the live master from source with the updated reference template; re-verified all five properties together in the final file (footer present with both field codes, 11pt body text, Appendix-A page break, both map images, correct two-line author byline).

## v0.2 — 2026-12-12 (font-size fix, fully regenerated from markdown source)

**Resolves the open font-size item from v0.1.** The document-wide 11pt body-text reduction (originally applied directly in Word, lost once in an earlier Pandoc regeneration, then confirmed present again in v0.1 on closer inspection — see v0.1 entry below) is now captured properly in the build pipeline rather than existing only as a one-off hand edit:

- Confirmed, by inspecting `word/document.xml` directly, that v0.1's body text carried **1,117 instances of a `w:sz="22"` (11pt) run-level override** — i.e., the font-size reduction genuinely was present in v0.1; an earlier check had missed it by only inspecting the style-level `docDefaults` (which still showed the un-overridden 12pt default) rather than the actual per-run formatting Word wrote when applying "select all → shrink font."
- Built a custom Pandoc reference template (`hyperonomy_reference_11pt.docx`, included in this directory) by taking Pandoc's own default reference document and changing its `docDefaults` body size from `sz="24"` (12pt) to `sz="22"` (11pt) — verified with a clean regex-scoped edit confined to the `docDefaults` block only, not a blanket find/replace.
- Test-built the report with `--reference-doc=hyperonomy_reference_11pt.docx` into a throwaway file first and verified the resulting `docDefaults` and body-text size before touching the live master, per the process lesson logged in the v0.1 entry.
- Regenerated the live master `.docx` from the markdown source using this reference template; verified afterward that all of the following survived the full regeneration: both embedded map images, the Appendix-A page break, the two-line author byline, and the new 11pt body size.

**Naming:** continues the user's `v0.1`-style (space/decimal) versioning, confirmed as the convention to use going forward per explicit instruction.

**Going forward:** any future Pandoc regeneration of this report should include `--reference-doc=hyperonomy_reference_11pt.docx` (relative to the working directory) so the 11pt body size persists; omitting it will silently revert body text to Pandoc's 12pt default, the same class of problem noted in the v0.1 entry.

## v0.1 — 2026-12-12 (master .docx, versioned directly; supersedes v1 as the current master)

**Naming-convention note:** this version is numbered "v0.1" (space-separated, decimal) per the user's explicit naming of the live working file (`Hyperonomy_China_Traffic_Analysis_Report v0.1.docx`), which differs from the "v1" (underscore, integer) scheme used for the first versioned snapshot below. Despite the lower number, **v0.1 is chronologically newer than v1** and is the current master going forward. Future versions should continue the user's "v0.1"-style naming (e.g. v0.2, v0.3) unless redirected otherwise.

This version was versioned directly from the live `.docx` working file, rather than regenerated from the markdown source via Pandoc, because it contains direct Word-applied formatting edits made after v1 that do not yet have a markdown-source equivalent:

- A page-break before Appendix A — **this one has since been captured in the markdown source** (`hyperonomy_china_traffic_report.md`, via a raw-OpenXML `<w:br w:type="page"/>` directive) and will survive future Pandoc regenerations.
- A document-wide font-size reduction (user selected all text and clicked "smaller font size" in Word) — **not yet confirmed captured anywhere.** An attempt to verify and preserve this change was made but inadvertently overwritten by a Pandoc regeneration run for an unrelated verification step before the actual resulting font size was recorded. The user was asked to redo the edit and report the resulting point size so it can be captured in the Pandoc generation command (e.g. via `-V fontsize=`) going forward; unresolved as of this entry.
- Author byline changed twice by the user directly in Word (final form: "Prepared by Cody Pando (cody) in collaboration with China Pando (chinai)" / "Pando Intellectuals, Web 7.0 Foundation") — both changes were back-ported to the markdown source's YAML frontmatter and verified to regenerate identically.

**Process lesson from this version, noted here so it isn't repeated:** whenever the user has made direct edits to the `.docx` that are not yet reflected in the markdown source, a `pandoc ... -o` regeneration run — even one intended only to verify an unrelated change — will silently discard those un-sourced edits. Going forward, the live `.docx` should be backed up (see `_docx_backups/` in the working directory) before any regeneration while un-sourced direct edits are known to be pending.


This report was produced iteratively across a single working session (December 12, 2026) by three Pando Intellectuals — China Pando (chinai, analysis/sourcing), Cody Pando (code, implementation/tooling), and Pando Alchemist (persona configuration) — working from the pre-versioned markdown source at `AgentSharpApp/bin/Debug/net8.0/hyperonomy_china_traffic_report.md`. Versioning of the report itself began with v1, below; earlier draft states existed only as that single working file and were not separately preserved.

## v1 — 2026-12-12 (this version)

First version placed under version control, in `docs/reports/hyperonomy-china-traffic/`.

Content as of this version reflects the full session's iterative history, folded into one document:

- Part 1: six-category framework for countering/working around Chinese LLM censorship, written for Charles Fitzgerald's Platformonomics TGIF #148 question, plus a follow-up on feeding-vs-blocking crawlers and a caution against attributing a Russia/Belarus traffic spike to China without further evidence.
- Part 2: hyperonomy.com traffic investigation, including:
  - an image-forensics/geospatial-reconstruction exercise (OCR, color analysis, two successive rounds of map-projection calibration — an approximate aspect-ratio fit, then a precise fit using a user-supplied Claude-generated graticule overlay) to read country-level traffic intensity off an otherwise-unreadable PNG chart;
  - validation of that image-derived finding against three real Jetpack analytics CSV exports (countries, referrers, top posts) covering Nov 13–Dec 12, 2026;
  - a synthesis arguing hyperonomy.com's China-dominant traffic reflects crawler/search-engine indexing of evergreen technical content, not politically-motivated interest.
- Appendices A–D: tools/methods used, key sources cited, a reproducibility guide for applying the same methodology to another WordPress/Jetpack site, and a verbatim excerpt of the source Claude.ai conversation that derived the graticule calibration.

**Known revision made going into v1** (per China Pando's second review pass, after gaining file-read/write access): corrected a stale cross-reference in the Executive Summary that pointed to "§2.2.4" for the attribution caveat; the caveat actually lives at §2.2.2 after an earlier renumbering. Fixed directly in the source file before this version was cut.

**Editorial history prior to v1** (reconstructed from session record, for context — not separately versioned):

1. Initial draft: six-category censorship-countermeasure framework (Part 1.2) plus the feeding-vs-blocking follow-up (Part 1.3).
2. Added Part 2 after the user asked for image/traffic analysis of hyperonomy.com: image forensics, first-pass (approximate) geospatial reconstruction, validation against the three Jetpack CSVs, synthesis, and limitations.
3. Added Appendices A (tools) and B (sources).
4. Added Appendix C (reproducibility guide), prompted by the user asking whether another site operator (Charles) could replicate the method.
5. Re-ran the geospatial reconstruction as a precisely-calibrated second pass after the user supplied a graticule overlay (SVG + 2x PNG) generated in a separate Claude.ai conversation; updated Part 2.1 accordingly and embedded both map images in the document.
6. Added Appendix D, reproducing the user-pasted excerpt of that Claude.ai conversation verbatim, with a provenance note explaining why it could not be independently fetched from the share URL, and a cross-check confirming its derived calibration constants matched the report's own independently-derived constants.
7. Revised per China Pando's first review pass (assessing the report against its own evidentiary structure): reframed the Executive Summary and Part 2 introduction so the Jetpack CSV exports are presented as the primary evidence and the image reconstruction as a corroborating methodology exercise; elevated the country-is-not-actor-attribution caveat into its own headed subsection (§2.2.2) with an explicit cross-reference back to Part 1.2's residential-proxy research; added an explicit n=1 caveat to the Tencent Yuanbao referrer finding. This required renumbering the Referrers and Top Posts subsections.
8. China Pando gained `read_file`/`write_file`/`run_shell` access (added to its tool configuration by Pando Alchemist) and performed a second review pass by reading the actual file rather than a description of it; found and corrected the stale "§2.2.4" cross-reference noted above.

## Versioning conventions going forward

- Each substantive revision gets a new version file: `hyperonomy_china_traffic_report_vN.md` / `Hyperonomy_China_Traffic_Analysis_Report_vN.docx`, N incrementing.
- The two embedded map images (`report_img_original_choropleth.png`, `report_img_graticule_overlay.png`) are shared across versions unless the underlying source data changes; they are not re-suffixed per version.
- Every new version gets an entry at the top of this changelog (reverse-chronological) describing what changed and why, before the version is committed.
- The working/editable copy continues to live at `AgentSharpApp/bin/Debug/net8.0/hyperonomy_china_traffic_report.md` for active editing and `.docx` regeneration via Pandoc; versions are cut into this `docs/reports/hyperonomy-china-traffic/` directory and committed to git when a revision is considered stable.
