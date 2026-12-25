using System;
using System.Linq;
using System.Net;
using System.Threading.Tasks;
using PrecisionArena.Server;
using Xunit;

namespace PrecisionArena.Server.Tests;

public sealed class TcpAdmissionTests
{
    [Fact]
    public void Mapped_and_native_IPs_share_a_slot()
    {
        var gate = new TcpAdmission(2, 1);
        var first = Assert.IsAssignableFrom<IDisposable>(gate.TryAcquire(IPAddress.Loopback));
        Assert.Null(gate.TryAcquire(IPAddress.Loopback.MapToIPv6()));
        using var unknown = gate.TryAcquire(null);
        Assert.NotNull(unknown);
        Assert.Null(gate.TryAcquire(IPAddress.Parse("127.0.0.2")));

        first.Dispose();
        Assert.Null(gate.TryAcquire(null));
        using var next = gate.TryAcquire(IPAddress.Loopback);
        Assert.NotNull(next);

        first.Dispose();
        Assert.Null(gate.TryAcquire(IPAddress.Loopback));
        Assert.Null(gate.TryAcquire(IPAddress.Parse("127.0.0.2")));
    }

    [Fact]
    public async Task Global_limit_is_atomic()
    {
        var gate = new TcpAdmission(8, 1);
        var start = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var attempts = Enumerable.Range(1, 16).Select(async i =>
        {
            var peer = IPAddress.Parse($"127.0.0.{i}");
            await start.Task.ConfigureAwait(false);
            return gate.TryAcquire(peer);
        }).ToArray();

        // Start together and hold all winning leases until every attempt has finished.
        start.SetResult();
        var leases = await Task.WhenAll(attempts).WaitAsync(TimeSpan.FromSeconds(5));
        try
        {
            Assert.Equal(8, leases.Count(lease => lease is not null));
        }
        finally
        {
            foreach (var lease in leases)
            {
                lease?.Dispose();
            }
        }
    }
}
