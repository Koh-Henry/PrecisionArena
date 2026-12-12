using System;
using System.IO;
using System.Net.Security;
using System.Net.Sockets;
using System.Security.Authentication;
using System.Threading;
using System.Threading.Tasks;
using PrecisionArena.ClientCore;
using PrecisionArena.ClientCore.Steam;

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
                    Console.WriteLine($"Round {round}: {report.Transport}, score {report.Result.Score}, hits {report.Result.Hits}, misses {report.Result.Misses}");
                }
                catch (RankedSignInException e)
                {
                    bool pinMismatch = e.Code == RankedSignInException.ConnectionFailed && await PinMismatchAsync(host, port, pin);
                    Console.Error.WriteLine(pinMismatch ? "Error: pin: the server's key does not match the pin" : $"Error: {e.Code}: {e.Message}");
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

    // The sign-in error keeps no inner exception, so after a failed connect this asks the server for its certificate again
    // and checks the pin itself. Only a server that answers with a different key counts as a mismatch.
    private static async Task<bool> PinMismatchAsync(string host, int port, string pin)
    {
        try
        {
            using var tcp = new TcpClient();
            await tcp.ConnectAsync(host, port);
            bool? matches = null;
            using var ssl = new SslStream(tcp.GetStream(), false, (_, certificate, _, _) => (matches = CertificatePin.Matches(certificate, pin)) == true);
            try
            {
                await ssl.AuthenticateAsClientAsync(host);
            }
            catch (AuthenticationException)
            {
            }

            return matches == false;
        }
        catch (Exception e) when (e is SocketException or IOException)
        {
            return false;
        }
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
