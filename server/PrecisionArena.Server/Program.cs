using System;
using System.Security.Cryptography.X509Certificates;
using Microsoft.AspNetCore.Builder;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using PrecisionArena.Server;

// Startup exceptions can contain paths, credentials or SQL details. Report only the failed step.
string diagnostic = "Could not load the ranked configuration.";
try
{
    var configuration = new ConfigurationBuilder()
        .SetBasePath(AppContext.BaseDirectory)
        .AddJsonFile("appsettings.json", optional: true)
        .AddEnvironmentVariables()
        .Build();

    // Only a launch without arguments starts the host. Even a mistyped command stays local.
    if (args.Length > 0)
    {
        string[] command = args[0] == "admin" ? args[1..] : [];
        return AdminCommand.Run(
            command, configuration["Ranked:DatabasePath"] ?? "", Console.Out, Console.Error,
            configuration.GetSection("Ranked:Review"));
    }

    var options = configuration.GetSection("Ranked").Get<RankedServerOptions>() ?? new RankedServerOptions();

    diagnostic = "Could not initialize ranked storage. Check the absolute Ranked:DatabasePath, access and maintenance lock.";
    var database = new RankedDatabase(options.DatabasePath);
    // Keep confirmed erasure and other servers out until the host has drained and shut down.
    using var lease = database.AcquireMaintenance();
    if (options.RequireExistingDatabase)
    {
        database.InitializeExisting();
    }
    else
    {
        database.Initialize();
    }

    diagnostic = "Could not load the ranked certificate. Check Ranked:CertificatePath and the PFX password.";
    if (string.IsNullOrWhiteSpace(options.CertificatePath))
    {
        Console.Error.WriteLine(diagnostic);
        return 1;
    }

    // Exportable: the round channel hands the same key to BouncyCastle for DTLS.
    using var certificate = X509CertificateLoader.LoadPkcs12FromFile(
        options.CertificatePath, options.CertificatePassword, X509KeyStorageFlags.Exportable);

    diagnostic = "Steam could not start. Check the Steam game server installation.";
    string version = (typeof(RankedServerOptions).Assembly.GetName().Version ?? new Version(1, 0, 0, 0)).ToString(4);
    if (!SteamworksGameServerApi.TryStart(SteamIdentityVerifier.SpacewarAppId, (ushort)options.Port, version, out var steam, out _))
    {
        Console.Error.WriteLine(diagnostic);
        return 1;
    }

    using var api = steam!;
    using ILoggerFactory loggerFactory = LoggerFactory.Create(b => b.AddConsole());
    using var verifier = new SteamIdentityVerifier(api, loggerFactory.CreateLogger<SteamIdentityVerifier>());
    verifier.Start();

    diagnostic = "The ranked host failed. Check the server configuration and listening ports.";
    WebApplication app = RankedServerHost.Build(options, certificate, verifier, new RankedStore(database));
    var shutdown = app.Services.GetRequiredService<ShutdownStatus>();
    await app.RunAsync();
    return shutdown.Failed ? 1 : 0;
}
catch (Exception)
{
    Console.Error.WriteLine(diagnostic);
    return 1;
}
