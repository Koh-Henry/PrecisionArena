using System;
using System.IO;
using System.Net;
using System.Net.WebSockets;
using System.Security.Authentication;
using System.Security.Cryptography.X509Certificates;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Server.Kestrel.Core;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using PrecisionArena.Protocol;

namespace PrecisionArena.Server;

/// <summary>
/// Builds the Kestrel host: TLS 1.2+ on one HTTP/1 endpoint, and WebSockets only on the ranked path. Unless
/// <see cref="RankedServerOptions.ChannelEnabled"/> is false, it also starts the UDP round channel on the same address,
/// before returning. Every WebSocket needs a place in the <see cref="ConnectionRegistry{TConnection}"/> first; one over a
/// cap is told why and closed. Stopping the host goes through the <see cref="ShutdownDrain"/> first.
/// </summary>
public static class RankedServerHost
{
    private static readonly TimeSpan RefusalTimeout = TimeSpan.FromSeconds(1);

    /// <summary>What the host's shutdown timeout leaves, after the drain, for closing the last connections and services.</summary>
    private static readonly TimeSpan ShutdownMargin = TimeSpan.FromSeconds(15);

    /// <summary>
    /// <paramref name="logging"/> adjusts the host's logging; <paramref name="freeBytes"/> defaults to the free space on the
    /// disk that holds <see cref="RankedServerOptions.DatabasePath"/>. The store stays the caller's: it may only be
    /// disposed once the host's <see cref="RoundWriter"/> has finished.
    /// </summary>
    public static WebApplication Build(
        RankedServerOptions options,
        X509Certificate2 certificate,
        IIdentityVerifier verifier,
        IRoundStore store,
        Action<ILoggingBuilder>? logging = null,
        Func<long>? freeBytes = null)
    {
        ArgumentNullException.ThrowIfNull(options);
        ArgumentNullException.ThrowIfNull(certificate);
        ArgumentNullException.ThrowIfNull(verifier);
        ArgumentNullException.ThrowIfNull(store);
        if (options.ChannelAdvertisedPort is < 1 or > 65535)
        {
            throw new ArgumentOutOfRangeException(nameof(options), options.ChannelAdvertisedPort, "Ranked:ChannelAdvertisedPort must be a port from 1 to 65535.");
        }

        if (options.ShutdownDrainMs < 0)
        {
            throw new ArgumentOutOfRangeException(nameof(options), options.ShutdownDrainMs, "Ranked:ShutdownDrainMs must not be negative.");
        }

        if (options.StatsIntervalMs < 1)
        {
            throw new ArgumentOutOfRangeException(nameof(options), options.StatsIntervalMs, "Ranked:StatsIntervalMs must be at least 1.");
        }

        if (options.MaxMessagesPerSecond < 1)
        {
            throw new ArgumentOutOfRangeException(nameof(options), options.MaxMessagesPerSecond, "Ranked:MaxMessagesPerSecond must be at least 1.");
        }

        if (options.MaxShotsPerSecond < 1)
        {
            throw new ArgumentOutOfRangeException(nameof(options), options.MaxShotsPerSecond, "Ranked:MaxShotsPerSecond must be at least 1.");
        }

        if (options.MaxShotsPerRound < 1)
        {
            throw new ArgumentOutOfRangeException(nameof(options), options.MaxShotsPerRound, "Ranked:MaxShotsPerRound must be at least 1.");
        }

        if (options.ChannelMaxUnverifiedPerAddressPerSecond < 1)
        {
            throw new ArgumentOutOfRangeException(nameof(options), options.ChannelMaxUnverifiedPerAddressPerSecond, "Ranked:ChannelMaxUnverifiedPerAddressPerSecond must be at least 1.");
        }

        if (options.MinFreeDiskMb < 0)
        {
            throw new ArgumentOutOfRangeException(nameof(options), options.MinFreeDiskMb, "Ranked:MinFreeDiskMb must not be negative.");
        }

        if (options.RoundStartBurst < 1)
        {
            throw new ArgumentOutOfRangeException(nameof(options), options.RoundStartBurst, "Ranked:RoundStartBurst must be at least 1.");
        }

        if (options.RoundStartIntervalMs < 1)
        {
            throw new ArgumentOutOfRangeException(nameof(options), options.RoundStartIntervalMs, "Ranked:RoundStartIntervalMs must be at least 1.");
        }

        if (options.StoreWatchIntervalMs < 1)
        {
            throw new ArgumentOutOfRangeException(nameof(options), options.StoreWatchIntervalMs, "Ranked:StoreWatchIntervalMs must be at least 1.");
        }

        if (!Path.IsPathFullyQualified(options.DatabasePath))
        {
            throw new ArgumentException("Ranked:DatabasePath must be an absolute path.", nameof(options));
        }

        if (freeBytes is null)
        {
            // DriveInfo wants a drive on Windows and takes any path elsewhere.
            string folder = Path.GetDirectoryName(options.DatabasePath)!;
            var drive = new DriveInfo(OperatingSystem.IsWindows() ? Path.GetPathRoot(folder)! : folder);
            freeBytes = () => drive.AvailableFreeSpace;
        }

        // Built now, so a cap below one fails the build rather than the first connection.
        var registry = new ConnectionRegistry<PlayerConnection>(maxConnections: options.MaxConnections, maxConnectionsPerAddress: options.MaxConnectionsPerAddress, maxRounds: options.MaxRounds);
        var address = IPAddress.Parse(options.ListenAddress);
        var builder = WebApplication.CreateBuilder(new WebApplicationOptions { ContentRootPath = AppContext.BaseDirectory });
        builder.WebHost.ConfigureKestrel(kestrel => kestrel.Listen(address, options.Port, listen =>
        {
            listen.Protocols = HttpProtocols.Http1;
            listen.UseHttps(certificate, https => https.SslProtocols = SslProtocols.Tls12 | SslProtocols.Tls13);
        }));
        builder.Services.AddSingleton(options);
        builder.Services.AddSingleton(verifier);
        builder.Services.AddSingleton(store);
        builder.Services.AddSingleton(registry);

        // First of the hosted services: they stop in reverse order, so it stops last, after Kestrel and the scheduler,
        // and whatever they ended on the way down is still saved.
        builder.Services.AddSingleton(services => new RoundWriter(store.Save, services.GetRequiredService<ILogger<RoundWriter>>()));
        builder.Services.AddHostedService(services => services.GetRequiredService<RoundWriter>());
        builder.Services.AddSingleton(new RoundStartLimiter(options.RoundStartBurst, options.RoundStartIntervalMs));
        builder.Services.AddSingleton(services => new StoreWatch(
            () => registry.SignedIn(), store.BlockedById, freeBytes, options.MinFreeDiskMb * 1024L * 1024L,
            TimeSpan.FromMilliseconds(options.StoreWatchIntervalMs), services.GetRequiredService<ILogger<StoreWatch>>()));
        builder.Services.AddHostedService(services => services.GetRequiredService<StoreWatch>());
        builder.Services.AddSingleton<ServerStats>();
        builder.Services.AddHostedService<ServerStatsLog>();
        logging?.Invoke(builder.Logging);
        builder.Services.AddSingleton<RoundScheduler>();
        builder.Services.AddHostedService(services => services.GetRequiredService<RoundScheduler>());
        if (options.ChannelEnabled)
        {
            // The certificate is read now, so a key the channel can't use fails the build rather than the first handshake.
            var credentials = ChannelCredentials.FromCertificate(certificate);
            builder.Services.AddSingleton<ChannelTokens<PlayerConnection>>();
            builder.Services.AddSingleton<ChannelBinder>();
            builder.Services.AddSingleton(services => new ChannelListener(
                new ChannelListenerOptions(address, options.ChannelPort ?? options.Port, MaxUnverifiedPerAddressPerSecond: options.ChannelMaxUnverifiedPerAddressPerSecond),
                credentials,
                services.GetRequiredService<ChannelBinder>(),
                services.GetRequiredService<ILogger<ChannelListener>>()));
        }

        builder.Services.AddHostedService(services => new ShutdownDrain(
            options, registry, services.GetService<ChannelListener>(), services.GetRequiredService<ILogger<ShutdownDrain>>()));

        // .NET's default of 30 s would cut the drain short.
        builder.Services.Configure<HostOptions>(host => host.ShutdownTimeout = TimeSpan.FromMilliseconds(options.ShutdownDrainMs) + ShutdownMargin);

        var app = builder.Build();
        if (options.ChannelEnabled)
        {
            StartChannel(app);
        }

        // Ping frames keep a switched connection's quiet WSS watched; every connection gets them.
        app.UseWebSockets(new WebSocketOptions
        {
            KeepAliveInterval = TimeSpan.FromMilliseconds(options.KeepAliveIntervalMs),
            KeepAliveTimeout = TimeSpan.FromMilliseconds(options.KeepAliveTimeoutMs),
        });
        app.Map(RankedProtocol.Path, (RequestDelegate)AcceptAsync);
        return app;
    }

