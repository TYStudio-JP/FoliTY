# Changelog

## 1.0.0 — 2026-12-02

First public release, together with FoliTY 1.0.0.

- Reads Microsoft Publisher files saved by Publisher 97 to Publisher 2010: pages and master pages, shapes and Office
  preset shapes, fills, lines, shadows, pictures, tables with merged cells, formatted text with paragraph styles,
  bullets, tabs and columns, page numbers, and text that flows through linked frames. Files from Publisher 2013 and
  later have not been tested (no samples yet). Master pages of Publisher 98 and 2000 files are not drawn yet.
- FoliTY.Render lays out text (line breaking, linked frames, text wrapping around objects, best fit) and draws the
  pages with SkiaSharp; it saves PDF and PNG. Missing fonts are replaced with metric-compatible fonts where possible
  and every replacement is reported.
- FoliTY, free for everyone (commercial use included): open, view and edit Publisher files, save FoliTY documents,
  export PDF and images, make problem reports, in 30 languages. The official build also exports editable Word and
  PowerPoint files and converts whole folders; that part of the source is not published.
- folity-pdf: a command-line tool that saves .pub files, or whole folders of them, as PDF or PNG.
