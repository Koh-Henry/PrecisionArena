using System;
using System.Net;
using System.Threading;
using System.Threading.Tasks;
using PrecisionArena.Protocol;
using PrecisionArena.Server;
using Xunit;

namespace PrecisionArena.Server.Tests;

public class ConnectionRegistryTests
{
    private const ulong Player = 76561198000000001;
    private static readonly TimeSpan Timeout = TimeSpan.FromSeconds(5);
    private static readonly IPAddress Address = IPAddress.Parse("203.0.113.7");

    private sealed class Connection;

    [Fact]
    public void Rounds_over_the_cap_are_refused_and_ending_one_frees_a_slot()
    {
        var registry = new ConnectionRegistry<Connection>(64, 4, 2);
        Assert.True(registry.TryStartRound());
        Assert.True(registry.TryStartRound());
        Assert.False(registry.TryStartRound());
        Assert.Equal(2, registry.RunningRounds);

        registry.EndRound();

        Assert.Equal(1, registry.RunningRounds);
        Assert.True(registry.TryStartRound());
    }

    [Fact]
    public void Ending_a_round_that_was_never_started_throws()
    {
        var registry = new ConnectionRegistry<Connection>(64, 4, 2);
        Assert.Throws<InvalidOperationException>(registry.EndRound);
        Assert.Equal(0, registry.RunningRounds);
    }

    [Fact]
    public void Draining_refuses_admissions_with_serverShutdown_and_new_rounds()
    {
        var registry = new ConnectionRegistry<Connection>(64, 4, 32);
        Assert.True(registry.TryStartRound());
        Assert.False(registry.IsDraining);
        Assert.False(registry.DrainStarted.IsCancellationRequested);

        registry.BeginDrain();
        registry.BeginDrain();

        Assert.True(registry.IsDraining);
        Assert.True(registry.DrainStarted.IsCancellationRequested);
        Assert.False(registry.TryAdmit(Address, out var admission, out string? refusal));
        Assert.Null(admission);
        Assert.Equal(RankedErrorCodes.ServerShutdown, refusal);
        Assert.False(registry.TryStartRound());

        // The round already running keeps its place until it ends, and the drain isn't over.
        Assert.Equal(1, registry.RunningRounds);
        Assert.False(registry.DrainEnded.IsCancellationRequested);

        registry.EndDrain();
        registry.EndDrain();

        Assert.True(registry.DrainEnded.IsCancellationRequested);
    }

    [Fact]
    public async Task When_no_rounds_completes_once_the_last_round_ends()
    {
        var registry = new ConnectionRegistry<Connection>(64, 4, 32);
        Assert.True(registry.WhenNoRoundsAsync(CancellationToken.None).IsCompletedSuccessfully);
        Assert.True(registry.TryStartRound());
        Assert.True(registry.TryStartRound());
        registry.BeginDrain();
        Task noRounds = registry.WhenNoRoundsAsync(CancellationToken.None);

        registry.EndRound();
        Assert.False(noRounds.IsCompleted);

        registry.EndRound();
        await noRounds.WaitAsync(Timeout);
    }

