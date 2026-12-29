using System.Runtime.InteropServices;
using Idp.Core.Grid;
using Idp.Core.Imaging;
using SkiaSharp;

namespace Idp.Imaging;

/// <summary>Reads PNG and JPEG files into grayscale and writes page previews.</summary>
public sealed class SkiaImageCodec : IImageCodec
{
    private const long MaxPixels = 60_000_000;

    public GrayImage Decode(byte[] data)
    {
        using var stream = SKData.CreateCopy(data);
        using var codec = SKCodec.Create(stream) ?? throw new InvalidDataException("Không đọc được file ảnh.");
        // The size is checked before any memory is allocated for the pixels.
        if ((long)codec.Info.Width * codec.Info.Height > MaxPixels) throw new InvalidDataException("Ảnh quá lớn (tối đa 60 megapixel).");
        var info = new SKImageInfo(codec.Info.Width, codec.Info.Height, SKColorType.Rgba8888, SKAlphaType.Unpremul);
        using var bitmap = new SKBitmap(info);
        var result = codec.GetPixels(info, bitmap.GetPixels());
        if (result is not (SKCodecResult.Success or SKCodecResult.IncompleteInput)) throw new InvalidDataException("File ảnh bị hỏng.");

        var span = bitmap.GetPixelSpan();
        var gray = new GrayImage(info.Width, info.Height);
        for (var y = 0; y < info.Height; y++)
            for (var x = 0; x < info.Width; x++)
            {
                var i = y * bitmap.RowBytes + x * 4;
                var lum = (span[i] * 299 + span[i + 1] * 587 + span[i + 2] * 114) / 1000;
                gray[x, y] = (byte)((lum * span[i + 3] + 255 * (255 - span[i + 3])) / 255);
            }
        return Orient(gray, codec.EncodedOrigin);
    }

    public byte[] EncodeJpeg(GrayImage image)
    {
        using var bitmap = new SKBitmap(new SKImageInfo(image.Width, image.Height, SKColorType.Gray8, SKAlphaType.Opaque));
        for (var y = 0; y < image.Height; y++)
            Marshal.Copy(image.Pixels, y * image.Width, bitmap.GetPixels() + y * bitmap.RowBytes, image.Width);
        using var picture = SKImage.FromBitmap(bitmap);
        using var data = picture.Encode(SKEncodedImageFormat.Jpeg, 82);
        return data.ToArray();
    }

    public byte[] DrawGrid(GridPicture picture)
    {
        // Text stays sharp when the reviewer zooms in, but very large sheets must still fit in memory.
        var scale = Math.Min(2f, (float)Math.Sqrt(24_000_000.0 / ((double)picture.Width * picture.Height)));
        using var bitmap = new SKBitmap(new SKImageInfo((int)(picture.Width * scale), (int)(picture.Height * scale), SKColorType.Rgba8888, SKAlphaType.Opaque));
        using var canvas = new SKCanvas(bitmap);
        canvas.Clear(SKColors.White);
        canvas.Scale(scale);
        using var border = new SKPaint { Color = new SKColor(0xC4, 0xD0, 0xDA), Style = SKPaintStyle.Stroke, StrokeWidth = 1 };
        using var ink = new SKPaint { Color = SKColors.Black, IsAntialias = true };
        using var normal = new SKFont(SKTypeface.Default, 15);
        foreach (var cell in picture.Cells)
        {
            var box = new SKRect(cell.X, cell.Y, cell.X + cell.W, cell.Y + cell.H);
            canvas.DrawRect(box, border);
            canvas.Save();
            canvas.ClipRect(new SKRect(box.Left + 5, box.Top, box.Right - 5, box.Bottom));
            using var other = FontFor(cell.Text, normal);
            var font = other ?? normal;
            var width = font.MeasureText(cell.Text);
            var x = cell.Right && width < cell.W - 14 ? box.Right - 7 - width : box.Left + 7;
            canvas.DrawText(cell.Text, x, box.Top + 20, font, ink);
            canvas.Restore();
        }
        canvas.Flush();
        using var image = SKImage.FromBitmap(bitmap);
        using var data = image.Encode(SKEncodedImageFormat.Jpeg, 85);
        return data.ToArray();
    }

    /// <summary>Another font when the default one lacks a character, for example in Chinese item names.</summary>
    private static SKFont? FontFor(string text, SKFont font)
    {
        foreach (var rune in text.EnumerateRunes())
        {
            if (rune.Value < 0x250 || font.ContainsGlyph(rune.Value)) continue;
            var typeface = SKFontManager.Default.MatchCharacter(rune.Value);
            return typeface is null ? null : new SKFont(typeface, font.Size);
        }
        return null;
    }

    /// <summary>Phone cameras store photos sideways and put the rotation in EXIF.</summary>
    private static GrayImage Orient(GrayImage g, SKEncodedOrigin origin)
    {
        int w = g.Width, h = g.Height;
        GrayImage Map(int width, int height, Func<int, int, byte> source)
        {
            var r = new GrayImage(width, height);
            for (var y = 0; y < height; y++) for (var x = 0; x < width; x++) r[x, y] = source(x, y);
            return r;
        }
        return origin switch
        {
            SKEncodedOrigin.BottomRight => Map(w, h, (x, y) => g[w - 1 - x, h - 1 - y]),
            SKEncodedOrigin.RightTop => Map(h, w, (x, y) => g[y, h - 1 - x]),
            SKEncodedOrigin.LeftBottom => Map(h, w, (x, y) => g[w - 1 - y, x]),
            _ => g
        };
    }
}
