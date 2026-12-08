using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Imaging;

namespace Overmark.Editor;

/// <summary>
/// The colours of the picture as it's shown (the cropped capture with its marks drawn on it), for the eye dropper.
/// Made once and kept while the picture doesn't change, so moving the pointer doesn't render it again.
/// </summary>
internal sealed class ColourSampler
{
    private readonly byte[] _pixels;
    private readonly int _width;
    private readonly int _height;
    private readonly Int32Rect _crop;

    /// <param name="picture">The cropped picture, as <see cref="EditorDocument.Render"/> gives it.</param>
    /// <param name="crop">Where <paramref name="picture"/> sits in the capture, so points can be in the capture's pixels.</param>
    public ColourSampler(BitmapSource picture, Int32Rect crop)
    {
        var bgra = new FormatConvertedBitmap(picture, PixelFormats.Bgra32, null, 0);
        _width = bgra.PixelWidth;
        _height = bgra.PixelHeight;
        _pixels = new byte[_width * _height * 4];
        bgra.CopyPixels(_pixels, _width * 4, 0);
        _crop = crop;
    }

    public static ColourSampler Of(EditorDocument document) => new(document.Render(), document.Crop);

    /// <summary>
    /// The colour of the pixel at <paramref name="point"/> (in the capture's pixels), without its transparency; null
    /// outside the crop, or where the picture has been made see-through.
    /// </summary>
    public Color? At(Point point)
    {
        var x = (int)Math.Floor(point.X) - _crop.X;
        var y = (int)Math.Floor(point.Y) - _crop.Y;
        if (x < 0 || y < 0 || x >= _width || y >= _height)
        {
            return null;
        }

        var i = (y * _width + x) * 4;
        return _pixels[i + 3] == 0 ? null : Color.FromRgb(_pixels[i + 2], _pixels[i + 1], _pixels[i]);
    }
}
