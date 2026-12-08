using System.Globalization;
using System.Windows;
using System.Windows.Media;

namespace Overmark.Editor;

/// <summary>
/// A drafting-style angle dimension: the angle at <see cref="Vertex"/> between the line through <see cref="A"/> and the
/// line through <see cref="B"/>, shown by an arc with arrowheads that passes through <see cref="Through"/>. Styled like
/// a <see cref="DimensionMark"/>: the lines half the thickness slider's value and the text four times it.
/// </summary>
/// <remarks>
/// The two lines cross at the vertex, making four angles: the one between the sides as picked, the one opposite it
/// (the same size), and the two beside it (180° less it). <see cref="Through"/> picks which is measured, the one it's
/// in, and the arc's radius, its distance from the vertex. Where the arc ends beyond a side as picked (or on the far
/// side of the vertex), an extension line carries the side out to it.
/// With no <see cref="TextAt"/>, the text sits level in a gap in the middle of the arc, or just outside it if it doesn't
/// fit between the arrows. <see cref="TextAt"/> pins its centre somewhere else: on the arc's circle (which the arc then
/// reaches round to), or anywhere off it, with a leader line back to the arc. <see cref="TextAngle"/> turns the text,
/// in degrees clockwise from level.
/// </remarks>
internal sealed record AngleMark(
    StrokeStyle Style, Point Vertex, Point A, Point B, Point Through, string Text, Point? TextAt = null, double TextAngle = 0) : Mark(Style), IDimension
{
    /// <summary>The narrowest angle (in degrees) between the sides that can be measured; nearer parallel, they don't cross.</summary>
    public const double SmallestAngle = 0.5;

    public double LineWidth => Math.Max(1, Style.Width / 2);

    public double FontSize => Palette.StrokeWidth(ToolKind.Text, Style.Width);

    public double HeadLength => Math.Max(8, LineWidth * 5);

    /// <summary>Where everything goes, worked out from the points, text and placement.</summary>
    public AngleLayout Layout => new(this);

    IDimensionLayout IDimension.Layout => Layout;

    /// <summary>True if the text says the angle it measures (it hasn't been typed over).</summary>
    public bool ShowsMeasurement => Text == Format(Layout.Measured);

    public override Rect Extent => Layout.Extent;

    /// <summary>An angle as its text starts: in degrees, to a tenth of a degree where it isn't whole (37.5°, 90°).</summary>
    public static string Format(double degrees) => Math.Round(degrees, 1).ToString("0.#", CultureInfo.CurrentCulture) + "°";

    /// <summary>True if the lines from <paramref name="vertex"/> through <paramref name="a"/> and <paramref name="b"/> make an angle: they're not (nearly) parallel.</summary>
    public static bool CanMeasure(Point vertex, Point a, Point b)
    {
        var one = a - vertex;
        var two = b - vertex;
        if (one.Length < 1e-6 || two.Length < 1e-6)
        {
            return false;
        }

        var degrees = Math.Abs(Vector.AngleBetween(one, two));
        return degrees >= SmallestAngle && degrees <= 180 - SmallestAngle;
    }

    /// <summary>The angle between the sides as picked, from 0° to 180°: what's shown while picking the second side.</summary>
    public static double Between(Point vertex, Point a, Point b) => Math.Abs(Vector.AngleBetween(a - vertex, b - vertex));

    public Mark WithText(string text) => this with { Text = text };

    public Mark WithTextAt(Point? at) => this with { TextAt = at };

    public Mark WithTextAngle(double degrees) => this with { TextAngle = degrees };

    public Mark WithThrough(Point through) => this with { Through = through };

    public override Mark MovedBy(Vector offset) =>
        this with { Vertex = Vertex + offset, A = A + offset, B = B + offset, Through = Through + offset, TextAt = TextAt + offset };

    /// <summary>The corner and the point picked on each side.</summary>
    public override IReadOnlyList<(ShapeHandle Handle, Point At)> Handles =>
        [(ShapeHandle.Vertex, Vertex), (ShapeHandle.Start, A), (ShapeHandle.End, B)];

    /// <summary>
    /// Moves the corner or the point on a side (Shift snaps a side to 0°, 45° or 90°, as when it was picked). It keeps
    /// measuring the same one of the four angles, with the arc the same distance from the corner; text that's been
    /// moved stays where it is. A side can't be dragged parallel to the other, where they'd no longer cross.
    /// </summary>
    public override Mark Reshaped(ShapeHandle handle, Point to, bool shift)
    {
        var reshaped = handle switch
        {
            ShapeHandle.Vertex => this with { Vertex = to },
            ShapeHandle.Start => this with { A = shift ? MarkGeometry.SnapAngle(Vertex, to) : to },
            ShapeHandle.End => this with { B = shift ? MarkGeometry.SnapAngle(Vertex, to) : to },
            _ => this,
        };
        if (ReferenceEquals(reshaped, this) || !CanMeasure(reshaped.Vertex, reshaped.A, reshaped.B))
        {
            return this;
        }

        var layout = Layout;
        var side1 = (reshaped.A - reshaped.Vertex) * layout.Side1;
        var side2 = (reshaped.B - reshaped.Vertex) * layout.Side2;
        side1.Normalize();
        side2.Normalize();
        var middle = side1 + side2;
        middle.Normalize();
        return reshaped with { Through = reshaped.Vertex + middle * layout.Radius };
    }

    public override bool IsTouchedBy(Point point, double radius) => Layout.PartAt(point, radius) != DimensionPart.None;

    public override void Draw(DrawingContext dc)
    {
        var layout = Layout;
        var brush = Fill();
        var line = new Pen(brush, LineWidth);
        line.Freeze();
        var thin = new Pen(brush, LineWidth * 0.7);
        thin.Freeze();

        foreach (var (from, to) in layout.ExtensionLines)
        {
            dc.DrawLine(thin, from, to);
        }

        if (layout.Leader is { } leader)
        {
            dc.DrawLine(thin, leader.From, leader.To);
        }

        // The arc breaks where the text sits on it.
        var gap = layout.HasText && layout.TextOnLine ? layout.TextBox.Outside(layout.Extent, LineWidth) : null;
        if (gap is not null)
        {
            dc.PushClip(gap);
        }

        var (arcFrom, arcTo) = layout.VisibleArc;
        if (arcTo > arcFrom)
        {
            dc.DrawGeometry(null, line, layout.Arc(arcFrom, arcTo));
        }

        if (gap is not null)
        {
            dc.Pop();
        }

        foreach (var (tip, direction) in layout.Arrowheads)
        {
            dc.DrawGeometry(brush, null, MarkGeometry.ArrowHead(tip, direction, HeadLength, 0.33));
        }

        if (layout.HasText)
        {
            layout.TextBox.Draw(dc, Text, FontSize, brush);
        }
    }

    protected override Geometry Centreline()
    {
        var layout = Layout;
        var lines = new GeometryGroup();
        lines.Children.Add(layout.Arc(layout.ArcFrom, layout.ArcTo));
        foreach (var (from, to) in layout.ExtensionLines)
        {
            lines.Children.Add(new LineGeometry(from, to));
        }

        return lines;
    }
}

