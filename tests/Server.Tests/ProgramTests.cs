using System;
using System.Diagnostics;
using System.Threading;
using System.Threading.Tasks;
using PrecisionArena.Ranked.TestSupport;
using Xunit;

namespace PrecisionArena.Server.Tests;

public class ProgramTests
{
    [Theory]
    [InlineData(AdminCli.NoDatabase, "admin", "stats")]
    [InlineData(AdminCli.Usage, "nope")]
    public async Task Arguments_never_start_the_server(int expected, params string[] args)
    {
        using var folder = new TempFolder();
        var start = new ProcessStartInfo(Environment.GetEnvironmentVariable("DOTNET_HOST_PATH") ?? "dotnet") { RedirectStandardError = true };
        start.ArgumentList.Add(typeof(RankedServerOptions).Assembly.Location);
        foreach (string arg in args)
        {
            start.ArgumentList.Add(arg);
        }

        // Without a certificate a server that did try to start stops at once.
        start.Environment.Remove("Ranked__CertificatePath");
        start.Environment["Ranked__DatabasePath"] = folder.File("missing.db");

        using Process process = Process.Start(start)!;
        using var timeout = new CancellationTokenSource(10_000);
        try
        {
            string error = await process.StandardError.ReadToEndAsync(timeout.Token);
            await process.WaitForExitAsync(timeout.Token);

            Assert.True(process.ExitCode == expected, $"exit {process.ExitCode}: {error}");
        }
        finally
        {
            process.Kill(entireProcessTree: true); // does nothing once it has exited
        }
    }
}
