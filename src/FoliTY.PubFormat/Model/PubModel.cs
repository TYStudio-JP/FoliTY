/* SPDX-License-Identifier: MPL-2.0
 * Copyright © 2026 TYStudio
 *
 * This Source Code Form is subject to the terms of the Mozilla Public
 * License, v. 2.0. If a copy of the MPL was not distributed with this
 * file, You can obtain one at http://mozilla.org/MPL/2.0/.
 */
using System.Text.Json.Serialization;

namespace FoliTY.PubFormat.Model;

// Units: lengths are EMU (914400 per inch, 12700 per point) unless a name says otherwise.
// Coordinates are measured from the top-left corner of the page (Publisher itself stores them from the page centre).

/// <summary>An sRGB colour with alpha, packed as 0xAARRGGBB.</summary>
public readonly record struct Rgba(byte R, byte G, byte B, byte A = 255)
{
    public static readonly Rgba Black = new(0, 0, 0);
    public static readonly Rgba White = new(255, 255, 255);
    public Rgba WithAlpha(double opacity) => this with { A = (byte)Math.Clamp(Math.Round(opacity * 255), 0, 255) };
    public override string ToString() => A == 255 ? $"#{R:X2}{G:X2}{B:X2}" : $"#{R:X2}{G:X2}{B:X2}{A:X2}";
}

public readonly record struct RectEmu(long X, long Y, long Width, long Height)
{
    public long Right => X + Width;
    public long Bottom => Y + Height;
}

public enum HAlign { Left, Center, Right, Justify }
public enum VAlign { Top, Middle, Bottom }
public enum SuperSub { None, Superscript, Subscript }
public enum UnderlineKind { None, Single, WordsOnly, Double, Dotted, Thick, Dash, DotDash, DotDotDash, Wave, Other }

/// <summary>Text that Publisher fills in when it shows the page. The story keeps the placeholder character ("#").</summary>
public enum TextField { PageNumber }

/// <summary>Fully resolved character formatting (defaults from the document style sheet already applied).</summary>
public sealed record CharFormat
{
    public string FontName { get; init; } = "Times New Roman";
    public double SizePt { get; init; } = 10;
    /// <summary>False when neither the run nor its default style stores a size (Publisher's "best fit" text).</summary>
    public bool SizeSpecified { get; init; } = true;
    public bool Bold { get; init; }
    public bool Italic { get; init; }
    public UnderlineKind Underline { get; init; }
    public Rgba Color { get; init; } = Rgba.Black;
    public SuperSub SuperSub { get; init; }
    public bool SmallCaps { get; init; }
    public bool AllCaps { get; init; }
    public bool Outline { get; init; }
    public bool Shadow { get; init; }
    /// <summary>Horizontal scaling in percent (100 = normal).</summary>
    public double ScalePercent { get; init; } = 100;
    /// <summary>Set when this text is a field (for example the page number); null for ordinary text.</summary>
    public TextField? Field { get; init; }
}

public enum LineSpacingKind { Multiple, Exactly }

/// <summary>Fully resolved paragraph formatting.</summary>
public sealed record ParaFormat
{
    public HAlign Align { get; init; }
    /// <summary>For <see cref="LineSpacingKind.Multiple"/>, 1.0 = single spacing; for Exactly, a value in points.</summary>
    public double LineSpacing { get; init; } = 1.0;
    public LineSpacingKind LineSpacingKind { get; init; } = LineSpacingKind.Multiple;
    public long SpaceBefore { get; init; }
    public long SpaceAfter { get; init; }
    public long FirstLineIndent { get; init; }
    public long LeftIndent { get; init; }
    public long RightIndent { get; init; }
    public IReadOnlyList<long> TabStops { get; init; } = [];
    public int DropCapLines { get; init; }
    public int DropCapLetters { get; init; }
    /// <summary>Bullet character when the paragraph is a bulleted list item.</summary>
    public char? Bullet { get; init; }
    public bool Numbered { get; init; }
}

public sealed record TextRun(string Text, CharFormat Format);

public sealed record Paragraph(IReadOnlyList<TextRun> Runs, ParaFormat Format)
{
    public string PlainText => string.Concat(Runs.Select(r => r.Text));
}

/// <summary>A story: text that may flow through a chain of linked text frames, or fill the cells of a table.</summary>
public sealed record Story(uint Id, IReadOnlyList<Paragraph> Paragraphs)
{
    /// <summary>For table stories: offsets (in UTF-16 units, exclusive) where each cell's text ends.</summary>
    public IReadOnlyList<int> CellEnds { get; init; } = [];
    public string PlainText => string.Concat(Paragraphs.Select(p => p.PlainText));
}

