using System;
using System.Security.Cryptography.X509Certificates;
using Microsoft.AspNetCore.Builder;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using PrecisionArena.Server;

// Options come from the "Ranked" section of appsettings.json, overridden by environment variables (Ranked__Port).
IConfiguration configuration;
try
{
    configuration = new ConfigurationBuilder()
        .SetBasePath(AppContext.BaseDirectory)
        .AddJsonFile("appsettings.json", optional: true)
        .AddEnvironmentVariables()
        .Build();
}
catch (Exception) when (args.Length > 0)
{
    Console.Error.WriteLine("Could not load the ranked configuration.");
    return 1;
}

// Only a launch without arguments starts the host. Even a mistyped command stays local.
if (args.Length > 0)
{
    string[] command = args[0] == "admin" ? args[1..] : [];
    return AdminCommand.Run(command, configuration["Ranked:DatabasePath"] ?? "", Console.Out, Console.Error);
}

RankedServerOptions options = configuration.GetSection("Ranked").Get<RankedServerOptions>() ?? new RankedServerOptions();

if (string.IsNullOrWhiteSpace(options.CertificatePath))
{
    Console.Error.WriteLine("Ranked:CertificatePath must point to a PFX file");
    return 1;
}

// Exportable: the round channel hands the same key to BouncyCastle for DTLS.
using X509Certificate2 certificate = X509CertificateLoader.LoadPkcs12FromFile(
    options.CertificatePath, options.CertificatePassword, X509KeyStorageFlags.Exportable);

// Ranked sign-in is Steam's: the game server logs on anonymously and checks every ticket. Without Steam the server won't start.
string version = (typeof(RankedServerOptions).Assembly.GetName().Version ?? new Version(1, 0, 0, 0)).ToString(4);
if (!SteamworksGameServerApi.TryStart(SteamIdentityVerifier.SpacewarAppId, (ushort)options.Port, version, out SteamworksGameServerApi? steam, out string steamError))
{
    Console.Error.WriteLine($"Steam could not start: {steamError}");
    return 1;
}

using ILoggerFactory loggerFactory = LoggerFactory.Create(b => b.AddConsole());
var verifier = new SteamIdentityVerifier(steam!, SteamIdentityVerifier.SpacewarAppId, loggerFactory.CreateLogger<SteamIdentityVerifier>());
verifier.Start();
try
{
    WebApplication app = RankedServerHost.Build(options, certificate, verifier, new InMemoryRoundStore());
    var shutdown = app.Services.GetRequiredService<ShutdownStatus>();
    await app.RunAsync();
    return shutdown.Failed ? 1 : 0;
}
finally
{
    verifier.Dispose();
    steam!.Dispose();
}
