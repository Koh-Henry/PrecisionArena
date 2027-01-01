using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using PrecisionArena.Ranked;
using PrecisionArena.Ranked.TestSupport;

namespace PrecisionArena.Ranked.NetworkGate;

// Inside the namespace: PrecisionArena.RankedBot (the namespace) would otherwise hide the RankedBot class from a file-level using.
using PrecisionArena.RankedBot;

/// <summary>
/// Plays full ranked rounds with bots against an in-process server and scores them against one network profile. The
/// shell script shapes the loopback interface with netem first; <c>--netem</c> prints the profile's arguments for it.
/// </summary>
public static class Program
{
    private const string Usage = "usage: NetworkGate --profile A|B|C [--rounds 20 | --handshakes <n>] [--parallel 4] [--transport channel|wss] [--out <file>] | --netem A|B|C";

    private static readonly TimeSpan RoundTimeout = TimeSpan.FromSeconds(180);

    private static readonly JsonSerializerOptions JsonOptions = new() { WriteIndented = true, PropertyNamingPolicy = JsonNamingPolicy.CamelCase };

    public static async Task<int> Main(string[] args)
    {
        if (!TryParse(args, out Arguments? parsed, out string? problem))
        {
            Console.Error.WriteLine(problem);
            Console.Error.WriteLine(Usage);
            return 2;
        }

        if (parsed.NetemOnly)
        {
            Console.WriteLine(parsed.Profile.NetemArguments);
            return 0;
        }

        if (parsed.Handshakes is { } handshakes)
        {
            HandshakeReport handshakeReport = await HandshakeRun.RunAsync(parsed.Profile.Name, handshakes, parsed.Parallel);
            await WriteReportAsync(parsed.Out, handshakeReport);
            Console.WriteLine(string.Create(
                CultureInfo.InvariantCulture,
                $"handshakes {handshakeReport.Profile}: {(handshakeReport.Passed ? "PASS" : "FAIL")} completed {handshakeReport.Completed}/{handshakeReport.Attempts} "
                + $"p50 {handshakeReport.P50Ms}ms p95 {handshakeReport.P95Ms}ms max {handshakeReport.MaxMs}ms"));
            foreach (string failure in handshakeReport.Failures)
            {
                Console.Error.WriteLine(failure);
            }

            return handshakeReport.Passed ? 0 : 1;
        }

        GateReport report = await RunAsync(parsed);
        await WriteReportAsync(parsed.Out, report);

        Console.WriteLine(string.Create(
            CultureInfo.InvariantCulture,
            $"profile {report.Profile} transport {report.Transport}: {(report.Passed ? "PASS" : "FAIL")} reports {report.Rounds}/{report.RequestedRounds} accepted {report.AcceptedPercent:F3}% "
            + $"lost mean {report.MeanLostSecondsPerRound:F3}s max {report.MaxLostSecondsPerRound:F3}s charged mean {report.MeanChargedSecondsPerRound:F3}s "
            + $"provisional mismatches {report.ProvisionalMismatches} dropped shots {report.DroppedShots} "
            + $"rtt p50 {report.RttP50Ms}ms p95 {report.RttP95Ms}ms audit failures {report.AuditFailures} failed rounds {report.FailedRounds.Count} "
            + $"evidence failures {report.EvidenceFailures.Count} records {report.StoredRecords} other transport rounds {report.OtherTransportRounds} emulator applied {report.EmulatorApplied}"));
        foreach (string failure in report.FailedRounds.Concat(report.EvidenceFailures))
        {
            Console.Error.WriteLine(failure);
        }

        return report.Passed ? 0 : 1;
    }

    private static async Task WriteReportAsync<T>(string? path, T report)
    {
        if (path is null)
        {
            return;
        }

        string? directory = Path.GetDirectoryName(Path.GetFullPath(path));
        if (!string.IsNullOrEmpty(directory))
        {
            Directory.CreateDirectory(directory);
        }

        await File.WriteAllTextAsync(path, JsonSerializer.Serialize(report, JsonOptions) + "\n");
    }

