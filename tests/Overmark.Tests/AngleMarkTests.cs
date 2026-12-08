using System.Globalization;
using System.Windows;
using System.Windows.Media;
using Overmark.Editor;

namespace Overmark.Tests;

public class AngleMarkTests
{
    private static readonly StrokeStyle Red = new(Palette.Colours[0], 4); // 2 px lines, 16 px text

    // A 60° angle at (100, 300): one side 200 px to the right, the other 200 px up and to the right.
    private static readonly Point Vertex = new(100, 300);
    private static readonly Point Right = new(300, 300);
    private static readonly Point UpRight = Vertex + Towards(-60) * 200;

    private static Vector Towards(double degrees) => new(Math.Cos(degrees * Math.PI / 180), Math.Sin(degrees * Math.PI / 180));

    private static AngleMark Placed(double degrees, double radius, string text = "", Point? textAt = null) =>
        new(Red, Vertex, Right, UpRight, Vertex + Towards(degrees) * radius, text, textAt);

    [Fact]
    public void Where_it_is_placed_picks_which_of_the_four_angles_it_measures()
    {
        var between = Placed(-30, 80).Layout;
        Assert.Equal(60, between.Measured, 6);
        Assert.Equal((1, 1), (between.Side1, between.Side2));

        var opposite = Placed(150, 80).Layout;
        Assert.Equal(60, opposite.Measured, 6);
        Assert.Equal((-1, -1), (opposite.Side1, opposite.Side2));

        Assert.Equal(120, Placed(-120, 80).Layout.Measured, 6);
        Assert.Equal(120, Placed(60, 80).Layout.Measured, 6);
    }

    [Fact]
    public void The_arc_goes_through_where_it_was_placed_with_its_text_level_in_the_middle()
    {
        var layout = Placed(-10, 120, "60°").Layout;

        Assert.Equal(120, layout.Radius, 6);
        Assert.Equal(Right.X - 80, layout.P1.X, 6); // on the first side
        Assert.Equal((Vertex + Towards(-60) * 120).Y, layout.P2.Y, 6);
        Assert.True(layout.TextOnLine);
        Assert.True(layout.ArrowsInside);
        Assert.Equal((Vertex + Towards(-30) * 120).X, layout.TextCentre.X, 6);
        Assert.Equal((Vertex + Towards(-30) * 120).Y, layout.TextCentre.Y, 6);
        Assert.Equal(0, layout.TextAngle);
    }

    [Fact]
    public void Sides_are_carried_out_to_an_arc_beyond_them()
    {
        Assert.Empty(Placed(-30, 120).Layout.ExtensionLines); // the arc crosses both sides as picked

        var beyond = Placed(-30, 260).Layout.ExtensionLines;
        Assert.Equal(2, beyond.Count);
        Assert.True((beyond[0].From - Vertex).Length > 200); // from just past the picked point
        Assert.True((beyond[0].To - Vertex).Length > 260); // to a little past the arc

        // The angle opposite: both sides run back through the corner, so both are carried out from it.
        var opposite = Placed(150, 80).Layout.ExtensionLines;
        Assert.Equal(2, opposite.Count);
        Assert.True((opposite[0].From - Vertex).Length < 10);
    }

    [Fact]
    public void A_small_arc_puts_the_arrows_and_text_outside()
    {
        var layout = Placed(-30, 20, "60°").Layout;

        Assert.False(layout.ArrowsInside);
        Assert.False(layout.TextOnLine);
        Assert.True((layout.TextCentre - Vertex).Length > layout.Radius);
    }

    [Fact]
    public void Its_parts_are_found_where_they_are_drawn()
    {
        var mark = Placed(-30, 260, "60°");
        var layout = mark.Layout;

        Assert.Equal(DimensionPart.Text, layout.PartAt(layout.TextCentre, 3));
        Assert.Equal(DimensionPart.Line, layout.PartAt(Vertex + Towards(-15) * 261, 3));
        Assert.Equal(DimensionPart.Extension, layout.PartAt(Vertex + Towards(0) * 240, 3));
        Assert.Equal(DimensionPart.None, layout.PartAt(Vertex + Towards(-30) * 150, 3));
        Assert.Equal(DimensionPart.None, layout.PartAt(Vertex + Towards(150) * 260, 3)); // the rest of the circle
        Assert.True(mark.IsTouchedBy(layout.Middle, 2));
    }

    [Fact]
    public void Text_dragged_near_the_arc_snaps_onto_its_circle()
    {
        var layout = Placed(-30, 120, "60°").Layout;

        var snapped = layout.SnapText(Vertex + Towards(-80) * 124, 8);
        Assert.Equal(120, (snapped - Vertex).Length, 6);
        Assert.Equal(Vertex + Towards(-80) * 200, layout.SnapText(Vertex + Towards(-80) * 200, 8));

        // Placed on the circle past the arc's end, the arc reaches round to it.
        var moved = Placed(-30, 120, "60°", textAt: snapped).Layout;
        Assert.True(moved.TextOnLine);
        Assert.True(moved.ArcTo > moved.ArcFrom + 60 * Math.PI / 180);
    }

    [Fact]
    public void Text_says_the_angle_to_a_tenth_of_a_degree()
    {
        Assert.Equal("60°", AngleMark.Format(59.99));
        Assert.Equal(37.5.ToString(CultureInfo.CurrentCulture) + "°", AngleMark.Format(37.46));
        Assert.True(Placed(-30, 80, "60°").ShowsMeasurement);
        Assert.False(Placed(-30, 80, "Draft").ShowsMeasurement);
    }

    [Fact]
    public void Sides_in_line_dont_make_an_angle()
    {
        Assert.True(AngleMark.CanMeasure(Vertex, Right, UpRight));
        Assert.False(AngleMark.CanMeasure(Vertex, Right, new Point(400, 300)));
        Assert.False(AngleMark.CanMeasure(Vertex, Right, new Point(0, 300.5)));
        Assert.False(AngleMark.CanMeasure(Vertex, Vertex, UpRight));
    }

    [Fact]
    public void Moving_a_point_keeps_measuring_the_same_angle_at_the_same_distance()
    {
        var mark = Placed(-120, 80); // the 120° beside the one picked

        var reshaped = Assert.IsType<AngleMark>(mark.Reshaped(ShapeHandle.Start, new Point(300, 400), false));

        Assert.Equal(new Point(300, 400), reshaped.A);
        Assert.Equal((-1, 1), (reshaped.Layout.Side1, reshaped.Layout.Side2));
        Assert.Equal(80, reshaped.Layout.Radius, 6);

        var moved = Assert.IsType<AngleMark>(mark.Reshaped(ShapeHandle.Vertex, new Point(120, 310), false));
        Assert.Equal(new Point(120, 310), moved.Vertex);
        Assert.Equal(80, moved.Layout.Radius, 6);

        // Not into line with the other side.
        Assert.Same(mark, mark.Reshaped(ShapeHandle.End, new Point(0, 300), false));
    }

    [Fact]
    public void Moving_it_moves_everything()
    {
        var moved = (AngleMark)Placed(-30, 80, "60°", textAt: new Point(400, 60)).MovedBy(new Vector(10, -5));

        Assert.Equal((new Point(110, 295), new Point(310, 295), new Point(410, 55)), (moved.Vertex, moved.A, moved.TextAt!.Value));
    }
}