/// <summary>
/// Where each part of an <see cref="AngleMark"/> goes. All points are image pixels. Places on the arc are given by how
/// far round they are (in radians) from its first end, <see cref="P1"/>, towards its second, <see cref="P2"/>.
/// </summary>
internal sealed class AngleLayout : IDimensionLayout
{
    private readonly AngleMark _mark;
    private readonly double _start;
    private readonly double _turn;
    private readonly double _span;

    public AngleLayout(AngleMark mark)
    {
        _mark = mark;
        var vertex = mark.Vertex;
        var one = Unit(mark.A - vertex, new Vector(1, 0));
        var two = Unit(mark.B - vertex, new Vector(0, -1));
        var towards = mark.Through - vertex;

        // Which of the four angles the placement is in: towards = a·one + b·two, and the signs of a and b say which
        // way along each line its sides run.
        var across = Cross(one, two);
        var (a, b) = Math.Abs(across) < 1e-9 ? (1.0, 1.0) : (Cross(towards, two) / across, Cross(one, towards) / across);
        Side1 = a < 0 ? -1 : 1;
        Side2 = b < 0 ? -1 : 1;
        Arm1 = one * Side1;
        Arm2 = two * Side2;

        Measured = Math.Abs(Vector.AngleBetween(Arm1, Arm2));
        Radius = Math.Max(towards.Length, mark.HeadLength * 1.5);
        _span = Measured * Math.PI / 180;
        _start = Math.Atan2(Arm1.Y, Arm1.X);
        _turn = Cross(Arm1, Arm2) < 0 ? -1 : 1;
        P1 = At(0);
        P2 = At(_span);
        Bisector = Unit(Arm1 + Arm2, new Vector(-Arm1.Y, Arm1.X) * _turn);
        Middle = vertex + Bisector * Radius;
        Length = Radius * _span;
        ArrowsInside = Length >= mark.HeadLength * 2.6;

        TextSize = DimensionTextBox.SizeOf(mark.Text, mark.FontSize);
        TextAngle = mark.TextAngle;
        var textX = DimensionTextBox.XFor(TextAngle);
        TextY = new Vector(-textX.Y, textX.X);

        // Along the arc at its middle (from P1 towards P2).
        var tangent = Unit(Arm2 - Arm1, new Vector(-Bisector.Y, Bisector.X));
        LineAngle = Math.Atan2(tangent.Y, tangent.X) * 180 / Math.PI;
        if (mark.TextAt is { } at)
        {
            TextCentre = at;
            TextOnLine = Math.Abs((at - vertex).Length - Radius) < 0.5;
        }
        else
        {
            // In the middle of the arc if it fits between the arrowheads, otherwise just outside the arc.
            TextOnLine = 2 * DimensionTextBox.Reach(TextSize, TextAngle, tangent) + 2.4 * mark.HeadLength <= Length;
            TextCentre = TextOnLine
                ? Middle
                : Middle + Bisector * (DimensionTextBox.Reach(TextSize, TextAngle, Bisector) + mark.LineWidth * 2 + 2);
        }

        TextAround = Around(TextCentre);

        // The arc runs between the arrowheads, on past them when they're outside, and round to text placed beyond them;
        // never all the way round.
        var head = mark.HeadLength / Radius;
        var start = ArrowsInside ? 0 : -2 * head;
        var end = ArrowsInside ? _span : _span + 2 * head;
        if (HasText && TextOnLine)
        {
            start = Math.Min(start, TextAround);
            end = Math.Max(end, TextAround);
        }

        ArcFrom = Math.Max(start, _span / 2 - Math.PI + 0.05);
        ArcTo = Math.Min(end, _span / 2 + Math.PI - 0.05);

        // Hidden under the arrowheads, so their tips stay sharp.
        var trim = mark.HeadLength * 0.8 / Radius;
        VisibleArc = (
            ArrowsInside && start == 0 ? trim : ArcFrom,
            ArrowsInside && end == _span ? _span - trim : ArcTo);

        // Inside the sides, the arrows point out to them; when there's no room, they sit outside pointing in. Each
        // points along the chord its head covers, so it lies along the arc.
        var inward = ArrowsInside ? 1 : -1;
        Arrowheads = [(P1, P1 - At(head * inward)), (P2, P2 - At(_span - head * inward))];

        // A side is carried out to the arc where it ends beyond the point picked on it, or on the far side of the corner.
        var gap = Math.Max(2, mark.LineWidth * 1.5);
        var overshoot = mark.HeadLength * 0.6;
        ExtensionLines = [.. new[] { (Arm1, Side1 > 0 ? (mark.A - vertex).Length : 0), (Arm2, Side2 > 0 ? (mark.B - vertex).Length : 0) }
            .Where(side => Radius > side.Item2 + gap)
            .Select(side => (vertex + side.Item1 * (side.Item2 + gap), vertex + side.Item1 * (Radius + overshoot)))];

        if (HasText && !TextOnLine)
        {
            Leader = TextBox.LeaderFrom(At(Math.Clamp(TextAround, 0, _span)));
        }
    }