    private static void StartChannel(WebApplication app)
    {
        var listener = app.Services.GetRequiredService<ChannelListener>();
        try
        {
            listener.Start();
        }
        catch
        {
            // Disposing the host disposes the listener with it.
            ((IDisposable)app).Dispose();
            throw;
        }

        app.Services.GetRequiredService<RoundScheduler>().Register(app.Services.GetRequiredService<ChannelBinder>());
    }

    private static async Task AcceptAsync(HttpContext context)
    {
        if (!context.WebSockets.IsWebSocketRequest)
        {
            context.Response.StatusCode = StatusCodes.Status400BadRequest;
            return;
        }

        var services = context.RequestServices;
        var registry = services.GetRequiredService<ConnectionRegistry<PlayerConnection>>();

        // Kestrel's TCP connections always carry the remote address; anything without one shares a single place.
        IPAddress remote = context.Connection.RemoteIpAddress ?? IPAddress.None;
        if (!registry.TryAdmit(remote, out IDisposable? admission, out string? refusal))
        {
            services.GetRequiredService<ServerStats>().ConnectionRefused();
            await RefuseAsync(context, refusal, services.GetRequiredService<ILogger<PlayerConnection>>());
            return;
        }

        // The place is held until the connection has ended, however it ends, its WebSocket upgrade included.
        using (admission)
        {
            var options = services.GetRequiredService<RankedServerOptions>();
            var listener = services.GetService<ChannelListener>();
            using WebSocket socket = await context.WebSockets.AcceptWebSocketAsync();
            var connection = new PlayerConnection(
                socket,
                options,
                services.GetRequiredService<IIdentityVerifier>(),
                services.GetRequiredService<IRoundStore>(),
                services.GetRequiredService<RoundScheduler>(),
                registry,
                services.GetRequiredService<ServerStats>(),
                services.GetRequiredService<RoundWriter>(),
                services.GetRequiredService<RoundStartLimiter>(),
                services.GetRequiredService<StoreWatch>(),
                services.GetService<ChannelTokens<PlayerConnection>>(),
                listener is null ? 0 : options.ChannelAdvertisedPort ?? listener.Port,
                services.GetRequiredService<ILogger<PlayerConnection>>());
            await connection.RunAsync(context.RequestAborted);
        }
    }

