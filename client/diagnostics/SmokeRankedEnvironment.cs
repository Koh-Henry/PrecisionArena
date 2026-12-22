using System;
using System.Collections.Concurrent;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using PrecisionArena.ClientCore;
using PrecisionArena.Protocol;
using PrecisionArena.Simulation;

namespace PrecisionArena.Client;

/// <summary>Scripted offline Steam and transport boundaries. Main still owns the real coordinator and connection.</summary>
internal sealed class SmokeRankedEnvironment : IRankedEnvironment
{
    public const ulong Player = 7001;
    public const string Board = "smoke";
    private int _configReads;
    private int _identityStarts;
    private int _connections;
    private int _cancellations;
    private int _liveIdentities;
    private readonly object _identities = new();
    private volatile Server? _server;

    public int ConfigReads => Volatile.Read(ref _configReads);
    public int IdentityStarts => Volatile.Read(ref _identityStarts);
    public int Connections => Volatile.Read(ref _connections);
    public int Cancellations => Volatile.Read(ref _cancellations);
    public int MaxLiveIdentities { get; private set; }
    public bool MissingEndpoint { get; set; }
    public bool MissingLibrary { get; set; }
    public Server? Current => _server;
    public Task Connect { get; set; } = Task.CompletedTask;
    public ulong[]? Friends { get; set; } = [];
    public Func<ulong, Task<string?>> Name { get; set; } = _ => Task.FromResult<string?>(null);

    public RankedConfig ReadConfig()
    {
        Interlocked.Increment(ref _configReads);
        if (MissingEndpoint) throw new InvalidOperationException("private endpoint detail");
        return new RankedConfig(new RankedServerEndpoint("127.0.0.1", 7443, new string('a', 64)), "smoke");
    }

    public IRankedIdentity StartIdentity()
    {
        Interlocked.Increment(ref _identityStarts);
        if (MissingLibrary) throw new RankedEnvironmentException(RankedEnvironmentException.MissingRuntime);
        lock (_identities) MaxLiveIdentities = Math.Max(MaxLiveIdentities, ++_liveIdentities);
        return new Identity(this);
    }

    public IRankedTransport CreateTransport(ISessionClock clock)
    {
        _server = new Server(clock, Connect);
        Interlocked.Increment(ref _connections);
        return _server;
    }

    private sealed class Identity(SmokeRankedEnvironment owner) : IRankedIdentity
    {
        public ulong SteamId => Player;
        public Task<byte[]> GetTicketAsync(CancellationToken token) => Task.FromResult<byte[]>([1]);
        public void CancelTicket() => Interlocked.Increment(ref owner._cancellations);
        public void Dispose()
        {
            lock (owner._identities) owner._liveIdentities--;
        }

        public Task<string?> GetNameAsync(ulong steamId, CancellationToken token) => owner.Name(steamId);
        public Task<ulong[]> GetImmediateFriendsAsync(CancellationToken token) =>
            owner.Friends is { } ids ? Task.FromResult(ids) : Task.FromException<ulong[]>(new InvalidOperationException());
    }

    internal sealed class Server(ISessionClock clock, Task connect) : IRankedTransport
    {
        private readonly ConcurrentQueue<RankedClientMessage> _sent = new();

        public event Action<RankedServerMessage, long>? Received;
        public event Action<string>? Closed;
        public Task ConnectAsync(RankedServerEndpoint endpoint, CancellationToken token) => connect.WaitAsync(token);
        public Task SendAsync(RankedClientMessage message, CancellationToken token)
        {
            _sent.Enqueue(message);
            return Task.CompletedTask;
        }

        public void Dispose() { }
        public bool Hello => _sent.Any(m => m is HelloMessage);
        public LeaderboardMessage? Query => _sent.OfType<LeaderboardMessage>().LastOrDefault(m => m.Last);
        public int Starts => _sent.Count(m => m is StartRoundMessage);
        public StopRoundMessage[] Stops => _sent.OfType<StopRoundMessage>().ToArray();
        public ShotMessage[] Shots => _sent.OfType<ShotMessage>().ToArray();
        public long? LastPong => _sent.OfType<PongMessage>().LastOrDefault()?.PingId;
        public void Drop() => Closed?.Invoke("private transport detail");
        public void Deliver(RankedServerMessage message) => Received?.Invoke(message, clock.NowMicroseconds);
        public void Welcome(BestEntryDto? best = null) => Deliver(new WelcomeMessage
        {
            SteamId = Player, BoardId = Board, Best = best, ServerVersion = "v3",
            Timing = new TimingRulesDto
            {
                Version = 1, RenderMarginTicks = 2, JitterTicks = 2, CapTicks = 18,
                MaxAgeTicks = 60, PingIntervalMs = 250, PingWindow = 8,
            },
        });

        public void Starting(long id, int countdownMs = 3000) => Deliver(new RoundStartingMessage
        {
            RoundId = id, CountdownMs = countdownMs, RulesHash = RulesetHash.Compute(Ruleset.ChaosClickV1),
        });

        public void Spawn(long id, int targetId, int roundTick) => Deliver(new TargetSpawnedMessage
        {
            RoundId = id, TargetId = targetId, RoundTick = roundTick, StartTick = 0,
            State = new ChaosStateDto { X = 1210L << 16, Y = 400L << 16, Vx = 100_000, Vy = 100_000, Dx = 0, Dy = 0 },
        });

        public void Abort(long id, string reason) => Deliver(new RoundEndedMessage
        {
            RoundId = id, Terminal = RankedTerminals.Aborted, AbortReason = reason,
            Score = 0, Hits = 0, Misses = 0, Expired = 0, Rejected = 0, AccuracyBasisPoints = 0,
            MedianAcquisitionTicks = null, MeanAcquisitionTicksX1000 = null, NewBest = false, Rank = null,
        });

        public void Complete(long id, bool newBest = true, int? rank = 3) => Deliver(new RoundEndedMessage
        {
            RoundId = id, Terminal = RankedTerminals.Completed, AbortReason = null,
            Score = newBest ? 7400 : 4200, Hits = newBest ? 74 : 42, Misses = 5, Expired = 0, Rejected = 0,
            AccuracyBasisPoints = newBest ? 9367 : 8936, MedianAcquisitionTicks = 69, MeanAcquisitionTicksX1000 = 73_920,
            NewBest = newBest, Rank = rank,
        });

        public void Reply(LeaderboardEntryDto[] rows, LeaderboardEntryDto? own = null)
        {
            var request = Query ?? throw new InvalidOperationException("Expected a leaderboard request.");
            const int size = RankedProtocol.LeaderboardPageSize;
            for (int first = 0; first == 0 || first < rows.Length; first += size)
            {
                int end = Math.Min(rows.Length, first + size);
                Deliver(new LeaderboardPageMessage
                {
                    RequestId = request.RequestId, Kind = request.Kind, BoardId = Board, Page = first / size,
                    Entries = rows[first..end], Last = end == rows.Length, YourEntry = own,
                });
            }
        }
    }
}
