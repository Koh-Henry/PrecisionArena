using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.Extensions.Logging.Abstractions;
using PrecisionArena.Server;
using Xunit;

namespace PrecisionArena.Server.Tests;

public class SteamIdentityVerifierTests
{
    private const ulong Id = 76561198000000001;
    private static readonly byte[] Ticket = { 1, 2, 3 };

    private sealed class FakeSteamGameServerApi : ISteamGameServerApi
    {
        private readonly Queue<Action> _callbacks = new();

        public bool LoggedOn { get; set; } = true;

        public List<ulong> Begins { get; } = new();

        public List<ulong> Ends { get; } = new();

        public List<int> BeginThreads { get; } = new();
        public List<int> CallbackThreads { get; } = new();
        public List<int> EndThreads { get; } = new();

        public Queue<SteamBeginAuthResult> BeginResults { get; } = new();

        public bool BeginThrows { get; set; }

        public event Action<ulong, SteamAuthResponse>? AuthResponse;

        public event Action<bool>? LogOnChanged;

        public SteamBeginAuthResult BeginAuthSession(ReadOnlySpan<byte> ticket, ulong steamId)
        {
            BeginThreads.Add(Environment.CurrentManagedThreadId);
            Begins.Add(steamId);
            if (BeginThrows)
            {
                throw new InvalidOperationException("steam is broken");
            }

            return BeginResults.Count > 0 ? BeginResults.Dequeue() : SteamBeginAuthResult.Ok;
        }

        public void EndAuthSession(ulong steamId)
        {
            EndThreads.Add(Environment.CurrentManagedThreadId);
            Ends.Add(steamId);
        }

        public void RunCallbacks()
        {
            CallbackThreads.Add(Environment.CurrentManagedThreadId);
            while (_callbacks.Count > 0)
            {
                _callbacks.Dequeue()();
            }
        }

        public void QueueResponse(ulong steamId, SteamAuthResponse response) => _callbacks.Enqueue(() => AuthResponse?.Invoke(steamId, response));

        public void QueueLogOn(bool loggedOn) => _callbacks.Enqueue(() =>
        {
            LoggedOn = loggedOn;
            LogOnChanged?.Invoke(loggedOn);
        });
    }

    private sealed class Rig
    {
        public Rig()
        {
            Verifier = new SteamIdentityVerifier(Fake, NullLogger<SteamIdentityVerifier>.Instance);
        }

        public FakeSteamGameServerApi Fake { get; } = new();

        public SteamIdentityVerifier Verifier { get; }

        public List<string> Withdrawn { get; } = new();

        public Task<IdentityResult> Verify(ulong id = Id, CancellationToken ct = default, List<string>? withdrawn = null) =>
            Verifier.VerifyAsync(id, Ticket, (withdrawn ?? Withdrawn).Add, ct);

        public void Respond(ulong id, SteamAuthResponse response)
        {
            Fake.QueueResponse(id, response);
            Verifier.Pump();
        }

        public async Task<IdentityResult> Accept(ulong id = Id, List<string>? withdrawn = null)
        {
            Task<IdentityResult> task = Verify(id, default, withdrawn);
            Verifier.Pump();
            Respond(id, SteamAuthResponse.Ok);
            return await task;
        }
    }

    [Fact]
    public async Task Verifications_while_logged_off_are_unavailable_and_succeed_after_logon()
    {
        var rig = new Rig();
        rig.Fake.LoggedOn = false;

        Task<IdentityResult> first = rig.Verify();
        rig.Verifier.Pump();
        Assert.Equal(IdentityVerdict.Unavailable, (await first).Verdict);
        Assert.Empty(rig.Fake.Begins);

        rig.Fake.QueueLogOn(true);
        rig.Verifier.Pump();
        IdentityResult second = await rig.Accept();
        Assert.Equal(IdentityVerdict.Accepted, second.Verdict);
    }

    [Fact]
    public async Task An_immediate_begin_failure_is_rejected_without_ending()
    {
        var rig = new Rig();
        rig.Fake.BeginResults.Enqueue(SteamBeginAuthResult.InvalidTicket);

        Task<IdentityResult> task = rig.Verify();
        rig.Verifier.Pump();

        Assert.Equal(IdentityVerdict.Rejected, (await task).Verdict);
        Assert.Empty(rig.Fake.Ends);
    }

    [Fact]
    public async Task An_ok_response_is_accepted_with_a_session()
    {
        var rig = new Rig();

        IdentityResult result = await rig.Accept();

        Assert.Equal(IdentityVerdict.Accepted, result.Verdict);
        Assert.NotNull(result.Session);
    }

