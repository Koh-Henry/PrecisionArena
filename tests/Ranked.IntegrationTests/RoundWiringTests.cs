using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Linq;
using System.Net.WebSockets;
using System.Threading.Tasks;
using PrecisionArena.Protocol;
using PrecisionArena.Ranked.TestSupport;
using PrecisionArena.Server;
using Xunit;

namespace PrecisionArena.Ranked.IntegrationTests;

public class RoundWiringTests
{
    private const ulong Player = 76561198000000001;
    private static readonly TimeSpan Timeout = TimeSpan.FromSeconds(5);

    [Fact]
    public async Task StartRound_gets_roundStarting_then_target_0_three_seconds_later()
    {
        await using var server = await TestServer.StartAsync();
        await using var client = await SignedInAsync(server);
        await client.SendAsync(new StartRoundMessage());
        var starting = await client.ReceiveAsync<RoundStartingMessage>(Timeout);
        long startingUs = client.LastReceiptUs;
        var spawned = await client.ReceiveAsync<TargetSpawnedMessage>(Timeout);
        long gapUs = client.LastReceiptUs - startingUs;

        Assert.Equal(RankedRound.RulesHash, starting.RulesHash);
        Assert.Equal(3000, starting.CountdownMs);
        Assert.Equal((starting.RoundId, 0, 0, 0), (spawned.RoundId, spawned.TargetId, spawned.RoundTick, spawned.StartTick));
        Assert.InRange(gapUs, 2_900_000, 3_300_000);

        var round = new PlayedRound(client, starting.RoundId);
        await round.StopAsync(RankedStopReasons.Restart);
        Assert.Empty(StoredRounds.AuditFailures(server.Store));
    }

    [Fact]
    public async Task A_shot_at_the_shown_target_hits_and_the_next_target_spawns()
    {
        await using var server = await TestServer.StartAsync();
        await using var client = await SignedInAsync(server);
        var round = await PlayedRound.StartAsync(client);
        await round.PumpAsync(TimeSpan.FromMilliseconds(200));

        var shot = round.AimedShot();
        await client.SendAsync(shot);
        var decided = await round.NextAsync<ShotDecidedMessage>();
        var next = await round.NextAsync<TargetSpawnedMessage>();

        Assert.Equal((shot.Sequence, RankedShotStatuses.Hit, null, 0, 1, 0),
            (decided.Sequence, decided.Status, decided.Reason, decided.TargetId, decided.Hits, decided.Misses));
        Assert.Equal((1, shot.TargetTick + 1), (next.TargetId, next.RoundTick));

        await round.StopAsync(RankedStopReasons.Restart);
        Assert.Empty(StoredRounds.AuditFailures(server.Store));
    }

    [Fact]
    public async Task The_per_round_shot_allowance_starts_over_with_each_round()
    {
        const int allowance = 3;
        await using var server = await TestServer.StartAsync(configure: o => o.MaxShotsPerRound = allowance);
        await using var client = await SignedInAsync(server);

        for (int played = 0; played < 2; played++)
        {
            var round = await PlayedRound.StartAsync(client);
            for (int i = 0; i < allowance; i++)
            {
                await client.SendAsync(round.AimedShot());
                // A shot with no running round isn't counted, so it mustn't pass for part of the allowance.
                Assert.NotEqual(RankedRejectReasons.NotRunning, (await round.NextAsync<ShotDecidedMessage>()).Reason);
            }

            // Every shot above got its decision, so none was rate limited; roundEnded shows the connection is still served.
            await round.StopAsync(RankedStopReasons.Restart);
        }
    }

    [Fact]
    public async Task A_second_startRound_during_a_round_is_refused_with_busy()
    {
        await using var server = await TestServer.StartAsync();
        await using var client = await SignedInAsync(server);
        var round = await PlayedRound.StartAsync(client, waitForTarget: false);
        await client.SendAsync(new StartRoundMessage());

        var error = await client.ReceiveAsync<ServerErrorMessage>(Timeout);
        client.AutoPong = false;
        var ping = await client.ReceiveAsync<PingMessage>(Timeout);
        client.AutoPong = true;
        await client.SendAsync(new PongMessage { PingId = ping.PingId });

        Assert.Equal(RankedErrorCodes.Busy, error.Code);
        await round.StopAsync(RankedStopReasons.Menu);
        Assert.Single(server.Store.Snapshot());
        Assert.Empty(StoredRounds.AuditFailures(server.Store));
    }

