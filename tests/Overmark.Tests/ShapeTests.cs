using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using Overmark.Editor;

namespace Overmark.Tests;

/// <summary>Filled shapes and triangles.</summary>
public class ShapeTests
{
    private const double Tolerance = 8;
    private static readonly StrokeStyle Red = new(Palette.Colours[0], 4);
    private static readonly Color Blue = Palette.Colours[4];

    private readonly DrawingTools _tools = new();
    private readonly List<Mark> _committed = [];

    public ShapeTests() => _tools.Committed += _committed.Add;

    private void Drag(double x1, double y1, double x2, double y2, bool shift = false)
    {
        _tools.PointerDown(new Point(x1, y1), shift, Tolerance);
        _tools.PointerMove(new Point((x1 + x2) / 2, (y1 + y2) / 2), shift);
        _tools.PointerUp(new Point(x2, y2), shift);
    }

    private static BitmapSource BlankImage()
    {
        var image = BitmapSource.Create(500, 400, 96, 96, PixelFormats.Bgr32, null, new byte[500 * 400 * 4], 500 * 4);
        image.Freeze();
        return image;
    }

    [Theory]
    [InlineData(nameof(ToolKind.Rectangle))]
    [InlineData(nameof(ToolKind.Ellipse))]
    [InlineData(nameof(ToolKind.Triangle))]
    [InlineData(nameof(ToolKind.RightTriangle))]
    public void Shapes_take_the_fill_picked_when_they_start(string tool)
    {
        _tools.Tool = Enum.Parse<ToolKind>(tool);
        _tools.FillColour = Blue;

        _tools.PointerDown(new Point(10, 10), false, Tolerance);
        _tools.FillColour = null;
        _tools.PointerUp(new Point(110, 80), false);

        var shape = Assert.IsAssignableFrom<ShapeMark>(Assert.Single(_committed));
        Assert.Equal(Blue, shape.FillColour);
        Assert.Equal(_tools.Colour, shape.Style.Color);
    }

    [Fact]
    public void Shapes_are_empty_with_no_fill()
    {
        _tools.Tool = ToolKind.Rectangle;

        Drag(10, 10, 110, 80);

        Assert.Null(Assert.IsType<RectangleMark>(Assert.Single(_committed)).FillColour);
    }

    [Fact]
    public void Dragging_down_and_right_puts_a_right_angle_at_the_bottom_left()
    {
        _tools.Tool = ToolKind.RightTriangle;

        Drag(10, 20, 110, 80);

        var triangle = Assert.IsType<TriangleMark>(Assert.Single(_committed));
        Assert.True(triangle.RightAngle);
        Assert.Equal([new Point(10, 20), new Point(10, 80), new Point(110, 80)], triangle.Corners);
        Assert.Equal(new Rect(10, 20, 100, 60), triangle.Bounds);
    }

    [Fact]
    public void Dragging_up_and_left_turns_a_right_triangle_the_other_way_round()
    {
        _tools.Tool = ToolKind.RightTriangle;

        Drag(110, 80, 10, 20);

        var triangle = Assert.IsType<TriangleMark>(Assert.Single(_committed));
        Assert.Equal([new Point(110, 80), new Point(110, 20), new Point(10, 20)], triangle.Corners);
    }

    [Fact]
    public void An_isosceles_triangle_points_up_when_dragged_down_and_down_when_dragged_up()
    {
        _tools.Tool = ToolKind.Triangle;

        Drag(10, 20, 110, 80);
        Drag(10, 80, 110, 20);

        var up = Assert.IsType<TriangleMark>(_committed[0]);
        var down = Assert.IsType<TriangleMark>(_committed[1]);
        Assert.False(up.RightAngle);
        Assert.Equal([new Point(60, 20), new Point(10, 80), new Point(110, 80)], up.Corners);
        Assert.Equal([new Point(60, 80), new Point(10, 20), new Point(110, 20)], down.Corners);
    }

    [Fact]
    public void Shift_makes_a_triangles_box_square()
    {
        _tools.Tool = ToolKind.Triangle;

        Drag(10, 10, 110, 40, shift: true);

        Assert.Equal(new Rect(10, 10, 100, 100), Assert.IsType<TriangleMark>(Assert.Single(_committed)).Bounds);
    }

    [Fact]
    public void A_flat_triangle_is_not_kept()
    {
        _tools.Tool = ToolKind.Triangle;

        Drag(10, 10, 110, 10);

        Assert.Empty(_committed);
    }