    [Fact]
    public async Task A_failed_response_is_rejected_and_ended()
    {
        var rig = new Rig();
        Task<IdentityResult> task = rig.Verify();
        rig.Verifier.Pump();

        rig.Respond(Id, SteamAuthResponse.AuthTicketInvalid);

        Assert.Equal(IdentityVerdict.Rejected, (await task).Verdict);
        Assert.Equal(new[] { Id }, rig.Fake.Ends);
    }

    [Fact]
    public async Task No_license_or_expiry_rejects_pending()
    {
        var rig = new Rig();
        Task<IdentityResult> pending = rig.Verify();
        rig.Verifier.Pump();

        rig.Respond(Id, SteamAuthResponse.NoLicenseOrExpired);

        IdentityResult result = await pending;
        Assert.Equal(IdentityVerdict.Rejected, result.Verdict);
        Assert.Null(result.Session);
        Assert.Equal(new[] { Id }, rig.Fake.Ends);
    }

    [Fact]
    public async Task Expiry_after_OK_withdraws_once()
    {
        var rig = new Rig();
        IdentityResult accepted = await rig.Accept();

        rig.Respond(Id, SteamAuthResponse.NoLicenseOrExpired);
        rig.Respond(Id, SteamAuthResponse.NoLicenseOrExpired);

        Assert.False(accepted.Lease.IsCurrent);
        Assert.Equal(new[] { "NoLicenseOrExpired" }, rig.Withdrawn);
        Assert.Equal(new[] { Id }, rig.Fake.Ends);
    }

    [Theory]
    [InlineData(SteamAuthResponse.Other)]
    [InlineData(SteamAuthResponse.AuthTicketCanceled)]
    public async Task Non_OK_rejects(SteamAuthResponse response)
    {
        var rig = new Rig();
        Task<IdentityResult> task = rig.Verify();
        rig.Verifier.Pump();

        rig.Respond(Id, response);

        Assert.Equal(IdentityVerdict.Rejected, (await task).Verdict);
        Assert.Equal(new[] { Id }, rig.Fake.Ends);
    }

