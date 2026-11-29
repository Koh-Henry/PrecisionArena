using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using PrecisionArena.Ranked.TestSupport;

namespace PrecisionArena.Ranked.NetworkGate;

/// <summary>
/// Plays full ranked rounds with bots against an in-process server and scores them against one network profile. The
/// shell script shapes the loopback interface with netem first; <c>--netem</c> prints the profile's arguments for it.
/// </summary>
public static class Program
{
    private const string Usage = "usage: NetworkGate --profile A|B|C [--rounds 20] [--parallel 4] [--out <file>] | --netem A|B|C";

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

        GateReport report = await RunAsync(parsed);
        if (parsed.Out is { } path)
        {
            string? directory = Path.GetDirectoryName(Path.GetFullPath(path));
            if (!string.IsNullOrEmpty(directory))
            {
                Directory.CreateDirectory(directory);
            }

            await File.WriteAllTextAsync(path, JsonSerializer.Serialize(report, JsonOptions) + "\n");
        }

        Console.WriteLine(string.Create(
            CultureInfo.InvariantCulture,
            $"profile {report.Profile}: {(report.Passed ? "PASS" : "FAIL")} rounds {report.Rounds} accepted {report.AcceptedPercent:F3}% "
            + $"lost mean {report.MeanLostSecondsPerRound:F3}s max {report.MaxLostSecondsPerRound:F3}s charged mean {report.MeanChargedSecondsPerRound:F3}s "
            + $"rtt p50 {report.RttP50Ms}ms p95 {report.RttP95Ms}ms audit failures {report.AuditFailures} emulator applied {report.EmulatorApplied}"));
        return report.Passed ? 0 : 1;
    }

    private static async Task<GateReport> RunAsync(Arguments arguments)
    {
        await using TestServer server = await TestServer.StartAsync();
        using var limiter = new SemaphoreSlim(arguments.Parallel);
        Task<BotRoundReport>[] bots = Enumerable.Range(0, arguments.Rounds).Select(async i =>
        {
            await limiter.WaitAsync();
            try
            {
                var options = new BotOptions(Seed: 1000 + i);
                return await new RankedBot(server.Endpoint, 76561198100000000UL + (ulong)i, options).PlayRoundAsync(default);
            }
            finally
            {
                limiter.Release();
            }
        }).ToArray();

        BotRoundReport[] rounds = await Task.WhenAll(bots);
        return GateScoring.Score(arguments.Profile, rounds, server.Store.Snapshot());
    }

    private sealed record Arguments(GateProfile Profile, bool NetemOnly, int Rounds, int Parallel, string? Out);

    private static bool TryParse(string[] args, [System.Diagnostics.CodeAnalysis.NotNullWhen(true)] out Arguments? parsed, [System.Diagnostics.CodeAnalysis.NotNullWhen(false)] out string? problem)
    {
        parsed = null;
        problem = null;
        string? profileName = null;
        bool netem = false;
        int rounds = 20;
        int parallel = 4;
        string? output = null;

        for (int i = 0; i < args.Length; i++)
        {
            string name = args[i];
            if (name is not ("--profile" or "--rounds" or "--parallel" or "--out" or "--netem") || i + 1 >= args.Length)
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
                case "--out":
                    output = value;
                    break;
                case "--rounds" when int.TryParse(value, NumberStyles.None, CultureInfo.InvariantCulture, out int r) && r > 0:
                    rounds = r;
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

        parsed = new Arguments(profile, netem, rounds, parallel, output);
        return true;
    }
}
