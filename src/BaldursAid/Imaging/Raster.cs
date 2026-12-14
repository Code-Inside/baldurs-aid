namespace BaldursAid.Imaging;

/// <summary>An image together with the anchor point (in image pixels) that is placed on the target position.</summary>
internal readonly record struct Sprite(Raster Image, int CenterX, int CenterY)
{
    public Sprite Mirrored() => new(Image.Mirrored(), Image.Width - CenterX, CenterY);

    public Sprite Faded(double factor) => this with { Image = Image.Faded(factor) };

    public Sprite Grayscale() => this with { Image = Image.Grayscale() };
}

/// <summary>
/// A plain 8-bit RGBA image (not premultiplied) with the few operations the scenes need.
/// Compositing uses the same integer arithmetic as Pillow, so the output matches the former Python tooling.
/// </summary>
internal sealed class Raster(int width, int height)
{
    public int Width { get; } = width;

    public int Height { get; } = height;

    /// <summary>Pixels row by row, four bytes each: red, green, blue, alpha.</summary>
    public byte[] Data { get; } = new byte[width * height * 4];

    public static Raster Filled(int width, int height, byte r, byte g, byte b, byte a = 255)
    {
        var image = new Raster(width, height);
        for (var i = 0; i < image.Data.Length; i += 4)
        {
            (image.Data[i], image.Data[i + 1], image.Data[i + 2], image.Data[i + 3]) = (r, g, b, a);
        }
        return image;
    }

    /// <summary>Alpha-composites <paramref name="source"/> over this image with its top-left corner at (x, y).</summary>
    public void Composite(Raster source, int x, int y)
    {
        ForEachOverlap(source, x, y, (s, d) =>
        {
            uint sourceAlpha = source.Data[s + 3];
            if (sourceAlpha == 0)
            {
                return;
            }
            // Same fixed-point formula as Pillow's ImagingAlphaComposite (7 bits of extra precision).
            var blend = Data[d + 3] * (255 - sourceAlpha);
            var alpha255 = sourceAlpha * 255 + blend;
            var sourceWeight = sourceAlpha * 255 * 255 * 128 / alpha255;
            var targetWeight = 255 * 128 - sourceWeight;
            for (var c = 0; c < 3; c++)
            {
                var value = source.Data[s + c] * sourceWeight + Data[d + c] * targetWeight + (0x80 << 7);
                Data[d + c] = (byte)((((value >> 8) + value) >> 8) >> 7);
            }
            var alpha = alpha255 + 0x80;
            Data[d + 3] = (byte)(((alpha >> 8) + alpha) >> 8);
        });
    }

    /// <summary>Copies <paramref name="source"/> into this image, replacing colour and alpha.</summary>
    public void Copy(Raster source, int x, int y)
    {
        ForEachOverlap(source, x, y, (s, d) => source.Data.AsSpan(s, 4).CopyTo(Data.AsSpan(d, 4)));
    }

    /// <summary>Blends <paramref name="source"/> onto this opaque image; the alpha of this image stays as it is.</summary>
    public void Blend(Raster source, int x, int y)
    {
        ForEachOverlap(source, x, y, (s, d) =>
        {
            int alpha = source.Data[s + 3];
            for (var c = 0; c < 3; c++)
            {
                var value = Data[d + c] * (255 - alpha) + source.Data[s + c] * alpha + 128;
                Data[d + c] = (byte)(((value >> 8) + value) >> 8);
            }
        });
    }

    public Raster Mirrored()
    {
        var result = new Raster(Width, Height);
        for (var y = 0; y < Height; y++)
        {
            for (var x = 0; x < Width; x++)
            {
                Data.AsSpan((y * Width + x) * 4, 4).CopyTo(result.Data.AsSpan((y * Width + Width - 1 - x) * 4, 4));
            }
        }
        return result;
    }

    /// <summary>Copy with the alpha channel multiplied by <paramref name="factor"/>.</summary>
    public Raster Faded(double factor)
    {
        var result = Clone();
        for (var i = 3; i < Data.Length; i += 4)
        {
            result.Data[i] = (byte)Math.Clamp((int)(Data[i] * factor), 0, 255);
        }
        return result;
    }

    /// <summary>Copy in shades of gray; alpha is kept.</summary>
    public Raster Grayscale()
    {
        var result = Clone();
        for (var i = 0; i < Data.Length; i += 4)
        {
            result.Data[i] = result.Data[i + 1] = result.Data[i + 2] = Luminance(i);
        }
        return result;
    }