    [Fact]
    public async Task A_shot_naming_another_round_is_rejected_wrongRound()
    {
        await using var server = await TestServer.StartAsync();
        await using var client = await SignedInAsync(server);
        var round = await PlayedRound.StartAsync(client);
        await round.PumpAsync(TimeSpan.FromMilliseconds(100));

        var shot = round.AimedShot() with { RoundId = round.Id ^ 1 };
        await client.SendAsync(shot);
        var decided = await round.NextAsync<ShotDecidedMessage>();

        Assert.Equal((shot.Sequence, RankedShotStatuses.Rejected, RankedRejectReasons.WrongRound, 0, 0),
            (decided.Sequence, decided.Status, decided.Reason, decided.Hits, decided.Misses));
        await round.StopAsync(RankedStopReasons.Restart);
        Assert.Empty(StoredRounds.AuditFailures(server.Store));
    }

    [Fact]
    public async Task A_shot_with_no_round_is_rejected_notRunning()
    {
        await using var server = await TestServer.StartAsync();
        await using var client = await SignedInAsync(server);
        await client.SendAsync(new ShotMessage { RoundId = 77, Sequence = 4, TargetId = 2, TargetTick = 30, X = 100_000, Y = 100_000 });

        var decided = await client.ReceiveAsync<ShotDecidedMessage>(Timeout);

        Assert.Equal(new ShotDecidedMessage
            {
                RoundId = 77, Sequence = 4, Status = RankedShotStatuses.Rejected, Reason = RankedRejectReasons.NotRunning,
                TargetId = 2, Hits = 0, Misses = 0,
            },
            decided);
        Assert.Empty(server.Store.Snapshot());
        Assert.Empty(StoredRounds.AuditFailures(server.Store));
    }

    [Fact]
    public async Task Future_late_and_stale_shots_are_rejected_over_the_wire()
    {
        await using var server = await TestServer.StartAsync();
        await using var client = await SignedInAsync(server);
        var round = await PlayedRound.StartAsync(client);
        await round.PumpAsync(TimeSpan.FromMilliseconds(100));

        var future = round.AimedShot();
        future = future with { TargetTick = future.TargetTick + 30 };
        await client.SendAsync(future);
        var futureDecided = await round.NextAsync<ShotDecidedMessage>();

        var stale = round.AimedShot() with { TargetId = 5 };
        await client.SendAsync(stale);
        var staleDecided = await round.NextAsync<ShotDecidedMessage>();

        // The server's clock for the target is at least the time since the spawn arrived here.
        await round.PumpAsync(TimeSpan.FromMicroseconds(round.SpawnReceiptUs + 1_000_000 - ServerClock.NowUs));
        int serverClockAtLeast = RankedTicks.FromMicroseconds(ServerClock.NowUs - round.SpawnReceiptUs);
        var late = round.AimedShot() with { TargetTick = serverClockAtLeast - 70 };
        await client.SendAsync(late);
        var lateDecided = await round.NextAsync<ShotDecidedMessage>();

        Assert.Equal((RankedShotStatuses.Rejected, RankedRejectReasons.Future, 0, 0),
            (futureDecided.Status, futureDecided.Reason, futureDecided.Hits, futureDecided.Misses));
        Assert.Equal((RankedShotStatuses.Rejected, RankedRejectReasons.Stale, 0, 0),
            (staleDecided.Status, staleDecided.Reason, staleDecided.Hits, staleDecided.Misses));
        Assert.Equal((RankedShotStatuses.Rejected, RankedRejectReasons.Late, 0, 0),
            (lateDecided.Status, lateDecided.Reason, lateDecided.Hits, lateDecided.Misses));
        Assert.Equal(new[] { future.Sequence, stale.Sequence, late.Sequence },
            new[] { futureDecided.Sequence, staleDecided.Sequence, lateDecided.Sequence });

        await round.StopAsync(RankedStopReasons.Restart);
        Assert.Empty(StoredRounds.AuditFailures(server.Store));
    }

