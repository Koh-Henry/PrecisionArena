using System;
using System.Buffers.Binary;
using System.IO;

namespace PrecisionArena.ClientCore;

/// <summary>Limits for a player-supplied cursor image. The PNG check reads only the header, so it runs before any decoder sees the bytes.</summary>
public static class CustomCursorImageRules
{
    public const long MaxBytes = 1_048_576;
    public const int MinSide = 16;
    public const int MaxSide = 512;

    private static ReadOnlySpan<byte> Signature => new byte[] { 0x89, 0x50, 0x4E, 0x47, 0x0D, 0x0A, 0x1A, 0x0A };

    private static ReadOnlySpan<byte> Ihdr => "IHDR"u8;

    public static string? CheckLength(long bytes) => bytes > MaxBytes ? "The image is larger than 1 MiB." : null;

    /// <summary>Checks the size before allocating and the PNG header before decoding. Reads from a seekable file at its start.</summary>
    public static string? ReadForDecode(Stream source, out byte[] bytes)
    {
        ArgumentNullException.ThrowIfNull(source);
        bytes = Array.Empty<byte>();
        long length = source.Length;
        if (CheckLength(length) is { } tooLarge)
        {
            return tooLarge;
        }

        // Read only the checked length, even if the file grows while open.
        var data = new byte[length];
        source.ReadExactly(data);
        if (source.ReadByte() != -1)
        {
            return "The image changed while it was being read.";
        }

        if (CheckPng(data) is { } invalid)
        {
            return invalid;
        }

        bytes = data;
        return null;
    }

    /// <summary>Reads the signature and the IHDR width and height (bytes 0 to 23). False when they are not a PNG start.</summary>
    public static bool TryReadPngSize(ReadOnlySpan<byte> data, out int width, out int height)
    {
        width = 0;
        height = 0;
        if (data.Length < 24
            || !data[..8].SequenceEqual(Signature)
            || BinaryPrimitives.ReadUInt32BigEndian(data[8..12]) != 13
            || !data[12..16].SequenceEqual(Ihdr))
        {
            return false;
        }

        uint w = BinaryPrimitives.ReadUInt32BigEndian(data[16..20]);
        uint h = BinaryPrimitives.ReadUInt32BigEndian(data[20..24]);
        width = w > int.MaxValue ? int.MaxValue : (int)w;
        height = h > int.MaxValue ? int.MaxValue : (int)h;
        return true;
    }

    public static string? CheckPng(ReadOnlySpan<byte> data)
    {
        if (!TryReadPngSize(data, out int width, out int height))
        {
            return "The file is not a PNG image.";
        }

        return width is < MinSide or > MaxSide || height is < MinSide or > MaxSide
            ? "The image must be 16 to 512 pixels on each side."
            : null;
    }
}
