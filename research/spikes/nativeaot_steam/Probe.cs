using System;
using System.Diagnostics;
using System.IO;
using System.Runtime.CompilerServices;
using System.Threading;
using System.Threading.Tasks;
using Godot;
using PrecisionArena.Client;
using PrecisionArena.ClientCore;
using PrecisionArena.ClientCore.Channel;
using PrecisionArena.ClientCore.Steam;

public partial class Probe : Node
{
    private readonly CancellationTokenSource _stop = new(TimeSpan.FromSeconds(70));
    private Task<int>? _work;

    public override void _Ready()
    {
        GetTree().AutoAcceptQuit = false;
        string directory = OS.GetExecutablePath().GetBaseDir();
        _work = Task.Run(() => Run(directory, _stop.Token));
    }

    public override void _Notification(int what)
    {
        if (what == NotificationWMCloseRequest)
            _stop.Cancel();
    }

    public override void _Process(double delta)
    {
        if (_work is not { IsCompleted: true } completed) return;
        _work = null;
        GetTree().Quit(completed.IsCompletedSuccessfully ? completed.Result : 1);
    }

    public override void _ExitTree()
    {
        _stop.Cancel();
        _stop.Dispose();
    }

    // Emit only fixed events and elapsed times. Neither an exception message nor an identity belongs in this log.
    private static void Event(string name) => GD.Print("PROBE " + name);

    private static async Task<int> Run(string directory, CancellationToken token)
    {
        try
        {
            string? mode = System.Environment.GetEnvironmentVariable("PA_PROBE_CASE");
            string? pin = System.Environment.GetEnvironmentVariable("PA_PROBE_PIN");
            string? ack = System.Environment.GetEnvironmentVariable("PA_PROBE_DISCONNECTED");
            if (mode is not ("missing" or "wrong" or "pair") || pin?.Length != 64 || string.IsNullOrEmpty(ack))
                return 2;

            Event(RuntimeFeature.IsDynamicCodeSupported ? "ordinary" : "nativeaot");
            if (mode == "wrong") pin = new string('0', 64);
            var endpoint = new RankedServerEndpoint("127.0.0.1", 7443, pin);
            var build = System.Environment.GetEnvironmentVariable("PA_PROBE_BUILD") ?? "probe";
            ulong first = await Attempt(directory, endpoint, build, 1, token);
            if (mode != "pair") return 3;

            // The runner acknowledges the real host's disconnect log before allowing another ticket.
            using var wait = CancellationTokenSource.CreateLinkedTokenSource(token);
            wait.CancelAfter(TimeSpan.FromSeconds(10));
            while (!File.Exists(ack)) await Task.Delay(50, wait.Token);
            Event("host-released");
            ulong second = await Attempt(directory, endpoint, build, 2, token);
            if (first == 0 || first != second) return 4;
            Event("same-account");
            return 0;
        }
        catch (RankedEnvironmentException e)
        {
            Event("startup " + e.Code);
            return 5;
        }
        catch (RankedSignInException e)
        {
            Event("signin " + e.Code);
            return 6;
        }
        catch (Exception e)
        {
            Event("error " + e.GetBaseException().GetType().Name);
            return 7;
        }
    }

    private static async Task<ulong> Attempt(string directory, RankedServerEndpoint endpoint,
        string build, int number, CancellationToken token)
    {
        var watch = Stopwatch.StartNew();
        void Mark(string stage) => Event($"{number} {stage} {watch.ElapsedMilliseconds}ms");

        Mark("start");
        try
        {
            using var identity = SteamworksIdentity.StartRanked();
            Mark("initialized");
            using var process = Process.GetCurrentProcess();
            string expected = Path.GetFullPath(Path.Combine(directory, "steam_api64.dll"));
            int matches = 0;
            foreach (ProcessModule module in process.Modules)
            {
                if (!string.Equals(module.ModuleName, "steam_api64.dll", StringComparison.OrdinalIgnoreCase)) continue;
                if (!string.Equals(module.FileName, expected, StringComparison.OrdinalIgnoreCase))
                    throw new InvalidDataException();
                matches++;
            }
            if (matches != 1) throw new InvalidDataException();
            Mark("sdk-local");

            var clock = new MonotonicSessionClock();
            using var connection = new RankedConnection(new ChannelRankedTransport(clock), clock);
            var welcome = await connection.SignInAsync(endpoint, new TimedIdentity(identity, Mark), build, "none", token);
            if (welcome.SteamId != identity.SteamId || connection.State != RankedConnectionState.Ready)
                throw new InvalidOperationException();
            Mark("welcome-matched");
            return welcome.SteamId;
        }
        finally
        {
            Mark("disposed");
        }
    }

    private sealed class TimedIdentity(ISteamIdentity inner, Action<string> mark) : ISteamIdentity
    {
        public ulong SteamId => inner.SteamId;

        public async Task<byte[]> GetTicketAsync(CancellationToken cancellationToken)
        {
            mark("ticket-requested");
            var ticket = await inner.GetTicketAsync(cancellationToken);
            mark("ticket-ready");
            return ticket;
        }

        public void CancelTicket()
        {
            inner.CancelTicket();
            mark("cancel-requested");
        }
    }
}
