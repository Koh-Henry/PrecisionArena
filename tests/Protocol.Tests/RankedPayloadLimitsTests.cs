using Xunit;

namespace PrecisionArena.Protocol.Tests;

public sealed class RankedPayloadLimitsTests
{
    private static readonly string Long65 = new('x', 65);

    private static string? V(RankedClientMessage m) => RankedPayloadLimits.Validate(m);
    private static string? V(RankedServerMessage m) => RankedPayloadLimits.Validate(m);

    [Fact]
    public void Samples_are_valid()
    {
        Assert.Null(V(RankedSamples.Hello()));
        Assert.Null(V(new StartRoundMessage()));
        Assert.Null(V(RankedSamples.Shot()));
        Assert.Null(V(RankedSamples.Stop()));
        Assert.Null(V(RankedSamples.Pong()));
        Assert.Null(V(RankedSamples.Welcome()));
        Assert.Null(V(RankedSamples.Welcome() with { Best = null }));
        Assert.Null(V(RankedSamples.Starting()));
        Assert.Null(V(RankedSamples.Spawned()));
        Assert.Null(V(RankedSamples.Changed()));
        Assert.Null(V(RankedSamples.Decided()));
        Assert.Null(V(RankedSamples.Ended()));
        Assert.Null(V(RankedSamples.Ping()));
        Assert.Null(V(RankedSamples.ServerError()));
    }

    [Fact]
    public void Null_messages_are_refused()
    {
        Assert.Equal("null payload", RankedPayloadLimits.Validate((RankedClientMessage?)null));
        Assert.Equal("null payload", RankedPayloadLimits.Validate((RankedServerMessage?)null));
    }

    [Fact]
    public void Hello_rules()
    {
        var h = RankedSamples.Hello();
        Assert.Null(V(h with { ProtocolVersion = 0 }));
        Assert.Null(V(h with { ProtocolVersion = 99 }));
        Assert.Equal("ProtocolVersion out of range", V(h with { ProtocolVersion = -1 }));
        Assert.Null(V(h with { BuildId = new string('b', 64) }));
        Assert.Equal("BuildId out of range", V(h with { BuildId = "" }));
        Assert.Equal("BuildId out of range", V(h with { BuildId = Long65 }));
        Assert.Equal("BuildId out of range", V(h with { BuildId = "café" }));
        Assert.Equal("BuildId is null", V(h with { BuildId = null! }));
        Assert.Equal("ProtectionStatus out of range", V(h with { ProtectionStatus = "" }));
        Assert.Equal("ProtectionStatus out of range", V(h with { ProtectionStatus = new string('p', 33) }));
        Assert.Null(V(h with { ProtectionStatus = new string('p', 32) }));
        Assert.Equal("SteamId out of range", V(h with { SteamId = 0 }));
        Assert.Null(V(h with { SteamId = 1 }));
    }

    [Theory]
    [InlineData("ab", true)]
    [InlineData("0123456789abcdef", true)]
    [InlineData("abc", false)]
    [InlineData("AB", false)]
    [InlineData("zz", false)]
    [InlineData("", false)]
    [InlineData("a", false)]
    public void Ticket_rules(string ticket, bool ok)
    {
        var error = V(RankedSamples.Hello() with { Ticket = ticket });
        Assert.Equal(ok ? null : "Ticket must be even-length lowercase hex of 2-2048 characters", error);
    }

    [Fact]
    public void Ticket_length_bounds()
    {
        var h = RankedSamples.Hello();
        Assert.Null(V(h with { Ticket = new string('a', 2048) }));
        Assert.NotNull(V(h with { Ticket = new string('a', 2050) }));
        Assert.Equal("Ticket is null", V(h with { Ticket = null! }));
    }

    [Theory]
    [InlineData(0, true)]
    [InlineData(7199, true)]
    [InlineData(-1, false)]
    [InlineData(7200, false)]
    public void Shot_target_tick(int tick, bool ok) =>
        Assert.Equal(ok ? null : "TargetTick out of range", V(RankedSamples.Shot() with { TargetTick = tick }));

