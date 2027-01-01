// Throwaway spike for the Steam check (plan 2, Task 1). Not production code; see research/steam_check.md.
//
// Every Steam call runs on the main thread, which also pumps callbacks every 10 ms. Commands come from a
// control file (--control <file>, tailed for appended lines) or, without one, from stdin.
using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Text;
using System.Threading;
using Steamworks;

namespace SteamCheck;

internal static class Program
{
    private const string Help = """
        SteamCheck: the plan 2 Steam check spike (App ID 480 via steam_appid.txt in the working directory).

          SteamCheck client [--control <file>] [--submit-to <file>] [--null-identity] [--delay <ms>]
              SteamAPI.InitEx, print the Steam ID, get a ticket naming no recipient (a default
              SteamNetworkingIdentity, or a NULL pointer with --null-identity) and print it as hex.
              Keeps running and pumping callbacks. --submit-to appends "submit <hex> <steamId>" to that
              file as soon as the ticket exists (before any callback is pumped). --delay pumps callbacks
              for that long before the first ticket.
              Commands: ticket [null] [submit=<file>] | cancel <handle>|all | status | exit

          SteamCheck server [<ticketHex> <steamId>] [--control <file>] [--game-port <port>]
              Game server in authentication mode (query port STEAMGAMESERVER_QUERY_PORT_SHARED),
              anonymous logon, SetAdvertiseServerActive(false); prints every callback.
              Commands: submit <ticketHex> <steamId> | end <steamId> | mark <text> | status | quit

          SteamCheck flip <ticketHex>
              Offline: print a copy with one byte (16 from the end) inverted. Starts nothing.

          SteamCheck echo [--control <file>]
              Offline: echo commands until "quit", to test the command reader. Starts nothing.
        """;

    private static int Main(string[] args)
    {
        if (args.Length == 0 || args[0] is "--help" or "-h" or "help")
        {
            Console.Out.WriteLine(Help);
            return args.Length == 0 ? 1 : 0;
        }

        try
        {
            var options = Options.Parse(args, 1);
            return args[0] switch
            {
                "client" => ClientMode.Run(options),
                "server" => ServerMode.Run(options),
                "flip" => Flip(options),
                "echo" => Echo(options),
                _ => Unknown(args[0]),
            };
        }
        catch (Exception e)
        {
            Log.Line($"FATAL {e}");
            return 3;
        }
    }

    private static int Unknown(string mode)
    {
        Console.Error.WriteLine($"Unknown mode '{mode}'. Run with --help.");
        return 1;
    }

    private static int Echo(Options options)
    {
        Commands commands = Commands.Start(options.Get("--control"));
        while (true)
        {
            while (commands.TryNext(out string line))
            {
                Log.Line($"command: {line}");
                if (line == "quit")
                {
                    return 0;
                }
            }

            Thread.Sleep(10);
        }
    }

    private static int Flip(Options options)
    {
        if (options.Positional.Count != 1)
        {
            Console.Error.WriteLine("Usage: SteamCheck flip <ticketHex>");
            return 1;
        }

        byte[] ticket = Convert.FromHexString(options.Positional[0]);
        int index = ticket.Length - 16;
        byte old = ticket[index];
        ticket[index] = (byte)(old ^ 0xFF);
        Console.Out.WriteLine($"FLIPPED index={index} of {ticket.Length} old={old:X2} new={ticket[index]:X2}");
        Console.Out.WriteLine(Convert.ToHexString(ticket));
        return 0;
    }
}

internal static class Log
{
    private static readonly object Gate = new();

    public static void Line(string message)
    {
        lock (Gate)
        {
            string stamp = DateTime.UtcNow.ToString("yyyy-MM-ddTHH:mm:ss.fffZ", CultureInfo.InvariantCulture);
            Console.Out.WriteLine($"{stamp} {message}");
            Console.Out.Flush();
        }
    }

    public static string Short(byte[] ticket) => Convert.ToHexString(SHA256.HashData(ticket), 0, 6);

