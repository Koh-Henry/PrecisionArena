using System;
using System.Buffers.Binary;
using System.IO;
using System.IO.Compression;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using PrecisionArena.Ranked;
using PrecisionArena.Simulation;

namespace PrecisionArena.Server;

internal sealed record StoredReplay(byte[] Hash, byte[] Gzip)
{
    private static readonly UTF8Encoding Utf8 = new(false, throwOnInvalidBytes: true);

    internal static StoredReplay Pack(RankedRoundRecord record)
    {
        string json = RankedRecordSerializer.Serialize(record);
        if (Utf8.GetByteCount(json) > RankedRecordSerializer.MaxBytes)
        {
            throw new InvalidDataException("Ranked record exceeds the storage limit.");
        }

        byte[] bytes = Utf8.GetBytes(json);
        byte[] hash = SHA256.HashData(bytes);
        using var output = new MemoryStream();
        using (var gzip = new GZipStream(output, CompressionLevel.Optimal, leaveOpen: true))
        {
            gzip.Write(bytes);
        }

        return new StoredReplay(hash, output.ToArray());
    }

    internal RankedRoundRecord Unpack()
    {
        // One gzip member. GZipStream can report EOF on a truncated trailer. Check ISIZE
        // independently and bound the actual output even when that size is forged.
        if (Gzip.Length < 18)
        {
            throw new InvalidDataException("Truncated ranked replay.");
        }

        uint size = BinaryPrimitives.ReadUInt32LittleEndian(Gzip.AsSpan(^4));
        if (size is 0 or > RankedRecordSerializer.MaxBytes)
        {
            throw new InvalidDataException("Invalid ranked replay length.");
        }

        byte[] bytes = new byte[size];
        using var input = new MemoryStream(Gzip, writable: false);
        using var gzip = new GZipStream(input, CompressionMode.Decompress);
        if (gzip.ReadAtLeast(bytes, bytes.Length, throwOnEndOfStream: false) != bytes.Length || gzip.ReadByte() != -1)
        {
            throw new InvalidDataException("Ranked replay length mismatch.");
        }

        if (!SHA256.HashData(bytes).AsSpan().SequenceEqual(Hash))
        {
            throw new InvalidDataException("Ranked replay hash mismatch.");
        }

        try
        {
            string json = Utf8.GetString(bytes);
            var record = RankedRecordSerializer.Deserialize(json);
            if (json != RankedRecordSerializer.Serialize(record)
                || record.Envelope.FormatVersion != RankedEnvelope.CurrentFormatVersion)
            {
                throw new InvalidDataException("Invalid ranked replay format.");
            }

            return record;
        }
        catch (Exception ex) when (ex is JsonException or DecoderFallbackException or InvalidReplayException)
        {
            throw new InvalidDataException("Invalid ranked replay data.");
        }
    }
}