    [Fact]
    public void Shot_rules()
    {
        var s = RankedSamples.Shot();
        Assert.Equal("RoundId must be >= 0", V(s with { RoundId = -1 }));
        Assert.Equal("Sequence must be >= 0", V(s with { Sequence = -1 }));
        Assert.Equal("Sequence must be >= 0", V(s with { Sequence = -1, X = -1 }));
        Assert.Equal("TargetId must be >= 0", V(s with { TargetId = -1 }));
        Assert.Null(V(s with { X = PayloadLimits.MinX, Y = PayloadLimits.MinY }));
        Assert.Null(V(s with { X = PayloadLimits.MaxXExclusive - 1, Y = PayloadLimits.MaxYExclusive - 1 }));
        Assert.Equal("X out of range", V(s with { X = -1 }));
        Assert.Equal("X out of range", V(s with { X = PayloadLimits.MaxXExclusive }));
        Assert.Equal("Y out of range", V(s with { Y = PayloadLimits.MinY - 1 }));
        Assert.Equal("Y out of range", V(s with { Y = PayloadLimits.MaxYExclusive }));
    }

    [Fact]
    public void Stop_and_pong_rules()
    {
        Assert.Equal("RoundId must be >= 0", V(RankedSamples.Stop() with { RoundId = -1 }));
        Assert.Equal("Reason unknown", V(RankedSamples.Stop() with { Reason = "quit" }));
        Assert.Equal("Reason unknown", V(RankedSamples.Stop() with { Reason = null! }));
        foreach (var r in new[] { "restart", "menu", "focusLoss", "displayChange" })
            Assert.Null(V(RankedSamples.Stop() with { Reason = r }));
        Assert.Equal("PingId must be >= 0", V(RankedSamples.Pong() with { PingId = -1 }));
    }

    [Fact]
    public void Welcome_rules()
    {
        var w = RankedSamples.Welcome();
        var t = RankedSamples.Timing();
        Assert.Equal("SteamId out of range", V(w with { SteamId = 0 }));
        Assert.Equal("ServerVersion out of range", V(w with { ServerVersion = "" }));
        Assert.Equal("ServerVersion out of range", V(w with { ServerVersion = Long65 }));
        Assert.Equal("ServerVersion is null", V(w with { ServerVersion = null! }));
        Assert.Null(V(w with { ServerVersion = new string('v', 64) }));
        Assert.Null(V(w with { ServerVersion = "1.0.é" }));
        Assert.Equal("BoardId out of range", V(w with { BoardId = "" }));
        Assert.Equal("BoardId out of range", V(w with { BoardId = "bé" }));
        Assert.Equal("Timing is null", V(w with { Timing = null! }));
        Assert.Equal("Timing.Version out of range", V(w with { Timing = t with { Version = 0 } }));
        Assert.Equal("Timing.RenderMarginTicks out of range", V(w with { Timing = t with { RenderMarginTicks = 31 } }));
        Assert.Equal("Timing.RenderMarginTicks out of range", V(w with { Timing = t with { RenderMarginTicks = -1 } }));
        Assert.Equal("Timing.JitterTicks out of range", V(w with { Timing = t with { JitterTicks = 31 } }));
        Assert.Equal("Timing.CapTicks out of range", V(w with { Timing = t with { CapTicks = 0 } }));
        Assert.Equal("Timing.CapTicks out of range", V(w with { Timing = t with { CapTicks = 121 } }));
        Assert.Null(V(w with { Timing = t with { CapTicks = 120, MaxAgeTicks = 240 } }));
        Assert.Equal("Timing.MaxAgeTicks out of range", V(w with { Timing = t with { MaxAgeTicks = 17 } }));
        Assert.Null(V(w with { Timing = t with { MaxAgeTicks = 18 } }));
        Assert.Equal("Timing.MaxAgeTicks out of range", V(w with { Timing = t with { MaxAgeTicks = 241 } }));
        Assert.Equal("Timing.PingIntervalMs out of range", V(w with { Timing = t with { PingIntervalMs = 49 } }));
        Assert.Equal("Timing.PingIntervalMs out of range", V(w with { Timing = t with { PingIntervalMs = 2001 } }));
        Assert.Equal("Timing.PingWindow out of range", V(w with { Timing = t with { PingWindow = 0 } }));
        Assert.Equal("Timing.PingWindow out of range", V(w with { Timing = t with { PingWindow = 65 } }));
        Assert.Equal("Best.Score must be >= 0", V(w with { Best = new BestEntryDto { Score = -1, Misses = 0, Rank = 1 } }));
        Assert.Equal("Best.Misses must be >= 0", V(w with { Best = new BestEntryDto { Score = 0, Misses = -1, Rank = 1 } }));
        Assert.Equal("Best.Rank out of range", V(w with { Best = new BestEntryDto { Score = 0, Misses = 0, Rank = 0 } }));
    }

