using System.Globalization;
using System.Windows;
using System.Windows.Media;

namespace Overmark.Capture;

/// <summary>
/// The magnifier card drawn beside the pointer, in the capture overlay and when picking a colour in the editor: a round
/// lens of zoomed pixels with the centre pixel outlined, and under it the pointer's position and the colour of the pixel
/// under it, as hex with a swatch.
/// </summary>
internal static class Magnifier
{
    private const int Cells = 15; // odd, so there's a centre pixel
    private const double LensSize = 128;
    private const double CardPadding = 6;
    private const double CardWidth = LensSize + 2 * CardPadding;
    private const double CardRadius = 18;
    private const double InfoRowHeight = 17;
    private const double Offset = 22;

    private static readonly Brush InkBrush = Frozen(new SolidColorBrush(Color.FromRgb(0x16, 0x19, 0x1D)));
    private static readonly Brush MutedBrush = Frozen(new SolidColorBrush(Color.FromRgb(0x5A, 0x62, 0x6D)));
    private static readonly Brush EdgeBrush = Frozen(new SolidColorBrush(Color.FromArgb(0x59, 0, 0, 0)));
    private static readonly Brush GridBrush = Frozen(new SolidColorBrush(Color.FromArgb(0x1A, 0x16, 0x19, 0x1D)));
    private static readonly Brush LensRimBrush = Frozen(new SolidColorBrush(Color.FromRgb(0xE3, 0xE7, 0xEC)));
    private static readonly Brush[] ShadowBrushes =
    [
        Frozen(new SolidColorBrush(Color.FromArgb(0x10, 0, 0, 0))),
        Frozen(new SolidColorBrush(Color.FromArgb(0x16, 0, 0, 0))),
        Frozen(new SolidColorBrush(Color.FromArgb(0x22, 0, 0, 0))),
    ];

    private static readonly Typeface LabelFont = new("Segoe UI");
    private static readonly Typeface CoordinateFont = new(new FontFamily("Cascadia Mono, Consolas"), FontStyles.Normal, FontWeights.Normal, FontStretches.Normal);

    /// <summary>
    /// A brush for <see cref="Draw"/> over <paramref name="image"/>, kept and re-aimed for each frame so the image is
    /// only uploaded once.
    /// </summary>
    public static ImageBrush BrushFor(ImageSource image)
    {
        var brush = new ImageBrush(image) { ViewboxUnits = BrushMappingMode.Absolute, Stretch = Stretch.Fill };
        RenderOptions.SetBitmapScalingMode(brush, BitmapScalingMode.NearestNeighbor);
        return brush;
    }

    /// <summary>
    /// Draws the card below-right of <paramref name="pointer"/> (flipping sides near the edges of <paramref name="area"/>),
    /// its lens centred on <paramref name="pixel"/> of the image under <paramref name="brush"/>.
    /// </summary>
    /// <param name="px">One physical pixel, in DIPs.</param>
    /// <param name="position">What the Pointer row says.</param>
    /// <param name="colour">The pixel's colour, or null for none (shown as a dash, or <paramref name="colourText"/>).</param>
    /// <param name="behind">What shows past the image's edges and through see-through pixels; black by default.</param>
    public static void Draw(
        DrawingContext dc, Rect area, Point pointer, ImageBrush brush, (int X, int Y) pixel, string position, Color? colour,
        double px, double pixelsPerDip, string? colourText = null, Brush? behind = null)
    {
        var pointerLabel = Text("Pointer", LabelFont, pixelsPerDip, MutedBrush);
        var pointerValue = Text(position, CoordinateFont, pixelsPerDip, InkBrush);
        var colourLabel = Text("Colour", LabelFont, pixelsPerDip, MutedBrush);
        var colourValue = Text(colourText ?? (colour is { } c ? $"{c.R:X2}{c.G:X2}{c.B:X2}" : "–"), CoordinateFont, pixelsPerDip, InkBrush);
        var cardHeight = CardPadding + LensSize + 8 + 2 * InfoRowHeight + 8;

        // Below-right of the pointer, flipping to the other side near the edges.
        var x = pointer.X + Offset;
        if (x + CardWidth > area.Right)
        {
            x = pointer.X - Offset - CardWidth;
        }

        var y = pointer.Y + Offset;
        if (y + cardHeight > area.Bottom)
        {
            y = pointer.Y - Offset - cardHeight;
        }

        var card = new Rect(x, y, CardWidth, cardHeight);

        // A soft shadow from a few faint layers, cheap enough to redraw on every pointer move.
        for (var i = 0; i < ShadowBrushes.Length; i++)
        {
            var spread = (ShadowBrushes.Length - i) * 3;
            var shadow = new Rect(card.X - spread, card.Y - spread + 6, card.Width + 2 * spread, card.Height + 2 * spread);
            dc.DrawRoundedRectangle(ShadowBrushes[i], null, shadow, CardRadius + spread, CardRadius + spread);
        }

        dc.DrawRoundedRectangle(Brushes.White, null, card, CardRadius, CardRadius);

        var lens = new Rect(x + CardPadding, y + CardPadding, LensSize, LensSize);
        var cell = LensSize / Cells;
        var half = Cells / 2;

        dc.PushClip(new EllipseGeometry(lens));
        dc.DrawRectangle(behind ?? Brushes.Black, null, lens);
        brush.Viewbox = new Rect(pixel.X - half, pixel.Y - half, Cells, Cells);
        dc.DrawRectangle(brush, null, lens);

        var gridPen = new Pen(GridBrush, px);
        for (var i = 1; i < Cells; i++)
        {
            dc.DrawLine(gridPen, new Point(lens.X + i * cell, lens.Y), new Point(lens.X + i * cell, lens.Bottom));
            dc.DrawLine(gridPen, new Point(lens.X, lens.Y + i * cell), new Point(lens.Right, lens.Y + i * cell));
        }

        var centre = new Rect(lens.X + half * cell, lens.Y + half * cell, cell, cell);
        dc.DrawRectangle(null, new Pen(Brushes.White, 4 * px), centre);
        dc.DrawRectangle(null, new Pen(InkBrush, 2 * px), centre);
        dc.Pop();

        var middle = new Point(lens.X + LensSize / 2, lens.Y + LensSize / 2);
        dc.DrawEllipse(null, new Pen(LensRimBrush, px), middle, LensSize / 2, LensSize / 2);

        // The two rows under the lens: label on the left, value on the right.
        var left = x + CardPadding + 6;
        var right = card.Right - CardPadding - 6;
        var row = lens.Bottom + 8;
        dc.DrawText(pointerLabel, new Point(left, row));
        dc.DrawText(pointerValue, new Point(right - pointerValue.Width, row + (pointerLabel.Height - pointerValue.Height) / 2));

        row += InfoRowHeight;
        dc.DrawText(colourLabel, new Point(left, row));
        var valueX = right - colourValue.Width;
        dc.DrawText(colourValue, new Point(valueX, row + (colourLabel.Height - colourValue.Height) / 2));
        if (colour is { } swatch)
        {
            var dot = new Point(valueX - 9, row + colourLabel.Height / 2);
            dc.DrawEllipse(new SolidColorBrush(swatch), new Pen(EdgeBrush, px), dot, 4.5, 4.5);
        }
    }

    private static FormattedText Text(string text, Typeface font, double pixelsPerDip, Brush brush) =>
        new(text, CultureInfo.CurrentCulture, FlowDirection.LeftToRight, font, 11, brush, pixelsPerDip);

    private static T Frozen<T>(T freezable)
        where T : Freezable
    {
        freezable.Freeze();
        return freezable;
    }
}
