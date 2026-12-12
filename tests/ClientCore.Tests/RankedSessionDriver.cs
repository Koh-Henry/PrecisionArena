using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using PrecisionArena.Protocol;
using PrecisionArena.Simulation;
using Xunit;

namespace PrecisionArena.ClientCore.Tests;

/// <summary>
/// Drives a <see cref="RankedSessionClient"/> over a signed-in <see cref="RankedConnection"/> on a fake transport, with a
/// fake clock. The server's target is a real <see cref="ChaosMotion"/> of a fixed spawn whose first direction change is
/// at <c>firstChangeTick</c>; every target in a test moves along it from its start tick.
/// </summary>
internal sealed class RankedSessionDriver
{
    public const long RoundId = 77;
    public const long StartingUs = 10_000;

    /// <summary>Where <see cref="WithShownTarget"/> receives its spawn: three seconds after the round started.</summary>
    public const long SpawnUs = 3_010_000;

    /// <summary>The render margin of 2 ticks: ceil(2 × 1e6 / 120).</summary>
    public const long MarginUs = 16_667;

    public static readonly string RulesHash = RulesetHash.Compute(Ruleset.ChaosClickV1);

    private const int ReferenceTicks = 300;
    private const ulong ReferenceSeed = 0x5EED;
    private static readonly Ruleset Rules = Ruleset.ChaosClickV1;

    // 100 units from the left edge, heading left fast, so the target bounces off the wall within its first 20 ticks.
    private static readonly ChaosState SpawnState = new(25_600L << 8, 150_000L << 8, -300_000, 100_000, -200_000, 250_000, 0);

    private static readonly WelcomeMessage Welcome = new()
    {
        SteamId = 76561198000000001,
        ServerVersion = "s",
        BoardId = "b",
        Timing = new TimingRulesDto { Version = 1, RenderMarginTicks = 2, JitterTicks = 2, CapTicks = 18, MaxAgeTicks = 60, PingIntervalMs = 250, PingWindow = 8 },
        Best = null,
    };

    private readonly List<ChaosState> _reference = new();
    private readonly List<int> _bounces = new();
    private long _anchorUs;
    private int _startTick;
    private int _sequence;
    private long _marker;

    private RankedSessionDriver(int firstChangeTick, bool signIn)
    {
        Connection = new RankedConnection(Transport, Clock);
        if (signIn)
        {
            _ = Connection.SignInAsync(new RankedServerEndpoint("127.0.0.1", 4000, "00"), new Identity(), "b1", "none", CancellationToken.None);
            Transport.Deliver(Welcome);
            Assert.Equal(RankedConnectionState.Ready, Connection.State);
        }

        Session = new RankedSessionClient(Connection, Clock);
        Log = new EventLog(Session);

        var motion = new ChaosMotion(Rules, SpawnState with { Timer = firstChangeTick }, ReferenceSeed);
        for (int clock = 0; clock <= ReferenceTicks; clock++)
        {
            if (clock > 0)
            {
                motion.Step();
            }

            _reference.Add(motion.State);
            _bounces.Add(motion.Bounces);
        }
    }

    public FakeClock Clock { get; } = new();

    public FakeRankedTransport Transport { get; } = new();

    public RankedConnection Connection { get; }

    public RankedSessionClient Session { get; }

    public EventLog Log { get; }

    public SessionSnapshot LastSnapshot => Log.LastSnapshot;

    /// <summary>The anchor of the latest spawn delivered.</summary>
    public long AnchorUs => _anchorUs;

    public static SessionStartRequest Request() => new()
    {
        SchemaVersion = ProtocolVersion.Current,
        RulesetId = RulesetCatalog.ChaosClickV1Id,
        InputCategory = "bot",
        CustomRules = null,
    };

    /// <summary>The smallest elapsed time that is <paramref name="ticks"/> ticks: ceil(ticks × 1e6 / 120).</summary>
    public static long ToMicroseconds(int ticks) => ((ticks * 1_000_000L) + 119) / 120;

    /// <summary>A connection that never signed in.</summary>
    public static RankedSessionDriver NotSignedIn() => new(40, signIn: false);

    public static RankedSessionDriver SignedIn(int firstChangeTick = 40) => new(firstChangeTick, signIn: true);

    /// <summary>Signed in, started, and in the countdown of round <see cref="RoundId"/>.</summary>
    public static RankedSessionDriver InRound(int firstChangeTick = 40)
    {
        var d = SignedIn(firstChangeTick);
        d.Session.Start(Request());
        d.PumpAt(0);
        d.Deliver(d.Starting(), StartingUs);
        d.PumpAt(StartingUs);
        Assert.Equal(SessionPhase.Countdown, d.Session.Phase);
        return d;
    }

    /// <summary>Delivers a spawn at <see cref="SpawnUs"/> and pumps at its anchor, so the target shows at its start tick.</summary>
    public RankedSessionDriver WithShownTarget(int targetId, int roundTick = 0, int startTick = 0)
    {
        Deliver(Spawned(targetId, roundTick, startTick), SpawnUs);
        PumpAt(_anchorUs);
        Assert.Equal(targetId, Assert.Single(LastSnapshot.Targets).Id);
        return this;
    }

