using System;
using System.Buffers.Binary;
using System.Security.Cryptography;
using PrecisionArena.Simulation;

namespace PrecisionArena.Ranked;

/// <summary>
/// Produces ranked targets from a per-round secret key, so clients cannot predict them.
/// Generator v1: d = HMAC-SHA256(roundKey, Label || uint32_le(id)); the first two 64-bit words
/// pick the centre within <see cref="TargetBounds"/> and the third is the motion seed.
/// Each centre span is below 2^19, so the modulo bias is below 2^-45. This bias is accepted.
/// </summary>
public sealed class RankedTargetSource : ITargetSource
{
    public const int GeneratorVersion = 1;
    public const int KeyBytes = 32;

    private const int IdBytes = 4;

    private readonly byte[] _key;
    private readonly (int MinCx, int MaxCx, int MinCy, int MaxCy) _bounds;

    public static ReadOnlySpan<byte> Label => "precision-arena/ranked-target/v1"u8;

    public RankedTargetSource(ReadOnlySpan<byte> roundKey, Ruleset rules)
    {
        if (roundKey.Length != KeyBytes)
        {
            throw new ArgumentException($"The round key must be {KeyBytes} bytes.", nameof(roundKey));
        }

        if (rules.Mode != TargetMode.Chaos)
        {
            throw new ArgumentException("Ranked targets use the Chaos motion ruleset.", nameof(rules));
        }

        _key = roundKey.ToArray();
        _bounds = TargetBounds.For(rules.TargetRadius);
    }

    public TargetSpawn Next(int id, int spawnTick)
    {
        if (id < 0)
        {
            throw new ArgumentOutOfRangeException(nameof(id), id, "Target ids start at zero.");
        }

        Span<byte> message = stackalloc byte[Label.Length + IdBytes];
        Label.CopyTo(message);
        BinaryPrimitives.WriteUInt32LittleEndian(message[Label.Length..], (uint)id);

        byte[] digest = HMACSHA256.HashData(_key, message);
        ulong a = BinaryPrimitives.ReadUInt64LittleEndian(digest.AsSpan(0, 8));
        ulong b = BinaryPrimitives.ReadUInt64LittleEndian(digest.AsSpan(8, 8));
        ulong seed = BinaryPrimitives.ReadUInt64LittleEndian(digest.AsSpan(16, 8));

        var (minCx, maxCx, minCy, maxCy) = _bounds;
        int cx = minCx + (int)(a % (ulong)(maxCx - minCx + 1));
        int cy = minCy + (int)(b % (ulong)(maxCy - minCy + 1));
        return new TargetSpawn(id, spawnTick, cx, cy, Dir: 0, MotionSeed: seed);
    }

    public static byte[] NewRoundKey() => RandomNumberGenerator.GetBytes(KeyBytes);
}
