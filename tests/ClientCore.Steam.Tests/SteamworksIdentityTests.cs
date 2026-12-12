using System;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;
using Xunit;

namespace PrecisionArena.ClientCore.Steam.Tests;

public sealed class SteamworksIdentityTests
{
    private static readonly TimeSpan Long = TimeSpan.FromSeconds(30);

    [Theory]
    [InlineData("NoSteamClient", SteamStartFailure.SteamNotRunning)]
    [InlineData("NativeLibraryMissing", SteamStartFailure.NativeLibraryMissing)]
    [InlineData("VersionMismatch", SteamStartFailure.VersionMismatch)]
    [InlineData("Failed", SteamStartFailure.Other)]
    public void Each_failed_init_becomes_its_start_failure(string initName, SteamStartFailure expected)
    {
        var fake = new FakeSteam { InitResult = Enum.Parse<SteamInitResult>(initName), InitDetail = "why" };

        var e = Assert.Throws<SteamStartException>(() => new SteamworksIdentity(fake, false, Long));

        Assert.Equal(expected, e.Failure);
    }

    [Theory]
    [InlineData("NoSteamClient", "Steam isn't running. Start Steam and sign in, then try again.")]
    [InlineData("NativeLibraryMissing", "Steam's library (steam_api64.dll) is missing next to the program.")]
    [InlineData("VersionMismatch", "This Steam client is too old for the game. Update Steam and try again.")]
    [InlineData("Failed", "Steam could not start: why")]
    public void Each_start_failure_has_its_fixed_message(string initName, string message)
    {
        var fake = new FakeSteam { InitResult = Enum.Parse<SteamInitResult>(initName), InitDetail = "why" };

        Assert.Equal(message, Assert.Throws<SteamStartException>(() => new SteamworksIdentity(fake, false, Long)).Message);
    }

    [Fact]
    public void The_steam_id_is_the_signed_in_users()
    {
        using var identity = new SteamworksIdentity(new FakeSteam(), false, Long);

        Assert.Equal(76561198000000001UL, identity.SteamId);
    }

    [Fact]
    public async Task The_ticket_completes_when_steam_says_it_is_ready()
    {
        var fake = new FakeSteam();
        using var identity = new SteamworksIdentity(fake, false, Long);

        Task<byte[]> task = identity.GetTicketAsync(CancellationToken.None);
        identity.Pump();
        fake.Ready.Enqueue((fake.LastHandle, true));
        identity.Pump();

        Assert.True(task.IsCompleted);
        Assert.True(task.IsCompleted);
        Assert.Equal(fake.Ticket, await task);
    }

    [Fact]
    public async Task A_ready_signal_for_another_handle_is_ignored()
    {
        var fake = new FakeSteam();
        using var identity = new SteamworksIdentity(fake, false, Long);

        Task<byte[]> task = identity.GetTicketAsync(CancellationToken.None);
        identity.Pump();
        fake.Ready.Enqueue((fake.LastHandle + 50, true));
        identity.Pump();
        Assert.False(task.IsCompleted);
        fake.Ready.Enqueue((fake.LastHandle, true));
        identity.Pump();

        Assert.True(task.IsCompleted);
        Assert.True(task.IsCompleted);
        Assert.Equal(fake.Ticket, await task);
    }

    [Fact]
    public async Task A_ticket_steam_refuses_fails()
    {
        var fake = new FakeSteam();
        using var identity = new SteamworksIdentity(fake, false, Long);

        Task<byte[]> task = identity.GetTicketAsync(CancellationToken.None);
        identity.Pump();
        fake.Ready.Enqueue((fake.LastHandle, false));
        identity.Pump();

        Assert.True(task.IsCompleted);
        var e = await Assert.ThrowsAsync<InvalidOperationException>(() => task);
        Assert.Contains("Steam refused the ticket", e.Message, StringComparison.Ordinal);
        Assert.Equal([fake.LastHandle], fake.Cancelled);
    }

    [Fact]
    public async Task A_ticket_steam_never_answers_times_out()
    {
        var fake = new FakeSteam();
        using var identity = new SteamworksIdentity(fake, false, TimeSpan.FromMilliseconds(50));

        Task<byte[]> task = identity.GetTicketAsync(CancellationToken.None);
        PumpUntil(identity, task);

        Assert.True(task.IsCompleted);
        await Assert.ThrowsAsync<TimeoutException>(() => task);
        Assert.Equal([fake.LastHandle], fake.Cancelled);
    }

