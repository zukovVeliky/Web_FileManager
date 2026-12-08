using SkiaSharp;

namespace WebFileManager.Services.Imaging;

/// <summary>The image could not be read: not an allowed format, damaged, or too large.</summary>
public sealed class ImageReadException(string message, Exception? inner = null) : Exception(message, inner);

/// <summary>
/// Image work of the file manager (thumbnails, web images, PDF export, shrinking uploads), on SkiaSharp.
/// Only JPEG, PNG, GIF (first frame), WebP and BMP are decoded;
/// anything else, TIFF included, is refused before decoding. Decoded bitmaps carry no metadata (EXIF, GPS, XMP),
/// so every saved image is clean. Callers dispose the returned bitmaps.
/// </summary>
public static class ImageTools
{
    /// <summary>Default limit against decompression bombs (100 megapixels ≈ 400 MB in memory).</summary>
    public const long DefaultMaxPixels = 100_000_000;

    private static readonly HashSet<SKEncodedImageFormat> AllowedFormats =
    [
        SKEncodedImageFormat.Jpeg, SKEncodedImageFormat.Png, SKEncodedImageFormat.Gif, SKEncodedImageFormat.Webp, SKEncodedImageFormat.Bmp
    ];

    private static readonly SKSamplingOptions Cubic = new(SKCubicResampler.Mitchell);
    private static readonly SKSamplingOptions Linear = new(SKFilterMode.Linear, SKMipmapMode.None);

    /// <summary>Width, height and format without decoding the pixels. Null when the data is not an allowed image.</summary>
    public static (int Width, int Height, SKEncodedImageFormat Format)? Identify(byte[] data)
    {
        using var codec = CreateCodec(data);
        if (codec is null || !AllowedFormats.Contains(codec.EncodedFormat))
        {
            return null;
        }

        var (width, height) = OrientedSize(codec.Info.Width, codec.Info.Height, codec.EncodedOrigin);
        return (width, height, codec.EncodedFormat);
    }

    public static SKBitmap Load(string path, long maxPixels = DefaultMaxPixels) => Load(File.ReadAllBytes(path), maxPixels);

    public static SKBitmap Load(Stream stream, long maxPixels = DefaultMaxPixels)
    {
        using var buffer = new MemoryStream();
        stream.CopyTo(buffer);
        return Load(buffer.ToArray(), maxPixels);
    }

    /// <summary>Decodes an allowed image and turns it upright according to its EXIF orientation.</summary>
    public static SKBitmap Load(byte[] data, long maxPixels = DefaultMaxPixels) => Decode(data, maxPixels, 0, 0);

    /// <summary>
    /// A thumbnail that fits into the box, upright. The final size is computed from the original dimensions (like
    /// ImageSharp ResizeMode.Max); with <paramref name="enlarge"/> false a smaller image keeps its size. A JPEG is decoded
    /// already reduced (1/8 … 7/8), never below twice the final size, so the quality stays and a 17-megapixel photo needs
    /// a few MB instead of ~70 MB. Other formats are decoded at full size.
    /// </summary>
    public static SKBitmap LoadFitted(byte[] data, int boxWidth, int boxHeight, bool enlarge, long maxPixels = DefaultMaxPixels)
    {
        var original = Identify(data) ?? throw new ImageReadException("Soubor není povolený obrázek nebo je poškozený.");
        var (width, height) = FitInsideSize(original.Width, original.Height, Math.Max(1, boxWidth), Math.Max(1, boxHeight));
        if (!enlarge && width >= original.Width)
        {
            return Decode(data, maxPixels, 0, 0);
        }

        using var decoded = Decode(data, maxPixels, Math.Max(1, boxWidth), Math.Max(1, boxHeight));
        return Resize(decoded, width, height);
    }