    /// <summary>
    /// A connection over a cap, or one while draining: it's accepted so the game gets a reason, then the error goes out
    /// and the socket closes with 1008, or 1001 for serverShutdown. Waiting for the client's close is bounded.
    /// </summary>
    private static async Task RefuseAsync(HttpContext context, string code, ILogger logger)
    {
        bool stopping = code == RankedErrorCodes.ServerShutdown;
        var error = new ServerErrorMessage { Code = code, Message = stopping ? "the server is stopping" : "the server is full" };
        var status = stopping ? WebSocketCloseStatus.EndpointUnavailable : WebSocketCloseStatus.PolicyViolation;
        logger.LogDebug("Refused a connection from {Remote}: {Code}", context.Connection.RemoteIpAddress, code);
        using WebSocket socket = await context.WebSockets.AcceptWebSocketAsync();
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(context.RequestAborted);
        timeout.CancelAfter(RefusalTimeout);
        try
        {
            await socket.SendAsync(RankedCodec.Encode(error), WebSocketMessageType.Text, endOfMessage: true, timeout.Token);
            await socket.CloseAsync(status, null, timeout.Token);
        }
        catch (Exception e) when (e is WebSocketException or OperationCanceledException)
        {
            // The client is already gone or won't close: dropping the socket is all that's left.
        }
    }
}
