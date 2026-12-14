using System.Buffers.Binary;
using System.Text;

namespace BaldursAid.InfinityEngine;

/// <summary>Little-endian accessors and text helpers for the binary game formats.</summary>
internal static class Bytes
{
    public static ushort U16(this byte[] data, int offset) => BinaryPrimitives.ReadUInt16LittleEndian(data.AsSpan(offset, 2));

    public static short I16(this byte[] data, int offset) => BinaryPrimitives.ReadInt16LittleEndian(data.AsSpan(offset, 2));

    public static uint U32(this byte[] data, int offset) => BinaryPrimitives.ReadUInt32LittleEndian(data.AsSpan(offset, 4));

    public static int I32(this byte[] data, int offset) => BinaryPrimitives.ReadInt32LittleEndian(data.AsSpan(offset, 4));

    /// <summary>Resource reference: up to eight characters, NUL-terminated, returned upper-case.</summary>
    public static string ResRef(this byte[] data, int offset)
    {
        if (offset >= data.Length)
        {
            return "";
        }
        var span = data.AsSpan(offset, Math.Min(8, data.Length - offset));
        var end = span.IndexOf((byte)0);
        return Encoding.Latin1.GetString(end >= 0 ? span[..end] : span).ToUpperInvariant();
    }

    public static string[] Lines(string text) => text.Split(["\r\n", "\n", "\r"], StringSplitOptions.None);

    /// <summary>Splits a line of a 2DA or IDS table on any whitespace.</summary>
    public static string[] Words(string line) => line.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries);
}
