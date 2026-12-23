using System;
using System.Security.Cryptography.X509Certificates;
using Microsoft.AspNetCore.Builder;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using PrecisionArena.Server;

// Options come from the "Ranked" section of appsettings.json, overridden by environment variables (Ranked__Port).
IConfiguration configuration = new ConfigurationBuilder()
    .SetBasePath(AppContext.BaseDirectory)
    .AddJsonFile("appsettings.json", optional: true)
    .AddEnvironmentVariables()
    .Build();
RankedServerOptions options = configuration.GetSection("Ranked").Get<RankedServerOptions>() ?? new RankedServerOptions();

// Any argument means "don't serve": a mistyped command must not start a server.
if (args.Length > 0)
{
    if (args[0] == "admin")
    {
        return AdminCli.Run(args[1..], options.DatabasePath, Console.Out, Console.Error);
    }

    Console.Error.WriteLine("usage: PrecisionArena.Server [admin <command>]");
    return AdminCli.Usage;
}

if (string.IsNullOrWhiteSpace(options.CertificatePath))
{
    Console.Error.WriteLine("Ranked:CertificatePath must point to a PFX file");
    return 1;
}

// Before the certificate and Steam: a database the server can't use stops it before it is seen anywhere.
RankedDatabase database;
try
{
    database = RankedDatabase.OpenForServer(options.DatabasePath);
}
catch (RankedDatabaseException e)
{
    Console.Error.WriteLine(e.Message);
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
    var store = new SqliteRoundStore(database);
    WebApplication app = RankedServerHost.Build(options, certificate, verifier, store);

    // Taken now: RunAsync disposes the services.
    RoundWriter writer = app.Services.GetRequiredService<RoundWriter>();
    await app.RunAsync();

    // Otherwise a save is stuck on the disk and still uses the store: it is left, and SQLite rolls that transaction back
    // at the next start.
    if (writer.HasFinished)
    {
        store.Dispose();
    }
}
finally
{
    verifier.Dispose();
    steam!.Dispose();
}

return 0;
