using Windows.Graphics.Imaging;
using Windows.Storage.Streams;
using System.Runtime.InteropServices.WindowsRuntime;
using Serilog;

namespace VoiceWink.Helpers;

/// <summary>CF_DIB and, for targets that understand transparency, a PNG of the same pixels.</summary>
internal sealed record ClipboardDib(byte[] Bytes, int Width, int Height, byte[]? Png);

/// <summary>
/// Builds the image clipboard formats from one bounded decode.
///
/// <para><b>Why this exists (2026-08-03).</b> <c>ClipboardService</c> decoded with
/// <c>System.Drawing.Bitmap</c> — GDI+, which reads BMP/GIF/JPEG/PNG/TIFF and nothing else. When
/// OpenRouter's riverflow models started returning WebP, every copy failed with
/// <c>ArgumentException: Parameter is not valid.</c> while History rendered the same file happily,
/// because WinUI decodes through WIC. Swapping to WIC fixes WebP and generalizes to AVIF/HEIF as
/// providers adopt them, with no assumptions about the source format.</para>
///
/// <para>Extracted rather than inlined per the hub-responsibility rule: <c>ClipboardService</c> keeps
/// the clipboard mechanics (open/empty/set, the write lease, CF_DIB ownership) and this owns pixels.
/// It is also the half that can be tested — the clipboard itself cannot.</para>
/// </summary>
internal static class ClipboardDibConverter
{
    /// <summary>
    /// Decoded-pixel bound, deliberately NOT shared with
    /// <c>ReferenceImageNormalizer.MaxNormalizePixels</c> (100 MP) — that bound is sized for a
    /// single decode, and this operation holds several buffers at once.
    ///
    /// <para>At 16 MP a BGRA buffer is 64 MB. Release the WIC bitmap before encoding PNG and
    /// the PNG stream before building the DIB. During publication both payloads and their native
    /// copies can coexist. An incompressible PNG can approach another full BGRA buffer per copy.
    /// This bound excludes source bytes, codec scratch space and buffers awaiting collection.</para>
    ///
    /// <para>16 MP is ~2× a 3840×2160 frame (8.3 MP) and keeps the whole chain inside a few hundred
    /// MB. It is NOT a ceiling on provider output: Gemini's "4K" tier returns up to ~17–18 MP
    /// (5632×3072 at Auto, measured 2026-10-07, IMG-19). An image above this bound is therefore
    /// DOWNSCALED to fit — WIC hands back the smaller size for both formats and History keeps its full
    /// resolution. A decoder that must decode the whole frame before scaling (WebP, AVIF/HEIF,
    /// interlaced PNG, by assumption) still holds the full-size frame inside WIC for that moment;
    /// <see cref="MaxSourcePixels"/> bounds it.</para>
    /// </summary>
    internal const long MaxClipboardPixels = 16_000_000;

    /// <summary>
    /// Source-size refusal: an image whose header claims more than this is not decoded at all. It
    /// is the normalizer's single-decode bound (100 MP), far above anything a provider returns, and
    /// exists so an odd or hostile payload still fails instead of being scaled.
    /// </summary>
    internal const long MaxSourcePixels = 100_000_000;

    private const int BitmapInfoHeaderSize = 40;

    /// <summary>
    /// Decode <paramref name="imageBytes"/> once. BI_RGB has no alpha contract, so offer PNG
    /// for transparent images. Re-encoding keeps the same size limit and omits source metadata.
    /// </summary>
    internal static async Task<ClipboardDib> ConvertAsync(byte[] imageBytes)
    {
        var (pixels, width, height) = await DecodeAsync(imageBytes);
        var png = HasTransparency(pixels) ? await TryEncodePngAsync(pixels, width, height) : null;
        return new ClipboardDib(BuildDib(pixels, width, height), width, height, png);
    }

    private static bool HasTransparency(byte[] pixels)
    {
        for (var i = 3; i < pixels.Length; i += 4)
            if (pixels[i] != byte.MaxValue) return true;
        return false;
    }

    private static async Task<byte[]?> TryEncodePngAsync(byte[] pixels, int width, int height)
    {
        try
        {
            using var output = new InMemoryRandomAccessStream();
            var encoder = await BitmapEncoder.CreateAsync(BitmapEncoder.PngEncoderId, output);
            encoder.SetPixelData(BitmapPixelFormat.Bgra8, BitmapAlphaMode.Straight,
                (uint)width, (uint)height, 96, 96, pixels);
            await encoder.FlushAsync();

            if (output.Size == 0) throw new InvalidDataException("Empty clipboard PNG");
            var png = new byte[checked((int)output.Size)];
            output.Seek(0);
            using var reader = output.AsStreamForRead();
            await reader.ReadExactlyAsync(png);
            return png;
        }
        catch (Exception ex)
        {
            Log.ForContext(typeof(ClipboardDibConverter)).Warning(
                "Clipboard PNG encoding failed, using DIB ({ErrorType}, HResult=0x{HResult:X8})",
                ex.GetType().Name, ex.HResult);
            return null;
        }
    }

