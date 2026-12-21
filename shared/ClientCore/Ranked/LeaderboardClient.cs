using System;
using System.Collections.Generic;
using System.IO;
using PrecisionArena.Protocol;

namespace PrecisionArena.ClientCore;

/// <summary>A complete snapshot, or a recoverable refusal that leaves the displayed board unchanged.</summary>
public sealed record BoardReply(int RequestId, string Kind, bool Busy, LeaderboardEntryDto[] Entries, LeaderboardEntryDto? YourEntry);

/// <summary>Frame-loop owner of the leaderboard inbox for one connection. Only the last page publishes any rows.</summary>
public sealed class LeaderboardClient
{
    private readonly RankedConnection _connection;
    private int _requestId;
    private Query? _pending;

    public LeaderboardClient(RankedConnection connection)
    {
        ArgumentNullException.ThrowIfNull(connection);
        connection.ClaimLobbyInbox();
        _connection = connection;
    }

    public bool Pending => _pending is not null;

    /// <summary>Null requests Top. Even an empty Friends filter is a real query for the caller's current best.</summary>
    public int Begin(ulong[]? friends)
    {
        if (Pending || _connection.State != RankedConnectionState.Ready || _connection.Welcome is not { } welcome)
            throw new InvalidOperationException("A leaderboard request needs a ready connection with no query pending.");
        if (friends is { Length: > RankedProtocol.MaxFriendIds })
            throw new ArgumentOutOfRangeException(nameof(friends));

        // Snapshot the whole filter before posting either part. The send loop runs asynchronously.
        ulong[] ids = friends is null ? [] : [.. friends];
        if (Array.IndexOf(ids, 0UL) >= 0)
            throw new ArgumentException("A friend ID must be positive.", nameof(friends));

        // While idle, only replies to settled requests may have arrived. Check before advancing the ID.
        DrainLobby();
        const int size = RankedProtocol.MaxFriendIdsPerPart;
        _pending = new Query(checked(++_requestId), welcome, friends is null ? null : new HashSet<ulong>(ids));
        var first = new LeaderboardMessage
        {
            RequestId = _requestId,
            Kind = _pending.Kind,
            Part = 0,
            Last = ids.Length <= size,
            FriendIds = ids.Length <= size ? ids : ids[..size],
        };
        _connection.Post(first);
        if (!first.Last)
            _connection.Post(first with { Part = 1, Last = true, FriendIds = ids[size..] });
        return _requestId;
    }

    /// <summary>Returns null while incomplete. An inconsistent reply requires the coordinator to disconnect.</summary>
    public BoardReply? Pump()
    {
        if (_connection.State == RankedConnectionState.Closed)
        {
            _pending = null;
            return null;
        }

        try
        {
            return DrainLobby();
        }
        catch (InvalidDataException)
        {
            // A later frame must never complete a rejected snapshot while the coordinator tears down.
            _pending = null;
            throw;
        }
    }

    private BoardReply? DrainLobby()
    {
        while (_connection.TryDequeueLobby(out var message))
        {
            int id = message switch
            {
                LeaderboardPageMessage page => page.RequestId,
                LeaderboardBusyMessage busy => busy.RequestId,
                _ => throw new InvalidDataException("Unexpected lobby message."),
            };
            if (id <= 0 || id > _requestId)
                throw new InvalidDataException("Unrequested leaderboard reply.");
            if (id < _requestId || _pending is null)
                continue;

            if (_pending.Accept(message) is { } reply)
            {
                _pending = null;
                return reply;
            }
        }
        return null;
    }

    private sealed class Query(int id, WelcomeMessage welcome, HashSet<ulong>? friends)
    {
        private readonly List<LeaderboardEntryDto> _entries = [];
        private readonly HashSet<ulong> _seen = [];
        private LeaderboardEntryDto? _own;
        private int _nextPage;

        public string Kind => friends is null ? RankedLeaderboardKinds.Top : RankedLeaderboardKinds.Friends;

        public BoardReply? Accept(RankedServerMessage message)
        {
            if (message is LeaderboardBusyMessage)
            {
                if (_nextPage != 0)
                    throw new InvalidDataException("Leaderboard refused after sending rows.");
                return new BoardReply(id, Kind, true, [], null);
            }

            var page = (LeaderboardPageMessage)message;
            // The protocol owns page sizes and aggregate limits. This query owns consistency across pages.
            if (RankedPayloadLimits.Validate(page) is not null || page.Kind != Kind
                || page.BoardId != welcome.BoardId || page.Page != _nextPage)
                throw new InvalidDataException("Invalid leaderboard page.");
            if ((page.YourEntry is { } own && own.SteamId != welcome.SteamId)
                || (_nextPage != 0 && _own != page.YourEntry))
                throw new InvalidDataException("Inconsistent personal entry.");

            _own = page.YourEntry;
            _nextPage++;
            foreach (var entry in page.Entries)
            {
                if (!_seen.Add(entry.SteamId) || (friends is not null && !friends.Contains(entry.SteamId)))
                    throw new InvalidDataException("Unexpected leaderboard player.");
                bool wrongRank = friends is null
                    ? entry.Rank != _entries.Count + 1
                    : _entries.Count > 0 && entry.Rank <= _entries[^1].Rank;
                if (wrongRank)
                    throw new InvalidDataException("Invalid leaderboard rank order.");
                if ((entry.SteamId == welcome.SteamId || entry.Rank == _own?.Rank) && entry != _own)
                    throw new InvalidDataException("Conflicting personal entry.");
                _entries.Add(entry);
            }

            if (!page.Last)
            {
                if (_entries.Count == friends?.Count)
                    throw new InvalidDataException("Leaderboard exceeds the friend filter.");
                return null;
            }

            if (friends is null && _own?.Rank > RankedProtocol.MaxTopEntries && _entries.Count != RankedProtocol.MaxTopEntries)
                throw new InvalidDataException("Incomplete Top leaderboard.");
            if (_own is not null && (friends?.Contains(welcome.SteamId) ?? _own.Rank <= RankedProtocol.MaxTopEntries)
                && !_seen.Contains(welcome.SteamId))
                throw new InvalidDataException("Missing personal entry.");
            return new BoardReply(id, Kind, false, _entries.ToArray(), _own);
        }
    }
}