    /// <summary>Colours a grayscale effect: brightness is kept, the hue comes from <paramref name="color"/>.</summary>
    public Raster Tinted((int R, int G, int B) color)
    {
        var top = Math.Max(1, Math.Max(color.R, Math.Max(color.G, color.B)));
        int[] channels = [color.R, color.G, color.B];
        var result = Clone();
        for (var i = 0; i < Data.Length; i += 4)
        {
            var luminance = Luminance(i);
            for (var c = 0; c < 3; c++)
            {
                result.Data[i + c] = (byte)Math.Min(255, (int)(luminance * (0.35 + 0.65 * channels[c] / top)));
            }
        }
        return result;
    }

    /// <summary>Nearest-neighbour scaling, sampling at pixel centres.</summary>
    public Raster Resized(int width, int height)
    {
        var result = new Raster(width, height);
        for (var y = 0; y < height; y++)
        {
            var sourceY = (int)((2L * y + 1) * Height / (2L * height));
            for (var x = 0; x < width; x++)
            {
                var sourceX = (int)((2L * x + 1) * Width / (2L * width));
                Data.AsSpan((sourceY * Width + sourceX) * 4, 4).CopyTo(result.Data.AsSpan((y * width + x) * 4, 4));
            }
        }
        return result;
    }

    /// <summary>
    /// Draws the outline of the ellipse inscribed in the box (x0, y0)-(x1, y1). Pixels are replaced, not blended.
    /// </summary>
    public void DrawEllipse(double x0, double y0, double x1, double y1, (byte R, byte G, byte B, byte A) color, int thickness = 1)
    {
        int left = (int)x0, top = (int)y0, right = (int)x1, bottom = (int)y1;
        double centerX = (left + right) / 2.0, centerY = (top + bottom) / 2.0;
        double radiusX = (right - left) / 2.0 + 0.5, radiusY = (bottom - top) / 2.0 + 0.5;
        double innerX = radiusX - thickness, innerY = radiusY - thickness;

        for (var y = Math.Max(top, 0); y <= Math.Min(bottom, Height - 1); y++)
        {
            var dy = y - centerY;
            var outer = 1 - dy * dy / (radiusY * radiusY);
            if (outer < 0)
            {
                continue;
            }
            var reach = radiusX * Math.Sqrt(outer);
            int from = (int)Math.Ceiling(centerX - reach), to = (int)Math.Floor(centerX + reach);
            var inner = innerX > 0 && innerY > 0 ? 1 - dy * dy / (innerY * innerY) : -1;
            if (inner <= 0)
            {
                Span(y, from, to);
                continue;
            }
            // The row crosses the hole: draw the two pieces left and right of it.
            var hole = innerX * Math.Sqrt(inner);
            Span(y, from, Math.Max(from, (int)Math.Ceiling(centerX - hole) - 1));
            Span(y, Math.Min(to, (int)Math.Floor(centerX + hole) + 1), to);
        }

        void Span(int y, int from, int to)
        {
            for (var x = Math.Max(from, 0); x <= Math.Min(to, Width - 1); x++)
            {
                var i = (y * Width + x) * 4;
                (Data[i], Data[i + 1], Data[i + 2], Data[i + 3]) = color;
            }
        }
    }

    public Raster Clone()
    {
        var result = new Raster(Width, Height);
        Data.CopyTo(result.Data, 0);
        return result;
    }

    /// <summary>ITU-R 601 luma, rounded the way Pillow does it.</summary>
    private byte Luminance(int i) => (byte)((Data[i] * 19595 + Data[i + 1] * 38470 + Data[i + 2] * 7471 + 0x8000) >> 16);

    /// <summary>Calls <paramref name="pixel"/> with the data offsets (source, target) of every pixel both images share.</summary>
    private void ForEachOverlap(Raster source, int x, int y, Action<int, int> pixel)
    {
        int fromX = Math.Max(0, x), toX = Math.Min(Width, x + source.Width);
        int fromY = Math.Max(0, y), toY = Math.Min(Height, y + source.Height);
        for (var row = fromY; row < toY; row++)
        {
            var s = ((row - y) * source.Width + fromX - x) * 4;
            var d = (row * Width + fromX) * 4;
            for (var column = fromX; column < toX; column++, s += 4, d += 4)
            {
                pixel(s, d);
            }
        }
    }
}