    public static void SteamModules()
    {
        foreach (ProcessModule module in Process.GetCurrentProcess().Modules)
        {
            string name = module.ModuleName.ToLowerInvariant();
            if (name.Contains("steam", StringComparison.Ordinal) || name.Contains("tier0", StringComparison.Ordinal) || name.Contains("vstdlib", StringComparison.Ordinal))
            {
                Line($"module {module.FileName}");
            }
        }
    }

    public static string AppIdFile() =>
        File.Exists("steam_appid.txt") ? File.ReadAllText("steam_appid.txt").Trim() : "<missing>";
}

internal sealed class Options
{
    private readonly Dictionary<string, string?> _flags = new(StringComparer.Ordinal);

    public List<string> Positional { get; } = new();

    public static Options Parse(string[] args, int start)
    {
        var options = new Options();
        for (int i = start; i < args.Length; i++)
        {
            string arg = args[i];
            if (arg == "--null-identity")
            {
                options._flags[arg] = null;
            }
            else if (arg.StartsWith("--", StringComparison.Ordinal))
            {
                if (i + 1 >= args.Length)
                {
                    throw new ArgumentException($"{arg} needs a value");
                }

                options._flags[arg] = args[++i];
            }
            else
            {
                options.Positional.Add(arg);
            }
        }

        return options;
    }

    public bool Has(string flag) => _flags.ContainsKey(flag);

    public string? Get(string flag) => _flags.TryGetValue(flag, out string? value) ? value : null;
}

/// <summary>Command lines from a tailed control file or stdin, queued for the Steam thread.</summary>
internal sealed class Commands
{
    private readonly ConcurrentQueue<string> _queue = new();

    public static Commands Start(string? controlFile)
    {
        var commands = new Commands();
        var thread = new Thread(() =>
        {
            if (controlFile is null)
            {
                commands.ReadStdin();
            }
            else
            {
                commands.Tail(controlFile);
            }
        })
        {
            IsBackground = true,
            Name = "commands",
        };
        thread.Start();
        Log.Line(controlFile is null ? "commands: stdin" : $"commands: tailing {Path.GetFullPath(controlFile)}");
        return commands;
    }

    public bool TryNext(out string line)
    {
        while (_queue.TryDequeue(out string? next))
        {
            string trimmed = next.Trim();
            if (trimmed.Length > 0 && !trimmed.StartsWith('#'))
            {
                line = trimmed;
                return true;
            }
        }

        line = string.Empty;
        return false;
    }

    private void ReadStdin()
    {
        string? line;
        while ((line = Console.In.ReadLine()) is not null)
        {
            _queue.Enqueue(line);
        }
    }