    [Fact]
    public async Task Stop_aborts_the_round_and_stores_it()
    {
        await using var server = await TestServer.StartAsync();
        await using var client = await SignedInAsync(server);
        var round = await PlayedRound.StartAsync(client);

        var ended = await round.StopAsync(RankedStopReasons.Restart);

        Assert.Equal((round.Id, RankedTerminals.Aborted, "restart"), (ended.RoundId, ended.Terminal, ended.AbortReason));
        var record = Assert.Single(server.Store.Snapshot());
        Assert.Equal((round.Id, "restart"), (record.Envelope.RoundId, record.Envelope.End.AbortReason));
        Assert.Empty(StoredRounds.AuditFailures(server.Store));
    }

    [Fact]
    public async Task A_stopRound_naming_another_round_is_ignored()
    {
        await using var server = await TestServer.StartAsync();
        await using var client = await SignedInAsync(server);
        var round = await PlayedRound.StartAsync(client, waitForTarget: false);
        await client.SendAsync(new StopRoundMessage { RoundId = round.Id ^ 1, Reason = RankedStopReasons.Restart });

        var ended = await round.StopAsync(RankedStopReasons.Menu);

        Assert.Equal("menu", ended.AbortReason);
        Assert.Equal("menu", Assert.Single(server.Store.Snapshot()).Envelope.End.AbortReason);
        Assert.Empty(StoredRounds.AuditFailures(server.Store));
    }

    [Fact]
    public async Task The_stored_round_keeps_the_player_the_claims_and_the_pings_from_before_and_during_it()
    {
        await using var server = await TestServer.StartAsync();
        await using var client = await SignedInAsync(server);
        await Task.Delay(1200);
        var round = await PlayedRound.StartAsync(client, waitForTarget: false);
        await round.PumpAsync(TimeSpan.FromSeconds(1.2));
        await round.StopAsync(RankedStopReasons.Menu);

        var envelope = Assert.Single(server.Store.Snapshot()).Envelope;
        Assert.Equal((Player, new ClientClaims("raw-ranked-client", "none", RankedProtocol.Version)), (envelope.SteamId, envelope.Claims));
        Assert.Equal(RankedTransports.Wss, envelope.Transport);

        // Ping times are kept relative to the round's start.
        int before = envelope.Pings.Count(p => p.SentUs < 0);
        int during = envelope.Pings.Count(p => p.SentUs >= 0);
        Assert.True(before >= 3 && during >= 3, $"{before} pings before the start, {during} during the round");
        Assert.Empty(StoredRounds.AuditFailures(server.Store));
    }

    [Fact]
    public async Task Disconnecting_mid_round_stores_an_aborted_round()
    {
        await using var server = await TestServer.StartAsync();
        await using var client = await SignedInAsync(server);
        var round = await PlayedRound.StartAsync(client);

        await client.DisposeAsync();
        var record = await StoredRecordAsync(server, TimeSpan.FromSeconds(2));

        Assert.Equal((round.Id, "connectionLost"), (record.Envelope.RoundId, record.Envelope.End.AbortReason));
        Assert.Empty(StoredRounds.AuditFailures(server.Store));
    }

    [Fact]
    public async Task A_protocol_violation_mid_round_stores_the_round_as_protocolViolation()
    {
        await using var server = await TestServer.StartAsync();
        await using var client = await SignedInAsync(server);
        var round = await PlayedRound.StartAsync(client);

        await client.SendRawAsync("{");
        var ended = await round.NextAsync<RoundEndedMessage>();
        var error = await client.ReceiveAsync<ServerErrorMessage>(Timeout);

        Assert.Equal((RankedTerminals.Aborted, "protocolViolation"), (ended.Terminal, ended.AbortReason));
        Assert.Equal(RankedErrorCodes.ProtocolViolation, error.Code);
        Assert.Equal(WebSocketCloseStatus.PolicyViolation, await client.WaitForCloseAsync(Timeout));
        var record = Assert.Single(server.Store.Snapshot());
        Assert.Equal("protocolViolation", record.Envelope.End.AbortReason);
        Assert.Empty(StoredRounds.AuditFailures(server.Store));
    }

