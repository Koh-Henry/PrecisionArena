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
    public void Ranked_start_releases_a_partially_initialized_runtime()
    {
        var fake = new FakeSteam { ReadIdFailure = new EntryPointNotFoundException("private native detail") };
        var error = Assert.Throws<RankedEnvironmentException>(() => SteamworksIdentity.StartRanked(fake));
        Assert.Equal("missingRuntime", error.Code);
        Assert.Equal(1, fake.Shutdowns);
    }

    [Theory]
    [InlineData("NoSteamClient", "steamClosed")]
    [InlineData("NativeLibraryMissing", "missingRuntime")]
    [InlineData("VersionMismatch", "missingRuntime")]
    [InlineData("Failed", "authenticationUnavailable")]
    public void Ranked_start_translates_failures_without_native_details(string initName, string expected)
    {
        var fake = new FakeSteam { InitResult = Enum.Parse<SteamInitResult>(initName), InitDetail = "private native detail" };
        var error = Assert.Throws<RankedEnvironmentException>(() => SteamworksIdentity.StartRanked(fake));
        Assert.Equal(expected, error.Code);
        Assert.DoesNotContain(fake.InitDetail, error.Message);
        Assert.Equal(0, fake.Shutdowns);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void Missing_or_incompatible_library_is_reported_by_type(bool wrapped)
    {
        Exception error = new BadImageFormatException("private native detail");
        var fake = new FakeSteam { InitFailure = wrapped ? new TypeInitializationException("native", error) : error };
        var failure = Assert.Throws<RankedEnvironmentException>(() => SteamworksIdentity.StartRanked(fake));
        Assert.Equal("missingRuntime", failure.Code);
        Assert.DoesNotContain("private native detail", failure.Message);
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
        var e = await Assert.ThrowsAsync<SteamSignedOutException>(() => task);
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
        await Assert.ThrowsAsync<SteamSignedOutException>(() => task);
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
    public async Task Steam_shutdown_revokes_a_delivered_ticket_on_the_pump_before_owner_disposal()
    {
        var fake = new FakeSteam { ReadyOnRequest = true };
        var identity = new SteamworksIdentity(fake, false, Long);
        var ticket = identity.GetTicketAsync(default);
        identity.Pump();
        Assert.Equal(fake.Ticket, await ticket);

        fake.RequestShutdown = true;
        identity.Pump();

        Assert.Equal([fake.LastHandle], fake.Cancelled);
        Assert.Equal(fake.RequestThread, fake.CancelThread);
        Assert.Equal(0, fake.Shutdowns);
        var retry = identity.GetTicketAsync(default);
        Assert.True(retry.IsFaulted);
        Assert.Equal(RankedEnvironmentException.SteamClosed,
            (await Assert.ThrowsAsync<RankedEnvironmentException>(() => retry)).Code);
        identity.CancelTicket();
        identity.Pump();
        identity.Dispose();
        Assert.Equal(1, fake.Requests);
        Assert.Equal(1, fake.CancelsAtShutdown);
        Assert.Equal(1, fake.Shutdowns);
    }

    [Fact]
    public async Task Steam_shutdown_rejects_pending_ticket_and_ignores_a_late_ready_callback()
    {
        var fake = new FakeSteam();
        using var identity = new SteamworksIdentity(fake, false, Long);
        var pending = identity.GetTicketAsync(default);
        identity.Pump();
        fake.Ready.Enqueue((fake.LastHandle, true));
        fake.RequestShutdown = true;
        identity.Pump();

        Assert.True(pending.IsFaulted);
        Assert.Equal(RankedEnvironmentException.SteamClosed,
            (await Assert.ThrowsAsync<RankedEnvironmentException>(() => pending)).Code);
        Assert.Equal([fake.LastHandle], fake.Cancelled);
    }

    [Fact]
    public async Task A_failure_on_the_first_callback_rejects_future_tickets_without_exposing_native_details()
    {
        var fake = new FakeSteam { CallbackFailure = new EntryPointNotFoundException("private native detail") };
        var identity = new SteamworksIdentity(fake, false, Long);
        identity.Pump();

        var ticket = identity.GetTicketAsync(default);
        Assert.True(ticket.IsFaulted);
        var error = await Assert.ThrowsAsync<RankedEnvironmentException>(() => ticket);
        Assert.Equal("missingRuntime", error.Code);
        Assert.DoesNotContain("private native detail", error.Message);
        var friends = identity.GetImmediateFriendsAsync(default);
        var name = identity.GetNameAsync(9, default);
        identity.Pump();
        Assert.True(friends.IsFaulted);
        await Assert.ThrowsAsync<InvalidOperationException>(() => friends);
        Assert.True(name.IsCompletedSuccessfully);
        Assert.Null(await name);
        Assert.Empty(fake.SocialThreads);
        Assert.Equal(0, fake.Requests);
        Assert.Equal(1, fake.CallbackRuns);
        Assert.Equal(0, fake.Shutdowns);
        identity.Dispose();
        identity.Dispose();
        Assert.Equal(1, fake.Shutdowns);
        await Assert.ThrowsAsync<ObjectDisposedException>(() => identity.GetTicketAsync(default));
    }

    [Fact]
    public async Task Callback_failure_settles_pending_and_queued_work_and_cancels_the_ticket_once()
    {
        var fake = new FakeSteam();
        var identity = new SteamworksIdentity(fake, false, Long);
        var pending = identity.GetTicketAsync(default);
        var name = identity.GetNameAsync(9, default);
        identity.Pump();
        Assert.False(pending.IsCompleted);
        Assert.False(name.IsCompleted);
        int calls = fake.SocialThreads.Count;
        var queued = identity.GetNameAsync(10, default);
        var friends = identity.GetImmediateFriendsAsync(default);
        fake.CallbackFailure = new InvalidOperationException("private native detail");
        identity.Pump();

        Assert.True(pending.IsFaulted);
        var error = await Assert.ThrowsAsync<RankedEnvironmentException>(() => pending);
        Assert.Equal("authenticationUnavailable", error.Code);
        Assert.DoesNotContain("private native detail", error.Message);
        Assert.Equal([fake.LastHandle], fake.Cancelled);
        Assert.True(name.IsCompletedSuccessfully);
        Assert.True(queued.IsCompletedSuccessfully);
        Assert.Null(await name);
        Assert.Null(await queued);
        Assert.True(friends.IsFaulted);
        await Assert.ThrowsAsync<InvalidOperationException>(() => friends);
        Assert.Equal(calls, fake.SocialThreads.Count);
        Assert.Equal(0, fake.Shutdowns);
        identity.CancelTicket();
        identity.Pump();
        identity.Dispose();
        Assert.Equal(2, fake.CallbackRuns);
        Assert.Equal(1, fake.CancelsAtShutdown);
        Assert.Equal(1, fake.Shutdowns);
    }

    [Fact]
    public async Task Callback_failure_still_allows_pump_cancellation_and_owner_shutdown()
    {
        var fake = new FakeSteam { ReadyOnRequest = true };
        var identity = new SteamworksIdentity(fake, false, Long);
        var ticket = identity.GetTicketAsync(default);
        // A dedicated manual pump keeps any regression observable through the task.
        await Task.Factory.StartNew(() =>
        {
            identity.Pump();
            Assert.True(ticket.IsCompletedSuccessfully);
            fake.CallbackFailure = new InvalidOperationException("private native detail");
            identity.Pump();
            identity.CancelTicket();
            identity.Pump();
        }, CancellationToken.None, TaskCreationOptions.LongRunning | TaskCreationOptions.RunContinuationsAsynchronously,
            TaskScheduler.Default).WaitAsync(Long);

        Assert.Equal(fake.Ticket, await ticket);
        Assert.Equal(0, fake.Shutdowns);
        Assert.Equal([fake.LastHandle], fake.Cancelled);
        Assert.Equal(fake.RequestThread, fake.CancelThread);
        Assert.NotEqual(Environment.CurrentManagedThreadId, fake.CancelThread);
        identity.Dispose();
        Assert.Equal(1, fake.CancelsAtShutdown);
        Assert.Equal(1, fake.Shutdowns);
    }

    [Fact]
    public async Task A_native_ticket_failure_does_not_escape_the_callback_pump()
    {
        var fake = new FakeSteam { TicketFailure = new EntryPointNotFoundException("private native detail") };
        using var identity = new SteamworksIdentity(fake, false, Long);
        var ticket = identity.GetTicketAsync(default);
        identity.Pump();

        Assert.True(ticket.IsFaulted);
        var error = await Assert.ThrowsAsync<InvalidOperationException>(() => ticket);
        Assert.DoesNotContain("private native detail", error.Message);
    }

    [Fact]
    public async Task Shutdown_still_runs_if_the_native_cancel_fails()
    {
        var fake = new FakeSteam { ReadyOnRequest = true, CancelFailure = new InvalidOperationException("private native detail") };
        var identity = new SteamworksIdentity(fake, false, Long);
        var ticket = identity.GetTicketAsync(default);
        identity.Pump();
        Assert.True(ticket.IsCompletedSuccessfully);
        await ticket;

        identity.CancelTicket();
        identity.Dispose();

        Assert.Equal(1, fake.Shutdowns);
    }

    [Fact]
    public async Task Shutdown_cancels_an_issued_ticket_even_before_the_next_pump()
    {
        var fake = new FakeSteam { ReadyOnRequest = true };
        var identity = new SteamworksIdentity(fake, false, Long);
        Task<byte[]> ticket = identity.GetTicketAsync(default);
        identity.Pump();
        Assert.True(ticket.IsCompletedSuccessfully);
        await ticket;

        identity.CancelTicket();
        identity.Dispose();
        identity.Dispose();

        Assert.Equal([fake.LastHandle], fake.Cancelled);
        Assert.Equal(1, fake.CancelsAtShutdown);
        Assert.Equal(1, fake.Shutdowns);
    }

    [Fact]
    public async Task The_last_native_cancel_runs_on_the_pump_before_shutdown()
    {
        var fake = new FakeSteam { ReadyOnRequest = true };
        var identity = new SteamworksIdentity(fake, true, Long);
        await identity.GetTicketAsync(default).WaitAsync(Long);

        identity.Dispose();

        Assert.Equal([fake.LastHandle], fake.Cancelled);
        Assert.Equal(1, fake.CancelsAtShutdown);
        Assert.Equal(fake.RequestThread, fake.CancelThread);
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
        Assert.Equal([fake.LastHandle], fake.Cancelled);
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
    public async Task Ticket_continuations_run_off_the_identity_pump()
    {
        var fake = new FakeSteam { ReadyOnRequest = true };
        using var identity = new SteamworksIdentity(fake, false, Long);
        var ticket = identity.GetTicketAsync(default);
        var continuation = ticket.ContinueWith(_ => Environment.CurrentManagedThreadId,
            CancellationToken.None, TaskContinuationOptions.ExecuteSynchronously, TaskScheduler.Default);
        Assert.False(ticket.IsCompleted);

        var pumpThread = await Task.Factory.StartNew(() =>
        {
            identity.Pump();
            return Environment.CurrentManagedThreadId;
        }, CancellationToken.None, TaskCreationOptions.LongRunning, TaskScheduler.Default);

        Assert.Equal(pumpThread, fake.RequestThread);
        Assert.NotEqual(pumpThread, await continuation.WaitAsync(TimeSpan.FromSeconds(10)));
        Assert.Equal(fake.Ticket, await ticket);
    }

    [Fact]
    public async Task Social_calls_run_only_on_identity_pump()
    {
        ulong[] expected = [12, 9];
        var fake = new FakeSteam { Friends = expected, ReadyOnRequest = true };
        using var identity = new SteamworksIdentity(fake, false, Long);
        ISteamSocial social = identity;
        fake.Names[identity.SteamId] = "Local";
        fake.Names[9] = "Cached";
        var friends = social.GetImmediateFriendsAsync(default);
        var local = social.GetNameAsync(identity.SteamId, default);
        var cached = social.GetNameAsync(9, default);
        var stranger = social.GetNameAsync(77, default);
        var ticket = identity.GetTicketAsync(default);
        var continuation = friends.ContinueWith(_ => Environment.CurrentManagedThreadId,
            CancellationToken.None, TaskContinuationOptions.ExecuteSynchronously, TaskScheduler.Default);
        Assert.False(friends.IsCompleted);
        Assert.False(local.IsCompleted);
        Assert.Empty(fake.SocialThreads);

        var pumpThread = await Task.Factory.StartNew(() =>
        {
            identity.Pump();
            Assert.False(stranger.IsCompleted);
            Assert.True(ticket.IsCompletedSuccessfully);
            Assert.True(cached.IsCompletedSuccessfully);
            fake.Names[77] = "Arrived";
            identity.Pump();
            return Environment.CurrentManagedThreadId;
        }, CancellationToken.None, TaskCreationOptions.LongRunning, TaskScheduler.Default);

        Assert.True(friends.IsCompletedSuccessfully);
        Assert.True(stranger.IsCompletedSuccessfully);
        Assert.Equal(expected, await friends);
        Assert.Equal("Local", await local);
        Assert.Equal("Cached", await cached);
        Assert.Equal("Arrived", await stranger);
        Assert.Equal([77UL], fake.NameRequests);
        Assert.Equal(fake.Ticket, await ticket);
        Assert.NotEqual(pumpThread, await continuation);
        var callThreads = fake.SocialThreads;
        Assert.All(callThreads, t => Assert.Equal(pumpThread, t));
    }

    [Theory]
    [InlineData(false, 0)]
    [InlineData(true, -1)]
    public async Task Unavailable_friends_are_distinct_from_an_empty_list(bool signedIn, int count)
    {
        var fake = new FakeSteam { LoggedOn = signedIn, FriendCount = count };
        using var identity = new SteamworksIdentity(fake, false, Long);
        var unavailable = identity.GetImmediateFriendsAsync(default);
        var name = identity.GetNameAsync(9, default);
        identity.Pump();
        Assert.True(unavailable.IsFaulted);
        await Assert.ThrowsAsync<InvalidOperationException>(() => unavailable);
        if (!signedIn)
        {
            Assert.True(name.IsCompletedSuccessfully);
            Assert.Null(await name);
            Assert.Empty(fake.SocialThreads);
        }

        fake.LoggedOn = true;
        fake.FriendCount = 0;
        var empty = identity.GetImmediateFriendsAsync(default);
        identity.Pump();
        Assert.True(empty.IsCompletedSuccessfully);
        Assert.Empty(await empty);
    }

    [Fact]
    public async Task A_name_already_available_when_requested_is_read_again()
    {
        var fake = new FakeSteam { NameOnRequest = "Now cached" };
        fake.Names[9] = "";
        using var identity = new SteamworksIdentity(fake, false, Long);
        var name = identity.GetNameAsync(9, default);
        identity.Pump();
        Assert.True(name.IsCompletedSuccessfully);
        Assert.Equal("Now cached", await name);
        Assert.Equal([9UL], fake.NameRequests);
    }

    [Fact]
    public async Task Unknown_names_are_bounded_and_coalesced_without_blocking_cached_names()
    {
        var fake = new FakeSteam();
        using var identity = new SteamworksIdentity(fake, false, Long);
        using var cts = new CancellationTokenSource();
        var first = identity.GetNameAsync(1, cts.Token);
        var names = new List<Task<string?>>();
        for (ulong id = 1; id <= 12; id++)
        {
            names.Add(identity.GetNameAsync(id, default));
        }
        fake.Names[22] = "Cached";
        var cached = identity.GetNameAsync(22, default);
        identity.Pump();
        Assert.True(cached.IsCompletedSuccessfully);
        Assert.Equal("Cached", await cached);
        Assert.All(names, n => Assert.False(n.IsCompleted));
        var alsoFirst = identity.GetNameAsync(1, default);
        cts.Cancel();
        identity.Pump();
        Assert.True(first.IsCanceled);
        Assert.False(alsoFirst.IsCompleted);
        Assert.Single(fake.NameRequests, id => id == 1);

        for (int i = 0; i < 12; i++)
        {
            foreach (ulong id in fake.NameRequests)
            {
                fake.Names[id] = $"Name {id}";
            }
            identity.Pump();
        }

        var peakRequests = fake.PeakRequests;
        Assert.InRange(peakRequests, 1, 8);
        Assert.Equal(12, fake.NameRequests.Count);
        Assert.All(names, n => Assert.True(n.IsCompletedSuccessfully));
        Assert.Equal("Name 1", await alsoFirst);
        for (int i = 0; i < names.Count; i++)
        {
            Assert.Equal($"Name {i + 1}", await names[i]);
        }
    }

    [Fact]
    public async Task A_queued_cache_miss_can_resolve_while_eight_requests_remain_pending()
    {
        var clock = new Clock();
        var fake = new FakeSteam();
        using var identity = new SteamworksIdentity(fake, false, Long, clock);
        var pending = new List<Task<string?>>();
        for (ulong id = 1; id <= 8; id++)
        {
            pending.Add(identity.GetNameAsync(id, default));
        }
        var ninth = identity.GetNameAsync(9, default);
        identity.Pump();
        Assert.False(ninth.IsCompleted);
        Assert.Equal(8, fake.NameRequests.Count);
        Assert.DoesNotContain(9UL, fake.NameRequests);

        clock.Milliseconds = 1999;
        fake.Names[9] = "Now cached";
        identity.Pump();

        Assert.True(ninth.IsCompletedSuccessfully);
        Assert.Equal("Now cached", await ninth);
        Assert.All(pending, name => Assert.False(name.IsCompleted));
        Assert.Equal(8, fake.NameRequests.Count);
    }

    [Fact]
    public async Task A_fresh_caller_does_not_inherit_a_lookup_that_expired_before_the_pump()
    {
        var clock = new Clock();
        var fake = new FakeSteam();
        using var identity = new SteamworksIdentity(fake, false, Long, clock);
        var expired = identity.GetNameAsync(9, default);
        identity.Pump();
        Assert.False(expired.IsCompleted);
        clock.Milliseconds = 2000;
        fake.Names[9] = "Available";
        var fresh = identity.GetNameAsync(9, default);
        identity.Pump();

        Assert.True(expired.IsCompletedSuccessfully);
        Assert.Null(await expired);
        Assert.True(fresh.IsCompletedSuccessfully);
        Assert.Equal("Available", await fresh);
        Assert.Equal([9UL], fake.NameRequests);
    }

    [Fact]
    public async Task Unknown_name_returns_null_at_two_seconds_and_can_be_requested_again()
    {
        var clock = new Clock();
        var fake = new FakeSteam();
        using var identity = new SteamworksIdentity(fake, false, Long, clock);
        var name = identity.GetNameAsync(9, default);
        identity.Pump();
        clock.Milliseconds = 1999;
        identity.Pump();
        Assert.False(name.IsCompleted);
        clock.Milliseconds = 2000;
        identity.Pump();
        Assert.True(name.IsCompletedSuccessfully);
        Assert.Null(await name);
        Assert.Equal([9UL], fake.NameRequests);
        fake.Names[9] = "Later";
        var later = identity.GetNameAsync(9, default);
        identity.Pump();
        Assert.True(later.IsCompletedSuccessfully);
        Assert.Equal("Later", await later);
    }

    [Fact]
    public async Task Queued_time_counts_toward_the_name_deadline()
    {
        var clock = new Clock();
        var fake = new FakeSteam();
        using var identity = new SteamworksIdentity(fake, false, Long, clock);
        var name = identity.GetNameAsync(9, default);
        clock.Milliseconds = 2000;
        identity.Pump();
        Assert.True(name.IsCompletedSuccessfully);
        Assert.Null(await name);
        Assert.Empty(fake.NameRequests);
    }

    [Fact]
    public async Task A_disappearing_friend_fails_the_lookup_instead_of_returning_an_invalid_filter()
    {
        var fake = new FakeSteam { Friends = [1, 0] };
        using var identity = new SteamworksIdentity(fake, false, Long);
        var friends = identity.GetImmediateFriendsAsync(default);
        identity.Pump();
        Assert.True(friends.IsFaulted);
        await Assert.ThrowsAsync<InvalidOperationException>(() => friends);
    }

    [Fact]
    public void Cancellation_during_a_native_read_discards_the_result()
    {
        using var friendsToken = new CancellationTokenSource();
        var fake = new FakeSteam { Friends = [1, 2], OnRead = friendsToken.Cancel };
        using var identity = new SteamworksIdentity(fake, false, Long);
        var friends = identity.GetImmediateFriendsAsync(friendsToken.Token);
        identity.Pump();
        Assert.True(friends.IsCanceled);

        using var nameToken = new CancellationTokenSource();
        fake.OnRead = nameToken.Cancel;
        fake.Names[9] = "Too late";
        var name = identity.GetNameAsync(9, nameToken.Token);
        identity.Pump();
        Assert.True(name.IsCanceled);

        using var uncachedToken = new CancellationTokenSource();
        fake.OnRead = uncachedToken.Cancel;
        var unknown = identity.GetNameAsync(10, uncachedToken.Token);
        identity.Pump();
        Assert.True(unknown.IsCanceled);
        Assert.Empty(fake.NameRequests);
    }

    [Fact]
    public async Task A_native_social_failure_does_not_break_tickets_or_expose_native_details()
    {
        var fake = new FakeSteam
        {
            ReadyOnRequest = true,
            Friends = [12],
            OnRead = () => throw new EntryPointNotFoundException("native details"),
        };
        using var identity = new SteamworksIdentity(fake, false, Long);
        var friends = identity.GetImmediateFriendsAsync(default);
        var name = identity.GetNameAsync(12, default);
        identity.Pump();
        Assert.True(friends.IsFaulted);
        var error = await Assert.ThrowsAsync<InvalidOperationException>(() => friends);
        Assert.DoesNotContain("native details", error.Message);
        Assert.True(name.IsCompletedSuccessfully);
        Assert.Null(await name);
        var ticket = identity.GetTicketAsync(default);
        identity.Pump();
        Assert.True(ticket.IsCompletedSuccessfully);
        Assert.Equal(fake.Ticket, await ticket);
    }

    [Fact]
    public void Cancellation_before_pumping_skips_social_calls()
    {
        var fake = new FakeSteam();
        using var identity = new SteamworksIdentity(fake, false, Long);
        using var cts = new CancellationTokenSource();
        var friends = identity.GetImmediateFriendsAsync(cts.Token);
        var name = identity.GetNameAsync(9, cts.Token);
        cts.Cancel();
        Assert.True(identity.GetNameAsync(7, cts.Token).IsCanceled);
        identity.Pump();
        Assert.True(friends.IsCanceled);
        Assert.True(name.IsCanceled);
        Assert.Empty(fake.SocialThreads);
    }

    [Fact]
    public async Task Dispose_cancels_pending_and_queued_social_requests_before_shutdown()
    {
        var fake = new FakeSteam();
        var identity = new SteamworksIdentity(fake, false, Long);
        var pending = identity.GetNameAsync(9, default);
        identity.Pump();
        Assert.False(pending.IsCompleted);
        int calls = fake.SocialThreads.Count;
        var queued = identity.GetNameAsync(7, default);
        var friends = identity.GetImmediateFriendsAsync(default);
        identity.Dispose();
        Assert.True(pending.IsCanceled);
        Assert.True(queued.IsCanceled);
        Assert.True(friends.IsCanceled);
        await Assert.ThrowsAsync<ObjectDisposedException>(() => identity.GetImmediateFriendsAsync(default));
        await Assert.ThrowsAsync<ObjectDisposedException>(() => identity.GetNameAsync(9, default));
        identity.Pump();
        Assert.Equal(calls, fake.SocialThreads.Count);
        Assert.Equal(1, fake.CallbackRuns);
        Assert.Equal(1, fake.Shutdowns);
    }

    private sealed class Clock : TimeProvider
    {
        public long Milliseconds { get; set; }
        public override long TimestampFrequency => 1000;
        public override long GetTimestamp() => Milliseconds;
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
        private readonly HashSet<ulong> _outstanding = [];

        public SteamInitResult InitResult { get; set; } = SteamInitResult.Ok;
        public string InitDetail { get; set; } = string.Empty;
        public Exception? InitFailure { get; init; }
        public Exception? ReadIdFailure { get; init; }
        public Exception? TicketFailure { get; init; }
        public Exception? CancelFailure { get; init; }
        public Exception? CallbackFailure { get; set; }
        public bool LoggedOn { get; set; } = true;
        public int ZeroHandles { get; set; }
        public bool ReadyOnRequest { get; set; }
        public int Requests { get; private set; }
        public int Shutdowns { get; private set; }
        public int CancelsAtShutdown { get; private set; }
        public int RequestThread { get; private set; }
        public int CancelThread { get; private set; }
        public uint LastHandle { get; private set; }
        public byte[] Ticket { get; } = [1, 2, 3, 4, 5];
        public List<uint> Cancelled { get; } = new();
        public Queue<(uint Handle, bool Ok)> Ready { get; } = new();
        public int? FriendCount { get; set; }
        public Action? OnRead { get; set; }
        public ulong[] Friends { get; set; } = [];
        public Dictionary<ulong, string> Names { get; } = [];
        public string? NameOnRequest { get; set; }
        public List<ulong> NameRequests { get; } = [];
        public List<int> SocialThreads { get; } = [];
        public int PeakRequests { get; private set; }
        public int CallbackRuns { get; private set; }

        public ulong SteamId => ReadIdFailure is null ? 76561198000000001UL : throw ReadIdFailure;

        public event Action<uint, bool>? TicketReady;
        public event Action? ShutdownRequested;
        public bool RequestShutdown { get; set; }

        public SteamInitResult Init(out string detail)
        {
            detail = InitDetail;
            return InitFailure is null ? InitResult : throw InitFailure;
        }

        public uint RequestTicket(byte[] buffer, out int length)
        {
            if (TicketFailure is not null) throw TicketFailure;
            RequestThread = Environment.CurrentManagedThreadId;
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

        public void CancelTicket(uint handle)
        {
            if (CancelFailure is not null) throw CancelFailure;
            CancelThread = Environment.CurrentManagedThreadId;
            Cancelled.Add(handle);
        }

        public int ImmediateFriendCount()
        {
            SocialThreads.Add(Environment.CurrentManagedThreadId);
            return FriendCount ?? Friends.Length;
        }

        public ulong ImmediateFriendAt(int index)
        {
            SocialThreads.Add(Environment.CurrentManagedThreadId);
            OnRead?.Invoke();
            return Friends[index];
        }

        public string PersonaName(ulong id)
        {
            SocialThreads.Add(Environment.CurrentManagedThreadId);
            OnRead?.Invoke();
            if (!Names.TryGetValue(id, out string? name))
            {
                return "[unknown]";
            }
            _outstanding.Remove(id);
            return name;
        }

        public bool RequestName(ulong id)
        {
            SocialThreads.Add(Environment.CurrentManagedThreadId);
            NameRequests.Add(id);
            if (NameOnRequest is not null)
            {
                Names[id] = NameOnRequest;
                return false;
            }
            _outstanding.Add(id);
            PeakRequests = Math.Max(PeakRequests, _outstanding.Count);
            return true;
        }

        public void RunCallbacks()
        {
            CallbackRuns++;
            if (RequestShutdown) ShutdownRequested?.Invoke();
            if (CallbackFailure is not null) throw CallbackFailure;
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

        public void Shutdown()
        {
            CancelsAtShutdown = Cancelled.Count;
            Shutdowns++;
        }
    }
}
