using System;
using System.Buffers.Binary;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Diagnostics;
using System.Linq;
using System.Net;
using System.Net.WebSockets;
using System.Reflection;
using System.Security.Cryptography;
using System.Threading;
using System.Threading.Tasks;
using Org.BouncyCastle.Tls;
using PrecisionArena.Protocol;
using PrecisionArena.Ranked.TestSupport;
using PrecisionArena.Server;
using Xunit;

namespace PrecisionArena.Ranked.IntegrationTests;

/// <summary>Rounds over a bound channel. Each test binds, and unless it says otherwise waits until pings arrive on the channel.</summary>
public class ChannelRoundTests
{
    private const ulong Player = 76561198000000001;
    private const ulong OtherPlayer = 76561198000000002;
    private static readonly TimeSpan Timeout = TimeSpan.FromSeconds(5);
    private static readonly TimeSpan OneSecond = TimeSpan.FromSeconds(1);
    private static readonly TimeSpan Quiet = TimeSpan.FromMilliseconds(300);

    [Fact]
    public async Task A_round_started_on_the_channel_runs_there_and_records_channel()
    {
        await using var server = await TestServer.StartAsync();
        await using var game = await ChannelGame.StartAsync(server);

        var round = await ChannelRound.StartAsync(game.Channel);
        await round.NextAsync<TargetSpawnedMessage>();
        var shot = round.AimedShot();
        await game.Channel.SendAsync(shot);
        var decided = await round.NextAsync<ShotDecidedMessage>();
        var ended = await round.StopAsync(RankedStopReasons.Restart);

        Assert.Equal((round.Id, shot.Sequence), (decided.RoundId, decided.Sequence));
        Assert.Equal((round.Id, RankedTerminals.Aborted, "restart"), (ended.RoundId, ended.Terminal, ended.AbortReason));
        await game.AssertNothingOnWssAsync();
        var envelope = Assert.Single(server.Store.Snapshot()).Envelope;
        Assert.Equal((round.Id, RankedTransports.Channel), (envelope.RoundId, envelope.Transport));
        Assert.Empty(StoredRounds.AuditFailures(server.Store));
    }

    [Theory]
    [InlineData("startRound")]
    [InlineData("shot")]
    [InlineData("stopRound")]
    public async Task A_round_message_over_wss_after_the_switch_is_a_protocol_violation(string type)
    {
        await using var server = await TestServer.StartAsync();
        await using var game = await ChannelGame.StartAsync(server);
        var round = await ChannelRound.StartAsync(game.Channel);

        RankedClientMessage message = type switch
        {
            "startRound" => new StartRoundMessage(),
            "shot" => new ShotMessage { RoundId = round.Id, Sequence = 0, TargetId = 0, TargetTick = 0, X = 100_000, Y = 100_000 },
            _ => new StopRoundMessage { RoundId = round.Id, Reason = RankedStopReasons.Restart },
        };
        await game.Wss.SendAsync(message);

        var error = await game.Wss.ReceiveAsync<ServerErrorMessage>(Timeout);
        Assert.Equal(RankedErrorCodes.ProtocolViolation, error.Code);
        Assert.Equal(WebSocketCloseStatus.PolicyViolation, await game.Wss.WaitForCloseAsync(Timeout));
        var record = Assert.Single(server.Store.Snapshot());
        Assert.Equal((round.Id, "protocolViolation"), (record.Envelope.RoundId, record.Envelope.End.AbortReason));
        Assert.Empty(StoredRounds.AuditFailures(server.Store));
    }

    [Fact]
    public async Task A_message_sent_twice_is_handled_once()
    {
        await using var server = await TestServer.StartAsync();
        await using var game = await ChannelGame.StartAsync(server);
        var round = await ChannelRound.StartAsync(game.Channel);
        await round.NextAsync<TargetSpawnedMessage>();

        var shot = round.AimedShot();
        await game.Channel.SendTwiceAsync(shot);
        var received = await round.PumpAsync(OneSecond);

        Assert.Equal(shot.Sequence, Assert.Single(received.OfType<ShotDecidedMessage>()).Sequence);
        await round.StopAsync(RankedStopReasons.Restart);
        var shots = Assert.Single(server.Store.Snapshot()).Envelope.Shots;
        Assert.Equal(shot.Sequence, Assert.Single(shots).Sequence);
        Assert.Empty(StoredRounds.AuditFailures(server.Store));
    }