    [Fact]
    public async Task Stopping_the_server_aborts_rounds_with_serverShutdown()
    {
        var server = await TestServer.StartAsync();
        await using var client = await SignedInAsync(server);
        var round = await PlayedRound.StartAsync(client);

        Task stopping = server.DisposeAsync().AsTask();
        var ended = await round.NextAsync<RoundEndedMessage>();
        var error = await client.ReceiveAsync<ServerErrorMessage>(Timeout);
        var status = await client.WaitForCloseAsync(Timeout);
        await stopping;

        Assert.Equal((RankedTerminals.Aborted, "serverShutdown"), (ended.Terminal, ended.AbortReason));
        Assert.Equal(RankedErrorCodes.ServerShutdown, error.Code);
        Assert.Equal(WebSocketCloseStatus.EndpointUnavailable, status);
        var record = Assert.Single(server.Store.Snapshot());
        Assert.Equal("serverShutdown", record.Envelope.End.AbortReason);
        Assert.Empty(StoredRounds.AuditFailures(server.Store));
    }

    [Fact]
    public async Task Messages_after_the_round_ended_leave_the_stored_round_unchanged()   // Review Focus 3
    {
        await using var server = await TestServer.StartAsync();
        await using var client = await SignedInAsync(server);
        var round = await PlayedRound.StartAsync(client);
        await round.PumpAsync(TimeSpan.FromMilliseconds(100));
        var lateShot = round.AimedShot();
        await round.StopAsync(RankedStopReasons.Restart);
        string before = RankedRecordSerializer.Serialize(Assert.Single(server.Store.Snapshot()));

        client.AutoPong = false;
        var ping = await client.ReceiveAsync<PingMessage>(Timeout);
        client.AutoPong = true;
        await client.SendAsync(lateShot);
        await client.SendAsync(new StopRoundMessage { RoundId = round.Id, Reason = RankedStopReasons.Menu });
        await client.SendAsync(new PongMessage { PingId = ping.PingId });

        // Frames are handled in order, so the answer to this last shot means the three before it were handled too.
        var lastShot = lateShot with { Sequence = lateShot.Sequence + 1 };
        await client.SendAsync(lastShot);
        var decided = await client.ReceiveAsync<ShotDecidedMessage>(Timeout);
        var lastDecided = await client.ReceiveAsync<ShotDecidedMessage>(Timeout);

        Assert.Equal((round.Id, lateShot.Sequence, RankedShotStatuses.Rejected, RankedRejectReasons.NotRunning),
            (decided.RoundId, decided.Sequence, decided.Status, decided.Reason));
        Assert.Equal((lastShot.Sequence, RankedRejectReasons.NotRunning), (lastDecided.Sequence, lastDecided.Reason));
        Assert.Equal(before, RankedRecordSerializer.Serialize(Assert.Single(server.Store.Snapshot())));
        Assert.Empty(StoredRounds.AuditFailures(server.Store));
    }

    [Fact]
    public async Task A_busy_round_still_audits()   // Review Focus 2
    {
        await using var server = await TestServer.StartAsync();
        await using var client = await SignedInAsync(server);
        var round = await PlayedRound.StartAsync(client);

        var sent = new List<int>();
        var watch = Stopwatch.StartNew();
        for (int i = 0; watch.Elapsed < TimeSpan.FromSeconds(5); i++)
        {
            await round.PumpAsync(TimeSpan.FromSeconds((i + 1) / 15.0) - watch.Elapsed);
            var shot = round.AimedShot();
            shot = (i % 3) switch
            {
                0 => shot,
                1 => shot with { TargetId = shot.TargetId + 7 },
                _ => shot with { X = shot.X < PayloadLimits.MaxXExclusive / 2 ? shot.X + 51_200 : shot.X - 51_200 },
            };
            await client.SendAsync(shot);
            sent.Add(shot.Sequence);
        }

        await round.StopAsync(RankedStopReasons.Restart);

        Assert.Equal(sent, round.Decisions.Select(d => d.Sequence));
        Assert.Contains(round.Decisions, d => d.Status == RankedShotStatuses.Hit);
        Assert.Contains(round.Decisions, d => d.Status == RankedShotStatuses.Miss);
        Assert.Contains(round.Decisions, d => d.Reason == RankedRejectReasons.Stale);
        var record = Assert.Single(server.Store.Snapshot());
        Assert.Equal(sent, record.Envelope.Shots.Select(s => s.Sequence));
        Assert.Empty(StoredRounds.AuditFailures(server.Store));
    }

