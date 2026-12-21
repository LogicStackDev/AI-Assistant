using System.IO;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using SystemControlPanel.Domain.Abstractions;
using SystemControlPanel.Domain.Models;

namespace SystemControlPanel.Infrastructure.Capture;

/// <summary>Кодирует кадр BGRA в PNG и строит PNG-миниатюру для ленты и истории.</summary>
public sealed class WpfImageEncoder : IImageEncoder
{
    public const int ThumbnailMaxSide = 320;

    /// <inheritdoc />
    public EncodedImage Encode(RawScreenFrame frame, int maxLongSide)
    {
        ArgumentNullException.ThrowIfNull(frame);
        if (frame.Width <= 0 || frame.Height <= 0)
        {
            throw new ArgumentException("Некорректные размеры кадра.", nameof(frame));
        }

        var expected = checked(frame.Width * frame.Height * 4);
        if (frame.BgraPixels.Length < expected)
        {
            throw new ArgumentException("Буфер кадра меньше ожидаемого размера.", nameof(frame));
        }

        var source = BitmapSource.Create(frame.Width, frame.Height, 96, 96, PixelFormats.Bgra32, null, frame.BgraPixels, frame.Width * 4);
        source.Freeze();

        var limit = Math.Clamp(maxLongSide, 64, 8192);
        var main = Scale(source, limit);
        var mainBytes = EncodePng(main);
        var thumbnail = Scale(main, ThumbnailMaxSide);
        var thumbnailBytes = EncodePng(thumbnail);

        return new EncodedImage(mainBytes, thumbnailBytes, main.PixelWidth, main.PixelHeight);
    }

    private static BitmapSource Scale(BitmapSource source, int maxSide)
    {
        var longSide = Math.Max(source.PixelWidth, source.PixelHeight);
        if (longSide <= maxSide)
        {
            return source;
        }

        var factor = (double)maxSide / longSide;
        var scaled = new TransformedBitmap(source, new ScaleTransform(factor, factor));
        scaled.Freeze();
        return scaled;
    }

    private static byte[] EncodePng(BitmapSource source)
    {
        var encoder = new PngBitmapEncoder();
        encoder.Frames.Add(BitmapFrame.Create(source));
        using var stream = new MemoryStream();
        encoder.Save(stream);
        return stream.ToArray();
    }
}
