using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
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

    private const string MalformedQuery = """
        {"type":"leaderboard","privateSentinel":1,"requestId":1,"kind":"top","part":0,"last":true,"friendIds":[]}
        """;

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Malformed_leaderboard_fields_never_reach_the_error_or_disconnect_log(bool onChannel)
    {
        using var logs = new CapturingLoggerProvider();
        await using var server = await TestServer.StartAsync(logs: logs);
        await using var client = await RawRankedClient.ConnectAsync(server.Port);
        await client.SignInAsync(Player);
        await using var channel = onChannel ? await RawChannelClient.ConnectAsync("127.0.0.1", server.ChannelPort, server.Pin) : null;
        if (channel is null)
        {
            await client.SendRawAsync(MalformedQuery);
        }
        else
        {
            channel.AutoPong = false;
            await channel.SendAsync(new BindMessage { Token = (await client.OfferAsync(Timeout)).Token });
            await channel.ReceiveAsync<BoundMessage>(Timeout);
            await channel.SendRawAsync(ChannelFrame.Encode(1, [new(1, Encoding.UTF8.GetBytes(MalformedQuery))]));
        }

        var error = await client.ReceiveAsync<ServerErrorMessage>(Timeout);
        Assert.Equal(RankedErrorCodes.ProtocolViolation, error.Code);
        await client.WaitForCloseAsync(Timeout);
        await WaitForAsync(() => logs.Lines.Any(l => l.Contains("disconnected:", StringComparison.Ordinal)));
        Assert.DoesNotContain("privateSentinel", error.Message, StringComparison.Ordinal);
        Assert.DoesNotContain(logs.Lines, line => line.Contains("privateSentinel", StringComparison.Ordinal));
    }

    [Fact]
    public async Task Malformed_first_channel_message_never_reaches_the_refusal_log()
    {
        using var logs = new CapturingLoggerProvider();
        await using var server = await TestServer.StartAsync(logs: logs);
        await using var channel = await RawChannelClient.ConnectAsync("127.0.0.1", server.ChannelPort, server.Pin);
        await channel.SendRawAsync(ChannelFrame.Encode(0, [new(0, Encoding.UTF8.GetBytes(MalformedQuery))]));
        await WaitForAsync(() => logs.Lines.Any(l => l.Contains("was refused:", StringComparison.Ordinal)));
        Assert.DoesNotContain(logs.Lines, line => line.Contains("privateSentinel", StringComparison.Ordinal));
    }

    [Fact]
    public async Task No_log_line_holds_a_ticket_or_a_round_key()
    {
        var logs = new CapturingLoggerProvider();
        await using var server = await TestServer.StartAsync(configure: o => o.StatsIntervalMs = 200, logs: logs);

        // One round over WSS, one over the channel: the channel has log lines of its own.
        // The first connection's token is never redeemed and the second's is, so both lifetimes are covered.
        var tokens = new List<(ulong Player, string Token)>();
        await using (var wss = await RawRankedClient.ConnectAsync(server.Port))
        {
            await wss.SignInAsync(Player);
            tokens.Add((Player, (await wss.OfferAsync(Timeout)).Token));
            await PlayWssRoundAsync(wss);
        }

        await using (var wss = await RawRankedClient.ConnectAsync(server.Port))
        {
            await wss.SignInAsync(OtherPlayer);
            var offer = await wss.OfferAsync(Timeout);
            tokens.Add((OtherPlayer, offer.Token));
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
        byte[] privateKey = server.Certificate.GetECDsaPrivateKey()!.ExportPkcs8PrivateKey();
        var secrets = new List<(string Name, string Text)>
        {
            ("the private key in base64", Convert.ToBase64String(privateKey)),
            ("the private key in hex", Convert.ToHexStringLower(privateKey)),
            ("the private key in upper hex", Convert.ToHexString(privateKey)),
        };
        foreach (var (player, token) in tokens)
        {
            secrets.Add(($"channel token {player} as sent", token));
            secrets.Add(($"channel token {player} in upper hex", token.ToUpperInvariant()));
            secrets.Add(($"channel token {player} in base64", Convert.ToBase64String(Convert.FromHexString(token))));
        }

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
    public async Task Startup_refuses_invalid_storage_and_configuration_without_logging_the_values()
    {
        var directory = Directory.CreateTempSubdirectory();
        try
        {
            string path = Path.Combine(directory.FullName, "private-ranked.sqlite");
            await AssertStartupFailureAsync(directory, "", "DatabasePath");
            await AssertStartupFailureAsync(directory, "private-relative.sqlite", "DatabasePath");
            await AssertStartupFailureAsync(directory, path, "configuration", port: "private-malformed-port");
            using (new RankedDatabase(path).AcquireMaintenance())
            {
                await AssertStartupFailureAsync(directory, path, "DatabasePath");
                Assert.False(File.Exists(path));
            }

            string corrupt = Path.Combine(directory.FullName, "private-corrupt.sqlite");
            File.WriteAllText(corrupt, "private-invalid-storage");
            await AssertStartupFailureAsync(directory, corrupt, "DatabasePath");
            Assert.Equal("private-invalid-storage", File.ReadAllText(corrupt));

            // Once the lease is available, startup initializes the file before it tries to load the PFX.
            await AssertStartupFailureAsync(directory, path, "CertificatePath");
            using var lease = new RankedDatabase(path).AcquireMaintenance();
            Assert.Equal(0, AdminCommand.Run(["stats"], path, TextWriter.Null, TextWriter.Null));
        }
        finally
        {
            directory.Delete(recursive: true);
        }
    }

    [Theory]
    [InlineData("saveFailed")]
    [InlineData("saveUnconfirmed")]
    public async Task Save_errors_report_the_round_and_category_without_private_details(string code)
    {
        using var logs = new CapturingLoggerProvider();
        var store = new FailedSave(code);
        await using var server = await TestServer.StartAsync(logs: logs, roundStore: store);
        await using var client = await RawRankedClient.ConnectAsync(server.Port);
        await client.SignInAsync(Player);
        await client.SendAsync(new StartRoundMessage());
        long roundId = (await client.ReceiveAsync<RoundStartingMessage>(Timeout)).RoundId;
        await client.SendAsync(new StopRoundMessage { RoundId = roundId, Reason = RankedStopReasons.Restart });
        var error = await client.ReceiveAsync<ServerErrorMessage>(Timeout);
        Assert.Equal(code, error.Code);
        await client.WaitForCloseAsync(Timeout);

        Assert.Contains(logs.Lines, line => line.Contains($"round {roundId} failed with {code}", StringComparison.Ordinal));
        string output = string.Join(Environment.NewLine, logs.Lines) + error.Message;
        Assert.DoesNotContain("Exception", output);
        Assert.DoesNotContain("private-parameter", output);
        Assert.DoesNotContain(store.Failure.Message, output);
        Assert.False(output.Contains(store.RoundKey, StringComparison.OrdinalIgnoreCase), "a failure exposed the round key");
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

    // Exercise the actual entry point. A missing test certificate prevents even a regressed startup reaching Steam.
    private static async Task AssertStartupFailureAsync(DirectoryInfo directory, string path, string category, string port = "0")
    {
        var start = new ProcessStartInfo("dotnet")
        {
            WorkingDirectory = directory.FullName,
            UseShellExecute = false,
            CreateNoWindow = true,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
        };
        start.ArgumentList.Add(typeof(RankedServerOptions).Assembly.Location);
        foreach (string key in start.Environment.Keys.ToArray())
        {
            if (key.StartsWith("Ranked", StringComparison.OrdinalIgnoreCase))
            {
                start.Environment.Remove(key);
            }
        }

        start.Environment["Ranked__DatabasePath"] = path;
        start.Environment["Ranked__CertificatePath"] = Path.Combine(directory.FullName, "private-missing.pfx");
        start.Environment["Ranked__Port"] = port;
        using var process = Process.Start(start)!;
        var output = process.StandardOutput.ReadToEndAsync();
        var error = process.StandardError.ReadToEndAsync();
        try
        {
            await process.WaitForExitAsync().WaitAsync(Timeout);
            Assert.Equal(1, process.ExitCode);
            Assert.Empty(await output);
            string diagnostic = await error;
            Assert.Contains(category, diagnostic);
            Assert.DoesNotContain("private-", diagnostic);
            Assert.DoesNotContain("Exception", diagnostic);
            Assert.DoesNotContain("Steam", diagnostic);
        }
        finally
        {
            if (!process.HasExited)
            {
                process.Kill(entireProcessTree: true);
            }
        }
    }

    private sealed class FailedSave(string code) : IRoundStore
    {
        public string RoundKey { get; private set; } = "";
        public Exception Failure { get; } = code == RankedErrorCodes.SaveUnconfirmed
            ? new SaveUnconfirmedException() : new IOException("write error $build=private-parameter");

        public Admission? CheckIn(ulong steamId, DateTimeOffset now, Func<bool> canAdmit) => canAdmit() ? new(false, null) : null;
        public BoardSnapshot ReadBoard(ulong caller, ulong[]? friendIds) => throw new NotSupportedException();
        public void Probe() => throw new IOException();

        public SaveReceipt Save(RankedRoundRecord record, DateTimeOffset finishedUtc)
        {
            RoundKey = record.Envelope.RoundKey;
            throw Failure;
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