    private static SKBitmap Decode(byte[] data, long maxPixels, int boxWidth, int boxHeight)
    {
        using var codec = CreateCodec(data) ?? throw new ImageReadException("Soubor není obrázek nebo je poškozený.");
        if (!AllowedFormats.Contains(codec.EncodedFormat))
        {
            throw new ImageReadException($"Formát {codec.EncodedFormat} není povolený. Použijte JPG, PNG, GIF, WebP nebo BMP.");
        }

        if ((long)codec.Info.Width * codec.Info.Height > maxPixels)
        {
            throw new ImageReadException($"Obrázek je příliš velký (víc než {maxPixels / 1_000_000} megapixelů).");
        }

        var size = new SKSizeI(codec.Info.Width, codec.Info.Height);
        if (boxWidth > 0 && codec.EncodedFormat == SKEncodedImageFormat.Jpeg)
        {
            size = ReducedSize(codec, boxWidth, boxHeight);
        }

        var info = new SKImageInfo(size.Width, size.Height, SKColorType.Rgba8888, SKAlphaType.Premul, SKColorSpace.CreateSrgb());
        var decoded = new SKBitmap(info);
        var result = codec.GetPixels(info, decoded.GetPixels());
        if (result is not (SKCodecResult.Success or SKCodecResult.IncompleteInput))
        {
            decoded.Dispose();
            throw new ImageReadException($"Obrázek se nepodařilo dekódovat ({result}).");
        }

        if (codec.EncodedOrigin == SKEncodedOrigin.TopLeft)
        {
            return decoded;
        }

        using (decoded)
        {
            return Orient(decoded, codec.EncodedOrigin);
        }
    }

    /// <summary>Exactly this size, the aspect ratio is not kept.</summary>
    public static SKBitmap Resize(SKBitmap source, int width, int height)
    {
        width = Math.Max(1, width);
        height = Math.Max(1, height);
        using var reduced = Halve(source, width, height);
        var input = reduced ?? source;
        var output = NewBitmap(width, height);
        using var canvas = new SKCanvas(output);
        canvas.Clear(SKColors.Transparent);
        using var image = SKImage.FromBitmap(input);
        canvas.DrawImage(image, new SKRect(0, 0, input.Width, input.Height), new SKRect(0, 0, width, height), Cubic, null);
        return output;
    }

    /// <summary>The largest size that fits inside the box, aspect ratio kept (also enlarges, like ImageSharp ResizeMode.Max).</summary>
    public static SKBitmap FitInside(SKBitmap source, int maxWidth, int maxHeight)
    {
        var (width, height) = FitInsideSize(source.Width, source.Height, maxWidth, maxHeight);
        return Resize(source, width, height);
    }

    /// <summary>Only makes the image smaller: a copy when it already fits.</summary>
    public static SKBitmap ShrinkToFit(SKBitmap source, int maxWidth, int maxHeight)
        => source.Width <= maxWidth && source.Height <= maxHeight ? source.Copy() : FitInside(source, maxWidth, maxHeight);

    public static (int Width, int Height) FitInsideSize(int width, int height, int maxWidth, int maxHeight)
    {
        var ratio = Math.Min(maxWidth / (double)width, maxHeight / (double)height);
        return (Math.Max(1, (int)Math.Round(width * ratio)), Math.Max(1, (int)Math.Round(height * ratio)));
    }

    /// <summary>Fills exactly this size, aspect ratio kept, the overflow is cut off evenly (ImageSharp ResizeMode.Crop).</summary>
    public static SKBitmap Cover(SKBitmap source, int width, int height)
    {
        var ratio = Math.Max(width / (double)source.Width, height / (double)source.Height);
        var cropWidth = Math.Clamp((int)Math.Round(width / ratio), 1, source.Width);
        var cropHeight = Math.Clamp((int)Math.Round(height / ratio), 1, source.Height);
        var part = SKRectI.Create((source.Width - cropWidth) / 2, (source.Height - cropHeight) / 2, cropWidth, cropHeight);
        using var cropped = Crop(source, part);
        return Resize(cropped, width, height);
    }