    [Theory]
    [InlineData(true, "steamInvalid")]
    [InlineData(false, "connectionLost")]
    public async Task Closing_wss_mid_channel_round_preserves_the_server_observed_reason(bool withdrawn, string expectedReason)
    {
        await using var server = await TestServer.StartAsync();
        await using var game = await ChannelGame.StartAsync(server);
        var round = await ChannelRound.StartAsync(game.Channel);
        await round.NextAsync<TargetSpawnedMessage>();

        // Only the server's verifier can establish that Steam withdrew the ticket before the socket closed.
        if (withdrawn)
        {
            server.Verifier.Withdraw(Player, "AuthTicketCanceled");
        }

        await game.Wss.DisposeAsync();

        var record = await StoredRecordAsync(server, Timeout);
        var envelope = record.Envelope;
        Assert.Equal((round.Id, RankedTransports.Channel), (envelope.RoundId, envelope.Transport));
        Assert.Equal((Simulation.RoundState.Aborted, expectedReason), (envelope.End.Terminal, envelope.End.AbortReason));
        Assert.Empty(StoredRounds.AuditFailures(server.Store));
    }

    [Fact]
    public async Task Channel_silence_aborts_the_round_as_connection_lost()
    {
        const int pongTimeoutMs = 1000;
        await using var server = await TestServer.StartAsync(configure: o => o.PongTimeoutMs = pongTimeoutMs);
        await using var game = await ChannelGame.StartAsync(server);
        var round = await ChannelRound.StartAsync(game.Channel);
        await round.NextAsync<TargetSpawnedMessage>();

        game.Channel.Silent = true;

        var record = await StoredRecordAsync(server, TimeSpan.FromMilliseconds(pongTimeoutMs + 1000));
        Assert.Equal((round.Id, "connectionLost"), (record.Envelope.RoundId, record.Envelope.End.AbortReason));
        Assert.Equal(WebSocketCloseStatus.PolicyViolation, await game.Wss.WaitForCloseAsync(Timeout));
        Assert.Empty(StoredRounds.AuditFailures(server.Store));
    }

    [Fact]
    public async Task A_busy_answer_goes_back_on_the_channel()
    {
        await using var server = await TestServer.StartAsync();
        await using var game = await ChannelGame.StartAsync(server);
        var round = await ChannelRound.StartAsync(game.Channel);

        await game.Channel.SendAsync(new StartRoundMessage());
        var error = await round.NextAsync<ServerErrorMessage>();

        // Short, fixed text: it arrives whole, well under the channel's error limit.
        Assert.Equal((RankedErrorCodes.Busy, "a round is already running"), (error.Code, error.Message));
        Assert.True(error.Message.Length < ChannelLimits.MaxChannelErrorMessageLength);
        await round.StopAsync(RankedStopReasons.Menu);
        await game.AssertNothingOnWssAsync();
        Assert.Single(server.Store.Snapshot());
        Assert.Empty(StoredRounds.AuditFailures(server.Store));
    }

    [Fact]
    public async Task A_flooding_switched_peer_is_closed_with_a_protocol_violation()
    {
        await using var server = await TestServer.StartAsync();
        await using var game = await ChannelGame.StartAsync(server);
        var round = await ChannelRound.StartAsync(game.Channel);

        // Well-formed and empty, so only their rate breaks the rules.
        byte[] empty = ChannelFrame.Encode(0, []);
        var burst = Stopwatch.StartNew();
        for (int i = 0; i < 400; i++)
        {
            await game.Channel.SendRawAsync(empty);
        }

        Assert.True(burst.Elapsed < OneSecond, $"sending took {burst.Elapsed}");
        var error = await game.Wss.ReceiveAsync<ServerErrorMessage>(Timeout);
        Assert.Equal(RankedErrorCodes.ProtocolViolation, error.Code);
        Assert.Equal(WebSocketCloseStatus.PolicyViolation, await game.Wss.WaitForCloseAsync(Timeout));
        var record = Assert.Single(server.Store.Snapshot());
        Assert.Equal((round.Id, "protocolViolation"), (record.Envelope.RoundId, record.Envelope.End.AbortReason));
        Assert.Empty(StoredRounds.AuditFailures(server.Store));
    }

