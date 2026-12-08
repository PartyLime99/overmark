using System.Reflection;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using Overmark.Editor;
using Overmark.Settings;

namespace Overmark.Tests;

/// <summary>The eye dropper: what colour it reads from the picture, and what picking one does in an editor that's never shown.</summary>
[Collection(WindowTests.Name)]
public class EyedropperTests
{
    private static readonly Color Teal = Color.FromRgb(0x12, 0x80, 0x90);

    /// <summary>A picture whose left half is <paramref name="left"/> and right half <paramref name="right"/> (alpha included).</summary>
    private static BitmapSource Halves(int width, int height, Color left, Color right)
    {
        var pixels = new byte[width * height * 4];
        for (var y = 0; y < height; y++)
        {
            for (var x = 0; x < width; x++)
            {
                var colour = x < width / 2 ? left : right;
                var i = (y * width + x) * 4;
                (pixels[i], pixels[i + 1], pixels[i + 2], pixels[i + 3]) = (colour.B, colour.G, colour.R, colour.A);
            }
        }

        var image = BitmapSource.Create(width, height, 96, 96, PixelFormats.Bgra32, null, pixels, width * 4);
        image.Freeze();
        return image;
    }

    private static T Field<T>(EditorWindow editor, string name) =>
        (T)typeof(EditorWindow).GetField(name, BindingFlags.NonPublic | BindingFlags.Instance)!.GetValue(editor)!;

    private static void Call(EditorWindow editor, string name, params object[] args) =>
        typeof(EditorWindow).GetMethod(name, BindingFlags.NonPublic | BindingFlags.Instance)!.Invoke(editor, args);

    private static void Press(EditorWindow editor, Key key) =>
        editor.RaiseEvent(new KeyEventArgs(Keyboard.PrimaryDevice, new OffScreen(), 0, key) { RoutedEvent = Keyboard.PreviewKeyDownEvent });

    [Fact]
    public void Sampler_reads_the_pixel_under_a_point_in_the_captures_pixels() => RunOnUiThread(() =>
    {
        var sampler = new ColourSampler(Halves(10, 4, Colors.Red, Teal), new Int32Rect(0, 0, 10, 4));

        Assert.Equal(Color.FromRgb(0xFF, 0, 0), sampler.At(new Point(2.7, 1.2)));
        Assert.Equal(Teal, sampler.At(new Point(9.9, 3.9)));
        Assert.Null(sampler.At(new Point(10, 0)));
        Assert.Null(sampler.At(new Point(-0.5, 0)));
    });

    [Fact]
    public void Sampler_allows_for_the_crop_and_has_nothing_where_its_see_through() => RunOnUiThread(() =>
    {
        // The rendered picture is the crop only: its first pixel is the capture's (20, 10).
        var sampler = new ColourSampler(Halves(10, 4, Colors.Transparent, Teal), new Int32Rect(20, 10, 10, 4));

        Assert.Null(sampler.At(new Point(21, 11)));
        Assert.Equal(Teal, sampler.At(new Point(27, 11)));
        Assert.Null(sampler.At(new Point(7, 1)));
    });

    [Fact]
    public void Sampler_sees_marks_drawn_on_the_picture() => RunOnUiThread(() =>
    {
        var document = new EditorDocument(Halves(40, 40, Colors.White, Colors.White));
        document.Add(new RectangleMark(new StrokeStyle(Teal, 6), new Rect(10, 10, 20, 20)));

        var sampler = ColourSampler.Of(document);

        Assert.Equal(Teal, sampler.At(new Point(10, 20)));
        Assert.Equal(Colors.White, sampler.At(new Point(20, 20)));
    });

    [Fact]
    public void I_picks_the_eye_dropper_and_a_click_loads_the_pen_then_goes_back() => RunOnUiThread(() =>
    {
        var editor = new EditorWindow(@"C:\x.png", Halves(100, 50, Colors.Black, Teal), new EditorSettings { Tool = "Highlighter" }, _ => { }, _ => { });
        var tools = Field<DrawingTools>(editor, "_tools");

        Press(editor, Key.I);
        Assert.Equal(ToolKind.Eyedropper, tools.Tool);

        Call(editor, "PickColourAt", new Point(80, 20));

        Assert.Equal(Teal, tools.Colour);
        Assert.Equal(ToolKind.Highlighter, tools.Tool);
        var custom = Field<RadioButton>(editor, "_customSwatch");
        Assert.True(custom.IsChecked);
        Assert.Equal(Visibility.Visible, custom.Visibility);
        editor.CloseWithoutAsking();
    });

