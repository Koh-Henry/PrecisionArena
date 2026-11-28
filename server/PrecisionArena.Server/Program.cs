using System;
using System.Security.Cryptography.X509Certificates;
using Microsoft.AspNetCore.Builder;
using Microsoft.Extensions.Configuration;
using PrecisionArena.Server;

// Options come from the "Ranked" section of appsettings.json, overridden by environment variables (Ranked__Port).
IConfiguration configuration = new ConfigurationBuilder()
    .SetBasePath(AppContext.BaseDirectory)
    .AddJsonFile("appsettings.json", optional: true)
    .AddEnvironmentVariables()
    .Build();
RankedServerOptions options = configuration.GetSection("Ranked").Get<RankedServerOptions>() ?? new RankedServerOptions();

if (string.IsNullOrWhiteSpace(options.CertificatePath))
{
    Console.Error.WriteLine("Ranked:CertificatePath must point to a PFX file");
    return 1;
}

using X509Certificate2 certificate = X509CertificateLoader.LoadPkcs12FromFile(options.CertificatePath, options.CertificatePassword);

// Until Steam login exists the server fails closed: it signs nobody in.
WebApplication app = RankedServerHost.Build(options, certificate, new UnavailableIdentityVerifier(), new InMemoryRoundStore());
await app.RunAsync();
return 0;
