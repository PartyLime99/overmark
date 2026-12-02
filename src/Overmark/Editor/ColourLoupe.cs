using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using Overmark.Capture;

namespace Overmark.Editor;

/// <summary>
/// The magnifier that follows the pointer while picking a colour to remove, like the capture overlay's: the pixels
/// round the pointer, zoomed, and the colour under it as hex. It sits over the picture's whole area and takes no input.
/// </summary>
internal sealed class ColourLoupe : FrameworkElement
{
    private byte[]? _pixels;
    private int _width;
    private int _height;
    private ImageBrush? _brush;
    private Point? _pointer;
    private (int X, int Y) _pixel;
    private (int X, int Y) _origin;

    /// <summary>Starts showing <paramref name="image"/>; positions in the Pointer row count from <paramref name="origin"/> (the crop's corner).</summary>
    public void Begin(BitmapSource image, (int X, int Y) origin)
    {
        _width = image.PixelWidth;
        _height = image.PixelHeight;
        _pixels = new byte[_width * _height * 4];
        var source = image.Format == PixelFormats.Bgra32 ? image : new FormatConvertedBitmap(image, PixelFormats.Bgra32, null, 0);
        source.CopyPixels(_pixels, _width * 4, 0);

        // At 96 DPI, so the brush's units are the image's pixels whatever DPI the file said.
        var copy = BitmapSource.Create(_width, _height, 96, 96, PixelFormats.Bgra32, null, _pixels, _width * 4);
        copy.Freeze();
        _brush = Magnifier.BrushFor(copy);
        _origin = origin;
        _pointer = null;
        InvalidateVisual();
    }

    public void End()
    {
        _pixels = null;
        _brush = null;
        _pointer = null;
        InvalidateVisual();
    }

    /// <summary>Shows the magnifier at <paramref name="pointer"/> (in this element's coordinates) over image pixel <paramref name="pixel"/>.</summary>
    public void Show(Point pointer, (int X, int Y) pixel)
    {
        _pointer = pointer;
        _pixel = pixel;
        InvalidateVisual();
    }

    public void Hide()
    {
        if (_pointer is not null)
        {
            _pointer = null;
            InvalidateVisual();
        }
    }

    /// <summary>The colour of image pixel <paramref name="pixel"/> and how solid it is (0 to 255), or null outside the image.</summary>
    public (Color Colour, byte Alpha)? ColourAt((int X, int Y) pixel)
    {
        if (_pixels is null || pixel.X < 0 || pixel.Y < 0 || pixel.X >= _width || pixel.Y >= _height)
        {
            return null;
        }

        var p = (pixel.Y * _width + pixel.X) * 4;
        return (Color.FromRgb(_pixels[p + 2], _pixels[p + 1], _pixels[p]), _pixels[p + 3]);
    }

    protected override void OnRender(DrawingContext dc)
    {
        if (_pointer is not { } pointer || _brush is null)
        {
            return;
        }

        var dpi = VisualTreeHelper.GetDpi(this);
        var position = $"{_pixel.X - _origin.X}, {_pixel.Y - _origin.Y}";
        var (colour, text) = ColourAt(_pixel) switch
        {
            { Alpha: 0 } => (null, "see-through"),
            { } found => ((Color?)found.Colour, null),
            null => ((Color?)null, (string?)null),
        };
        Magnifier.Draw(dc, new Rect(RenderSize), pointer, _brush, _pixel, position, colour, 1 / dpi.DpiScaleX, dpi.PixelsPerDip, text, Brushes.White);
    }
}