    [Fact]
    public async Task A_cancelled_verification_ends_the_auth_session()
    {
        var rig = new Rig();
        using var cts = new CancellationTokenSource();
        Task<IdentityResult> task = rig.Verify(Id, cts.Token);
        rig.Verifier.Pump();

        await cts.CancelAsync();
        rig.Verifier.Pump();

        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => task);
        Assert.Equal(new[] { Id }, rig.Fake.Ends);
    }

    [Fact]
    public async Task A_verification_cancelled_before_it_runs_never_calls_steam()
    {
        var rig = new Rig();
        using var cts = new CancellationTokenSource();
        await cts.CancelAsync();

        Task<IdentityResult> task = rig.Verify(Id, cts.Token);
        rig.Verifier.Pump();

        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => task);
        Assert.Empty(rig.Fake.Begins);
        Assert.Empty(rig.Fake.Ends);
    }

    [Fact]
    public async Task Disposing_the_session_ends_the_auth_session_once()
    {
        var rig = new Rig();
        IdentityResult result = await rig.Accept();

        result.Session!.Dispose();
        result.Session.Dispose();
        rig.Verifier.Pump();

        Assert.Equal(new[] { Id }, rig.Fake.Ends);
    }

    [Fact]
    public async Task Disposing_a_session_never_waits_for_the_pump()
    {
        var rig = new Rig();
        IdentityResult result = await rig.Accept();

        result.Session!.Dispose();

        Assert.Empty(rig.Fake.Ends);
        rig.Verifier.Pump();
        Assert.Equal(new[] { Id }, rig.Fake.Ends);
    }

    [Fact]
    public async Task A_later_failed_response_withdraws_once_and_ends()
    {
        var rig = new Rig();
        IdentityResult result = await rig.Accept();

        rig.Respond(Id, SteamAuthResponse.LoggedInElsewhere);
        rig.Respond(Id, SteamAuthResponse.LoggedInElsewhere);
        result.Session!.Dispose();
        rig.Verifier.Pump();

        Assert.Equal(new[] { "LoggedInElsewhere" }, rig.Withdrawn);
        Assert.Equal(new[] { Id }, rig.Fake.Ends);
    }

    [Fact]
    public async Task A_second_sign_in_while_one_is_pending_is_rejected_without_calling_steam()
    {
        var rig = new Rig();
        Task<IdentityResult> first = rig.Verify();
        rig.Verifier.Pump();

        Task<IdentityResult> second = rig.Verify();
        rig.Verifier.Pump();

        Assert.Equal(IdentityVerdict.Rejected, (await second).Verdict);
        Assert.Single(rig.Fake.Begins);
        Assert.False(first.IsCompleted);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task Only_the_current_verified_ticket_can_take_the_connection_after_a_lookup(bool duplicateRequest)
    {
        var rig = new Rig();
        var registry = new ConnectionRegistry<object>(64, 4, 32);
        var incumbent = new object();
        var older = await rig.Accept();
        var other = await rig.Accept(Id + 1);
        if (duplicateRequest)
        {
            rig.Fake.BeginResults.Enqueue(SteamBeginAuthResult.DuplicateRequest);
        }

        var newer = await rig.Accept();

        Assert.True(registry.TrySignIn(Id, incumbent, newer.Lease, out var previous));
        Assert.Null(previous);
        Assert.False(registry.TrySignIn(Id, new object(), older.Lease, out _));
        Assert.Same(incumbent, registry.SignedInConnection(Id));
        Assert.True(registry.TrySignIn(Id + 1, new object(), other.Lease, out _));

        rig.Respond(Id, SteamAuthResponse.LoggedInElsewhere);
        Assert.False(registry.TrySignIn(Id, new object(), newer.Lease, out _));
        Assert.False(registry.TrySignIn(Id, new object(), older.Lease, out _));
    }

    [Fact]
    public async Task A_second_sign_in_supersedes_the_first_on_duplicate_request()
    {
        var rig = new Rig();
        rig.Fake.BeginResults.Enqueue(SteamBeginAuthResult.Ok);
        rig.Fake.BeginResults.Enqueue(SteamBeginAuthResult.DuplicateRequest);
        rig.Fake.BeginResults.Enqueue(SteamBeginAuthResult.Ok);
        var firstWithdrawn = new List<string>();
        var secondWithdrawn = new List<string>();
        IdentityResult first = await rig.Accept(Id, firstWithdrawn);

        IdentityResult second = await rig.Accept(Id, secondWithdrawn);

        Assert.Equal(IdentityVerdict.Accepted, second.Verdict);
        Assert.Equal(new[] { Id }, rig.Fake.Ends);
        first.Session!.Dispose();
        rig.Verifier.Pump();
        Assert.Equal(new[] { Id }, rig.Fake.Ends);

        rig.Respond(Id, SteamAuthResponse.LoggedInElsewhere);
        Assert.Empty(firstWithdrawn);
        Assert.Equal(new[] { "LoggedInElsewhere" }, secondWithdrawn);
        Assert.Equal(new[] { Id, Id }, rig.Fake.Ends);
    }

    [Fact]
    public async Task A_refused_second_sign_in_leaves_the_first_session_superseded_but_its_connection_untouched()
    {
        var rig = new Rig();
        rig.Fake.BeginResults.Enqueue(SteamBeginAuthResult.Ok);
        rig.Fake.BeginResults.Enqueue(SteamBeginAuthResult.DuplicateRequest);
        rig.Fake.BeginResults.Enqueue(SteamBeginAuthResult.InvalidTicket);
        var firstWithdrawn = new List<string>();
        var secondWithdrawn = new List<string>();
        IdentityResult first = await rig.Accept(Id, firstWithdrawn);
        var registry = new ConnectionRegistry<object>(64, 4, 32);
        var incumbent = new object();
        Assert.True(registry.TrySignIn(Id, incumbent, first.Lease, out _));

        Task<IdentityResult> second = rig.Verify(Id, default, secondWithdrawn);
        rig.Verifier.Pump();

        var rejected = await second;
        Assert.Equal(IdentityVerdict.Rejected, rejected.Verdict);
        Assert.False(first.Lease.IsCurrent);
        Assert.False(registry.TrySignIn(Id, new object(), rejected.Lease, out _));
        Assert.Same(incumbent, registry.SignedInConnection(Id));
        Assert.Empty(firstWithdrawn);
        Assert.Empty(secondWithdrawn);
        first.Session!.Dispose();
        rig.Verifier.Pump();
        rig.Respond(Id, SteamAuthResponse.LoggedInElsewhere);
        Assert.Empty(firstWithdrawn);
        Assert.Empty(secondWithdrawn);
        Assert.Equal(new[] { Id }, rig.Fake.Ends);
    }

    [Fact]
    public async Task A_refused_sign_in_on_an_active_session_with_another_failure_keeps_the_session()
    {
        var rig = new Rig();
        rig.Fake.BeginResults.Enqueue(SteamBeginAuthResult.Ok);
        rig.Fake.BeginResults.Enqueue(SteamBeginAuthResult.InvalidTicket);
        IdentityResult first = await rig.Accept();

        Task<IdentityResult> second = rig.Verify();
        rig.Verifier.Pump();

        Assert.Equal(IdentityVerdict.Rejected, (await second).Verdict);
        Assert.True(first.Lease.IsCurrent);
        first.Session!.Dispose();
        rig.Verifier.Pump();
        Assert.Equal(new[] { Id }, rig.Fake.Ends);
    }

    [Fact]
    public async Task Losing_the_steam_connection_makes_pending_verifications_unavailable_and_ends_them()
    {
        var rig = new Rig();
        Task<IdentityResult> task = rig.Verify();
        rig.Verifier.Pump();

        rig.Fake.QueueLogOn(false);
        rig.Verifier.Pump();

        Assert.Equal(IdentityVerdict.Unavailable, (await task).Verdict);
        Assert.Equal(new[] { Id }, rig.Fake.Ends);
    }

    [Fact]
    public async Task Responses_for_unknown_players_are_ignored()
    {
        var rig = new Rig();

        rig.Respond(Id, SteamAuthResponse.VacBanned);

        Assert.Empty(rig.Fake.Ends);
        Assert.Empty(rig.Withdrawn);
        Assert.Equal(IdentityVerdict.Accepted, (await rig.Accept()).Verdict);
    }

    [Fact]
    public async Task A_throwing_withdrawn_callback_does_not_break_the_pump()
    {
        var rig = new Rig();
        Task<IdentityResult> task = rig.Verifier.VerifyAsync(Id, Ticket, _ => throw new InvalidOperationException("boom"), default);
        rig.Verifier.Pump();
        rig.Respond(Id, SteamAuthResponse.Ok);
        await task;

        rig.Respond(Id, SteamAuthResponse.VacBanned);

        Assert.Equal(new[] { Id }, rig.Fake.Ends);
    }

    [Fact]
    public async Task A_begin_that_throws_is_unavailable()
    {
        var rig = new Rig();
        rig.Fake.BeginThrows = true;
        Task<IdentityResult> task = rig.Verify();
        rig.Verifier.Pump();

        Assert.Equal(IdentityVerdict.Unavailable, (await task).Verdict);
        Assert.Empty(rig.Fake.Ends);
    }

    [Fact]
    public async Task Disposing_the_verifier_ends_open_and_pending_sessions_on_the_callback_thread()
    {
        var rig = new Rig();
        using var verifier = rig.Verifier;
        Task<IdentityResult> accepting = rig.Verify(1);
        Task<IdentityResult> pending = rig.Verify(2);
        rig.Fake.QueueResponse(1, SteamAuthResponse.Ok);

        verifier.Start();
        var accepted = await accepting.WaitAsync(TimeSpan.FromSeconds(5));
        Assert.True(accepted.Lease.IsCurrent);
        Assert.False(pending.IsCompleted);
        Assert.Throws<InvalidOperationException>(verifier.Pump);
        int disposer = Environment.CurrentManagedThreadId;
        verifier.Dispose();

        Assert.False(accepted.Lease.IsCurrent);
        Assert.Equal(IdentityVerdict.Unavailable, (await pending.WaitAsync(TimeSpan.FromSeconds(5))).Verdict);
        Assert.Equal(new ulong[] { 1, 2 }, rig.Fake.Begins);
        Assert.Equal(new ulong[] { 1, 2 }, rig.Fake.Ends.Order());
        int pump = Assert.Single(rig.Fake.CallbackThreads.Distinct());
        Assert.NotEqual(disposer, pump);
        Assert.Equal(new[] { pump, pump }, rig.Fake.BeginThreads);
        Assert.Equal(new[] { pump, pump }, rig.Fake.EndThreads);
        Assert.Equal(IdentityVerdict.Unavailable, (await rig.Verify(3)).Verdict);
    }

    [Fact]
    public async Task Disposal_without_a_background_pump_ends_sessions_and_resolves_queued_verification()
    {
        var rig = new Rig();
        var accepted = await rig.Accept(1);
        var queued = rig.Verify(2);

        rig.Verifier.Dispose();
        rig.Verifier.Dispose();

        Assert.False(accepted.Lease.IsCurrent);
        Assert.Equal(IdentityVerdict.Unavailable, (await queued.WaitAsync(TimeSpan.FromSeconds(5))).Verdict);
        Assert.Equal(new ulong[] { 1 }, rig.Fake.Begins);
        Assert.Equal(new ulong[] { 1 }, rig.Fake.Ends);
    }
}