    [Fact]
    public async Task A_replayed_hello_at_a_switched_session_leaves_the_round_running()
    {
        await using var server = await TestServer.StartAsync();
        var hellos = new ConcurrentQueue<byte[]>();
        using var relay = new UdpRelay(
            server.ChannelPort,
            datagram =>
            {
                if (IsClientHello(datagram))
                {
                    hellos.Enqueue(datagram);
                }

                return [datagram];
            },
            datagram => [datagram]);
        await using var game = await ChannelGame.StartAsync(server, channelPort: relay.Port);
        var round = await ChannelRound.StartAsync(game.Channel);
        await round.NextAsync<TargetSpawnedMessage>();

        // The game's last hello carries the cookie, which verifies from this endpoint for as long as the server runs: a
        // late copy of it, or one an on-path attacker replays, byte for byte.
        var hello = hellos.Last();
        Assert.True(CookieLength(hello) > 0, "The game's last hello carries no cookie.");
        relay.SendToServer(hello);

        await round.PumpAsync(Quiet);
        var shot = round.AimedShot();
        await game.Channel.SendAsync(shot);
        var decided = await round.NextAsync<ShotDecidedMessage>();
        var ended = await round.StopAsync(RankedStopReasons.Restart);

        Assert.Equal((round.Id, shot.Sequence), (decided.RoundId, decided.Sequence));
        Assert.Equal((round.Id, RankedTerminals.Aborted, "restart"), (ended.RoundId, ended.Terminal, ended.AbortReason));
        await game.AssertNothingOnWssAsync();
        Assert.Equal("restart", Assert.Single(server.Store.Snapshot()).Envelope.End.AbortReason);
        Assert.Empty(StoredRounds.AuditFailures(server.Store));
    }

    [Fact]
    public async Task Forged_records_from_a_players_endpoint_do_not_close_the_channel()
    {
        await using var server = await TestServer.StartAsync();
        using var relay = new UdpRelay(server.ChannelPort);
        await using var game = await ChannelGame.StartAsync(server, channelPort: relay.Port);
        var round = await ChannelRound.StartAsync(game.Channel);
        await round.NextAsync<TargetSpawnedMessage>();

        // Records DTLS can't authenticate, from the game's endpoint, as anyone spoofing its address can send them: more
        // in a second than the game itself may send.
        var burst = Stopwatch.StartNew();
        for (int i = 0; i < 400; i++)
        {
            relay.SendToServer(ForgedRecord(i));
        }

        Assert.True(burst.Elapsed < OneSecond, $"sending took {burst.Elapsed}");
        await round.PumpAsync(Quiet);
        var shot = round.AimedShot();
        await game.Channel.SendAsync(shot);
        var decided = await round.NextAsync<ShotDecidedMessage>();
        var ended = await round.StopAsync(RankedStopReasons.Restart);

        Assert.Equal((round.Id, shot.Sequence), (decided.RoundId, decided.Sequence));
        Assert.Equal((round.Id, RankedTerminals.Aborted, "restart"), (ended.RoundId, ended.Terminal, ended.AbortReason));
        await game.AssertNothingOnWssAsync();
        Assert.Equal("restart", Assert.Single(server.Store.Snapshot()).Envelope.End.AbortReason);
        Assert.Empty(StoredRounds.AuditFailures(server.Store));
    }

    [Fact]
    public async Task A_channel_session_busy_in_dtls_does_not_hold_up_other_players()
    {
        await using var server = await TestServer.StartAsync();
        await using var game = await ChannelGame.StartAsync(server);
        await using var other = await RawRankedClient.ConnectAsync(server.Port);
        await other.SignInAsync(OtherPlayer);
        other.AutoPong = false;

        // The game's pings fall due every interval and go out under its session's lock, which a DTLS receive holds while
        // it spins through a datagram that yields no record. Held here for good, it must not stop the one scheduler
        // ticking the other player, whose pings go out over WSS.
        using (HoldOnlySessionLock(server))
        {
            for (int i = 0; i < 3; i++)
            {
                var ping = await other.ReceiveAsync<PingMessage>(TimeSpan.FromMilliseconds(600));
                await other.SendAsync(new PongMessage { PingId = ping.PingId });
            }
        }

        // The game's flushes were put off while its session was busy, not lost: its channel carries on.
        var round = await ChannelRound.StartAsync(game.Channel);
        var ended = await round.StopAsync(RankedStopReasons.Menu);
        Assert.Equal((round.Id, RankedTerminals.Aborted, "menu"), (ended.RoundId, ended.Terminal, ended.AbortReason));
        await game.AssertNothingOnWssAsync();
    }

