using System;
using System.Collections.Generic;
using System.Linq;
using System.Security.Cryptography.X509Certificates;
using System.Text;
using System.Threading.Tasks;
using PrecisionArena.Protocol;
using PrecisionArena.Ranked.TestSupport;
using PrecisionArena.Server;
using Xunit;

namespace PrecisionArena.Ranked.IntegrationTests;

/// <summary>What the server logs, at every level of every category, and what it must never log.</summary>
public class LogHygieneTests
{
    private const ulong Player = 76561198000000001;
    private const ulong OtherPlayer = 76561198000000002;
    private static readonly TimeSpan Timeout = TimeSpan.FromSeconds(10);
    private static readonly TimeSpan OneSecond = TimeSpan.FromSeconds(1);

    [Fact]
    public async Task No_log_line_holds_a_ticket_or_a_round_key()
    {
        var logs = new CapturingLoggerProvider();
        await using var server = await TestServer.StartAsync(configure: o => o.StatsIntervalMs = 200, logs: logs);

        // One round over WSS, one over the channel: the channel has log lines of its own.
        await using (var wss = await RawRankedClient.ConnectAsync(server.Port))
        {
            await wss.SignInAsync(Player);
            await PlayWssRoundAsync(wss);
            await wss.SendAsync(new LeaderboardMessage { RequestId = 1, Kind = RankedLeaderboardKinds.Top, Offset = 0, FriendIds = [] });
            Assert.Null((await wss.ReceiveAsync<LeaderboardPageMessage>(Timeout)).Refused);
        }

        await using (var wss = await RawRankedClient.ConnectAsync(server.Port))
        {
            await wss.SignInAsync(OtherPlayer);
            var offer = await wss.OfferAsync(Timeout);
            await using var channel = await RawChannelClient.ConnectAsync("127.0.0.1", offer.Port, server.Pin);
            channel.AutoPong = false;
            await channel.SendAsync(new BindMessage { Token = offer.Token });
            await channel.ReceiveAsync<BoundMessage>(Timeout);
            var ping = await channel.ReceiveAsync<PingMessage>(OneSecond);
            await channel.SendAsync(new PongMessage { PingId = ping.PingId });
            wss.AutoPong = false;
            channel.AutoPong = true;
            await channel.SendAsync(new StartRoundMessage());
            long roundId = (await channel.ReceiveAsync<RoundStartingMessage>(Timeout)).RoundId;
            await channel.SendAsync(new StopRoundMessage { RoundId = roundId, Reason = RankedStopReasons.Restart });
            while (await channel.ReceiveAsync<RankedServerMessage>(Timeout) is not RoundEndedMessage)
            {
            }
        }

        await Task.Delay(500);

        IReadOnlyList<string> lines = logs.Lines;
        Assert.Contains(lines, l => l.Contains("signed in", StringComparison.Ordinal));
        Assert.Contains(lines, l => l.Contains("bound a round channel", StringComparison.Ordinal));
        var records = server.Store.Snapshot();
        Assert.Equal(2, records.Count);
        var secrets = new List<(string Name, string Text)>
        {
            ("the private key", Convert.ToBase64String(server.Certificate.GetECDsaPrivateKey()!.ExportPkcs8PrivateKey())),
        };
        foreach (ulong player in new[] { Player, OtherPlayer })
        {
            byte[] ticket = FakeIdentityVerifier.TicketFor(player);
            secrets.Add(($"ticket {player} in hex", Convert.ToHexStringLower(ticket)));
            secrets.Add(($"ticket {player} in upper hex", Convert.ToHexString(ticket)));
            secrets.Add(($"ticket {player} as text", Encoding.UTF8.GetString(ticket)));
            secrets.Add(($"ticket {player} in base64", Convert.ToBase64String(ticket)));
        }

        foreach (var record in records)
        {
            string stored = record.Envelope.RoundKey;
            byte[] key = Convert.FromHexString(stored);
            secrets.Add(("a round key as stored", stored));
            secrets.Add(("a round key in upper hex", Convert.ToHexString(key)));
            secrets.Add(("a round key in base64", Convert.ToBase64String(key)));
        }

        foreach (var (name, text) in secrets)
        {
            Assert.False(lines.Any(l => l.Contains(text, StringComparison.Ordinal)), $"a log line holds {name}");
        }
    }

    [Fact]
    public async Task The_stats_line_is_logged_each_interval()
    {
        var logs = new CapturingLoggerProvider();
        await using var server = await TestServer.StartAsync(configure: o => o.StatsIntervalMs = 200, logs: logs);

        await WaitForAsync(() => logs.Lines.Count(l => l.Contains("Stats: ", StringComparison.Ordinal)) >= 2);

        string[] stats = [.. logs.Lines.Where(l => l.Contains("Stats: ", StringComparison.Ordinal))];
        Assert.True(stats.Length >= 2, $"expected two stats lines within {Timeout}, got {stats.Length}");
        Assert.Contains("0 connections, 0 refused, 0 sign-in failures, 0 rounds started, 0 completed, 0 aborted, 0 late rejections", stats[0], StringComparison.Ordinal);
    }

    private static async Task PlayWssRoundAsync(RawRankedClient client)
    {
        await client.SendAsync(new StartRoundMessage());
        long roundId = (await client.ReceiveAsync<RoundStartingMessage>(Timeout)).RoundId;
        await client.SendAsync(new StopRoundMessage { RoundId = roundId, Reason = RankedStopReasons.Restart });
        while (await client.ReceiveAsync<RankedServerMessage>(Timeout) is not RoundEndedMessage)
        {
        }
    }

    private static async Task WaitForAsync(Func<bool> condition)
    {
        using var cancel = new System.Threading.CancellationTokenSource(Timeout);
        while (!condition() && !cancel.IsCancellationRequested)
        {
            await Task.Delay(20);
        }

        Assert.True(condition(), $"the condition did not hold within {Timeout}");
    }
}
