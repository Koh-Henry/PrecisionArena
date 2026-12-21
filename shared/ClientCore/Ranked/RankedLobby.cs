using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using PrecisionArena.Protocol;
using static PrecisionArena.Protocol.RankedLeaderboardKinds;

namespace PrecisionArena.ClientCore;

/// <summary>One signed-in attempt. Only the coordinator's frame pump publishes rows, names and ping.</summary>
public sealed class RankedLobby
{
    private const long TimeoutUs = 5_000_000;
    private const int MaxPendingNames = 8;
    private readonly RankedConnection _connection;
    private readonly LeaderboardClient _board;
    private readonly ISteamSocial _social;
    private readonly ISessionClock _clock;
    private readonly Dictionary<string, Snapshot> _cache = [];
    private readonly Dictionary<ulong, string> _labels = [];
    private readonly List<(ulong Id, Task<string?> Name)> _names = [];
    private Snapshot _snapshot;
    private CancellationTokenSource? _selection;
    private CancellationToken _querySelection;
    private Task<ulong[]?>? _friends;
    private string _queryNote = "";
    private long _startedUs;
    private int _nextName;

    internal RankedLobby(RankedConnection connection, ISteamSocial social, ISessionClock clock)
    {
        _connection = connection;
        _board = new LeaderboardClient(connection);
        _social = social;
        _clock = clock;
        var welcome = connection.Welcome!;
        SteamId = welcome.SteamId;
        _snapshot = new Snapshot([], welcome.Best, "");
        Select(Top);
    }

    public string Kind { get; private set; } = Top;
    public bool Loading { get; private set; }
    public bool CanPlay => _selection is not null && !Loading && _connection.State == RankedConnectionState.Ready;
    public BestEntryDto? Best => _snapshot.Best;
    public LeaderboardEntryDto[] Entries => _snapshot.Entries;
    public string Status { get; private set; } = "";
    public string FriendNote => _snapshot.FriendNote;
    public ulong SteamId { get; }
    public int? PingMs { get; private set; }
    public string Name(ulong id) => _labels.TryGetValue(id, out string? label) ? label : PlayerLabels.For(id, null);

    internal void Select(string kind)
    {
        if (kind is not (Top or Friends)) throw new ArgumentOutOfRangeException(nameof(kind));

        ResetSelection();
        Kind = kind;
        Loading = true;
        Status = kind == Top ? "Loading Top 100…" : "Loading Friends…";
        _snapshot = _cache.TryGetValue(kind, out var cached) ? cached : new Snapshot([], Best, "");
        _labels.Clear();
    }

    internal void Close()
    {
        if (_selection is not { } selection) return;

        _selection = null;
        Loading = false;
        _friends = null;
        _names.Clear();
        _ = CancelAsync(selection);
    }

    private void ResetSelection()
    {
        Close();
        _selection = new CancellationTokenSource();
        _nextName = -1;
    }

    internal RankedNotice? Pump(out bool changed)
    {
        changed = false;
        var reply = _board.Pump();
        if (_connection.State != RankedConnectionState.Ready) return null;

        int? ping = _connection.HasRttSample ? _connection.LastRttMs : null;
        changed = PingMs != ping;
        PingMs = ping;
        if (_selection is null) return null;

        // A wire request must settle even after a switch. Its token identifies the exact selection,
        // including a refresh or a switch back to the same kind while the old query was outstanding.
        var token = _selection.Token;
        if (reply is not null && _querySelection == token)
        {
            Apply(reply);
            changed = true;
        }

        if (_board.Pending)
        {
            if (_clock.NowMicroseconds - _startedUs >= TimeoutUs)
                return new RankedNotice("Leaderboard timed out.", "Reconnect to refresh the leaderboard.", true);
        }
        else if (Loading)
        {
            TryBegin(token);
            changed |= !Loading;
        }

        changed |= PumpNames(_selection.Token);
        return null;
    }

    private void TryBegin(CancellationToken token)
    {
        ulong[]? filter = null;
        _queryNote = "";
        if (Kind == Friends)
        {
            if (_friends is null)
            {
                _startedUs = _clock.NowMicroseconds;
                _friends = LookupAsync(() => _social.GetImmediateFriendsAsync(token));
            }
            if (!_friends.IsCompleted)
            {
                if (_clock.NowMicroseconds - _startedUs < TimeoutUs) return;

                // Steam can stall before a request reaches the wire. Retire its work, keep the connection.
                ResetSelection();
                FriendsUnavailable();
                return;
            }

            var ids = _friends.GetAwaiter().GetResult();
            _friends = null;
            if (ids is null || ids.Contains(0UL))
            {
                FriendsUnavailable();
                return;
            }

            var others = ids.Where(id => id != SteamId).Distinct().Order().ToArray();
            filter = others.Take(RankedProtocol.MaxFriendIds).ToArray();
            if (others.Length > filter.Length)
                _queryNote = $"Showing {filter.Length} of {others.Length} friends";
        }

        _board.Begin(filter);
        _startedUs = _clock.NowMicroseconds;
        _querySelection = token;
    }

    private void FriendsUnavailable()
    {
        Loading = false;
        Status = "Steam friends unavailable";
        _snapshot = new Snapshot([], Best, "");
    }

    private void Apply(BoardReply reply)
    {
        Loading = false;
        if (reply.Busy)
        {
            Status = "Leaderboard busy. Try Refresh.";
            return;
        }

        var best = reply.YourEntry is { } own
            ? new BestEntryDto { Score = own.Score, Misses = own.Misses, Rank = own.Rank }
            : null;
        _cache[Kind] = _snapshot = new Snapshot(reply.Entries, best, _queryNote);
        Status = (Kind, Entries.Length) switch
        {
            (Top, 0) => "No ranked rounds yet",
            (Friends, 0) => "No friends have ranked yet",
            (Top, 1) => "1 player ranked",
            (Top, int n) => $"{n} players ranked",
            (Friends, 1) => "1 friend ranked · Global ranks",
            (_, int n) => $"{n} friends ranked · Global ranks",
        };
    }

    private bool PumpNames(CancellationToken token)
    {
        // The local persona is available before the first page. Look up rows only on a settled view.
        while (_names.Count < MaxPendingNames && _nextName < (Loading ? 0 : Entries.Length))
        {
            int row = _nextName++;
            ulong id = row < 0 ? SteamId : Entries[row].SteamId;
            if (row >= 0 && id == SteamId) continue;
            _names.Add((id, LookupAsync(() => _social.GetNameAsync(id, token))));
        }

        bool changed = false;
        for (int i = _names.Count - 1; i >= 0; i--)
        {
            var (id, name) = _names[i];
            if (!name.IsCompleted) continue;

            _names.RemoveAt(i);
            string label = PlayerLabels.For(id, name.GetAwaiter().GetResult());
            changed |= Name(id) != label;
            _labels[id] = label;
        }
        return changed;
    }

    // Even discarded work observes its failure. No continuation writes to the live view.
    private static async Task<T?> LookupAsync<T>(Func<Task<T>> request) where T : class?
    {
        try
        {
            return await request().ConfigureAwait(false);
        }
        catch (Exception)
        {
            return null;
        }
    }

    private static async Task CancelAsync(CancellationTokenSource selection)
    {
        using (selection)
        {
            try
            {
                await selection.CancelAsync().ConfigureAwait(false);
            }
            catch (AggregateException)
            {
                // Retired social callbacks cannot affect another selection.
            }
        }
    }

    private sealed record Snapshot(LeaderboardEntryDto[] Entries, BestEntryDto? Best, string FriendNote);
}
