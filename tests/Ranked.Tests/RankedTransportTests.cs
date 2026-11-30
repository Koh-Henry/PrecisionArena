using System;
using Xunit;

namespace PrecisionArena.Ranked.Tests;

public sealed class RankedTransportTests
{
    [Fact]
    public void A_round_records_the_transport_it_ran_on()
    {
        var h = new RoundHarness();
        var round = new RankedRound(h.Setup with { Transport = RankedTransports.Channel }, RoundHarness.StartUs);
        round.Abort(RankedAbortReason.Menu, RoundHarness.StartUs + 1);

        Assert.Equal("channel", round.Record.Envelope.Transport);
    }

    [Theory]
    [InlineData("carrier")]
    [InlineData("")]
    [InlineData("WSS")]
    public void A_round_setup_with_an_unknown_transport_is_refused(string transport)
    {
        var h = new RoundHarness();
        Assert.Throws<ArgumentException>(() => new RankedRound(h.Setup with { Transport = transport }, RoundHarness.StartUs));
    }

    [Fact]
    public void Only_the_two_transports_are_known()
    {
        Assert.Equal(new[] { true, true, false, false }, new[]
        {
            RankedTransports.IsKnown("channel"), RankedTransports.IsKnown("wss"), RankedTransports.IsKnown(null), RankedTransports.IsKnown("udp"),
        });
    }
}