    [Fact]
    public async Task A_malformed_frame_after_the_switch_is_a_protocol_violation()
    {
        await using var server = await TestServer.StartAsync();
        await using var game = await ChannelGame.StartAsync(server);
        var round = await ChannelRound.StartAsync(game.Channel);

        await game.Channel.SendRawAsync([9, 0, 0, 0, 0, 0]);

        var error = await game.Wss.ReceiveAsync<ServerErrorMessage>(Timeout);
        Assert.Equal(RankedErrorCodes.ProtocolViolation, error.Code);
        Assert.Equal(WebSocketCloseStatus.PolicyViolation, await game.Wss.WaitForCloseAsync(Timeout));

        // The close's roundEnded still goes out on the channel, ahead of the session's close.
        var ended = await round.NextAsync<RoundEndedMessage>();
        Assert.Equal((round.Id, RankedTerminals.Aborted, "protocolViolation"), (ended.RoundId, ended.Terminal, ended.AbortReason));
        Assert.Equal("protocolViolation", Assert.Single(server.Store.Snapshot()).Envelope.End.AbortReason);
        Assert.Empty(StoredRounds.AuditFailures(server.Store));
    }

    [Fact]
    public async Task A_channel_overflow_loses_the_connection()
    {
        // Unacknowledged messages hold the channel's window, so once the first datagram's worth is outstanding no new
        // ping reaches the game and pongs stop. A pong timeout longer than the wait leaves the overflow as the only way out.
        var wait = TimeSpan.FromSeconds(30);
        await using var server = await TestServer.StartAsync(configure: o => o.PongTimeoutMs = (int)wait.TotalMilliseconds * 2);
        await using var game = await ChannelGame.StartAsync(server);
        var round = await ChannelRound.StartAsync(game.Channel);

        game.Channel.Acknowledge = false;

        Assert.Equal(WebSocketCloseStatus.PolicyViolation, await game.Wss.WaitForCloseAsync(wait));
        // Lost, not failed: no error came before the close.
        await Assert.ThrowsAsync<InvalidOperationException>(() => game.Wss.ReceiveAsync<RankedServerMessage>(Quiet));
        var record = Assert.Single(server.Store.Snapshot());
        Assert.Equal((round.Id, "connectionLost"), (record.Envelope.RoundId, record.Envelope.End.AbortReason));
        Assert.Empty(StoredRounds.AuditFailures(server.Store));
    }

    [Fact]
    public async Task Hello_on_the_channel_is_a_protocol_violation_even_before_the_switch()
    {
        await using var server = await TestServer.StartAsync();
        await using var game = await ChannelGame.StartAsync(server, switchToChannel: false);

        await game.Channel.SendAsync(new HelloMessage
        {
            ProtocolVersion = RankedProtocol.Version,
            BuildId = "raw-ranked-client",
            ProtectionStatus = "none",
            SteamId = Player,
            Ticket = Convert.ToHexStringLower(FakeIdentityVerifier.TicketFor(Player)),
        });

        var error = await game.Wss.ReceiveAsync<ServerErrorMessage>(Timeout);
        Assert.Equal(RankedErrorCodes.ProtocolViolation, error.Code);
        Assert.Equal(WebSocketCloseStatus.PolicyViolation, await game.Wss.WaitForCloseAsync(Timeout));
    }

    [Fact]
    public async Task A_round_message_on_the_channel_before_the_switch_is_a_protocol_violation()
    {
        await using var server = await TestServer.StartAsync();
        await using var game = await ChannelGame.StartAsync(server, switchToChannel: false);

        await game.Channel.SendAsync(new StartRoundMessage());

        var error = await game.Wss.ReceiveAsync<ServerErrorMessage>(Timeout);
        Assert.Equal(RankedErrorCodes.ProtocolViolation, error.Code);
        Assert.Equal(WebSocketCloseStatus.PolicyViolation, await game.Wss.WaitForCloseAsync(Timeout));
        Assert.Empty(server.Store.Snapshot());
    }

    // DTLS 1.2: a record header is 13 bytes and a handshake header 12. A ClientHello's body opens with client_version (2),
    // random (32) and session_id, then the cookie, each of the last two after a one-byte length.
    private const int HelloBodyAt = 13 + 12;
    private const int SessionIdAt = HelloBodyAt + 2 + 32;

