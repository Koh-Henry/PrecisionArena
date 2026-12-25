using System;
using System.Globalization;
using System.IO;
using System.Threading.Tasks;
using Microsoft.Extensions.Logging;
using PrecisionArena.Protocol;
using PrecisionArena.Ranked;

namespace PrecisionArena.Server;

internal sealed partial class PlayerConnection
{
    // Guarded by _gate. A refused assembly may outlive the work that caused its refusal.
    private readonly LeaderboardRequest _leaderboard = new();
    private bool _readingLeaderboard;

    private void OnLeaderboardLocked(LeaderboardMessage part, long arrivalUs)
    {
        QueryDecision query = _leaderboard.Accept(part, arrivalUs, _readingLeaderboard || _holdsRoundPlace);
        switch (query.Status)
        {
            case "partial":
                return;
            case "busy":
                PostLocked(new LeaderboardBusyMessage { RequestId = query.RequestId });
                return;
            case "ready":
                if (!_registry.BoardReads.Wait(0))
                {
                    PostLocked(new LeaderboardBusyMessage { RequestId = query.RequestId });
                    return;
                }

                ulong caller = _steamId!.Value;
                _readingLeaderboard = true;
                // A cancelled Task.Run would skip the worker that returns the permit.
                _ = Task.Run(() => ReadLeaderboard(caller, query));
                return;
            default:
                FailLocked(RankedErrorCodes.ProtocolViolation, "invalid leaderboard request sequence");
                return;
        }
    }

    private void ReadLeaderboard(ulong caller, QueryDecision query)
    {
        // The worker owns both the snapshot and its encoding. A close never waits for it.
        byte[][]? pages = null;
        try
        {
            if (_aborted.IsCancellationRequested)
            {
                return;
            }

            var snapshot = _store.ReadBoard(caller, query.Filter);
            pages = EncodePages(caller, query, snapshot);
        }
        catch (Exception)
        {
            _logger.LogError("Reading the ranked leaderboard failed");
        }
        finally
        {
            _registry.BoardReads.Release();
        }

        lock (_gate)
        {
            _readingLeaderboard = false;
            if (_state != ConnectionState.Ready)
            {
                return;
            }

            if (pages is null)
            {
                FailLocked(RankedErrorCodes.InternalError, "internal error");
                return;
            }

            // Even after a channel switch, all pages use the ordered, bounded WSS outbox.
            foreach (byte[] page in pages)
            {
                if (!_outbox.TryPost(page))
                {
                    break;
                }
            }

            CloseIfOverflowedLocked();
        }
    }

    private static byte[][] EncodePages(ulong caller, QueryDecision query, BoardSnapshot snapshot)
    {
        const int size = RankedProtocol.LeaderboardPageSize;
        int limit = query.Kind == RankedLeaderboardKinds.Top ? RankedProtocol.MaxTopEntries : RankedProtocol.MaxFriendIds;
        if (snapshot.Entries.Length > limit || snapshot.BoardId != RankedBoard.CurrentId
            || (snapshot.YourEntry is { } own && own.SteamId != caller))
        {
            throw new InvalidDataException("Invalid ranked snapshot.");
        }

        var entries = Array.ConvertAll(snapshot.Entries, ToEntry);
        var yourEntry = snapshot.YourEntry is null ? null : ToEntry(snapshot.YourEntry);
        var pages = new byte[Math.Max(1, (entries.Length + size - 1) / size)][];
        for (int i = 0; i < pages.Length; i++)
        {
            int start = i * size;
            var page = new LeaderboardPageMessage
            {
                RequestId = query.RequestId,
                Kind = query.Kind,
                BoardId = snapshot.BoardId,
                Page = i,
                Last = i == pages.Length - 1,
                Entries = entries[start..Math.Min(start + size, entries.Length)],
                YourEntry = yourEntry,
            };
            if (RankedPayloadLimits.Validate(page) is not null)
            {
                throw new InvalidDataException("Invalid ranked page.");
            }

            pages[i] = RankedCodec.Encode(page);
        }

        return pages;
    }

    private static LeaderboardEntryDto ToEntry(BoardRow row) => new()
    {
        SteamId = row.SteamId,
        Rank = row.Rank,
        Score = row.Score,
        Misses = row.Misses,
        AchievedUtc = row.AchievedUtc.UtcDateTime.ToString(RankedProtocol.AchievedUtcFormat, CultureInfo.InvariantCulture),
    };
}
