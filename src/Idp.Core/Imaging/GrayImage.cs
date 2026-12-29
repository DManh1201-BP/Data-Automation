using System.Text;

namespace Idp.Core.Imaging;

/// <summary>8-bit grayscale page image.</summary>
public sealed class GrayImage
{
    public int Width { get; }
    public int Height { get; }
    public byte[] Pixels { get; }

    public GrayImage(int width, int height, byte[]? pixels = null)
    {
        if (width <= 0 || height <= 0) throw new ArgumentException("Image is empty");
        Width = width;
        Height = height;
        Pixels = pixels ?? new byte[width * height];
        if (Pixels.Length != width * height) throw new ArgumentException("Pixel buffer size does not match");
    }

    public byte this[int x, int y]
    {
        get => Pixels[y * Width + x];
        set => Pixels[y * Width + x] = value;
    }

    /// <summary>Binary PGM, which Tesseract reads directly.</summary>
    public byte[] ToPgm()
    {
        var head = Encoding.ASCII.GetBytes($"P5\n{Width} {Height}\n255\n");
        var all = new byte[head.Length + Pixels.Length];
        head.CopyTo(all, 0);
        Pixels.CopyTo(all, head.Length);
        return all;
    }

    public static GrayImage FromPgm(byte[] data)
    {
        var pos = 0;
        string Token()
        {
            while (true)
            {
                while (char.IsWhiteSpace((char)data[pos])) pos++;
                if (data[pos] != '#') break;
                while (data[pos] != '\n') pos++;
            }
            var start = pos;
            while (!char.IsWhiteSpace((char)data[pos])) pos++;
            return Encoding.ASCII.GetString(data, start, pos - start);
        }
        if (Token() != "P5") throw new InvalidDataException("Not a binary PGM image");
        int w = int.Parse(Token()), h = int.Parse(Token()), max = int.Parse(Token());
        if (max != 255) throw new InvalidDataException("Only 8-bit PGM is supported");
        pos++;
        return new GrayImage(w, h, data.AsSpan(pos, w * h).ToArray());
    }

    public byte Percentile(double fraction)
    {
        var hist = new int[256];
        foreach (var p in Pixels) hist[p]++;
        long target = (long)(fraction * Pixels.Length), sum = 0;
        for (var i = 0; i < 256; i++)
        {
            sum += hist[i];
            if (sum > target) return (byte)i;
        }
        return 255;
    }

    /// <summary>Copies a rectangle and surrounds it with a plain border, which Tesseract needs for single cells.</summary>
    public GrayImage? Crop(int x0, int y0, int x1, int y1, int border)
    {
        x0 = Math.Max(0, x0); y0 = Math.Max(0, y0); x1 = Math.Min(Width, x1); y1 = Math.Min(Height, y1);
        if (x1 - x0 < 4 || y1 - y0 < 4) return null;
        var inner = new GrayImage(x1 - x0, y1 - y0);
        for (var y = y0; y < y1; y++) Array.Copy(Pixels, y * Width + x0, inner.Pixels, (y - y0) * inner.Width, inner.Width);
        var res = new GrayImage(inner.Width + 2 * border, inner.Height + 2 * border);
        Array.Fill(res.Pixels, inner.Percentile(0.9));
        for (var y = 0; y < inner.Height; y++)
            Array.Copy(inner.Pixels, y * inner.Width, res.Pixels, (y + border) * res.Width + border, inner.Width);
        return res;
    }

    public GrayImage Scale(double factor)
    {
        int w = Math.Max(1, (int)Math.Round(Width * factor)), h = Math.Max(1, (int)Math.Round(Height * factor));
        var res = new GrayImage(w, h);
        if (factor < 1)
        {
            // Box average keeps thin strokes when shrinking phone photos.
            for (var y = 0; y < h; y++)
            {
                int sy0 = (int)(y / factor), sy1 = Math.Min(Height, Math.Max(sy0 + 1, (int)((y + 1) / factor)));
                for (var x = 0; x < w; x++)
                {
                    int sx0 = (int)(x / factor), sx1 = Math.Min(Width, Math.Max(sx0 + 1, (int)((x + 1) / factor)));
                    long sum = 0;
                    for (var sy = sy0; sy < sy1; sy++)
                        for (var sx = sx0; sx < sx1; sx++) sum += Pixels[sy * Width + sx];
                    res[x, y] = (byte)(sum / Math.Max(1, (sy1 - sy0) * (sx1 - sx0)));
                }
            }
            return res;
        }
        for (var y = 0; y < h; y++)
            for (var x = 0; x < w; x++)
                res[x, y] = Sample((x + 0.5) / factor - 0.5, (y + 0.5) / factor - 0.5, 255);
        return res;
    }

    public byte Sample(double x, double y, byte outside)
    {
        int x0 = (int)Math.Floor(x), y0 = (int)Math.Floor(y);
        if (x0 < -1 || y0 < -1 || x0 >= Width || y0 >= Height) return outside;
        double fx = x - x0, fy = y - y0;
        int x0c = Math.Max(x0, 0), x1c = Math.Min(x0 + 1, Width - 1), y0c = Math.Max(y0, 0), y1c = Math.Min(y0 + 1, Height - 1);
        var top = this[x0c, y0c] * (1 - fx) + this[x1c, y0c] * fx;
        var bottom = this[x0c, y1c] * (1 - fx) + this[x1c, y1c] * fx;
        return (byte)Math.Clamp(top * (1 - fy) + bottom * fy + 0.5, 0, 255);
    }
}

/// <summary>Decodes and encodes compressed images. Implemented with SkiaSharp in the API project.</summary>
public interface IImageCodec
{
    GrayImage Decode(byte[] data);
    byte[] EncodeJpeg(GrayImage image);
    /// <summary>Draws a worksheet so the reviewer can compare it with the extracted data.</summary>
    byte[] DrawGrid(Idp.Core.Grid.GridPicture picture);
}