    private void Tail(string path)
    {
        using var stream = new FileStream(path, FileMode.OpenOrCreate, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
        stream.Seek(0, SeekOrigin.End);
        var pending = new StringBuilder();
        byte[] buffer = new byte[64 * 1024];
        while (true)
        {
            int read = stream.Read(buffer, 0, buffer.Length);
            if (read == 0)
            {
                Thread.Sleep(20);
                continue;
            }

            pending.Append(Encoding.UTF8.GetString(buffer, 0, read));
            string text = pending.ToString();
            int newline;
            while ((newline = text.IndexOf('\n', StringComparison.Ordinal)) >= 0)
            {
                _queue.Enqueue(text[..newline].TrimEnd('\r'));
                text = text[(newline + 1)..];
            }

            pending.Clear().Append(text);
        }
    }
}

internal static class ClientMode
{
    public static int Run(Options options)
    {
        Commands commands = Commands.Start(options.Get("--control"));
        Log.Line($"client pid={Environment.ProcessId} cwd={Environment.CurrentDirectory} steam_appid.txt={Log.AppIdFile()}");

        ESteamAPIInitResult init = SteamAPI.InitEx(out string error);
        Log.Line($"SteamAPI.InitEx -> {init} ({(int)init}) msg='{error}'");
        if (init != ESteamAPIInitResult.k_ESteamAPIInitResult_OK)
        {
            return 2;
        }

        CSteamID me = SteamUser.GetSteamID();
        Log.Line($"client steamId={me.m_SteamID} BLoggedOn={SteamUser.BLoggedOn()} GetAppID={SteamUtils.GetAppID().m_AppId} BIsSubscribed={SteamApps.BIsSubscribed()} BIsSubscribedApp(480)={SteamApps.BIsSubscribedApp(new AppId_t(480))}");
        Log.SteamModules();

        var callbacks = new List<object>
        {
            Callback<GetAuthSessionTicketResponse_t>.Create(r =>
                Log.Line($"CB GetAuthSessionTicketResponse_t handle={r.m_hAuthTicket.m_HAuthTicket} eResult={r.m_eResult} ({(int)r.m_eResult})")),
            Callback<SteamServersConnected_t>.Create(_ => Log.Line("CB SteamServersConnected_t")),
            Callback<SteamServersDisconnected_t>.Create(r => Log.Line($"CB SteamServersDisconnected_t eResult={r.m_eResult}")),
            Callback<SteamServerConnectFailure_t>.Create(r => Log.Line($"CB SteamServerConnectFailure_t eResult={r.m_eResult} stillRetrying={r.m_bStillRetrying}")),
        };

        var tickets = new List<HAuthTicket>();
        int count = 0;

        void RequestTicket(bool nullIdentity, string? submitTo)
        {
            if (!SteamUser.BLoggedOn())
            {
                Log.Line("TICKET refused by the spike: SteamUser.BLoggedOn() is False (Steam is signed out)");
                return;
            }

            byte[] buffer = new byte[1024];
            uint length;
            HAuthTicket handle;
            if (nullIdentity)
            {
                handle = new HAuthTicket(NullIdentityTicket.Get(buffer, out length));
            }
            else
            {
                SteamNetworkingIdentity identity = default;
                handle = SteamUser.GetAuthSessionTicket(buffer, buffer.Length, out length, ref identity);
            }

            string hex = Convert.ToHexString(buffer, 0, (int)length);
            if (submitTo is not null && length > 0)
            {
                File.AppendAllText(submitTo, $"submit {hex} {me.m_SteamID}\n");
            }

            count++;
            tickets.Add(handle);
            string kind = nullIdentity ? "NULL pointer" : "default SteamNetworkingIdentity";
            Log.Line($"TICKET n={count} handle={handle.m_HAuthTicket} len={length} identity={kind} steamId={me.m_SteamID} submittedTo={submitTo ?? "-"}");
            Log.Line($"TICKETHEX n={count} {hex}");
        }

        // Wait (pumping) for a live Steam connection before the first ticket: a signed-out client gets handle 0.
        for (int i = 0; i < 1500 && !SteamUser.BLoggedOn(); i++)
        {
            SteamAPI.RunCallbacks();
            Thread.Sleep(10);
        }

        int delayMs = int.Parse(options.Get("--delay") ?? "0", CultureInfo.InvariantCulture);
        for (int waited = 0; waited < delayMs; waited += 10)
        {
            SteamAPI.RunCallbacks();
            Thread.Sleep(10);
        }

        Log.Line($"before the first ticket: BLoggedOn={SteamUser.BLoggedOn()} delay={delayMs} ms");
        RequestTicket(options.Has("--null-identity"), options.Get("--submit-to"));

        while (true)
        {
            while (commands.TryNext(out string line))
            {
                Log.Line($"command: {line}");
                string[] parts = line.Split(' ', StringSplitOptions.RemoveEmptyEntries);
                switch (parts[0])
                {
                    case "ticket":
                        bool useNull = Array.IndexOf(parts, "null") > 0;
                        string? submit = Array.Find(parts, p => p.StartsWith("submit=", StringComparison.Ordinal))?["submit=".Length..];
                        RequestTicket(useNull, submit);
                        break;
                    case "cancel":
                        foreach (HAuthTicket handle in tickets)
                        {
                            if (parts.Length > 1 && (parts[1] == "all" || parts[1] == handle.m_HAuthTicket.ToString(CultureInfo.InvariantCulture)))
                            {
                                SteamUser.CancelAuthTicket(handle);
                                Log.Line($"CancelAuthTicket handle={handle.m_HAuthTicket} done");
                            }
                        }

                        break;
                    case "status":
                        Log.Line($"status BLoggedOn={SteamUser.BLoggedOn()} tickets={tickets.Count}");
                        break;
                    case "exit":
                        Log.Line("SteamAPI.Shutdown");
                        SteamAPI.Shutdown();
                        Log.Line("exit 0");
                        GC.KeepAlive(callbacks);
                        return 0;
                    default:
                        Log.Line($"unknown command '{parts[0]}'");
                        break;
                }
            }

            SteamAPI.RunCallbacks();
            Thread.Sleep(10);
        }
    }
}

/// <summary>A ticket with a NULL SteamNetworkingIdentity pointer, which the package's wrapper can't express.</summary>
internal static class NullIdentityTicket
{
    public static uint Get(byte[] buffer, out uint length) =>
        GetAuthSessionTicket(SteamUserV023(), buffer, buffer.Length, out length, IntPtr.Zero);

