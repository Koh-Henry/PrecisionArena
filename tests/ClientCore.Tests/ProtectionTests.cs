using System;
using System.Collections.Generic;
using Xunit;

namespace PrecisionArena.ClientCore.Tests;

public class ProtectionTests
{
    [Fact]
    public void Unprotected_session_is_the_truthful_no_op()
    {
        using var session = new UnprotectedSession();
        session.Initialize();
        session.BeginRound(1);
        session.EndRound(1);

        Assert.Equal(new ProtectionStatus(ProtectionState.Unprotected, "none", null), session.Status);
        Assert.Equal("Protection: unprotected (none)", session.Status.ToLogLine());
    }

    [Fact]
    public void Guard_passes_calls_through_while_the_session_works()
    {
        var spy = new SpySession();
        var warnings = new List<string>();
        using (var guard = new ProtectionGuard(spy, warnings.Add))
        {
            guard.Initialize();
            guard.BeginRound(7);
            guard.EndRound(7);
            Assert.Equal(new ProtectionStatus(ProtectionState.Active, "spy", "ok"), guard.Status);
        }

        Assert.Equal(new[] { "init", "begin 7", "end 7", "dispose" }, spy.Calls);
        Assert.Empty(warnings);
    }

    [Theory]
    [InlineData("init")]
    [InlineData("begin")]
    [InlineData("end")]
    [InlineData("status")]
    public void A_throwing_session_fails_once_and_later_calls_are_skipped(string throwOn)
    {
        var spy = new SpySession { ThrowOn = throwOn };
        var warnings = new List<string>();
        var guard = new ProtectionGuard(spy, warnings.Add);

        guard.Initialize();
        guard.BeginRound(1);
        guard.EndRound(1);
        ProtectionStatus status = guard.Status;
        guard.BeginRound(2);
        guard.Dispose();

        Assert.Equal(new ProtectionStatus(ProtectionState.Failed, "spy", nameof(InvalidOperationException)), status);
        Assert.Equal("Protection: failed (spy): InvalidOperationException", status.ToLogLine());
        Assert.Single(warnings);
        Assert.DoesNotContain("begin 2", spy.Calls);
        Assert.Contains("dispose", spy.Calls);
    }

    [Fact]
    public void A_session_whose_status_throws_at_construction_is_failed_with_an_unknown_provider()
    {
        var warnings = new List<string>();
        var guard = new ProtectionGuard(new SpySession { ThrowOn = "status-always" }, warnings.Add);

        Assert.Equal(new ProtectionStatus(ProtectionState.Failed, "unknown", nameof(InvalidOperationException)), guard.Status);
        Assert.Single(warnings);
    }

    [Fact]
    public void Dispose_exceptions_are_swallowed()
    {
        var guard = new ProtectionGuard(new SpySession { ThrowOn = "dispose" }, _ => { });
        guard.Dispose();
    }

    private sealed class SpySession : IProtectionSession
    {
        private int _statusReads;

        public string? ThrowOn { get; init; }

        public List<string> Calls { get; } = new();

        public ProtectionStatus Status
        {
            get
            {
                // The guard reads the provider once at construction; "status" throws on the next read.
                if (ThrowOn == "status-always" || (ThrowOn == "status" && _statusReads++ > 0))
                {
                    throw new InvalidOperationException("status");
                }

                return new ProtectionStatus(ProtectionState.Active, "spy", "ok");
            }
        }

        public void Initialize() => Hit("init", "init");

        public void BeginRound(long roundId) => Hit("begin", $"begin {roundId}");

        public void EndRound(long roundId) => Hit("end", $"end {roundId}");

        public void Dispose() => Hit("dispose", "dispose");

        private void Hit(string key, string call)
        {
            Calls.Add(call);
            if (ThrowOn == key)
            {
                throw new InvalidOperationException(key);
            }
        }
    }
}
