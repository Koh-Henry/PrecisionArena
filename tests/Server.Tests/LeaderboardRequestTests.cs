using System.Linq;
using PrecisionArena.Protocol;
using Xunit;

namespace PrecisionArena.Server.Tests;

public sealed class LeaderboardRequestTests
{
    [Theory]
    [InlineData(false, 4_999_999, "ready")]
    [InlineData(true, 4_999_999, "busy")]
    [InlineData(false, 5_000_000, "invalid")]
    [InlineData(true, 5_000_000, "invalid")]
    public void Two_full_friends_parts_keep_the_initial_decision_until_the_deadline(
        bool initiallyBusy, long elapsedUs, string expectedStatus)
    {
        const int size = RankedProtocol.MaxFriendIdsPerPart;
        var ids = Enumerable.Range(1, 2 * size).Select(id => (ulong)id).ToArray();
        Assert.Equal(RankedProtocol.MaxFriendIds, ids.Length);

        LeaderboardMessage Decode(int part)
        {
            var frame = RankedCodec.Encode(new LeaderboardMessage
            {
                RequestId = 1, Kind = RankedLeaderboardKinds.Friends, Part = part, Last = part == 1,
                FriendIds = ids[(part * size)..((part + 1) * size)],
            });
            return Assert.IsType<LeaderboardMessage>(RankedCodec.DecodeClient(frame).Message);
        }

        var request = new LeaderboardRequest();
        Assert.Equal("partial", request.Accept(Decode(0), 123, initiallyBusy).Status);
        var result = request.Accept(Decode(1), 123 + elapsedUs, !initiallyBusy);
        Assert.Equal(expectedStatus, result.Status);
        Assert.Equal(expectedStatus == "ready" ? ids : null, result.Filter);
    }
}
