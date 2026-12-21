using System;
using PrecisionArena.Protocol;

namespace PrecisionArena.Server;

public sealed record Admission(bool Blocked, BestEntryDto? Best);

public sealed record SaveReceipt(bool NewBest, int? Rank);

public sealed record BoardRow(int Rank, ulong SteamId, int Score, int Misses, DateTimeOffset AchievedUtc);

public sealed record BoardSnapshot(string BoardId, BoardRow[] Entries, BoardRow? YourEntry);