    [Fact]
    public async Task A_ticket_while_signed_out_fails_at_once()
    {
        var fake = new FakeSteam { LoggedOn = false };
        using var identity = new SteamworksIdentity(fake, false, Long);

        Task<byte[]> task = identity.GetTicketAsync(CancellationToken.None);
        identity.Pump();

        Assert.True(task.IsCompleted);
        var e = await Assert.ThrowsAsync<InvalidOperationException>(() => task);
        Assert.Equal("Steam is signed out. Sign in to Steam, then try again.", e.Message);
        Assert.Equal(0, fake.Requests);
    }

    [Fact]
    public async Task Signing_out_while_waiting_for_a_retry_fails_the_ticket()
    {
        var fake = new FakeSteam { ZeroHandles = int.MaxValue };
        using var identity = new SteamworksIdentity(fake, false, Long);

        Task<byte[]> task = identity.GetTicketAsync(CancellationToken.None);
        identity.Pump();
        fake.LoggedOn = false;
        PumpUntil(identity, task);

        Assert.True(task.IsCompleted);
        await Assert.ThrowsAsync<InvalidOperationException>(() => task);
    }

    [Fact]
    public async Task A_zero_handle_is_retried_until_steam_issues_a_ticket()
    {
        var fake = new FakeSteam { ZeroHandles = 2 };
        using var identity = new SteamworksIdentity(fake, false, Long);

        Task<byte[]> task = identity.GetTicketAsync(CancellationToken.None);
        DateTime until = DateTime.UtcNow.AddSeconds(5);
        while (fake.LastHandle == 0 && DateTime.UtcNow < until)
        {
            identity.Pump();
            Thread.Sleep(5);
        }

        Assert.NotEqual(0u, fake.LastHandle);
        fake.Ready.Enqueue((fake.LastHandle, true));
        identity.Pump();

        Assert.True(task.IsCompleted);
        Assert.Equal(fake.Ticket, await task);
        Assert.Equal(3, fake.Requests);
    }

    [Fact]
    public async Task A_zero_handle_forever_times_out()
    {
        var fake = new FakeSteam { ZeroHandles = int.MaxValue };
        using var identity = new SteamworksIdentity(fake, false, TimeSpan.FromMilliseconds(200));

        Task<byte[]> task = identity.GetTicketAsync(CancellationToken.None);
        PumpUntil(identity, task);

        Assert.True(task.IsCompleted);
        await Assert.ThrowsAsync<TimeoutException>(() => task);
        Assert.Empty(fake.Cancelled);
    }