    public void Deliver(RankedServerMessage message, long atUs)
    {
        if (message is TargetSpawnedMessage spawned)
        {
            _anchorUs = atUs + MarginUs;
            _startTick = spawned.StartTick;
        }

        Transport.Deliver(message, atUs);
    }

    public void PumpAt(long us)
    {
        Clock.NowMicroseconds = us;
        Session.Pump();
    }

    /// <summary>When the latest spawned target's displayed clock first reads <paramref name="clock"/>.</summary>
    public long UsAtClock(int clock) => _anchorUs + ToMicroseconds(clock - _startTick);

    public void PumpAtClock(int clock) => PumpAt(UsAtClock(clock));

    public (int X, int Y) ShownCentre()
    {
        VisibleTargetDto target = Assert.Single(LastSnapshot.Targets);
        return (target.Cx, target.Cy);
    }

    /// <summary>The server's target centre at <paramref name="clock"/>, direction changes included.</summary>
    public (int X, int Y) ReferenceCentre(int clock) => Centre(_reference[clock]);

    /// <summary>Where the target would be at <paramref name="clock"/> if no change had happened since the spawn.</summary>
    public (int X, int Y) UnchangedCentre(int clock)
    {
        var follower = ChaosMotion.Follower(Rules, SpawnState);
        for (int i = 0; i < clock; i++)
        {
            follower.Step();
        }

        return Centre(follower.State);
    }

    public int ReferenceBounces(int clock) => _bounces[clock];

    public RoundStartingMessage Starting() => new() { RoundId = RoundId, CountdownMs = 3000, RulesHash = RulesHash };

    /// <summary>A spawn whose state is the reference state at its start tick.</summary>
    public TargetSpawnedMessage Spawned(int targetId, int roundTick, int startTick) => new()
    {
        RoundId = RoundId,
        TargetId = targetId,
        RoundTick = roundTick,
        StartTick = startTick,
        State = Dto(_reference[startTick]),
    };

    /// <summary>The server's change message for the reference state at <paramref name="tick"/>.</summary>
    public TargetChangedMessage ChangedAt(int tick, int targetId = 0) => new()
    {
        RoundId = RoundId,
        TargetId = targetId,
        TargetTick = tick,
        State = Dto(_reference[tick]),
    };

    public static ShotDecidedMessage Decided(int sequence, string status, int hits, int misses, int targetId = 0, string? reason = null) => new()
    {
        RoundId = RoundId,
        Sequence = sequence,
        Status = status,
        Reason = reason,
        TargetId = targetId,
        Hits = hits,
        Misses = misses,
    };

    public static RoundEndedMessage Ended(string terminal = RankedTerminals.Completed, string? abortReason = null) => new()
    {
        RoundId = RoundId,
        Terminal = terminal,
        AbortReason = abortReason,
        Score = 4300,
        Hits = 43,
        Misses = 7,
        Expired = 1,
        Rejected = 2,
        AccuracyBasisPoints = 8600,
        MedianAcquisitionTicks = 51,
        MeanAcquisitionTicksX1000 = 52_345,
        NewBest = true,
        Rank = 12,
    };

    /// <summary>Submits a click for round <see cref="RoundId"/> and returns its sequence.</summary>
    public int Shoot(long callbackUs, int x, int y, long roundId = RoundId)
    {
        int sequence = ++_sequence;
        Session.SubmitShot(new ShotRequest
        {
            RoundId = roundId,
            Sequence = sequence,
            CallbackTimestampUs = callbackUs,
            X = x,
            Y = y,
            LastSnapshotId = Log.Snapshots.LastOrDefault()?.SnapshotId ?? 0,
        });
        return sequence;
    }

    /// <summary>Clicks the centre the last snapshot shows, now.</summary>
    public int ShootAtShownCentre()
    {
        (int x, int y) = ShownCentre();
        return Shoot(Clock.NowMicroseconds, x, y);
    }

    /// <summary>Everything the session has posted so far except pongs: a marker sent last proves the send loop got that far.</summary>
    public IReadOnlyList<RankedClientMessage> SentSoFar()
    {
        long marker = -++_marker;
        Connection.Post(new PongMessage { PingId = marker });
        if (!SpinWait.SpinUntil(() => Transport.Sent.Any(m => m is PongMessage p && p.PingId == marker), TimeSpan.FromSeconds(5)))
        {
            throw new TimeoutException("the send loop did not reach the marker");
        }

        return Transport.Sent.Where(m => m is not (HelloMessage or PongMessage)).ToList();
    }

    private static (int X, int Y) Centre(ChaosState s) => ((int)(s.XQ8 >> 8), (int)(s.YQ8 >> 8));

    private static ChaosStateDto Dto(ChaosState s) => new() { X = s.XQ8, Y = s.YQ8, Vx = s.VxQ8, Vy = s.VyQ8, Dx = s.DxQ8, Dy = s.DyQ8 };

    private sealed class Identity : ISteamIdentity
    {
        public ulong SteamId => 76561198000000001;

        public Task<byte[]> GetTicketAsync(CancellationToken cancellationToken) => Task.FromResult(new byte[] { 0x0a, 0x0b });

        public void CancelTicket()
        {
        }
    }
}