    /// <summary>A part of the image; the rectangle is limited to the image.</summary>
    public static SKBitmap Crop(SKBitmap source, SKRectI part)
    {
        var safe = SKRectI.Intersect(part, new SKRectI(0, 0, source.Width, source.Height));
        if (safe.Width <= 0 || safe.Height <= 0)
        {
            safe = new SKRectI(0, 0, source.Width, source.Height);
        }

        var output = NewBitmap(safe.Width, safe.Height);
        using var canvas = new SKCanvas(output);
        canvas.Clear(SKColors.Transparent);
        canvas.DrawBitmap(source, safe, new SKRect(0, 0, safe.Width, safe.Height));
        return output;
    }

    /// <summary>A blurred (Gaussian, sigma in pixels) and darkened copy; brightness 1 = unchanged, 0.7 = 70 %.</summary>
    public static SKBitmap BlurAndDarken(SKBitmap source, float sigma, float brightness)
    {
        var output = NewBitmap(source.Width, source.Height);
        using var canvas = new SKCanvas(output);
        canvas.Clear(SKColors.Black);
        using var darken = SKColorFilter.CreateColorMatrix(
        [
            brightness, 0, 0, 0, 0,
            0, brightness, 0, 0, 0,
            0, 0, brightness, 0, 0,
            0, 0, 0, 1, 0
        ]);
        using var blur = SKImageFilter.CreateBlur(sigma, sigma, SKShaderTileMode.Clamp, null);
        using var filter = SKImageFilter.CreateColorFilter(darken, blur);
        using var paint = new SKPaint { ImageFilter = filter };
        canvas.DrawBitmap(source, 0, 0, paint);
        return output;
    }

    /// <summary>Draws <paramref name="front"/> onto <paramref name="target"/> with its top left corner at x, y.</summary>
    public static void DrawOnto(SKBitmap target, SKBitmap front, int x, int y)
    {
        using var canvas = new SKCanvas(target);
        canvas.DrawBitmap(front, x, y);
    }

    /// <summary>JPEG has no transparency: transparent parts become white, not black.</summary>
    public static byte[] ToJpeg(SKBitmap bitmap, int quality) => Encode(Flatten(bitmap), SKEncodedImageFormat.Jpeg, quality, dispose: true);

    public static byte[] ToPng(SKBitmap bitmap) => Encode(bitmap, SKEncodedImageFormat.Png, 100, dispose: false);

    public static byte[] ToWebp(SKBitmap bitmap, int quality) => Encode(bitmap, SKEncodedImageFormat.Webp, quality, dispose: false);

    /// <summary>The smallest size the JPEG decoder offers that is still at least twice the final size in the box.</summary>
    private static SKSizeI ReducedSize(SKCodec codec, int boxWidth, int boxHeight)
    {
        var full = new SKSizeI(codec.Info.Width, codec.Info.Height);
        // The box is meant for the upright image; a sideways-stored photo is compared with the box turned too.
        var (uprightWidth, uprightHeight) = OrientedSize(full.Width, full.Height, codec.EncodedOrigin);
        var (finalWidth, _) = FitInsideSize(uprightWidth, uprightHeight, boxWidth, boxHeight);
        if (2 * finalWidth >= uprightWidth)
        {
            return full;
        }

        // The JPEG decoder reduces in eighths; the first one that is large enough wins.
        for (var eighths = 1; eighths < 8; eighths++)
        {
            var reduced = codec.GetScaledDimensions(eighths / 8f);
            var (reducedUprightWidth, _) = OrientedSize(reduced.Width, reduced.Height, codec.EncodedOrigin);
            if (reduced.Width > 0 && reduced.Height > 0 && reduced.Width < full.Width && reducedUprightWidth >= 2 * finalWidth)
            {
                return reduced;
            }
        }

        return full;
    }

    private static SKCodec? CreateCodec(byte[] data)
    {
        if (data.Length == 0)
        {
            return null;
        }

        // SKCodec reads from the data while it lives, so the bytes are copied into Skia's own buffer.
        using var skData = SKData.CreateCopy(data);
        return SKCodec.Create(skData);
    }

