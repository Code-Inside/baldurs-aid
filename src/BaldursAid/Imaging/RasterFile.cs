using System.Runtime.InteropServices;
using SkiaSharp;

namespace BaldursAid.Imaging;

/// <summary>Reads and writes image files. This is the only place that touches SkiaSharp.</summary>
internal static class RasterFile
{
    public static void SavePng(this Raster image, string path) =>
        Save(image, path, pixels => pixels.Encode(SKEncodedImageFormat.Png, 100));

    public static void SaveLosslessWebp(this Raster image, string path) =>
        Save(image, path, pixels => pixels.Encode(new SKWebpEncoderOptions(SKWebpEncoderCompression.Lossless, 75)));

    public static Raster Load(string path)
    {
        using var codec = SKCodec.Create(path) ?? throw new InvalidDataException($"Cannot read image {path}");
        var image = new Raster(codec.Info.Width, codec.Info.Height);
        var pinned = GCHandle.Alloc(image.Data, GCHandleType.Pinned);
        try
        {
            var result = codec.GetPixels(Info(image), pinned.AddrOfPinnedObject());
            return result == SKCodecResult.Success ? image : throw new InvalidDataException($"Cannot decode image {path}: {result}");
        }
        finally
        {
            pinned.Free();
        }
    }

    private static void Save(Raster image, string path, Func<SKPixmap, SKData?> encode)
    {
        var pinned = GCHandle.Alloc(image.Data, GCHandleType.Pinned);
        try
        {
            using var pixels = new SKPixmap(Info(image), pinned.AddrOfPinnedObject(), image.Width * 4);
            using var data = encode(pixels) ?? throw new InvalidOperationException($"Cannot encode image {path}");
            File.WriteAllBytes(path, data.ToArray());
        }
        finally
        {
            pinned.Free();
        }
    }

    private static SKImageInfo Info(Raster image) => new(image.Width, image.Height, SKColorType.Rgba8888, SKAlphaType.Unpremul);
}
