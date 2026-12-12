using System;
using System.IO;
using System.Threading;
using System.Threading.Tasks;
using PrecisionArena.ClientCore;
using PrecisionArena.ClientCore.Steam;
using PrecisionArena.Protocol;

namespace PrecisionArena.RankedDevClient;

// Inside a PrecisionArena.* namespace the name RankedBot means the namespace, so the class needs this using.
using PrecisionArena.RankedBot;

internal static class Program
{
    private const string Usage = "Usage: RankedDevClient [--host 127.0.0.1] [--port 7443] [--pin <hex>] [--rounds 1] [--wss-only]";

    private static async Task<int> Main(string[] args)
    {
        string host = "127.0.0.1";
        int port = 7443;
        string? pin = null;
        int rounds = 1;
        bool wssOnly = false;
        try
        {
            for (int i = 0; i < args.Length; i++)
            {
                switch (args[i])
                {
                    case "--host": host = args[++i]; break;
                    case "--port": port = int.Parse(args[++i]); break;
                    case "--pin": pin = args[++i]; break;
                    case "--rounds": rounds = int.Parse(args[++i]); break;
                    case "--wss-only": wssOnly = true; break;
                    default: throw new ArgumentException($"Unknown argument {args[i]}");
                }
            }

            if (rounds < 1)
            {
                throw new ArgumentException("--rounds must be at least 1");
            }
        }
        catch (Exception e) when (e is ArgumentException or FormatException or IndexOutOfRangeException or OverflowException)
        {
            Console.Error.WriteLine($"Error: {e.Message}");
            Console.Error.WriteLine(Usage);
            return 1;
        }

        pin ??= ReadDevPin();
        if (pin is null)
        {
            Console.Error.WriteLine("Error: no --pin, and no artifacts/dev-certificate/pin.txt (run tools/dev_certificate.ps1)");
            return 1;
        }

        SteamworksIdentity identity;
        try
        {
            identity = SteamworksIdentity.Start();
        }
        catch (SteamStartException e)
        {
            Console.Error.WriteLine(e.Message);
            return 2;
        }

        using (identity)
        {
            Console.WriteLine($"Steam: signed in as {identity.SteamId}");
            var endpoint = new RankedServerEndpoint(host, port, pin);
            var options = new BotOptions(UseChannel: !wssOnly);
            for (int round = 1; round <= rounds; round++)
            {
                try
                {
                    var report = await new RankedBot(endpoint, identity, options).PlayRoundAsync(CancellationToken.None);

                    // An aborted round is a failure: playing on would sign in again, and a replaced client would replace the other.
                    if (report.Result.Terminal != RankedTerminals.Completed)
                    {
                        Console.Error.WriteLine($"Error: {report.Result.AbortReason ?? report.Result.Terminal}: the round was aborted");
                        return 3;
                    }

                    Console.WriteLine($"Round {round}: {report.Transport}, score {report.Result.Score}, hits {report.Result.Hits}, misses {report.Result.Misses}");
                }
                catch (RankedSignInException e)
                {
                    bool pinMismatch = e.Code == RankedSignInException.PinMismatch;
                    Console.Error.WriteLine(pinMismatch ? "Error: pin: the server's key does not match the pin" : $"Error: {e.Code}: {e.Message}");
                    return 3;
                }
                catch (RankedRoundFailedException e)
                {
                    // The same abort as above when the server's error reached the session before its roundEnded.
                    Console.Error.WriteLine($"Error: {e.Code}: {e.Detail}");
                    return 3;
                }
                catch (Exception e)
                {
                    Console.Error.WriteLine($"Error: round: {e.Message}");
                    return 3;
                }
            }
        }

        return 0;
    }

    // Walks up from the executable to the folder holding the solution and reads the dev certificate's pin.
    private static string? ReadDevPin()
    {
        for (var dir = new DirectoryInfo(AppContext.BaseDirectory); dir is not null; dir = dir.Parent)
        {
            if (File.Exists(Path.Combine(dir.FullName, "PrecisionArena.sln")))
            {
                string path = Path.Combine(dir.FullName, "artifacts", "dev-certificate", "pin.txt");
                return File.Exists(path) ? File.ReadAllText(path).Trim() : null;
            }
        }

        return null;
    }
}
