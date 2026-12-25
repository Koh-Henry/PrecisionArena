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
    private const int HeaderBytes = 10;
    private const int TrailerBytes = 8;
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
        // Pack writes a single member with no optional gzip header fields.
        if (Gzip.Length <= HeaderBytes + TrailerBytes || Gzip[3] != 0)
        {
            throw new InvalidDataException("Invalid ranked replay framing.");
        }

        uint size = BinaryPrimitives.ReadUInt32LittleEndian(Gzip.AsSpan(^4));
        if (size is 0 or > RankedRecordSerializer.MaxBytes)
        {
            throw new InvalidDataException("Invalid ranked replay length.");
        }

        byte[] bytes = new byte[size];
        // GZipStream checks the header and CRC but accepts extra members and trailing
        // garbage. Independently require one complete DEFLATE stream up to the trailer.
        using (var payload = new DeflatePayload(Gzip))
        using (var deflate = new DeflateStream(payload, CompressionMode.Decompress))
        {
            ReadPayload(deflate, bytes);
            if (payload.Position != payload.Length)
            {
                throw new InvalidDataException("Trailing ranked replay data.");
            }
        }

        using var input = new MemoryStream(Gzip, writable: false);
        using var gzip = new GZipStream(input, CompressionMode.Decompress);
        ReadPayload(gzip, bytes);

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

    private static void ReadPayload(Stream stream, byte[] bytes)
    {
        if (stream.ReadAtLeast(bytes, bytes.Length, throwOnEndOfStream: false) != bytes.Length || stream.ReadByte() != -1)
        {
            throw new InvalidDataException("Ranked replay length mismatch.");
        }
    }

    // Withhold the last byte from read-ahead. The inflater must request it to reach
    // the end of the final block, and must finish without asking for another byte.
    private sealed class DeflatePayload(byte[] data)
        : MemoryStream(data, HeaderBytes, data.Length - HeaderBytes - TrailerBytes, writable: false)
    {
        public override int Read(byte[] buffer, int offset, int count)
        {
            int remaining = (int)(Length - Position);
            if (remaining == 0 && count > 0)
            {
                throw new InvalidDataException("Truncated ranked replay data.");
            }

            return base.Read(buffer, offset, remaining > 1 ? Math.Min(remaining - 1, count) : count);
        }
    }
}