    /// <summary>1 if the first side runs from the corner through the point picked on it, -1 if it runs the other way.</summary>
    public int Side1 { get; }

    /// <summary>The same for the second side.</summary>
    public int Side2 { get; }

    /// <summary>Unit vectors from the corner along the sides of the angle measured.</summary>
    public Vector Arm1 { get; }

    public Vector Arm2 { get; }

    /// <summary>A unit vector from the corner halfway between the sides.</summary>
    public Vector Bisector { get; }

    /// <summary>The angle measured, in degrees, between 0° and 180°.</summary>
    public double Measured { get; }

    /// <summary>How far the arc is from the corner.</summary>
    public double Radius { get; }

    /// <summary>Where the arc meets the sides (and the arrowheads' tips).</summary>
    public Point P1 { get; }

    public Point P2 { get; }

    /// <summary>Halfway along the arc.</summary>
    public Point Middle { get; }

    /// <summary>The length of the arc between the sides.</summary>
    public double Length { get; }

    public bool ArrowsInside { get; }

    public bool HasText => _mark.Text.Length > 0;

    public Point TextCentre { get; }

    public Size TextSize { get; }

    public double TextAngle { get; }

    public Vector TextY { get; }

    public double LineAngle { get; }

    public DimensionTextBox TextBox => new(TextCentre, TextSize, TextAngle);