    private static async Task<RawRankedClient> SignedInAsync(TestServer server)
    {
        var client = await RawRankedClient.ConnectAsync(server.Port);
        await client.SignInAsync(Player);
        return client;
    }

    private static async Task<RankedRoundRecord> StoredRecordAsync(TestServer server, TimeSpan timeout)
    {
        var watch = Stopwatch.StartNew();
        while (server.Store.Snapshot().Count == 0 && watch.Elapsed < timeout)
        {
            await Task.Delay(10);
        }

        return Assert.Single(server.Store.Snapshot());
    }

    /// <summary>
    /// The test's side of one round. Every message it reads feeds the target follower, and the shot decisions it reads
    /// are kept in <see cref="Decisions"/>.
    /// </summary>
    private sealed class PlayedRound
    {
        private readonly RawRankedClient _client;
        private int _nextSequence;

        public PlayedRound(RawRankedClient client, long id)
        {
            _client = client;
            Id = id;
        }

        public long Id { get; }

        public RawTargetFollower Target { get; } = new();

        /// <summary>When the latest targetSpawned arrived, on the server clock.</summary>
        public long SpawnReceiptUs { get; private set; }

        public List<ShotDecidedMessage> Decisions { get; } = new();

        /// <summary>Sends startRound and reads roundStarting, then, unless told not to, target 0.</summary>
        public static async Task<PlayedRound> StartAsync(RawRankedClient client, bool waitForTarget = true)
        {
            await client.SendAsync(new StartRoundMessage());
            var starting = await client.ReceiveAsync<RoundStartingMessage>(Timeout);
            var round = new PlayedRound(client, starting.RoundId);
            if (waitForTarget)
            {
                await round.NextAsync<TargetSpawnedMessage>();
            }

            return round;
        }

        /// <summary>A shot at the centre of the shown target on its displayed clock, with the next sequence.</summary>
        public ShotMessage AimedShot()
        {
            var (targetId, tick, x, y) = Target.AimNow(ServerClock.NowUs);
            return new ShotMessage { RoundId = Id, Sequence = _nextSequence++, TargetId = targetId, TargetTick = tick, X = x, Y = y };
        }

        /// <summary>The next <typeparamref name="T"/>; only target spawns, changes and shot decisions may come before it.</summary>
        public async Task<T> NextAsync<T>() where T : RankedServerMessage
        {
            while (true)
            {
                var message = await _client.ReceiveAsync<RankedServerMessage>(Timeout);
                bool known = Take(message);
                if (message is T wanted)
                {
                    return wanted;
                }

                Assert.True(known, $"expected {typeof(T).Name}, but received {message}");
            }
        }

        /// <summary>Reads target spawns, changes and shot decisions for <paramref name="duration"/>.</summary>
        public async Task PumpAsync(TimeSpan duration)
        {
            long untilUs = ServerClock.NowUs + (long)duration.TotalMicroseconds;
            while (true)
            {
                long remainingUs = untilUs - ServerClock.NowUs;
                if (remainingUs <= 0)
                {
                    return;
                }

                RankedServerMessage message;
                try
                {
                    message = await _client.ReceiveAsync<RankedServerMessage>(TimeSpan.FromMicroseconds(remainingUs));
                }
                catch (TimeoutException)
                {
                    return;
                }

                Assert.True(Take(message), $"unexpected {message}");
            }
        }

        /// <summary>Sends stopRound and reads up to its roundEnded.</summary>
        public async Task<RoundEndedMessage> StopAsync(string reason)
        {
            await _client.SendAsync(new StopRoundMessage { RoundId = Id, Reason = reason });
            return await NextAsync<RoundEndedMessage>();
        }

        private bool Take(RankedServerMessage message)
        {
            switch (message)
            {
                case TargetSpawnedMessage spawned when spawned.RoundId == Id:
                    Target.OnSpawned(spawned, _client.LastReceiptUs);
                    SpawnReceiptUs = _client.LastReceiptUs;
                    return true;
                case TargetChangedMessage changed when changed.RoundId == Id:
                    Target.OnChanged(changed);
                    return true;
                case ShotDecidedMessage decided:
                    Decisions.Add(decided);
                    return true;
                default:
                    return false;
            }
        }
    }
}