    [Fact]
    public async Task Waiting_for_no_rounds_stops_when_cancelled()
    {
        var registry = new ConnectionRegistry<Connection>(64, 4, 32);
        Assert.True(registry.TryStartRound());
        using var cancel = new CancellationTokenSource();
        Task noRounds = registry.WhenNoRoundsAsync(cancel.Token);

        await cancel.CancelAsync();

        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => noRounds.WaitAsync(Timeout));
        registry.EndRound();
        Assert.Equal(0, registry.RunningRounds);
    }

    [Fact]
    public void The_drain_tokens_are_cancelled_outside_the_registrys_lock()
    {
        var registry = new ConnectionRegistry<Connection>(64, 4, 32);
        int reached = 0;

        // Another thread stands in for one holding a connection's lock, which the callback waits for, as it calls in.
        void CallInFromAnotherThread()
        {
            var other = new Thread(() =>
            {
                _ = registry.RunningRounds;
                Interlocked.Increment(ref reached);
            })
            { IsBackground = true };
            other.Start();
            other.Join(Timeout);
        }

        using var started = registry.DrainStarted.Register(CallInFromAnotherThread);
        using var ended = registry.DrainEnded.Register(CallInFromAnotherThread);

        registry.BeginDrain();
        Assert.Equal(1, Volatile.Read(ref reached));
        registry.EndDrain();
        Assert.Equal(2, Volatile.Read(ref reached));
    }

    [Fact]
    public void A_fifth_admission_from_one_address_is_refused_with_busy()
    {
        var registry = new ConnectionRegistry<Connection>(64, 4, 32);
        for (int i = 0; i < 4; i++)
        {
            Assert.True(registry.TryAdmit(Address, out _, out _));
        }

        Assert.False(registry.TryAdmit(Address, out var admission, out string? refusal));
        Assert.Null(admission);
        Assert.Equal(RankedErrorCodes.Busy, refusal);
        Assert.True(registry.TryAdmit(IPAddress.Parse("203.0.113.8"), out _, out _));
        Assert.Equal(5, registry.OpenConnections);
    }

    [Fact]
    public void Admissions_over_the_total_are_refused_with_busy()
    {
        var registry = new ConnectionRegistry<Connection>(2, 10, 32);
        Assert.True(registry.TryAdmit(IPAddress.Parse("203.0.113.1"), out _, out _));
        Assert.True(registry.TryAdmit(IPAddress.Parse("203.0.113.2"), out _, out _));

        Assert.False(registry.TryAdmit(IPAddress.Parse("203.0.113.3"), out _, out string? refusal));
        Assert.Equal(RankedErrorCodes.Busy, refusal);
        Assert.Equal(2, registry.OpenConnections);
    }

    [Fact]
    public void Disposing_an_admission_frees_its_place()
    {
        var registry = new ConnectionRegistry<Connection>(64, 1, 32);
        Assert.True(registry.TryAdmit(Address, out var first, out _));
        Assert.False(registry.TryAdmit(Address, out _, out _));

        first.Dispose();

        Assert.Equal(0, registry.OpenConnections);
        Assert.True(registry.TryAdmit(Address, out _, out _));
    }

    [Fact]
    public void Disposing_an_admission_twice_frees_one_place()
    {
        var registry = new ConnectionRegistry<Connection>(64, 2, 32);
        Assert.True(registry.TryAdmit(Address, out var first, out _));
        Assert.True(registry.TryAdmit(Address, out _, out _));

        first.Dispose();
        first.Dispose();

        Assert.Equal(1, registry.OpenConnections);
        Assert.True(registry.TryAdmit(Address, out _, out _));
        Assert.False(registry.TryAdmit(Address, out _, out _));
    }

    [Fact]
    public void An_ipv4_mapped_address_counts_as_its_ipv4_address()
    {
        var registry = new ConnectionRegistry<Connection>(64, 2, 32);
        Assert.True(registry.TryAdmit(Address, out _, out _));
        Assert.True(registry.TryAdmit(Address.MapToIPv6(), out _, out _));

        Assert.False(registry.TryAdmit(Address.MapToIPv6(), out _, out string? refusal));
        Assert.Equal(RankedErrorCodes.Busy, refusal);
        Assert.False(registry.TryAdmit(Address, out _, out _));
    }

    [Fact]
    public void Signing_in_twice_returns_the_displaced_connection()
    {
        var registry = new ConnectionRegistry<Connection>(64, 4, 32);
        var a = new Connection();
        var b = new Connection();

        Assert.Null(registry.SignIn(Player, a));
        Assert.Same(a, registry.SignIn(Player, b));
    }

    [Fact]
    public void Signing_out_a_displaced_connection_keeps_the_new_one()
    {
        var registry = new ConnectionRegistry<Connection>(64, 4, 32);
        var a = new Connection();
        var b = new Connection();
        var c = new Connection();
        registry.SignIn(Player, a);
        registry.SignIn(Player, b);

        registry.SignOut(Player, a);

        Assert.Same(b, registry.SignIn(Player, c));
    }

    [Fact]
    public void Signing_out_the_own_connection_frees_the_steam_id()
    {
        var registry = new ConnectionRegistry<Connection>(64, 4, 32);
        var a = new Connection();
        registry.SignIn(Player, a);

        registry.SignOut(Player, a);

        Assert.Null(registry.SignIn(Player, new Connection()));
    }

    [Fact]
    public void SignedIn_lists_each_players_current_connection()
    {
        var registry = new ConnectionRegistry<Connection>(64, 4, 32);
        var a = new Connection();
        var b = new Connection();
        var other = new Connection();
        registry.SignIn(Player, a);
        registry.SignIn(Player + 1, other);
        var before = registry.SignedIn();

        registry.SignIn(Player, b);

        var after = registry.SignedIn();
        Assert.Equal(2, after.Count);
        Assert.Contains(b, after);
        Assert.Contains(other, after);
        Assert.Contains(a, before); // a copy: later sign-ins don't change it

        registry.SignOut(Player, b);

        Assert.Same(other, Assert.Single(registry.SignedIn()));
    }

    [Theory]
    [InlineData(0, 4, 32)]
    [InlineData(64, 0, 32)]
    [InlineData(64, 4, 0)]
    public void A_cap_below_one_is_refused(int maxConnections, int maxConnectionsPerAddress, int maxRounds) =>
        Assert.Throws<ArgumentOutOfRangeException>(() => new ConnectionRegistry<Connection>(maxConnections, maxConnectionsPerAddress, maxRounds));
}
