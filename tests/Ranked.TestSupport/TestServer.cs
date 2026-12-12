using System;
using System.Linq;
using System.Security.Cryptography.X509Certificates;
using System.Threading.Tasks;
using Microsoft.AspNetCore.Builder;
using Microsoft.Extensions.DependencyInjection;
using PrecisionArena.ClientCore;
using PrecisionArena.Server;

namespace PrecisionArena.Ranked.TestSupport;

/// <summary>The real ranked host, in process on 127.0.0.1 with a free port, a fresh certificate and the fake login.</summary>
public sealed class TestServer : IAsyncDisposable
{
    private readonly WebApplication _app;

    private TestServer(
        WebApplication app, int port, ChannelListener? channelListener, X509Certificate2 certificate, FakeIdentityVerifier verifier, InMemoryRoundStore store)
    {
        _app = app;
        Port = port;
        ChannelListener = channelListener;
        Certificate = certificate;
        Verifier = verifier;
        Store = store;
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

    public InMemoryRoundStore Store { get; }

    /// <summary>Every client connects from 127.0.0.1, so at most four at once unless <paramref name="configure"/> raises the cap.</summary>
    public static async Task<TestServer> StartAsync(
        FakeIdentityVerifier? verifier = null, Action<RankedServerOptions>? configure = null, IBlockList? blockList = null)
    {
        var options = new RankedServerOptions { ListenAddress = "127.0.0.1", Port = 0 };
        configure?.Invoke(options);
        verifier ??= new FakeIdentityVerifier();
        var store = new InMemoryRoundStore();
        var certificate = TestCertificates.CreateServer();
        var app = RankedServerHost.Build(options, certificate, verifier, store, blockList);
        await app.StartAsync();

        // Port 0 binds a free port; the bound address is known only once the host has started.
        int port = new Uri(app.Urls.Single()).Port;
        return new TestServer(app, port, app.Services.GetService<ChannelListener>(), certificate, verifier, store);
    }

    public async ValueTask DisposeAsync()
    {
        await _app.StopAsync();
        await _app.DisposeAsync();
        Certificate.Dispose();
    }
}