    [Fact]
    public async Task A_caller_who_cancels_gives_back_the_handle()
    {
        var fake = new FakeSteam();
        using var identity = new SteamworksIdentity(fake, false, Long);
        using var cts = new CancellationTokenSource();

        Task<byte[]> task = identity.GetTicketAsync(cts.Token);
        identity.Pump();
        await cts.CancelAsync();
        identity.Pump();

        Assert.True(task.IsCompleted);
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => task);
        Assert.Equal([fake.LastHandle], fake.Cancelled);
    }

    [Fact]
    public async Task A_token_cancelled_before_the_call_asks_steam_for_nothing()
    {
        var fake = new FakeSteam();
        using var identity = new SteamworksIdentity(fake, false, Long);
        using var cts = new CancellationTokenSource();
        await cts.CancelAsync();

        Task<byte[]> task = identity.GetTicketAsync(cts.Token);
        identity.Pump();

        Assert.True(task.IsCompleted);
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => task);
        Assert.Equal(0, fake.Requests);
    }

    [Fact]
    public async Task Cancel_ticket_cancels_the_last_ticket_requested()
    {
        var fake = new FakeSteam();
        using var identity = new SteamworksIdentity(fake, false, Long);
        Task<byte[]> task = identity.GetTicketAsync(CancellationToken.None);
        identity.Pump();
        fake.Ready.Enqueue((fake.LastHandle, true));
        identity.Pump();
        Assert.True(task.IsCompleted);
        await task;

        identity.CancelTicket();
        identity.Pump();
        identity.CancelTicket();
        identity.Pump();

        Assert.Equal([fake.LastHandle], fake.Cancelled);
    }

    [Fact]
    public async Task Cancel_ticket_fails_a_pending_ticket_and_cancels_it_once()
    {
        var fake = new FakeSteam();
        using var identity = new SteamworksIdentity(fake, false, Long);
        Task<byte[]> task = identity.GetTicketAsync(CancellationToken.None);
        identity.Pump();

        identity.CancelTicket();
        identity.Pump();

        Assert.True(task.IsCompleted);
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => task);
        Assert.Equal([fake.LastHandle], fake.Cancelled);
    }

    [Fact]
    public void Cancel_ticket_with_no_ticket_does_nothing()
    {
        var fake = new FakeSteam();
        using var identity = new SteamworksIdentity(fake, false, Long);

        identity.CancelTicket();
        identity.Pump();

        Assert.Empty(fake.Cancelled);
    }

    [Fact]
    public async Task Dispose_fails_a_pending_ticket_and_refuses_new_ones()
    {
        var fake = new FakeSteam();
        var identity = new SteamworksIdentity(fake, false, Long);
        Task<byte[]> task = identity.GetTicketAsync(CancellationToken.None);
        identity.Pump();

        identity.Dispose();

        Assert.True(task.IsCompleted);
        await Assert.ThrowsAsync<ObjectDisposedException>(() => task);
        await Assert.ThrowsAsync<ObjectDisposedException>(() => identity.GetTicketAsync(CancellationToken.None));
        identity.CancelTicket();
        identity.Pump();
    }

    [Fact]
    public async Task Dispose_fails_a_request_the_pump_never_began()
    {
        var fake = new FakeSteam();
        var identity = new SteamworksIdentity(fake, false, Long);
        Task<byte[]> task = identity.GetTicketAsync(CancellationToken.None);

        identity.Dispose();

        Assert.True(task.IsCompleted);
        Assert.True(task.IsCompleted);
        await Assert.ThrowsAsync<ObjectDisposedException>(() => task);
        Assert.Equal(0, fake.Requests);
    }

    [Fact]
    public void Dispose_shuts_steam_down_once()
    {
        var fake = new FakeSteam();
        var identity = new SteamworksIdentity(fake, false, Long);

        identity.Dispose();
        identity.Dispose();

        Assert.Equal(1, fake.Shutdowns);
    }

    [Fact]
    public async Task A_running_pump_delivers_the_ticket_off_its_own_thread()
    {
        var fake = new FakeSteam { ReadyOnRequest = true };
        using var identity = new SteamworksIdentity(fake, true, Long);

        byte[] ticket = await identity.GetTicketAsync(CancellationToken.None).WaitAsync(TimeSpan.FromSeconds(10));

        Assert.Equal(fake.Ticket, ticket);
    }

    private static void PumpUntil(SteamworksIdentity identity, Task task)
    {
        DateTime until = DateTime.UtcNow.AddSeconds(10);
        while (!task.IsCompleted && DateTime.UtcNow < until)
        {
            identity.Pump();
            Thread.Sleep(5);
        }
    }

    private sealed class FakeSteam : ISteamClientApi
    {
        private uint _next = 6;
        private readonly object _gate = new();

        public SteamInitResult InitResult { get; set; } = SteamInitResult.Ok;
        public string InitDetail { get; set; } = string.Empty;
        public bool LoggedOn { get; set; } = true;
        public int ZeroHandles { get; set; }
        public bool ReadyOnRequest { get; set; }
        public int Requests { get; private set; }
        public int Shutdowns { get; private set; }
        public uint LastHandle { get; private set; }
        public byte[] Ticket { get; } = [1, 2, 3, 4, 5];
        public List<uint> Cancelled { get; } = new();
        public Queue<(uint Handle, bool Ok)> Ready { get; } = new();

        public ulong SteamId => 76561198000000001UL;

        public event Action<uint, bool>? TicketReady;

        public SteamInitResult Init(out string detail)
        {
            detail = InitDetail;
            return InitResult;
        }

        public uint RequestTicket(byte[] buffer, out int length)
        {
            Requests++;
            if (ZeroHandles > 0)
            {
                ZeroHandles--;
                length = 0;
                return 0;
            }

            Ticket.CopyTo(buffer, 0);
            length = Ticket.Length;
            LastHandle = _next++;
            if (ReadyOnRequest)
            {
                lock (_gate)
                {
                    Ready.Enqueue((LastHandle, true));
                }
            }

            return LastHandle;
        }

        public void CancelTicket(uint handle) => Cancelled.Add(handle);

        public void RunCallbacks()
        {
            while (true)
            {
                (uint Handle, bool Ok) item;
                lock (_gate)
                {
                    if (!Ready.TryDequeue(out item))
                    {
                        return;
                    }
                }

                TicketReady?.Invoke(item.Handle, item.Ok);
            }
        }

        public void Shutdown() => Shutdowns++;
    }
}
