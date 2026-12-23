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
    private readonly RoundWriter _writer;
    private readonly TempFolder? _folder;
    private Task? _stopping;

    private TestServer(
        WebApplication app, int port, ChannelListener? channelListener, X509Certificate2 certificate, FakeIdentityVerifier verifier, TestStore store, TempFolder? folder)
    {
        _writer = app.Services.GetRequiredService<RoundWriter>();
        _folder = folder;
        store.Writer = _writer;
        Stats = app.Services.GetRequiredService<ServerStats>();
        _app = app;
        Port = port;
        ChannelListener = channelListener;
        Certificate = certificate;
        Verifier = verifier;
        Store = store;
    }

    public int Port { get; }

    public string DatabasePath { get; private init; } = "";

    /// <summary>The round channel's listener, or null when the channel is disabled.</summary>
    public ChannelListener? ChannelListener { get; }

    /// <summary>The round channel's bound UDP port, or 0 when the channel is disabled.</summary>
    public int ChannelPort => ChannelListener?.Port ?? 0;

    public X509Certificate2 Certificate { get; }

    /// <summary>The certificate pin a client must hold to trust this server.</summary>
    public string Pin => CertificatePin.Compute(Certificate);

    public RankedServerEndpoint Endpoint => new("127.0.0.1", Port, Pin);

    public FakeIdentityVerifier Verifier { get; }

    public TestStore Store { get; }

    /// <summary>The registry's <see cref="ConnectionRegistry{TConnection}.DrainStarted"/>. Callbacks registered on it run last-in, first-out.</summary>
    public CancellationToken DrainStarted => _app.Services.GetRequiredService<ConnectionRegistry<PlayerConnection>>().DrainStarted;

    /// <summary>The counts behind the stats log; taking a snapshot resets them, so a test that does needs a long StatsIntervalMs.</summary>
    public ServerStats Stats { get; }

    /// <summary>
    /// Every client connects from 127.0.0.1, so at most four at once unless <paramref name="configure"/> raises the cap.
    /// Stopping aborts the rounds still running at once unless it sets a <see cref="RankedServerOptions.ShutdownDrainMs"/>.
    /// With <paramref name="logs"/> the host logs every category at Trace to it, whatever its configuration says.
    /// The database is a file in a folder of its own, deleted on dispose, unless <paramref name="configure"/> names one.
    /// The players in <paramref name="blocked"/> are blocked from the start. The disk never runs low unless
    /// <paramref name="freeBytes"/> says so, so tests don't depend on the host's.
    /// </summary>
    public static async Task<TestServer> StartAsync(
        FakeIdentityVerifier? verifier = null, Action<RankedServerOptions>? configure = null, ulong[]? blocked = null, ILoggerProvider? logs = null, Func<long>? freeBytes = null)
    {
        var options = new RankedServerOptions { ListenAddress = "127.0.0.1", Port = 0, ShutdownDrainMs = 0 };
        configure?.Invoke(options);
        verifier ??= new FakeIdentityVerifier();
        TempFolder? folder = null;
        if (options.DatabasePath.Length == 0)
        {
            folder = new TempFolder();
            options.DatabasePath = folder.File("ranked.db");
        }

        var store = new TestStore(options.DatabasePath);
        foreach (ulong steamId in blocked ?? [])
        {
            store.Block(steamId);
        }

        var certificate = TestCertificates.CreateServer();
        WebApplication app;
        try
        {
            app = RankedServerHost.Build(options, certificate, verifier, store, logs is null ? null : logging => TraceTo(logging, logs), freeBytes ?? (() => long.MaxValue));
        }
        catch
        {
            // A test of options the host refuses: nothing else would clean up.
            certificate.Dispose();
            store.Dispose();
            folder?.Dispose();
            throw;
        }

        await app.StartAsync();

        // Port 0 binds a free port; the bound address is known only once the host has started.
        int port = new Uri(app.Urls.Single()).Port;
        return new TestServer(app, port, app.Services.GetService<ChannelListener>(), certificate, verifier, store, folder) { DatabasePath = options.DatabasePath };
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
        // A test that failed while holding saves or reads must not leave the writer or a connection stuck.
        Store.SavesMayRun.Set();
        Store.ReadsMayRun.Set();
        await StopAsync();
        await _app.DisposeAsync();
        Certificate.Dispose();

        // Otherwise a save is still using the store.
        if (_writer.HasFinished)
        {
            Store.Dispose();
            _folder?.Dispose();
        }
    }
}