    [Fact]
    public void Round_starting_rules()
    {
        var s = RankedSamples.Starting();
        Assert.Equal("RoundId must be >= 0", V(s with { RoundId = -1 }));
        Assert.Null(V(s with { CountdownMs = 10000 }));
        Assert.Equal("CountdownMs out of range", V(s with { CountdownMs = 10001 }));
        Assert.Equal("CountdownMs out of range", V(s with { CountdownMs = -1 }));
        Assert.Equal("RulesHash must be 64 lowercase hex characters", V(s with { RulesHash = new string('a', 63) }));
        Assert.Equal("RulesHash must be 64 lowercase hex characters", V(s with { RulesHash = new string('A', 64) }));
        Assert.Equal("RulesHash is null", V(s with { RulesHash = null! }));
    }

    [Fact]
    public void Target_spawned_and_changed_rules()
    {
        var s = RankedSamples.Spawned();
        Assert.Equal("RoundId must be >= 0", V(s with { RoundId = -1 }));
        Assert.Equal("TargetId must be >= 0", V(s with { TargetId = -1 }));
        Assert.Null(V(s with { RoundTick = 7199 }));
        Assert.Equal("RoundTick out of range", V(s with { RoundTick = 7200 }));
        Assert.Equal("RoundTick out of range", V(s with { RoundTick = -1 }));
        Assert.Null(V(s with { StartTick = 240 }));
        Assert.Equal("StartTick out of range", V(s with { StartTick = 241 }));
        Assert.Equal("StartTick out of range", V(s with { StartTick = -1 }));
        Assert.Equal("State is null", V(s with { State = null! }));
        Assert.Equal("State.Vx out of range", V(s with { State = RankedSamples.State() with { Vx = 393217 } }));

        var c = RankedSamples.Changed();
        Assert.Equal("RoundId must be >= 0", V(c with { RoundId = -1 }));
        Assert.Equal("TargetId must be >= 0", V(c with { TargetId = -1 }));
        Assert.Null(V(c with { TargetTick = 7199 }));
        Assert.Equal("TargetTick out of range", V(c with { TargetTick = 7200 }));
        Assert.Equal("TargetTick out of range", V(c with { TargetTick = -1 }));
        Assert.Equal("State.Dy out of range", V(c with { State = RankedSamples.State() with { Dy = -393217 } }));
    }

    [Fact]
    public void State_rules()
    {
        var s = RankedSamples.Spawned();
        string? Check(ChaosStateDto d) => V(s with { State = d });
        var ok = RankedSamples.State();
        Assert.Null(Check(ok with { X = 0, Y = PayloadLimits.MinY * 256L }));
        Assert.Null(Check(ok with { X = PayloadLimits.MaxXExclusive * 256L - 1, Y = PayloadLimits.MaxYExclusive * 256L - 1 }));
        Assert.Equal("State.X out of range", Check(ok with { X = -1 }));
        Assert.Equal("State.X out of range", Check(ok with { X = PayloadLimits.MaxXExclusive * 256L }));
        Assert.Equal("State.Y out of range", Check(ok with { Y = PayloadLimits.MinY * 256L - 1 }));
        Assert.Equal("State.Y out of range", Check(ok with { Y = PayloadLimits.MaxYExclusive * 256L }));
        Assert.Null(Check(ok with { Vx = 393216, Vy = -393216, Dx = 393216, Dy = -393216 }));
        Assert.Equal("State.Vx out of range", Check(ok with { Vx = -393217 }));
        Assert.Equal("State.Vy out of range", Check(ok with { Vy = 393217 }));
        Assert.Equal("State.Dx out of range", Check(ok with { Dx = 393217 }));
        Assert.Equal("State.Dy out of range", Check(ok with { Dy = 393217 }));
        Assert.Equal("State.Vx out of range", Check(ok with { Vx = long.MinValue }));
    }

    [Fact]
    public void Shot_decided_rules()
    {
        var d = RankedSamples.Decided();
        Assert.Equal("RoundId must be >= 0", V(d with { RoundId = -1 }));
        Assert.Equal("Sequence must be >= 0", V(d with { Sequence = -1 }));
        Assert.Equal("TargetId must be >= 0", V(d with { TargetId = -1 }));
        Assert.Equal("Hits must be >= 0", V(d with { Hits = -1 }));
        Assert.Equal("Misses must be >= 0", V(d with { Misses = -1 }));
        Assert.Equal("Status unknown", V(d with { Status = "Hit" }));
        Assert.Equal("Status unknown", V(d with { Status = null! }));
        foreach (var s in new[] { "hit", "miss", "rejected" })
            Assert.Null(V(d with { Status = s }));
        Assert.Equal("Reason too long", V(d with { Reason = Long65 }));
        Assert.Null(V(d with { Reason = new string('x', 64) }));
    }

