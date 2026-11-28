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

/// <summary>Builds the Kestrel host: TLS 1.2+ on one HTTP/1 endpoint, and WebSockets only on the ranked path.</summary>
public static class RankedServerHost
{
    public static WebApplication Build(RankedServerOptions options, X509Certificate2 certificate, IIdentityVerifier verifier, IRoundStore store)
    {
        ArgumentNullException.ThrowIfNull(options);
        ArgumentNullException.ThrowIfNull(certificate);
        ArgumentNullException.ThrowIfNull(verifier);
        ArgumentNullException.ThrowIfNull(store);

        var builder = WebApplication.CreateBuilder(new WebApplicationOptions { ContentRootPath = AppContext.BaseDirectory });
        builder.WebHost.ConfigureKestrel(kestrel => kestrel.Listen(IPAddress.Parse(options.ListenAddress), options.Port, listen =>
        {
            listen.Protocols = HttpProtocols.Http1;
            listen.UseHttps(certificate, https => https.SslProtocols = SslProtocols.Tls12 | SslProtocols.Tls13);
        }));
        builder.Services.AddSingleton(options);
        builder.Services.AddSingleton(verifier);
        builder.Services.AddSingleton(store);
        builder.Services.AddSingleton<RoundScheduler>();
        builder.Services.AddHostedService(services => services.GetRequiredService<RoundScheduler>());

        var app = builder.Build();
        app.UseWebSockets(new WebSocketOptions { KeepAliveInterval = TimeSpan.Zero });
        app.Map(RankedProtocol.Path, (RequestDelegate)AcceptAsync);
        return app;
    }

    private static async Task AcceptAsync(HttpContext context)
    {
        if (!context.WebSockets.IsWebSocketRequest)
        {
            context.Response.StatusCode = StatusCodes.Status400BadRequest;
            return;
        }

        var services = context.RequestServices;
        using WebSocket socket = await context.WebSockets.AcceptWebSocketAsync();
        var connection = new PlayerConnection(
            socket,
            services.GetRequiredService<RankedServerOptions>(),
            services.GetRequiredService<IIdentityVerifier>(),
            services.GetRequiredService<IRoundStore>(),
            services.GetRequiredService<RoundScheduler>(),
            services.GetRequiredService<ILogger<PlayerConnection>>());
        await connection.RunAsync(services.GetRequiredService<IHostApplicationLifetime>().ApplicationStopping, context.RequestAborted);
    }
}
