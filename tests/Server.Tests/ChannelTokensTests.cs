using System.Collections.Generic;
using System.Linq;
using PrecisionArena.Server;
using Xunit;

namespace PrecisionArena.Server.Tests;

public class ChannelTokensTests
{
    private const long IssuedUs = 5_000_000;

    private sealed class Owner;

    [Fact]
    public void A_token_redeems_once_for_its_owner()
    {
        var tokens = new ChannelTokens<Owner>();
        var owner = new Owner();
        string token = tokens.Issue(owner, IssuedUs);

        Assert.True(tokens.TryRedeem(token, IssuedUs + 1, out var redeemed));
        Assert.Same(owner, redeemed);
        Assert.False(tokens.TryRedeem(token, IssuedUs + 2, out var again));
        Assert.Null(again);
    }

    [Fact]
    public void A_token_expires_ten_seconds_after_issue()
    {
        var tokens = new ChannelTokens<Owner>();
        var late = new Owner();
        var inTime = new Owner();
        string lateToken = tokens.Issue(late, IssuedUs);
        string inTimeToken = tokens.Issue(inTime, IssuedUs);

        Assert.False(tokens.TryRedeem(lateToken, IssuedUs + 10_000_001, out _));
        Assert.True(tokens.TryRedeem(inTimeToken, IssuedUs + 9_999_999, out var redeemed));
        Assert.Same(inTime, redeemed);
    }

    [Fact]
    public void A_revoked_owner_s_token_never_redeems()
    {
        var tokens = new ChannelTokens<Owner>();
        var revoked = new Owner();
        var kept = new Owner();
        string revokedToken = tokens.Issue(revoked, IssuedUs);
        string keptToken = tokens.Issue(kept, IssuedUs);

        tokens.Revoke(revoked);

        Assert.False(tokens.TryRedeem(revokedToken, IssuedUs + 1, out _));
        Assert.True(tokens.TryRedeem(keptToken, IssuedUs + 1, out var redeemed));
        Assert.Same(kept, redeemed);
    }

    [Fact]
    public void Tokens_are_64_lowercase_hex_and_distinct()
    {
        var tokens = new ChannelTokens<Owner>();
        var issued = new List<string>();
        for (int i = 0; i < 1000; i++)
        {
            issued.Add(tokens.Issue(new Owner(), IssuedUs));
        }

        Assert.All(issued, token =>
        {
            Assert.Equal(64, token.Length);
            Assert.All(token, c => Assert.True(c is >= '0' and <= '9' or >= 'a' and <= 'f', $"'{c}' in {token}"));
        });
        Assert.Equal(issued.Count, issued.Distinct().Count());
    }
}
