using System;
using System.Net;
using System.Net.WebSockets;
using System.Security.Authentication;
using System.Security.Cryptography.X509Certificates;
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
/// before returning, and stops it as the host starts stopping.
/// </summary>
public static class RankedServerHost
{
    public static WebApplication Build(RankedServerOptions options, X509Certificate2 certificate, IIdentityVerifier verifier, IRoundStore store)
    {
        ArgumentNullException.ThrowIfNull(options);
        ArgumentNullException.ThrowIfNull(certificate);
        ArgumentNullException.ThrowIfNull(verifier);
        ArgumentNullException.ThrowIfNull(store);
        if (options.ChannelAdvertisedPort is < 1 or > 65535)
        {
            throw new ArgumentOutOfRangeException(nameof(options), options.ChannelAdvertisedPort, "Ranked:ChannelAdvertisedPort must be a port from 1 to 65535.");
        }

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
        builder.Services.AddSingleton<RoundScheduler>();
        builder.Services.AddHostedService(services => services.GetRequiredService<RoundScheduler>());
        if (options.ChannelEnabled)
        {
            // The certificate is read now, so a key the channel can't use fails the build rather than the first handshake.
            var credentials = ChannelCredentials.FromCertificate(certificate);
            builder.Services.AddSingleton<ChannelTokens<PlayerConnection>>();
            builder.Services.AddSingleton<ChannelBinder>();
            builder.Services.AddSingleton(services => new ChannelListener(
                new ChannelListenerOptions(address, options.ChannelPort ?? options.Port),
                credentials,
                services.GetRequiredService<ChannelBinder>(),
                services.GetRequiredService<ILogger<ChannelListener>>()));
        }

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
        app.Lifetime.ApplicationStopping.Register(listener.Dispose);
    }

    private static async Task AcceptAsync(HttpContext context)
    {
        if (!context.WebSockets.IsWebSocketRequest)
        {
            context.Response.StatusCode = StatusCodes.Status400BadRequest;
            return;
        }

        var services = context.RequestServices;
        var options = services.GetRequiredService<RankedServerOptions>();
        var listener = services.GetService<ChannelListener>();
        using WebSocket socket = await context.WebSockets.AcceptWebSocketAsync();
        var connection = new PlayerConnection(
            socket,
            options,
            services.GetRequiredService<IIdentityVerifier>(),
            services.GetRequiredService<IRoundStore>(),
            services.GetRequiredService<RoundScheduler>(),
            services.GetService<ChannelTokens<PlayerConnection>>(),
            listener is null ? 0 : options.ChannelAdvertisedPort ?? listener.Port,
            services.GetRequiredService<ILogger<PlayerConnection>>());
        await connection.RunAsync(services.GetRequiredService<IHostApplicationLifetime>().ApplicationStopping, context.RequestAborted);
    }
}
