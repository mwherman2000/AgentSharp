# Backlog: image recognition / image tool

| | |
|---|---|
| Status | **Backlogged.** Not built. |
| Date | 2026-12-18 |
| Raised by | Michael W. Herman |
| Affects (when taken up) | a new tool in `AgentSharpLib/Tools/Implementations/`; `CrawlWebTool.ConvertToMarkdownAsync`, `ReadFileTool`, `WebFetchTool` (image references) |

## The problem

Pages are converted to Markdown with image references only. Nothing downloads, opens or looks at an image, so the model cannot see logos, screenshots, charts or any text that lives in a picture. For a saved page the reference is now a local file path (see the saved-page image change), but still nothing reads it.

## The suggestion

Add an image tool the model can call on a chosen image (a local path from a saved page, or a URL):

- Describe the image and read any text in it (OCR), by passing it to a vision-capable model.
- Called on demand, for the images that matter, not for every image on a page (avatars, icons and star ratings are noise; star ratings already come through as `alt` text).
- Reject unreadable or oversized files loudly, per the no-truncation rule.

## Open questions

- Which provider and model do the vision call, and how it fits the existing provider setup.
- Size and format limits (svg, webp, animated gif), and cost.
- Whether `read_file` on an image path should do this itself rather than a separate tool.