    /// <summary>An epoch-0 handshake record carrying a ClientHello.</summary>
    private static bool IsClientHello(byte[] datagram) =>
        datagram.Length > SessionIdAt
        && datagram[0] == ContentType.handshake
        && datagram[3] == 0
        && datagram[4] == 0
        && datagram[13] == HandshakeType.client_hello;

    private static int CookieLength(byte[] hello) => hello[SessionIdAt + 1 + hello[SessionIdAt]];

    /// <summary>
    /// An application-data record in the session's epoch, with a well-formed header but a body no key made, so DTLS can't
    /// authenticate it. Its sequence number is far ahead of the game's, clear of the replay window.
    /// </summary>
    private static byte[] ForgedRecord(int index)
    {
        const int bodyBytes = 48;
        var record = new byte[13 + bodyBytes];
        record[0] = (byte)ContentType.application_data;
        record[1] = 0xFE; // DTLS 1.2
        record[2] = 0xFD;
        record[4] = 1; // epoch 1
        BinaryPrimitives.WriteUInt32BigEndian(record.AsSpan(7), 1_000_000u + (uint)index); // the low bytes of the sequence
        BinaryPrimitives.WriteUInt16BigEndian(record.AsSpan(11), bodyBytes);
        RandomNumberGenerator.Fill(record.AsSpan(13));
        return record;
    }

    /// <summary>
    /// Holds the lock of the server's only channel session on a thread of its own until disposed. The lock is the
    /// session's own, which nothing outside it should ever take, so the test reaches it by reflection.
    /// </summary>
    private static HeldLock HoldOnlySessionLock(TestServer server)
    {
        const BindingFlags Private = BindingFlags.NonPublic | BindingFlags.Instance;
        var sessions = typeof(ChannelListener).GetField("_sessions", Private)?.GetValue(server.ChannelListener)
            as Dictionary<IPEndPoint, ChannelSession> ?? throw new InvalidOperationException("ChannelListener has no _sessions map.");
        var session = Assert.Single(sessions.Values);
        var gate = typeof(ChannelSession).GetField("_gate", Private)?.GetValue(session)
            as Lock ?? throw new InvalidOperationException("ChannelSession has no _gate lock.");
        return new HeldLock(gate);
    }

    private sealed class HeldLock : IDisposable
    {
        private readonly ManualResetEventSlim _release = new();
        private readonly Thread _holder;

        public HeldLock(Lock gate)
        {
            var held = new ManualResetEventSlim();
            _holder = new Thread(() =>
            {
                gate.Enter();
                try
                {
                    held.Set();
                    _release.Wait();
                }
                finally
                {
                    gate.Exit();
                }
            })
            {
                IsBackground = true,
                Name = "Session lock holder",
            };
            _holder.Start();
            Assert.True(held.Wait(Timeout), "The session's lock was never free.");
        }

        public void Dispose()
        {
            _release.Set();
            _holder.Join();
        }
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

    /// <summary>A signed-in game with a bound channel, and the WSS connection it signed in on.</summary>
    private sealed class ChannelGame : IAsyncDisposable
    {
        private ChannelGame(RawRankedClient wss, RawChannelClient channel)
        {
            Wss = wss;
            Channel = channel;
        }

        public RawRankedClient Wss { get; }

        public RawChannelClient Channel { get; }

        /// <summary>
        /// Signs in and binds. With <paramref name="switchToChannel"/> it then waits for a ping on the channel, the sign
        /// of the switch, after which WSS stops answering pings so that any message there shows. Without it the game
        /// never acknowledges anything, so the connection stays on WSS. The channel goes to <paramref name="channelPort"/>
        /// when given, a relay's say, and otherwise to the offered port.
        /// </summary>
        public static async Task<ChannelGame> StartAsync(TestServer server, bool switchToChannel = true, int? channelPort = null)
        {
            var wss = await RawRankedClient.ConnectAsync(server.Port);
            RawChannelClient? channel = null;
            try
            {
                await wss.SignInAsync(Player);
                var offer = await wss.OfferAsync(Timeout);
                channel = await RawChannelClient.ConnectAsync("127.0.0.1", channelPort ?? offer.Port, server.Pin);
                channel.Acknowledge = switchToChannel;
                channel.AutoPong = false;
                await channel.SendAsync(new BindMessage { Token = offer.Token });
                await channel.ReceiveAsync<BoundMessage>(Timeout);
                if (switchToChannel)
                {
                    var ping = await channel.ReceiveAsync<PingMessage>(OneSecond);
                    await channel.SendAsync(new PongMessage { PingId = ping.PingId });

                    // Every WSS ping went out before the switch, at least a ping interval before this one, so none is
                    // still on its way.
                    wss.AutoPong = false;
                }

                channel.AutoPong = true;
                return new ChannelGame(wss, channel);
            }
            catch
            {
                if (channel is not null)
                {
                    await channel.DisposeAsync();
                }

                await wss.DisposeAsync();
                throw;
            }
        }

