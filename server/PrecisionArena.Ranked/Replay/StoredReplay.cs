using System;
using System.IO;
using System.IO.Compression;
using System.Security.Cryptography;
using System.Text;

namespace PrecisionArena.Ranked;

/// <summary>A replay as it is stored: the record's JSON gzipped, and the SHA-256 of the JSON before compression.</summary>
public sealed record PackedReplay(byte[] Gzip, byte[] Sha256);

public static class StoredReplay
{
    private const int BufferBytes = 64 * 1024;

    public static PackedReplay Pack(RankedRoundRecord record)
    {
        byte[] json = Encoding.UTF8.GetBytes(RankedRecordSerializer.Serialize(record));
        using var packed = new MemoryStream();
        using (var gzip = new GZipStream(packed, CompressionLevel.Optimal, leaveOpen: true))
        {
            gzip.Write(json);
        }

        return new PackedReplay(packed.ToArray(), SHA256.HashData(json));
    }

    /// <summary>
    /// Throws InvalidDataException on bytes .NET can't decompress, or past RankedRecordSerializer.MaxBytes without
    /// unpacking further. A cut stream or trailing bytes don't throw: StoredRoundAudit's hash check catches lost data.
    /// </summary>
    public static byte[] Unpack(byte[] gzip)
    {
        ArgumentNullException.ThrowIfNull(gzip);
        using var input = new GZipStream(new MemoryStream(gzip), CompressionMode.Decompress);
        using var output = new MemoryStream();
        byte[] buffer = new byte[BufferBytes];
        int read;
        while ((read = input.Read(buffer)) > 0)
        {
            // A few kilobytes of gzip can unpack to gigabytes, so the limit is checked while reading.
            if (output.Length + read > RankedRecordSerializer.MaxBytes)
            {
                throw new InvalidDataException($"ranked record: unpacks past the limit of {RankedRecordSerializer.MaxBytes} bytes");
            }

            output.Write(buffer, 0, read);
        }

        return output.ToArray();
    }
}