[JsonPolymorphic(TypeDiscriminatorPropertyName = "type")]
[JsonDerivedType(typeof(SolidFill), "solid")]
[JsonDerivedType(typeof(GradientFill), "gradient")]
[JsonDerivedType(typeof(ImageFill), "image")]
[JsonDerivedType(typeof(PatternFill), "pattern")]
public abstract record Fill;
public sealed record SolidFill(Rgba Color) : Fill;
public sealed record GradientStop(double Position, Rgba Color);
/// <param name="AngleDegrees">Direction of the gradient, as stored by Publisher (after libmspub's corrections).</param>
public sealed record GradientFill(double AngleDegrees, IReadOnlyList<GradientStop> Stops, bool Radial) : Fill;
public sealed record ImageFill(int ImageIndex, bool Tile) : Fill;
public sealed record PatternFill(int ImageIndex, Rgba Foreground, Rgba Background) : Fill;

public enum DashKind { Solid, Dash, Dot, DashDot, LongDash, Other }

public sealed record Stroke(Rgba Color, long Width, DashKind Dash = DashKind.Solid);

public sealed record Shadow(long OffsetX, long OffsetY, Rgba Color);

public sealed record TableGeometry(IReadOnlyList<long> ColumnWidths, IReadOnlyList<long> RowHeights, IReadOnlyList<TableCell> Cells);
public sealed record TableCell(int StartRow, int EndRow, int StartColumn, int EndColumn);

public enum ImageFormat { Unknown, Png, Jpeg, JpegCmyk, Dib, Wmf, Emf, Tiff, Pict }

/// <param name="Data">The picture bytes. Not part of the JSON in a .folity package; stored as a separate entry.</param>
public sealed record PubImage(int Index, ImageFormat Format, [property: JsonIgnore] byte[] Data);

/// <summary>A point of a custom (freeform) path in the shape's own coordinate space (0..GeoWidth, 0..GeoHeight).</summary>
public readonly record struct PathPoint(double X, double Y);

public sealed record CustomPath(IReadOnlyList<PathPoint> Vertices, IReadOnlyList<ushort> Segments, double GeoWidth, double GeoHeight);

public enum ShapeKind { Shape, Table, Group, Other }

public sealed class PubShape
{
    public required uint SeqNum { get; init; }
    public ShapeKind Kind { get; init; }
    /// <summary>Seq number of the chunk this shape belongs to (a page or a group).</summary>
    public uint ParentSeqNum { get; init; }

    /// <summary>Unrotated bounds on the page; null when the Escher stream gives no anchor.</summary>
    public RectEmu? Bounds { get; set; }
    public double RotationDegrees { get; set; }
    public bool FlipH { get; set; }
    public bool FlipV { get; set; }
    /// <summary>Office Art preset shape type ("spt"); 1 = rectangle, 3 = ellipse, 202 = text box, 75 = picture frame, 0 = custom.</summary>
    public int ShapeType { get; set; } = 1;
    public IReadOnlyList<int> AdjustValues { get; set; } = [];
    public CustomPath? Path { get; set; }

    public Fill? Fill { get; set; }
    /// <summary>One stroke for the whole outline, or four (top, right, bottom, left) for box borders.</summary>
    public IReadOnlyList<Stroke?> Strokes { get; set; } = [];
    public Shadow? Shadow { get; set; }
    public int? ImageIndex { get; set; }
    public int? Brightness { get; set; }
    public int? Contrast { get; set; }

    public uint? TextId { get; set; }
    public uint? PreviousLinkedShape { get; set; }
    public uint? NextLinkedShape { get; set; }
    /// <summary>Position of this frame in its chain of linked text frames (0 = first).</summary>
    public int ChainIndex { get; set; }
    public long MarginLeft { get; set; } = 36576;
    public long MarginTop { get; set; } = 36576;
    public long MarginRight { get; set; } = 36576;
    public long MarginBottom { get; set; } = 36576;
    public int Columns { get; set; } = 1;
    public long ColumnSpacing { get; set; }
    public VAlign VerticalAlign { get; set; }
    public TableGeometry? Table { get; set; }

    /// <summary>Raw Office Art properties (FOPT and tertiary FOPT), kept for diagnostics and future work.</summary>
    public Dictionary<ushort, uint> RawProperties { get; } = [];
    public Dictionary<ushort, uint> RawTertiaryProperties { get; } = [];

    /// <summary>Raw Contents blocks we do not interpret yet (id → value), kept for diagnostics and future work.</summary>
    public Dictionary<byte, uint> UnknownBlocks { get; } = [];
}

public sealed class PubPage
{
    public required uint SeqNum { get; init; }
    public bool IsMaster { get; init; }
    public string MasterName { get; init; } = "";
    public uint? MasterSeqNum { get; init; }
    /// <summary>Shapes on this page in drawing order (back to front), groups expanded to their leaf shapes.</summary>
    public List<uint> DrawingOrder { get; } = [];
    public uint? BackgroundShape { get; init; }
}

public sealed class PubDocument
{
    public required PubFormatFamily Family { get; init; }
    public long PageWidth { get; init; }
    public long PageHeight { get; init; }
    public List<PubPage> Pages { get; } = [];
    public Dictionary<uint, PubPage> MasterPages { get; } = [];
    public Dictionary<uint, PubShape> Shapes { get; } = [];
    public Dictionary<uint, Story> Stories { get; } = [];
    public Dictionary<int, PubImage> Images { get; } = [];
    public List<string> Fonts { get; } = [];
    public List<string> Warnings { get; } = [];
}