        /// <summary>WSS is still open and nothing has come over it: no message, and no ping either.</summary>
        public Task AssertNothingOnWssAsync() =>
            Assert.ThrowsAsync<TimeoutException>(() => Wss.ReceiveAsync<RankedServerMessage>(Quiet));

        public async ValueTask DisposeAsync()
        {
            await Channel.DisposeAsync();
            await Wss.DisposeAsync();
        }
    }

    /// <summary>The test's side of one round on the channel. The target spawns and changes it reads feed its target follower.</summary>
    private sealed class ChannelRound
    {
        private readonly RawChannelClient _channel;
        private readonly RawTargetFollower _target = new();
        private int _nextSequence;

        private ChannelRound(RawChannelClient channel, long id)
        {
            _channel = channel;
            Id = id;
        }

        public long Id { get; }

        /// <summary>Sends startRound on the channel and reads roundStarting there.</summary>
        public static async Task<ChannelRound> StartAsync(RawChannelClient channel)
        {
            await channel.SendAsync(new StartRoundMessage());
            var starting = await channel.ReceiveAsync<RoundStartingMessage>(Timeout);
            return new ChannelRound(channel, starting.RoundId);
        }

        /// <summary>A shot at the centre of the shown target on its displayed clock, with the next sequence.</summary>
        public ShotMessage AimedShot()
        {
            var (targetId, tick, x, y) = _target.AimNow(ServerClock.NowUs);
            return new ShotMessage { RoundId = Id, Sequence = _nextSequence++, TargetId = targetId, TargetTick = tick, X = x, Y = y };
        }

        /// <summary>The next <typeparamref name="T"/>; only target spawns, changes and shot decisions may come before it.</summary>
        public async Task<T> NextAsync<T>() where T : RankedServerMessage
        {
            while (true)
            {
                var message = await _channel.ReceiveAsync<RankedServerMessage>(Timeout);
                bool known = Take(message);
                if (message is T wanted)
                {
                    return wanted;
                }

                Assert.True(known, $"expected {typeof(T).Name}, but received {message}");
            }
        }

        /// <summary>Everything that arrives for <paramref name="duration"/>: target spawns, changes and shot decisions only.</summary>
        public async Task<List<RankedServerMessage>> PumpAsync(TimeSpan duration)
        {
            var received = new List<RankedServerMessage>();
            var watch = Stopwatch.StartNew();
            while (duration - watch.Elapsed is { Ticks: > 0 } remaining)
            {
                RankedServerMessage message;
                try
                {
                    message = await _channel.ReceiveAsync<RankedServerMessage>(remaining);
                }
                catch (TimeoutException)
                {
                    break;
                }

                Assert.True(Take(message), $"unexpected {message}");
                received.Add(message);
            }

            return received;
        }

        /// <summary>Sends stopRound on the channel and reads up to its roundEnded.</summary>
        public async Task<RoundEndedMessage> StopAsync(string reason)
        {
            await _channel.SendAsync(new StopRoundMessage { RoundId = Id, Reason = reason });
            return await NextAsync<RoundEndedMessage>();
        }

        private bool Take(RankedServerMessage message)
        {
            switch (message)
            {
                case TargetSpawnedMessage spawned when spawned.RoundId == Id:
                    // Handed over as soon as its datagram is read, so now stands in for its receipt.
                    _target.OnSpawned(spawned, ServerClock.NowUs);
                    return true;
                case TargetChangedMessage changed when changed.RoundId == Id:
                    _target.OnChanged(changed);
                    return true;
                case ShotDecidedMessage decided when decided.RoundId == Id:
                    return true;
                default:
                    return false;
            }
        }
    }
}