    [Fact]
    public void Round_ended_rules()
    {
        var e = RankedSamples.Ended();
        Assert.Equal("RoundId must be >= 0", V(e with { RoundId = -1 }));
        Assert.Equal("Terminal unknown", V(e with { Terminal = "done" }));
        Assert.Equal("Terminal unknown", V(e with { Terminal = null! }));
        Assert.Equal("AbortReason must be null unless aborted", V(e with { AbortReason = "menu" }));
        var a = e with { Terminal = RankedTerminals.Aborted, AbortReason = "menu" };
        Assert.Null(V(a));
        Assert.Equal("AbortReason required when aborted", V(a with { AbortReason = null }));
        Assert.Equal("AbortReason too long", V(a with { AbortReason = Long65 }));
        Assert.Equal("Score must be >= 0", V(e with { Score = -1 }));
        Assert.Equal("Hits must be >= 0", V(e with { Hits = -1 }));
        Assert.Equal("Misses must be >= 0", V(e with { Misses = -1 }));
        Assert.Equal("Expired must be >= 0", V(e with { Expired = -1 }));
        Assert.Equal("Rejected must be >= 0", V(e with { Rejected = -1 }));
        Assert.Null(V(e with { AccuracyBasisPoints = 0 }));
        Assert.Equal("AccuracyBasisPoints out of range", V(e with { AccuracyBasisPoints = -1 }));
        Assert.Equal("AccuracyBasisPoints out of range", V(e with { AccuracyBasisPoints = 10001 }));
        Assert.Equal("MedianAcquisitionTicks must be >= 0", V(e with { MedianAcquisitionTicks = -1 }));
        Assert.Equal("MeanAcquisitionTicksX1000 must be >= 0", V(e with { MeanAcquisitionTicksX1000 = -1 }));
        Assert.Equal("Rank out of range", V(e with { Rank = 0 }));
        Assert.Null(V(e with { MedianAcquisitionTicks = null, MeanAcquisitionTicksX1000 = null, Rank = null }));
    }

    [Fact]
    public void Ping_and_error_rules()
    {
        Assert.Equal("PingId must be >= 0", V(RankedSamples.Ping() with { PingId = -1 }));
        Assert.Null(V(RankedSamples.Ping() with { RttMs = 60000 }));
        Assert.Equal("RttMs out of range", V(RankedSamples.Ping() with { RttMs = 60001 }));
        Assert.Equal("RttMs out of range", V(RankedSamples.Ping() with { RttMs = -1 }));
        var e = RankedSamples.ServerError();
        Assert.Equal("Code unknown", V(e with { Code = "nope" }));
        Assert.Equal("Code unknown", V(e with { Code = null! }));
        Assert.Equal("Message is null", V(e with { Message = null! }));
        Assert.Equal("Message too long", V(e with { Message = new string('m', 257) }));
        Assert.Null(V(e with { Message = new string('m', 256) }));
    }

    [Fact]
    public void Known_sets()
    {
        Assert.All(new[] { "authFailed", "versionMismatch", "blocked", "busy", "replaced", "protocolViolation", "rateLimited", "serverShutdown", "internalError" },
            c => Assert.True(RankedErrorCodes.IsKnown(c)));
        Assert.False(RankedErrorCodes.IsKnown(null));
        Assert.False(RankedStopReasons.IsKnown(null));
        Assert.False(RankedShotStatuses.IsKnown(null));
    }

    [Theory, InlineData(0), InlineData(65536), InlineData(-1)]
    public void Channel_offer_ports_outside_1_to_65535_are_refused(int port)
    {
        Assert.Equal("Port out of range", V(RankedSamples.Offer() with { Port = port }));
        Assert.Null(V(RankedSamples.Offer() with { Port = 1 }));
        Assert.Null(V(RankedSamples.Offer() with { Port = 65535 }));
    }

    [Theory]
    [InlineData(63), InlineData(65), InlineData(0)]
    public void Tokens_must_be_64_lowercase_hex_by_length(int length)
    {
        var token = new string('a', length);
        Assert.NotNull(V(RankedSamples.Offer() with { Token = token }));
        Assert.NotNull(V(new BindMessage { Token = token }));
    }

    [Fact]
    public void Tokens_must_be_64_lowercase_hex()
    {
        foreach (var token in new[] { new string('A', 64), new string('a', 63) + "g", new string('a', 63) + " ", null! })
        {
            Assert.NotNull(V(RankedSamples.Offer() with { Token = token }));
            Assert.NotNull(V(new BindMessage { Token = token }));
        }
        Assert.Null(V(new BindMessage { Token = "0123456789abcdef" + new string('f', 48) }));
        Assert.Null(V(new BoundMessage()));
    }
}