    [Fact]
    public void Reshaping_a_triangle_keeps_it_the_same_way_round_and_flips_it_when_dragged_past_the_other_side()
    {
        var triangle = new TriangleMark(Red, new Point(10, 20), new Point(110, 80), RightAngle: true);

        var wider = Assert.IsType<TriangleMark>(triangle.Reshaped(ShapeHandle.Right, new Point(150, 50), shift: false));
        Assert.Equal([new Point(10, 20), new Point(10, 80), new Point(150, 80)], wider.Corners);

        // The bottom dragged above the top: the right angle goes to the top.
        var flipped = Assert.IsType<TriangleMark>(triangle.Reshaped(ShapeHandle.Bottom, new Point(60, 0), shift: false));
        Assert.Equal([new Point(10, 20), new Point(10, 0), new Point(110, 0)], flipped.Corners);

        var square = Assert.IsType<TriangleMark>(triangle.Reshaped(ShapeHandle.BottomRight, new Point(200, 60), shift: true));
        Assert.Equal(new Rect(10, 20, 190, 190), square.Bounds);
    }

    [Fact]
    public void Anywhere_inside_a_filled_shape_touches_it_but_only_the_outline_of_an_empty_one()
    {
        var empty = new RectangleMark(Red, new Rect(10, 10, 100, 100));
        var filled = empty with { FillColour = Blue };
        var triangle = new TriangleMark(Red, new Point(10, 10), new Point(110, 110), RightAngle: true, Blue);

        Assert.False(empty.IsTouchedBy(new Point(60, 60), 2));
        Assert.True(filled.IsTouchedBy(new Point(60, 60), 2));
        Assert.True(empty.IsTouchedBy(new Point(10, 60), 2));
        Assert.True(triangle.IsTouchedBy(new Point(30, 90), 2));
        Assert.False(triangle.IsTouchedBy(new Point(90, 30), 2)); // the other half of its box
    }

    [Fact]
    public void A_triangles_extent_covers_its_sharp_corners()
    {
        var triangle = new TriangleMark(new StrokeStyle(Palette.Colours[0], 10), new Point(0, 0), new Point(20, 100), RightAngle: false);

        Assert.True(triangle.Extent.Top < -5, $"{triangle.Extent}"); // the point's mitre reaches above the box
    }

    [Fact]
    public void Fills_and_triangles_are_kept_in_the_editable_format()
    {
        Mark[] marks =
        [
            new RectangleMark(Red, new Rect(10, 10, 100, 50), Blue),
            new EllipseMark(Red, new Rect(10, 10, 100, 50)),
            new TriangleMark(Red, new Point(110, 80), new Point(10, 20), RightAngle: true, Color.FromArgb(0xFF, 0x12, 0x34, 0x56)),
            new TriangleMark(Red, new Point(10, 20), new Point(110, 80), RightAngle: false),
        ];

        foreach (var mark in marks)
        {
            Assert.Equal(mark, MarkFormat.FromData(MarkFormat.ToData(mark)));
        }

        Assert.Null(MarkFormat.ToData(marks[1]).Fill);
        Assert.Null(MarkFormat.FromData(new MarkData { Type = "triangle", Colour = "#FFE53935", Width = 4, Points = [0, 0, 10, 10], Kind = "Scalene" }));
    }

    [Fact]
    public void The_move_tool_fills_selected_shapes_in_one_undo_step_and_leaves_other_marks_alone()
    {
        var document = new EditorDocument(BlankImage());
        var move = new MoveTool(document);
        var box = new RectangleMark(Red, new Rect(10, 10, 100, 100));
        var line = new LineMark(Red, new Point(200, 10), new Point(300, 10));
        var triangle = new TriangleMark(Red, new Point(10, 200), new Point(110, 300), RightAngle: true, Palette.Colours[3]);
        document.Add(box);
        document.Add(line);
        document.Add(triangle);
        move.SelectAll();

        move.Refill(Blue);

        Assert.Equal(box with { FillColour = Blue }, document.Marks[0]);
        Assert.Same(line, document.Marks[1]);
        Assert.Equal(triangle with { FillColour = Blue }, document.Marks[2]);

        move.Refill(null);
        Assert.Null(((ShapeMark)document.Marks[2]).FillColour);

        document.Undo();
        Assert.Equal(Blue, ((ShapeMark)document.Marks[2]).FillColour);
        document.Undo();
        Assert.Equal([box, line, triangle], document.Marks);
    }

    [Fact]
    public void Copied_triangles_are_named()
    {
        Assert.Equal("Triangle", MarkClipboard.NameOf(new TriangleMark(Red, new Point(0, 0), new Point(10, 10), RightAngle: false)));
        Assert.Equal("Right triangle", MarkClipboard.NameOf(new TriangleMark(Red, new Point(0, 0), new Point(10, 10), RightAngle: true)));
    }
}