    private static async Task<GateReport> RunAsync(Arguments arguments)
    {
        // Every bot connects from loopback, and a finished bot's connection can still be closing as the next one connects,
        // so the per-address cap is lifted to the total; every other limit stays on.
        await using TestServer server = await TestServer.StartAsync(configure: o =>
            {
                o.MaxTcpConnectionsPerAddress = o.MaxConnections;
                o.MaxConnectionsPerAddress = o.MaxConnections;

                // Every bot is on 127.0.0.1, so their channel handshakes would otherwise share the default of 10 unverified datagrams a second.
                o.ChannelMaxUnverifiedPerAddressPerSecond = o.MaxConnections * 10;
            });
        using var limiter = new SemaphoreSlim(arguments.Parallel);
        Task<(ulong Player, BotRoundReport? Report, string? Failure)>[] bots = Enumerable.Range(0, arguments.Rounds).Select(async i =>
        {
            ulong player = 76561198100000000UL + (ulong)i;
            await limiter.WaitAsync();
            try
            {
                // A hung round is cut off, and any failure counts against the profile instead of ending the whole run.
                using var timeout = new CancellationTokenSource(RoundTimeout);
                var options = new BotOptions(Seed: 1000 + i, UseChannel: arguments.Transport == RankedTransports.Channel);
                BotRoundReport report = await new RankedBot(server.Endpoint, new FakeSteamIdentity(player), options).PlayRoundAsync(timeout.Token);
                return (player, report, (string?)null);
            }
            catch (Exception ex)
            {
                string reason = ex is OperationCanceledException ? $"timed out after {RoundTimeout.TotalSeconds:F0}s" : ex.Message;
                return (player, (BotRoundReport?)null, $"round {i}: {reason}");
            }
            finally
            {
                limiter.Release();
            }
        }).ToArray();

        var results = await Task.WhenAll(bots);
        var returned = results.Where(r => r.Report is not null).ToArray();
        string[] failures = results.Where(r => r.Failure is not null).Select(r => r.Failure!).ToArray();
        return GateScoring.Score(arguments.Profile, arguments.Transport, returned.Select(r => r.Report!).ToArray(),
            server.Store.Snapshot(), failures, requestedRounds: arguments.Rounds, expectedPlayers: returned.Select(r => r.Player).ToArray());
    }

    private sealed record Arguments(GateProfile Profile, bool NetemOnly, int Rounds, int? Handshakes, int Parallel, string Transport, string? Out);

    private static bool TryParse(string[] args, [System.Diagnostics.CodeAnalysis.NotNullWhen(true)] out Arguments? parsed, [System.Diagnostics.CodeAnalysis.NotNullWhen(false)] out string? problem)
    {
        parsed = null;
        problem = null;
        string? profileName = null;
        bool netem = false;
        int rounds = 20;
        int? handshakes = null;
        int parallel = 4;
        string? output = null;
        string transport = RankedTransports.Channel;

        for (int i = 0; i < args.Length; i++)
        {
            string name = args[i];
            if (name is not ("--profile" or "--rounds" or "--handshakes" or "--parallel" or "--transport" or "--out" or "--netem") || i + 1 >= args.Length)
            {
                problem = $"bad argument: {name}";
                return false;
            }

            string value = args[++i];
            switch (name)
            {
                case "--netem":
                    netem = true;
                    profileName = value;
                    break;
                case "--profile":
                    profileName = value;
                    break;
                case "--transport" when value is RankedTransports.Channel or RankedTransports.Wss:
                    transport = value;
                    break;
                case "--out":
                    output = value;
                    break;
                case "--rounds" when int.TryParse(value, NumberStyles.None, CultureInfo.InvariantCulture, out int r) && r > 0:
                    rounds = r;
                    break;
                case "--handshakes" when int.TryParse(value, NumberStyles.None, CultureInfo.InvariantCulture, out int h) && h > 0:
                    handshakes = h;
                    break;
                case "--parallel" when int.TryParse(value, NumberStyles.None, CultureInfo.InvariantCulture, out int p) && p > 0:
                    parallel = p;
                    break;
                default:
                    problem = $"bad value for {name}: {value}";
                    return false;
            }
        }

        GateProfile? profile = GateProfile.All.FirstOrDefault(p => p.Name == profileName);
        if (profile is null)
        {
            problem = "a profile of A, B or C is required";
            return false;
        }

        parsed = new Arguments(profile, netem, rounds, handshakes, parallel, transport, output);
        return true;
    }
}
