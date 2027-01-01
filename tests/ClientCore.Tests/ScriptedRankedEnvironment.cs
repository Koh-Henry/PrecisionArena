using System;
using System.Collections.Concurrent;
using System.Threading;
using System.Threading.Channels;
using System.Threading.Tasks;
using PrecisionArena.Protocol;
using Xunit;

namespace PrecisionArena.ClientCore.Tests;

/// <summary>One real connection per attempt. The tests control only its Steam and network boundaries.</summary>
internal sealed class ScriptedRankedEnvironment : IRankedEnvironment
{
    public const ulong Player = 76561198000000001;
    public static readonly RankedServerEndpoint Endpoint = new("127.0.0.1", 7443, new string('a', 64));
    public static readonly WelcomeMessage Welcome = new()
    {
        SteamId = Player,
        ServerVersion = "v3",
        BoardId = "b",
        Timing = new TimingRulesDto
        {
            Version = 1, RenderMarginTicks = 2, JitterTicks = 2, CapTicks = 18, MaxAgeTicks = 60, PingIntervalMs = 250, PingWindow = 8,
        },
        Best = null,
    };

    private readonly Channel<FakeRankedTransport> _servers = Channel.CreateUnbounded<FakeRankedTransport>();
    private int _live;
    private int _peak;
    private int _disposals;

    public ConcurrentQueue<string> Lifecycle { get; } = new();
    public int PeakIdentities => _peak;
    public int LiveIdentities => _live;
    public int TransportDisposals => _disposals;
    public int ConfigReads { get; private set; }
    public int Transports { get; private set; }
    public RankedServerEndpoint? ConnectedTo { get; private set; }
    public Action? Read { get; init; }
    public Action? Start { get; init; }
    public Action? Cancel { get; init; }
    public Action? Shutdown { get; init; }
    public Exception? ConnectFailure { get; init; }
    public Func<CancellationToken, Task<byte[]>> Ticket { get; init; } = _ => Task.FromResult<byte[]>([1, 2]);
    public Func<CancellationToken, Task<ulong[]>> Friends { get; init; } = _ => Task.FromResult<ulong[]>([]);
    public Func<ulong, CancellationToken, Task<string?>> Name { get; init; } = (_, _) => Task.FromResult<string?>(null);

    public RankedCoordinator CreateCoordinator(ISessionClock? clock = null) =>
        new(this, clock ?? new FakeClock(), static () => "none");

    public RankedConfig ReadConfig()
    {
        ConfigReads++;
        Read?.Invoke();
        return new RankedConfig(Endpoint, "test-build");
    }

    public IRankedIdentity StartIdentity()
    {
        Lifecycle.Enqueue("start");
        Start?.Invoke();
        lock (Lifecycle)
        {
            _peak = Math.Max(_peak, Interlocked.Increment(ref _live));
        }
        return new Identity(this);
    }

    public IRankedTransport CreateTransport(ISessionClock clock)
    {
        Transports++;
        var server = new FakeRankedTransport { ConnectFailure = ConnectFailure };
        return new Transport(this, server);
    }

    public async Task<FakeRankedTransport> NextHelloAsync(string expectedClaim = "none")
    {
        var server = await _servers.Reader.ReadAsync().AsTask().WaitAsync(TimeSpan.FromSeconds(5));
        var hello = Assert.IsType<HelloMessage>(await server.NextSentAsync());
        Assert.Equal((Player, "test-build", expectedClaim), (hello.SteamId, hello.BuildId, hello.ProtectionStatus));
        Assert.Equal(Endpoint, ConnectedTo);
        return server;
    }

    public static async Task PumpUntilAsync(RankedCoordinator app, RankedView view)
    {
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(5));
        while (app.View != view)
        {
            await Task.Delay(1, timeout.Token);
            app.Pump();
        }
    }

    public async Task<FakeRankedTransport> OpenLobbyAsync(RankedCoordinator app, BestEntryDto? best = null)
    {
        app.Open();
        var server = await NextHelloAsync();
        server.Deliver(Welcome with { Best = best });
        await PumpUntilAsync(app, RankedView.Lobby);
        return server;
    }

    public static LeaderboardEntryDto Row(ulong id, int rank) => new()
    {
        SteamId = id, Rank = rank, Score = 1100, Misses = 3, AchievedUtc = "2026-01-02T03:04:05.678Z",
    };

    public static async Task<LeaderboardMessage> AnswerBoardAsync(RankedCoordinator app, FakeRankedTransport server, int? score = null)
    {
        app.Pump();
        var query = Assert.IsType<LeaderboardMessage>(await server.NextSentAsync());
        var own = score is int value ? Row(Player, 1) with { Score = value, Misses = 1 } : null;
        server.Deliver(new LeaderboardPageMessage
        {
            RequestId = query.RequestId, Kind = query.Kind, BoardId = Welcome.BoardId, Page = 0, Last = true,
            Entries = query.Kind == RankedLeaderboardKinds.Top && own is not null ? [own] : [], YourEntry = own,
        });
        app.Pump();
        return query;
    }

    public async Task<FakeRankedTransport> PlayAsync(RankedCoordinator app)
    {
        var server = await OpenLobbyAsync(app);
        await AnswerBoardAsync(app, server, 500);
        Assert.True(app.Play());
        Assert.IsType<StartRoundMessage>(await server.NextSentAsync());
        return server;
    }

    private sealed class Identity(ScriptedRankedEnvironment owner) : IRankedIdentity
    {
        public ulong SteamId => Player;
        public Task<byte[]> GetTicketAsync(CancellationToken token) => owner.Ticket(token);
        public Task<ulong[]> GetImmediateFriendsAsync(CancellationToken token) => owner.Friends(token);
        public Task<string?> GetNameAsync(ulong id, CancellationToken token) => owner.Name(id, token);

        public void CancelTicket()
        {
            owner.Cancel?.Invoke();
            owner.Lifecycle.Enqueue("cancel");
        }

        public void Dispose()
        {
            owner.Shutdown?.Invoke();
            owner.Lifecycle.Enqueue("shutdown");
            Interlocked.Decrement(ref owner._live);
        }
    }

    private sealed class Transport(ScriptedRankedEnvironment owner, FakeRankedTransport server) : IRankedTransport
    {
        public RankedTransportFailure Failure => server.Failure;

        public event Action<RankedServerMessage, long>? Received
        {
            add => server.Received += value;
            remove => server.Received -= value;
        }

        public event Action<string>? Closed
        {
            add => server.Closed += value;
            remove => server.Closed -= value;
        }

        public Task ConnectAsync(RankedServerEndpoint endpoint, CancellationToken token)
        {
            owner.ConnectedTo = endpoint;
            owner._servers.Writer.TryWrite(server);
            return server.ConnectAsync(endpoint, token);
        }

        public Task SendAsync(RankedClientMessage message, CancellationToken token) => server.SendAsync(message, token);

        public void Dispose()
        {
            Interlocked.Increment(ref owner._disposals);
            server.Dispose();
        }
    }
}