    private static byte[] Encode(SKBitmap bitmap, SKEncodedImageFormat format, int quality, bool dispose)
    {
        try
        {
            using var image = SKImage.FromBitmap(bitmap);
            using var data = image.Encode(format, Math.Clamp(quality, 1, 100))
                ?? throw new InvalidOperationException($"Encoding to {format} failed.");
            return data.ToArray();
        }
        finally
        {
            if (dispose)
            {
                bitmap.Dispose();
            }
        }
    }

    private static SKBitmap Flatten(SKBitmap source)
    {
        var output = NewBitmap(source.Width, source.Height);
        using var canvas = new SKCanvas(output);
        canvas.Clear(SKColors.White);
        canvas.DrawBitmap(source, 0, 0);
        return output;
    }

    private static SKBitmap NewBitmap(int width, int height)
        => new(new SKImageInfo(width, height, SKColorType.Rgba8888, SKAlphaType.Premul, SKColorSpace.CreateSrgb()));

    /// <summary>Large reductions are first halved step by step (a smooth average), the last step is bicubic.</summary>
    private static SKBitmap? Halve(SKBitmap source, int width, int height)
    {
        SKBitmap? current = null;
        var w = source.Width;
        var h = source.Height;
        while (w / 2 >= width && h / 2 >= height)
        {
            w /= 2;
            h /= 2;
            var next = NewBitmap(w, h);
            using (var canvas = new SKCanvas(next))
            using (var image = SKImage.FromBitmap(current ?? source))
            {
                canvas.Clear(SKColors.Transparent);
                canvas.DrawImage(image, new SKRect(0, 0, image.Width, image.Height), new SKRect(0, 0, w, h), Linear, null);
            }

            current?.Dispose();
            current = next;
        }

        return current;
    }

    private static (int Width, int Height) OrientedSize(int width, int height, SKEncodedOrigin origin)
        => origin is SKEncodedOrigin.LeftTop or SKEncodedOrigin.RightTop or SKEncodedOrigin.RightBottom or SKEncodedOrigin.LeftBottom
            ? (height, width)
            : (width, height);

    /// <summary>Turns a bitmap stored with this EXIF orientation upright (a new bitmap).</summary>
    public static SKBitmap Orient(SKBitmap source, SKEncodedOrigin origin)
    {
        var (width, height) = OrientedSize(source.Width, source.Height, origin);
        var output = NewBitmap(width, height);
        using var canvas = new SKCanvas(output);
        canvas.Clear(SKColors.Transparent);
        float w = source.Width, h = source.Height;
        switch (origin)
        {
            case SKEncodedOrigin.TopRight: // mirrored horizontally
                canvas.Scale(-1, 1);
                canvas.Translate(-w, 0);
                break;
            case SKEncodedOrigin.BottomRight: // rotated 180°
                canvas.RotateDegrees(180);
                canvas.Translate(-w, -h);
                break;
            case SKEncodedOrigin.BottomLeft: // mirrored vertically
                canvas.Scale(1, -1);
                canvas.Translate(0, -h);
                break;
            case SKEncodedOrigin.LeftTop: // transposed
                canvas.RotateDegrees(90);
                canvas.Scale(1, -1);
                break;
            case SKEncodedOrigin.RightTop: // rotated 90° clockwise
                canvas.Translate(h, 0);
                canvas.RotateDegrees(90);
                break;
            case SKEncodedOrigin.RightBottom: // transverse
                canvas.Translate(h, w);
                canvas.RotateDegrees(90);
                canvas.Scale(-1, 1);
                break;
            case SKEncodedOrigin.LeftBottom: // rotated 90° counter-clockwise
                canvas.Translate(0, w);
                canvas.RotateDegrees(-90);
                break;
        }

        canvas.DrawBitmap(source, 0, 0);
        return output;
    }
}
