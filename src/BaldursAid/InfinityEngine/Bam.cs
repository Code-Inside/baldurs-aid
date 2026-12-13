using System.IO.Compression;
using System.Text;
using BaldursAid.Imaging;

namespace BaldursAid.InfinityEngine;

/// <summary>A palette entry in the byte order of the file.</summary>
internal readonly record struct Bgra(byte B, byte G, byte R, byte A);

/// <summary>One frame of a BAM: palette indices plus the anchor point the engine draws it at.</summary>
internal sealed record BamFrame(int Width, int Height, int CenterX, int CenterY, byte[] Pixels);

/// <summary>BAM V1 animation (also the compressed BAMC variant): palette, frames and cycles of frame indices.</summary>
internal sealed class Bam
{
    public Bgra[] Palette { get; } = new Bgra[256];

    /// <summary>Palette index that is not drawn: the first pure green entry, otherwise index 0.</summary>
    public int Transparent { get; }

    public List<BamFrame> Frames { get; } = [];

    public List<int[]> Cycles { get; } = [];

    public Bam(byte[] data)
    {
        if (Signature(data) == "BAMCV1  ")
        {
            using var packed = new ZLibStream(new MemoryStream(data, 12, data.Length - 12), CompressionMode.Decompress);
            using var unpacked = new MemoryStream();
            packed.CopyTo(unpacked);
            data = unpacked.ToArray();
        }
        if (Signature(data) != "BAM V1  ")
        {
            throw new InvalidDataException($"Not a BAM V1 file: '{Signature(data)}'");
        }

        int frameCount = data.U16(8), cycleCount = data[10];
        var rleColor = data[11];
        int frameTable = (int)data.U32(12), paletteOffset = (int)data.U32(16), lookupTable = (int)data.U32(20);

        for (var i = 0; i < 256; i++)
        {
            var o = paletteOffset + 4 * i;
            Palette[i] = new Bgra(data[o], data[o + 1], data[o + 2], data[o + 3]);
        }
        Transparent = Math.Max(0, Array.FindIndex(Palette, c => c is { R: 0, G: 255, B: 0 }));

        for (var i = 0; i < frameCount; i++)
        {
            var entry = frameTable + 12 * i;
            int width = data.U16(entry), height = data.U16(entry + 2);
            var offset = data.U32(entry + 8);
            var uncompressed = (offset & 0x80000000) != 0;
            Frames.Add(new BamFrame(width, height, data.I16(entry + 4), data.I16(entry + 6),
                ReadPixels(data, (int)(offset & 0x7FFFFFFF), width * height, uncompressed, rleColor)));
        }

        var cycleTable = frameTable + 12 * frameCount;
        for (var i = 0; i < cycleCount; i++)
        {
            int count = data.U16(cycleTable + 4 * i), start = data.U16(cycleTable + 4 * i + 2);
            Cycles.Add(Enumerable.Range(0, count)
                .Select(k => (int)data.U16(lookupTable + 2 * (start + k)))
                .Where(frame => frame != 0xFFFF)
                .ToArray());
        }
    }

    /// <summary>
    /// A frame as an RGBA image. With <paramref name="blended"/> the brightness becomes the alpha value,
    /// which is how the additive spell effects of the game look on a dark background.
    /// </summary>
    public Sprite Rgba(int frameIndex, bool blended = false)
    {
        var frame = Frames[frameIndex];
        if (frame.Width == 0 || frame.Height == 0)
        {
            return new Sprite(new Raster(1, 1), 0, 0);
        }
        var colors = new uint[256];
        for (var i = 0; i < 256; i++)
        {
            var c = Palette[i];
            var alpha = blended ? Math.Max(c.R, Math.Max(c.G, c.B)) : c.A == 0 ? (byte)255 : c.A;
            colors[i] = i == Transparent ? 0u : (uint)(c.R | c.G << 8 | c.B << 16 | alpha << 24);
        }
        var image = new Raster(frame.Width, frame.Height);
        var target = System.Runtime.InteropServices.MemoryMarshal.Cast<byte, uint>(image.Data.AsSpan());
        for (var i = 0; i < frame.Pixels.Length; i++)
        {
            target[i] = colors[frame.Pixels[i]];
        }
        return new Sprite(image, frame.CenterX, frame.CenterY);
    }

    private byte[] ReadPixels(byte[] data, int offset, int count, bool uncompressed, byte rleColor)
    {
        var pixels = new byte[count];
        var written = 0;
        if (uncompressed)
        {
            written = Math.Clamp(data.Length - offset, 0, count);
            Array.Copy(data, offset, pixels, 0, written);
        }
        else
        {
            // Run-length encoding: the RLE colour is followed by the number of extra repetitions.
            var p = offset;
            while (written < count && p < data.Length)
            {
                var c = data[p++];
                if (c == rleColor && p < data.Length)
                {
                    var run = Math.Min(data[p++] + 1, count - written);
                    pixels.AsSpan(written, run).Fill(c);
                    written += run;
                }
                else
                {
                    pixels[written++] = c;
                }
            }
        }
        pixels.AsSpan(written).Fill((byte)Transparent);
        return pixels;
    }

    private static string Signature(byte[] data) => Encoding.ASCII.GetString(data, 0, Math.Min(8, data.Length));
}