    [DllImport("steam_api64", EntryPoint = "SteamAPI_SteamUser_v023", CallingConvention = CallingConvention.Cdecl)]
    private static extern IntPtr SteamUserV023();

    [DllImport("steam_api64", EntryPoint = "SteamAPI_ISteamUser_GetAuthSessionTicket", CallingConvention = CallingConvention.Cdecl)]
    private static extern uint GetAuthSessionTicket(IntPtr self, byte[] ticket, int maxTicket, out uint ticketLength, IntPtr identity);
}

internal static class ServerMode
{
    public static int Run(Options options)
    {
        ushort gamePort = ushort.Parse(options.Get("--game-port") ?? "27015", CultureInfo.InvariantCulture);
        Commands commands = Commands.Start(options.Get("--control"));
        Log.Line($"server pid={Environment.ProcessId} cwd={Environment.CurrentDirectory} steam_appid.txt={Log.AppIdFile()} os={RuntimeInformation.OSDescription}");

        ESteamAPIInitResult init = GameServer.InitEx(0, gamePort, Constants.STEAMGAMESERVER_QUERY_PORT_SHARED, EServerMode.eServerModeAuthentication, "1.0.0.0", out string error);
        Log.Line($"GameServer.InitEx(ip 0, game port {gamePort}, query port 0x{Constants.STEAMGAMESERVER_QUERY_PORT_SHARED:X4}, eServerModeAuthentication) -> {init} ({(int)init}) msg='{error}'");
        if (init != ESteamAPIInitResult.k_ESteamAPIInitResult_OK)
        {
            return 2;
        }

        Log.SteamModules();

        bool connected = false;
        var begun = new Dictionary<ulong, DateTime>();
        var callbacks = new List<object>
        {
            Callback<SteamServersConnected_t>.CreateGameServer(_ =>
            {
                connected = true;
                Log.Line($"CB SteamServersConnected_t serverSteamId={SteamGameServer.GetSteamID().m_SteamID} BSecure={SteamGameServer.BSecure()}");
            }),
            Callback<SteamServerConnectFailure_t>.CreateGameServer(r =>
                Log.Line($"CB SteamServerConnectFailure_t eResult={r.m_eResult} stillRetrying={r.m_bStillRetrying}")),
            Callback<SteamServersDisconnected_t>.CreateGameServer(r =>
            {
                connected = false;
                Log.Line($"CB SteamServersDisconnected_t eResult={r.m_eResult}");
            }),
            Callback<GSPolicyResponse_t>.CreateGameServer(r => Log.Line($"CB GSPolicyResponse_t secure={r.m_bSecure}")),
            Callback<ValidateAuthTicketResponse_t>.CreateGameServer(r =>
            {
                string since = begun.TryGetValue(r.m_SteamID.m_SteamID, out DateTime at)
                    ? $"{(DateTime.UtcNow - at).TotalMilliseconds:F0} ms after its BeginAuthSession"
                    : "no BeginAuthSession recorded";
                Log.Line($"CB ValidateAuthTicketResponse_t steamId={r.m_SteamID.m_SteamID} response={r.m_eAuthSessionResponse} ({(int)r.m_eAuthSessionResponse}) ownerSteamId={r.m_OwnerSteamID.m_SteamID} ({since})");
            }),
        };

        SteamGameServer.SetModDir("spacewar");
        SteamGameServer.SetProduct("SteamworksExample");
        SteamGameServer.SetGameDescription("PrecisionArena steam check");
        SteamGameServer.SetDedicatedServer(true);
        SteamGameServer.LogOnAnonymous();
        SteamGameServer.SetAdvertiseServerActive(false);
        Log.Line("LogOnAnonymous called; SetAdvertiseServerActive(false)");

        var waiting = new Queue<string>();
        if (options.Positional.Count == 2)
        {
            waiting.Enqueue($"submit {options.Positional[0]} {options.Positional[1]}");
        }

        while (true)
        {
            while (commands.TryNext(out string next))
            {
                waiting.Enqueue(next);
            }

            while (waiting.Count > 0)
            {
                string line = waiting.Peek();
                string[] parts = line.Split(' ', StringSplitOptions.RemoveEmptyEntries);
                if (parts[0] == "submit" && !connected)
                {
                    break; // held until the logon completes
                }

                waiting.Dequeue();
                Log.Line(parts[0] == "submit" && parts.Length > 2 ? $"command: submit <{parts[1].Length / 2} bytes> {parts[2]}" : $"command: {line}");
                switch (parts[0])
                {
                    case "submit":
                        byte[] ticket = Convert.FromHexString(parts[1]);
                        var steamId = new CSteamID(ulong.Parse(parts[2], CultureInfo.InvariantCulture));
                        DateTime attemptedAt = DateTime.UtcNow;
                        EBeginAuthSessionResult result = SteamGameServer.BeginAuthSession(ticket, ticket.Length, steamId);
                        if (result == EBeginAuthSessionResult.k_EBeginAuthSessionResultOK)
                        {
                            // A rejected duplicate leaves the original session and its timing intact.
                            begun[steamId.m_SteamID] = attemptedAt;
                        }

                        Log.Line($"BeginAuthSession steamId={steamId.m_SteamID} len={ticket.Length} sha256[0..6]={Log.Short(ticket)} -> {result} ({(int)result})");
                        break;
                    case "end":
                        SteamGameServer.EndAuthSession(new CSteamID(ulong.Parse(parts[1], CultureInfo.InvariantCulture)));
                        begun.Remove(ulong.Parse(parts[1], CultureInfo.InvariantCulture));
                        Log.Line($"EndAuthSession steamId={parts[1]} done");
                        break;
                    case "mark":
                        Log.Line($"MARK {line[4..].Trim()}");
                        break;
                    case "status":
                        Log.Line($"status BLoggedOn={SteamGameServer.BLoggedOn()} BSecure={SteamGameServer.BSecure()} serverSteamId={SteamGameServer.GetSteamID().m_SteamID} sessions={string.Join(',', begun.Keys)}");
                        break;
                    case "quit":
                        foreach (ulong id in begun.Keys)
                        {
                            SteamGameServer.EndAuthSession(new CSteamID(id));
                            Log.Line($"EndAuthSession steamId={id} done");
                        }

                        SteamGameServer.LogOff();
                        for (int i = 0; i < 50; i++)
                        {
                            GameServer.RunCallbacks();
                            Thread.Sleep(10);
                        }

                        GameServer.Shutdown();
                        Log.Line("GameServer.Shutdown; exit 0");
                        GC.KeepAlive(callbacks);
                        return 0;
                    default:
                        Log.Line($"unknown command '{parts[0]}'");
                        break;
                }
            }

            GameServer.RunCallbacks();
            Thread.Sleep(10);
        }
    }
}