    /// <summary>
    /// Decode into top-down BGRA for both clipboard formats.
    ///
    /// <para><b>Straight alpha, not premultiplied.</b> The GDI+ path this replaces locked
    /// <c>Format32bppArgb</c>, which is straight — and a BI_RGB CF_DIB carries no alpha semantics, so
    /// consumers read the channels as-is. Handing over premultiplied pixels darkens every
    /// semi-transparent edge, which is why <c>ReferenceImageNormalizer</c>'s Premultiplied decode is
    /// NOT the precedent to copy here despite being the nearest WIC code in the repo.</para>
    ///
    /// <para><c>IgnoreExifOrientation</c> for the same reason: GDI+ never applied EXIF rotation, so
    /// respecting it now would silently rotate images that used to paste upright.</para>
    /// </summary>
    private static async Task<(byte[] Pixels, int Width, int Height)> DecodeAsync(byte[] imageBytes)
    {
        // IMG-44: read in place; copying a 254 MiB 8K image into a WinRT stream peaked 820 MiB above it.
        using var input = new MemoryStream(imageBytes, writable: false).AsRandomAccessStream();

        var decoder = await BitmapDecoder.CreateAsync(input);
        var width = checked((int)decoder.PixelWidth);
        var height = checked((int)decoder.PixelHeight);
        if (width <= 0 || height <= 0)
            throw new InvalidOperationException("Image has no pixels");
        if ((long)width * height > MaxSourcePixels)
            throw new InvalidOperationException(
                $"Image dimensions ({width}x{height}) exceed the clipboard processing bound");

        var (outWidth, outHeight) = FitWithinPixels(width, height, MaxClipboardPixels);
        var transform = outWidth == width && outHeight == height
            ? new BitmapTransform()
            : new BitmapTransform
            {
                ScaledWidth = (uint)outWidth,
                ScaledHeight = (uint)outHeight,
                InterpolationMode = BitmapInterpolationMode.Fant,
            };

        using var bitmap = await decoder.GetSoftwareBitmapAsync(
            BitmapPixelFormat.Bgra8,
            BitmapAlphaMode.Straight,
            transform,
            ExifOrientationMode.IgnoreExifOrientation,
            ColorManagementMode.ColorManageToSRgb);

        // The buffer is sized from what WIC actually returned, never from the request: a smaller
        // bitmap would leave part of a request-sized buffer unfilled and paste a torn image.
        if (bitmap.PixelWidth != outWidth || bitmap.PixelHeight != outHeight)
            throw new InvalidOperationException(
                $"Decoder returned {bitmap.PixelWidth}x{bitmap.PixelHeight}, expected {outWidth}x{outHeight}");
        var pixels = new byte[checked(outWidth * outHeight * 4)];
        bitmap.CopyToBuffer(pixels.AsBuffer());

        return (pixels, outWidth, outHeight);
    }

    /// <summary>
    /// The largest size with the same aspect whose pixel count is at most
    /// <paramref name="maxPixels"/>; an image already within it is returned unchanged. Each side is
    /// rounded DOWN (so the product never exceeds the bound) and never below 1.
    /// </summary>
    internal static (int Width, int Height) FitWithinPixels(int width, int height, long maxPixels)
    {
        if ((long)width * height <= maxPixels)
            return (width, height);

        var scale = Math.Sqrt((double)maxPixels / ((double)width * height));
        var w = Math.Max(1, (int)Math.Floor(width * scale));
        var h = Math.Max(1, (int)Math.Floor(height * scale));
        // Rounding, or a side clamped up to 1, can leave the product over the bound: trim the
        // longer side to fit in one step.
        if ((long)w * h > maxPixels)
        {
            if (w >= h) w = Math.Max(1, (int)(maxPixels / h));
            else h = Math.Max(1, (int)(maxPixels / w));
        }
        return (w, h);
    }

    /// <summary>
    /// BITMAPINFOHEADER + bottom-up 32bpp BI_RGB rows — byte-for-byte the layout the GDI+ path
    /// produced, so nothing downstream had to change. Split out so the arithmetic is testable
    /// without a decoder: <c>checked</c> throughout, because a width×height×4 that silently wraps
    /// would produce a short buffer and a torn paste rather than a failure.
    /// </summary>
    internal static byte[] BuildDib(byte[] bgraTopDown, int width, int height)
    {
        var rowSize = checked(width * 4);
        var dib = new byte[checked(BitmapInfoHeaderSize + (rowSize * height))];

        BitConverter.GetBytes(BitmapInfoHeaderSize).CopyTo(dib, 0); // biSize
        BitConverter.GetBytes(width).CopyTo(dib, 4);                // biWidth
        BitConverter.GetBytes(height).CopyTo(dib, 8);               // biHeight (positive = bottom-up)
        BitConverter.GetBytes((short)1).CopyTo(dib, 12);            // biPlanes
        BitConverter.GetBytes((short)32).CopyTo(dib, 14);           // biBitCount
        // biCompression = 0 (BI_RGB); the remaining header fields stay zero.

        for (var y = 0; y < height; y++)
        {
            var src = y * rowSize;
            var dst = BitmapInfoHeaderSize + ((height - 1 - y) * rowSize);
            Array.Copy(bgraTopDown, src, dib, dst, rowSize);
        }

        return dib;
    }
}