    [Fact]
    public void A_palette_colour_picks_its_own_swatch() => RunOnUiThread(() =>
    {
        var editor = new EditorWindow(@"C:\x.png", Halves(100, 50, Palette.Colours[4], Teal), new EditorSettings { Tool = "Arrow" }, _ => { }, _ => { });
        var tools = Field<DrawingTools>(editor, "_tools");
        Press(editor, Key.I);

        Call(editor, "PickColourAt", new Point(10, 10));

        Assert.Equal(Palette.Colours[4], tools.Colour);
        Assert.True(Field<List<RadioButton>>(editor, "_swatches")[4].IsChecked);
        Assert.Equal(Visibility.Collapsed, Field<RadioButton>(editor, "_customSwatch").Visibility);
        editor.CloseWithoutAsking();
    });

    [Fact]
    public void The_colour_picked_goes_to_marks_selected_with_the_move_tool() => RunOnUiThread(() =>
    {
        var editor = new EditorWindow(@"C:\x.png", Halves(100, 50, Colors.Black, Teal), new EditorSettings { Tool = "Arrow" }, _ => { }, _ => { });
        var document = Field<EditorDocument>(editor, "_document");
        var tools = Field<DrawingTools>(editor, "_tools");
        document.Add(new LineMark(new StrokeStyle(Colors.Red, 4), new Point(10, 40), new Point(40, 40)));
        Press(editor, Key.V);
        Field<MoveTool>(editor, "_move").PointerDown(new Point(25, 40), false);
        Field<MoveTool>(editor, "_move").PointerUp();

        Press(editor, Key.I);
        Call(editor, "PickColourAt", new Point(80, 10));

        Assert.Equal(ToolKind.Move, tools.Tool);
        Assert.Equal(Teal, document.Marks.Single().Style.Color);
        editor.CloseWithoutAsking();
    });

    [Fact]
    public void A_see_through_spot_picks_nothing_and_keeps_the_eye_dropper() => RunOnUiThread(() =>
    {
        var editor = new EditorWindow(@"C:\x.png", Halves(100, 50, Colors.Transparent, Teal), new EditorSettings { Tool = "Arrow" }, _ => { }, _ => { });
        var tools = Field<DrawingTools>(editor, "_tools");
        var before = tools.Colour;
        Press(editor, Key.I);

        Call(editor, "PickColourAt", new Point(10, 10));

        Assert.Equal(before, tools.Colour);
        Assert.Equal(ToolKind.Eyedropper, tools.Tool);
        editor.CloseWithoutAsking();
    });

    [Fact]
    public void The_eye_dropper_is_never_the_tool_remembered_for_next_time() => RunOnUiThread(() =>
    {
        EditorSettings? remembered = null;
        var editor = new EditorWindow(@"C:\x.png", Halves(100, 50, Colors.Black, Teal), new EditorSettings { Tool = "Eyedropper" }, s => remembered = s, _ => { });
        Assert.Equal(ToolKind.Arrow, Field<DrawingTools>(editor, "_tools").Tool);

        Press(editor, Key.T);
        Press(editor, Key.I);
        Call(editor, "PickColourAt", new Point(80, 10));

        Assert.Equal("Text", remembered!.Tool);
        Assert.Equal("#128090", remembered.Colour);
        editor.CloseWithoutAsking();
    });

    private static void RunOnUiThread(Action work)
    {
        Exception? error = null;
        var thread = new Thread(() =>
        {
            try
            {
                work();
            }
            catch (Exception ex)
            {
                error = ex is TargetInvocationException { InnerException: { } inner } ? inner : ex;
            }
        });
        thread.SetApartmentState(ApartmentState.STA);
        thread.Start();
        thread.Join();
        if (error is not null)
        {
            throw error;
        }
    }

    /// <summary>Where the key presses come from: nowhere on screen.</summary>
    private sealed class OffScreen : PresentationSource
    {
        public override Visual? RootVisual { get; set; }

        public override bool IsDisposed => false;

        protected override CompositionTarget? GetCompositionTargetCore() => null;
    }
}