    /// <summary>True if the text sits on the arc (or its circle), which then breaks round it.</summary>
    public bool TextOnLine { get; }

    /// <summary>How far round the arc the text's centre is.</summary>
    public double TextAround { get; }

    /// <summary>How far round the whole arc starts and ends, including any part hidden under the arrowheads or the text.</summary>
    public double ArcFrom { get; }

    public double ArcTo { get; }

    /// <summary>The arc as drawn: stopping under arrowheads that point outwards.</summary>
    public (double From, double To) VisibleArc { get; }

    /// <summary>Each arrowhead's tip, and the way it points.</summary>
    public IReadOnlyList<(Point Tip, Vector Direction)> Arrowheads { get; }

    public IReadOnlyList<(Point From, Point To)> ExtensionLines { get; }

    /// <summary>The line from the arc to text that's been moved off it.</summary>
    public (Point From, Point To)? Leader { get; }

    /// <summary>Roughly everything that's drawn.</summary>
    public Rect Extent
    {
        get
        {
            var area = new Rect(P1, P2);
            const int steps = 24;
            for (var i = 0; i <= steps; i++)
            {
                area.Union(At(ArcFrom + (ArcTo - ArcFrom) * i / steps));
            }

            foreach (var (from, to) in ExtensionLines)
            {
                area.Union(from);
                area.Union(to);
            }

            if (HasText)
            {
                foreach (var corner in TextCorners(0))
                {
                    area.Union(corner);
                }
            }

            area.Inflate(_mark.HeadLength * 0.35, _mark.HeadLength * 0.35);
            return area;
        }
    }

    /// <summary>The point <paramref name="around"/> radians round the arc from <see cref="P1"/> (negative is before it).</summary>
    public Point At(double around)
    {
        var angle = _start + _turn * around;
        return _mark.Vertex + new Vector(Math.Cos(angle), Math.Sin(angle)) * Radius;
    }

    /// <summary>The arc from <paramref name="from"/> to <paramref name="to"/> radians round.</summary>
    public Geometry Arc(double from, double to)
    {
        var arc = new StreamGeometry();
        using (var context = arc.Open())
        {
            context.BeginFigure(At(from), isFilled: false, isClosed: false);
            context.ArcTo(
                At(to), new Size(Radius, Radius), 0, isLargeArc: to - from > Math.PI,
                _turn > 0 ? SweepDirection.Clockwise : SweepDirection.Counterclockwise, isStroked: true, isSmoothJoin: false);
        }

        arc.Freeze();
        return arc;
    }

    public Point[] TextCorners(double padding) => TextBox.Corners(padding);

    public Point SnapText(Point centre, double tolerance)
    {
        var offset = centre - _mark.Vertex;
        return offset.Length > 1e-6 && Math.Abs(offset.Length - Radius) < tolerance ? _mark.Vertex + offset / offset.Length * Radius : centre;
    }

    public DimensionPart PartAt(Point point, double tolerance)
    {
        var reach = tolerance + _mark.LineWidth / 2;
        if (HasText && (TextBox.Contains(point, tolerance) || (Leader is { } leader && DimensionTextBox.Distance(point, leader.From, leader.To) <= reach)))
        {
            return DimensionPart.Text;
        }

        var head = _mark.HeadLength / Radius;
        var around = Around(point);
        if (Math.Abs((point - _mark.Vertex).Length - Radius) <= reach && around >= ArcFrom - head && around <= ArcTo + head)
        {
            return DimensionPart.Line;
        }

        return ExtensionLines.Any(line => DimensionTextBox.Distance(point, line.From, line.To) <= reach) ? DimensionPart.Extension : DimensionPart.None;
    }

    /// <summary>How far round the arc <paramref name="point"/> is, from half a turn before its middle to half a turn after.</summary>
    private double Around(Point point)
    {
        var offset = point - _mark.Vertex;
        var around = _turn * (Math.Atan2(offset.Y, offset.X) - _start);
        var low = _span / 2 - Math.PI;
        return around - 2 * Math.PI * Math.Floor((around - low) / (2 * Math.PI));
    }

    private static double Cross(Vector one, Vector two) => one.X * two.Y - one.Y * two.X;

    private static Vector Unit(Vector vector, Vector otherwise) => vector.Length > 1e-9 ? vector / vector.Length : otherwise;
}
