<p align="center"><a href="https://tystudio-jp.github.io/FoliTY/"><img src="docs/assets/folity-logo.svg" alt="FoliTY" width="320"></a></p>

# FoliTY — open and convert Microsoft Publisher files, free

Microsoft Publisher reached the end of support in October 2026. **FoliTY** opens your .pub files without it: view
them, edit their text, and save them as PDF, Word or PowerPoint — on your own computer, nothing uploaded anywhere.

**[Download FoliTY for Windows](https://github.com/TYStudio-JP/FoliTY/releases/latest)** · [Website](https://tystudio-jp.github.io/FoliTY/)

**Free for everyone — at home, at school and at work.** If it helps you, you can support its development.
Paying is voluntary: nothing is locked.

## Please use it — and tell us when something goes wrong

Use it as much as you like, on as many files as you have. Publisher's format was never published, so FoliTY learns
from real files: **every error, crash, or page that looks different from Publisher is worth reporting**, and every
report makes FoliTY better for everyone.

- In FoliTY: **Report a problem…** makes a small report to email to **tystudiojp@gmail.com** (you choose whether the file is
  included; nothing is ever sent automatically).
- Or open an issue with the "File FoliTY gets wrong" form.

## What is here

The official FoliTY app (free) opens, views and edits Publisher files, saves FoliTY documents, and exports PDF, images,
editable Word and PowerPoint files, and whole folders with an audit log. This repository holds the source of
everything except Word/PowerPoint export and batch conversion, which are in the official build only.

## Build and run from source

Requires the .NET 10 SDK.

```
dotnet run --project src/FoliTY.App                       # the application
dotnet run --project src/FoliTY.Pdf -- newsletter.pub     # newsletter.pdf next to it
dotnet test FoliTY.OpenSource.slnx
```

folity-pdf also converts whole folders (`folity-pdf <folder> [output-folder]`), writes PNG images
(`--png [dpi]`), and makes problem reports (`--report <file.pub>`). It lists every font it had to replace, text that
did not fit its frame, and anything drawn approximately, so you know what to check.

## Library

```csharp
var doc = FoliTY.PubFormat.PubDocumentReader.Read("newsletter.pub");
var renderer = new FoliTY.Render.PageRenderer(doc);
FoliTY.Render.Exporter.ToPdf(doc, "newsletter.pdf", renderer);
foreach (var (font, used) in renderer.Report.FontSubstitutions)
    Console.WriteLine($"{font} replaced by {used}");
```

`PubDocumentReader.Read` does not throw for damaged or foreign files: problems are listed in `doc.Warnings`, and
`doc.Family` tells which Publisher format was recognised (`Unknown` for files that are not Publisher files).

| Component | What it does | License |
|---|---|---|
| `FoliTY.PubFormat` | Reads .pub files into a document model | MPL-2.0 (any use) |
| `FoliTY.Render` | Lays out and draws pages (SkiaSharp); saves PDF and PNG | PolyForm Noncommercial 1.0.0 |
| `FoliTY.Editor` | Editing: selection, text editing, undo, the FoliTY document format | PolyForm Noncommercial 1.0.0 |
| `FoliTY.App` | The desktop application (Avalonia) | PolyForm Noncommercial 1.0.0 |
| `folity-pdf` | Command-line converter to PDF/PNG | PolyForm Noncommercial 1.0.0 |

## Known limits

- Files from Publisher 2013 and later have not been tested (no samples yet: please send some). Master pages of
  Publisher 98 and 2000 files are not drawn yet.
- EMF pictures are not drawn yet (WMF, PNG, JPEG and BMP are).
- Table cell borders and shading, fields other than page numbers, and automatic hyphenation are not read yet.
- Without the fonts the publication used, text is set in substitute fonts, which can change line breaks; every
  substitution is reported.
- Microsoft has not published the .pub format. Everything here comes from independent analysis and libmspub.

## Licenses and names

Each file states its license in its header; see `LICENSE.md`. `FoliTY.PubFormat` is under the Mozilla Public License
2.0 and may be used for any purpose. Everything else here is under the PolyForm Noncommercial License 1.0.0: free for
noncommercial use of this source; other uses of the source need written permission from TYStudio (tystudiojp@gmail.com). The
official FoliTY app itself is free for everyone, commercial use included.

When you use this code — directly or through any tool, including AI assistants — keep the copyright notices, the
license notices and the "Required Notice" lines, as the licenses require. Forks must use another name
(`TRADEMARKS.md`).

Microsoft and Microsoft Publisher are trademarks of the Microsoft group of companies. FoliTY is not affiliated with,
endorsed by, or sponsored by Microsoft.

Contact: tystudiojp@gmail.com
