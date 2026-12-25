using System;
using System.Linq;
using System.Security.Cryptography.X509Certificates;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.AspNetCore.Builder;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using PrecisionArena.ClientCore;
using PrecisionArena.Server;

namespace PrecisionArena.Ranked.TestSupport;

/// <summary>The real ranked host, in process on 127.0.0.1 with a free port, a fresh certificate and the fake login.</summary>
public sealed class TestServer : IAsyncDisposable
{
    private readonly WebApplication _app;
    private readonly IRoundCount _rounds;
    private readonly InMemoryRoundStore? _memory;
    private Task? _stopping;

    private TestServer(
        WebApplication app, int port, ChannelListener? channelListener, X509Certificate2 certificate, FakeIdentityVerifier verifier, IRoundStore store)
    {
        Stats = app.Services.GetRequiredService<ServerStats>();
        Shutdown = app.Services.GetRequiredService<ShutdownStatus>();
        _app = app;
        Port = port;
        ChannelListener = channelListener;
        Certificate = certificate;
        Verifier = verifier;
        _rounds = app.Services.GetRequiredService<IRoundCount>();
        _memory = store as InMemoryRoundStore;
    }

    public int Port { get; }

    /// <summary>The round channel's listener, or null when the channel is disabled.</summary>
    public ChannelListener? ChannelListener { get; }

    /// <summary>The round channel's bound UDP port, or 0 when the channel is disabled.</summary>
    public int ChannelPort => ChannelListener?.Port ?? 0;

    public X509Certificate2 Certificate { get; }

    /// <summary>The certificate pin a client must hold to trust this server.</summary>
    public string Pin => CertificatePin.Compute(Certificate);

    public RankedServerEndpoint Endpoint => new("127.0.0.1", Port, Pin);

    public FakeIdentityVerifier Verifier { get; }

    public InMemoryRoundStore Store => _memory ?? throw new InvalidOperationException("This server uses a custom round store.");

    public int RunningRounds => _rounds.RunningRounds;

    public ShutdownStatus Shutdown { get; }

    /// <summary>The counts behind the stats log; taking a snapshot resets them, so a test that does needs a long StatsIntervalMs.</summary>
    public ServerStats Stats { get; }

    /// <summary>
    /// Every client connects from 127.0.0.1, so at most four at once unless <paramref name="configure"/> raises the cap.
    /// Stopping aborts the rounds still running at once unless it sets a <see cref="RankedServerOptions.ShutdownDrainMs"/>.
    /// With <paramref name="logs"/> the host logs every category at Trace to it, whatever its configuration says.
    /// </summary>
    public static async Task<TestServer> StartAsync(
        FakeIdentityVerifier? verifier = null, Action<RankedServerOptions>? configure = null, IBlockList? blockList = null, ILoggerProvider? logs = null,
        IRoundStore? roundStore = null)
    {
        var options = new RankedServerOptions { ListenAddress = "127.0.0.1", Port = 0, ShutdownDrainMs = 0 };
        configure?.Invoke(options);
        verifier ??= new FakeIdentityVerifier();
        var store = roundStore ?? new InMemoryRoundStore();
        var certificate = TestCertificates.CreateServer();
        var app = RankedServerHost.Build(options, certificate, verifier, store, blockList, logs is null ? null : logging => TraceTo(logging, logs));
        await app.StartAsync();

        // Port 0 binds a free port; the bound address is known only once the host has started.
        int port = new Uri(app.Urls.Single()).Port;
        return new TestServer(app, port, app.Services.GetService<ChannelListener>(), certificate, verifier, store);
    }

    private static void TraceTo(ILoggingBuilder logging, ILoggerProvider logs)
    {
        // A provider's own rule beats the configuration's category rules, so none of them can hold a line back from it.
        logging.SetMinimumLevel(LogLevel.Trace);
        logging.Services.Configure<LoggerFilterOptions>(filters => filters.Rules.Add(new LoggerFilterRule(logs.GetType().FullName, null, LogLevel.Trace, null)));
        logging.AddProvider(logs);
    }

    /// <summary>
    /// Stops the host, shutdown drain included, while its clients carry on; stopping again waits for the same stop.
    /// Cancelling <paramref name="giveUp"/> tells the host to stop waiting, as its own shutdown timeout does.
    /// </summary>
    public Task StopAsync(CancellationToken giveUp = default) => _stopping ??= _app.StopAsync(giveUp);

    /// <summary>
    /// As <see cref="StopAsync"/>, in the order of Ctrl+C and SIGTERM: the console lifetime calls StopApplication, so
    /// ApplicationStopping fires before the host starts stopping its services instead of after their StoppingAsync.
    /// </summary>
    public Task StopAsCtrlCDoesAsync()
    {
        _app.Lifetime.StopApplication();
        return StopAsync();
    }

    public async ValueTask DisposeAsync()
    {
        await StopAsync();
        await _app.DisposeAsync();
        Certificate.Dispose();
    }
}
