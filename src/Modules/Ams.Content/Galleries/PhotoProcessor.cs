using SkiaSharp;

namespace Ams.Content.Galleries;

/// <summary>The two web versions of a photo: WebP, no metadata, upright.</summary>
internal sealed record ProcessedPhoto(byte[] Small, byte[] Large, int Width, int Height);

/// <summary>
/// Turns an uploaded photo into its web versions (spec "Galerías"): decoded with SkiaSharp, turned upright by its EXIF
/// orientation, scaled so the long side is at most 400 and 1600 px (never enlarged) and encoded as WebP. Re-encoding the
/// pixels drops every metadata block (EXIF, GPS location, XMP, ICC), so nothing of the original file reaches the web.
/// </summary>
internal static class PhotoProcessor
{
    public const int SmallSide = 400;
    public const int LargeSide = 1600;
    public const int Quality = 80;

    /// <summary>Larger images are refused (decompression bombs; 100 MP is beyond any camera the board uses).</summary>
    public const long MaxPixels = 100_000_000;

    /// <summary>Null when the file is not an image SkiaSharp can read (HEIC, RAW, damaged) or is too large.</summary>
    public static ProcessedPhoto? Process(byte[] data)
    {
        ArgumentNullException.ThrowIfNull(data);
        using var stream = new SKMemoryStream(data);
        using var codec = SKCodec.Create(stream);
        if (codec is null || (long)codec.Info.Width * codec.Info.Height > MaxPixels || codec.Info.Width == 0 || codec.Info.Height == 0)
        {
            return null;
        }

        // Decode already scaled down when the format allows it (JPEG: 1/8 steps, never below the large size): a 24 MP photo
        // then needs about 25 MB instead of 100 MB, within the API container's memory limit.
        var scale = Math.Min(1f, (float)LargeSide / Math.Max(codec.Info.Width, codec.Info.Height));
        var size = scale < 1f ? codec.GetScaledDimensions(scale) : codec.Info.Size;
        var info = new SKImageInfo(size.Width, size.Height, SKColorType.Rgba8888, SKAlphaType.Premul);
        using var decoded = new SKBitmap(info);
        var result = codec.GetPixels(info, decoded.GetPixels());
        if (result is not (SKCodecResult.Success or SKCodecResult.IncompleteInput))
        {
            return null;
        }

        using var upright = Orient(decoded, codec.EncodedOrigin);
        var (large, width, height) = Encode(upright, LargeSide);
        var (small, _, _) = Encode(upright, SmallSide);
        return new ProcessedPhoto(small, large, width, height);
    }

    private static (byte[] Data, int Width, int Height) Encode(SKBitmap source, int maxSide)
    {
        var scale = Math.Min(1.0, (double)maxSide / Math.Max(source.Width, source.Height));
        var width = Math.Max(1, (int)Math.Round(source.Width * scale));
        var height = Math.Max(1, (int)Math.Round(source.Height * scale));
        using var resized = scale < 1.0
            ? source.Resize(new SKImageInfo(width, height, source.ColorType, source.AlphaType), new SKSamplingOptions(SKCubicResampler.Mitchell))
            : source.Copy();
        using var image = SKImage.FromBitmap(resized);
        using var webp = image.Encode(SKEncodedImageFormat.Webp, Quality);
        return (webp.ToArray(), width, height);
    }

    /// <summary>A copy of <paramref name="source"/> drawn upright for the EXIF orientation.</summary>
    private static SKBitmap Orient(SKBitmap source, SKEncodedOrigin origin)
    {
        var swap = origin is SKEncodedOrigin.LeftTop or SKEncodedOrigin.RightTop or SKEncodedOrigin.RightBottom or SKEncodedOrigin.LeftBottom;
        var (w, h) = swap ? (source.Height, source.Width) : (source.Width, source.Height);
        var target = new SKBitmap(new SKImageInfo(w, h, source.ColorType, source.AlphaType));
        using var canvas = new SKCanvas(target);
        switch (origin)
        {
            case SKEncodedOrigin.TopRight: // mirrored
                canvas.Scale(-1, 1, w / 2f, 0);
                break;
            case SKEncodedOrigin.BottomRight: // 180°
                canvas.RotateDegrees(180, w / 2f, h / 2f);
                break;
            case SKEncodedOrigin.BottomLeft: // mirrored vertically
                canvas.Scale(1, -1, 0, h / 2f);
                break;
            case SKEncodedOrigin.LeftTop: // transposed
                canvas.RotateDegrees(90);
                canvas.Scale(1, -1);
                break;
            case SKEncodedOrigin.RightTop: // 90° clockwise
                canvas.Translate(w, 0);
                canvas.RotateDegrees(90);
                break;
            case SKEncodedOrigin.RightBottom: // transverse
                canvas.Translate(w, h);
                canvas.RotateDegrees(90);
                canvas.Scale(-1, 1);
                break;
            case SKEncodedOrigin.LeftBottom: // 90° counter-clockwise
                canvas.Translate(0, h);
                canvas.RotateDegrees(-90);
                break;
        }

        using var image = SKImage.FromBitmap(source);
        canvas.DrawImage(image, 0, 0, new SKSamplingOptions(SKFilterMode.Nearest));
        return target;
    }
}
