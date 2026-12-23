using System.Collections.Generic;
using System.Linq;
using System.Text;
using Xunit;

namespace PrecisionArena.Protocol.Tests;

public class LeaderboardMessageTests
{
    private const long MaxUtcMs = 253_402_300_799_999;

    private static LeaderboardMessage Top(int offset = 0) =>
        new() { RequestId = 1, Kind = RankedLeaderboardKinds.Top, Offset = offset, FriendIds = [] };

    private static LeaderboardMessage Friends(params ulong[] ids) =>
        new() { RequestId = 1, Kind = RankedLeaderboardKinds.Friends, Offset = 0, FriendIds = ids };

    private static LeaderboardEntryDto Entry(int rank, ulong steamId) =>
        new() { Rank = rank, SteamId = steamId, Score = 100, Misses = 1, AchievedUtcMs = 1_798_000_000_000 };

    private static LeaderboardPageMessage Page(params LeaderboardEntryDto[] entries) =>
        new() { RequestId = 1, Entries = entries, YourEntry = null, Refused = null };

    private static ulong[] Ids(int count) => Enumerable.Range(0, count).Select(i => ulong.MaxValue - (ulong)i).ToArray();

    [Fact]
    public void Leaderboard_messages_round_trip_byte_for_byte()
    {
        // Records holding lists compare by reference, so the bytes are compared instead.
        byte[] request = RankedCodec.Encode(Friends(1, 2));
        Assert.Equal(request, RankedCodec.Encode(RankedCodec.DecodeClient(request).Message!));
        byte[] page = RankedCodec.Encode(Page(Entry(1, 5), Entry(2, 6)) with { YourEntry = Entry(2, 6) });
        Assert.Equal(page, RankedCodec.Encode(RankedCodec.DecodeServer(page).Message!));
        Assert.StartsWith("{\"type\":\"leaderboardPage\"", Encoding.UTF8.GetString(page));
    }

    [Fact]
    public void A_full_page_and_a_full_request_fit_in_one_frame()
    {
        var largest = new LeaderboardEntryDto
        {
            Rank = int.MaxValue, SteamId = ulong.MaxValue, Score = int.MaxValue, Misses = int.MaxValue, AchievedUtcMs = MaxUtcMs,
        };
        var page = new LeaderboardPageMessage
        {
            RequestId = int.MaxValue,
            Entries = Ids(RankedProtocol.LeaderboardPageSize).Select(id => largest with { SteamId = id }).ToArray(),
            YourEntry = largest,
            Refused = null,
        };
        byte[] pageBytes = RankedCodec.Encode(page);
        byte[] requestBytes = RankedCodec.Encode(Friends(Ids(RankedProtocol.LeaderboardPageSize)) with { RequestId = int.MaxValue });

        Assert.True(pageBytes.Length <= RankedProtocol.MaxFrameBytes, $"{pageBytes.Length} bytes");
        Assert.True(requestBytes.Length <= RankedProtocol.MaxFrameBytes, $"{requestBytes.Length} bytes");
        Assert.True(RankedCodec.DecodeServer(pageBytes).Ok);
        Assert.True(RankedCodec.DecodeClient(requestBytes).Ok);
    }

    public static IEnumerable<object?[]> Requests()
    {
        yield return [Top(), null];
        yield return [Top(75), null];
        yield return [Friends(), null];
        yield return [Friends(Ids(25)), null];
        yield return [Top() with { RequestId = -1 }, "RequestId must be >= 0"];
        yield return [Top() with { Kind = "all" }, "Kind unknown"];
        yield return [Top(10), "Offset out of range"];
        yield return [Top(100), "Offset out of range"];
        yield return [Top(-25), "Offset out of range"];
        yield return [Top() with { FriendIds = [1] }, "FriendIds must be empty for top"];
        yield return [Friends(1) with { Offset = 25 }, "Offset out of range"];
        yield return [Friends(Ids(26)), "FriendIds too long"];
        yield return [Friends(0), "FriendIds holds a zero"];
        yield return [Friends(7, 7), "FriendIds holds a repeat"];
        yield return [Top() with { FriendIds = null! }, "FriendIds is null"];
    }

    [Theory, MemberData(nameof(Requests))]
    public void Leaderboard_request_rules(LeaderboardMessage message, string? error) =>
        Assert.Equal(error, RankedPayloadLimits.Validate(message));

    public static IEnumerable<object?[]> Pages()
    {
        yield return [Page(), null];
        yield return [Page(Entry(1, 5), Entry(1, 6)), null];
        yield return [Page() with { Refused = RankedBoardRefusals.Busy }, null];
        yield return [Page() with { RequestId = -1 }, "RequestId must be >= 0"];
        yield return [Page() with { Entries = null! }, "Entries is null"];
        yield return [Page(Ids(26).Select(id => Entry(1, id)).ToArray()), "Entries too long"];
        yield return [Page([null!]), "Entry is null"];
        yield return [Page(Entry(2, 5), Entry(1, 6)), "Entries out of order"];
        yield return [Page(Entry(1, 5), Entry(2, 5)), "Entries holds a repeat"];
        yield return [Page(Entry(0, 5)), "Entry.Rank out of range"];
        yield return [Page(Entry(1, 0)), "Entry.SteamId out of range"];
        yield return [Page(Entry(1, 5) with { Score = -1 }), "Entry.Score must be >= 0"];
        yield return [Page(Entry(1, 5) with { Misses = -1 }), "Entry.Misses must be >= 0"];
        yield return [Page(Entry(1, 5) with { AchievedUtcMs = MaxUtcMs + 1 }), "Entry.AchievedUtcMs out of range"];
        yield return [Page(Entry(1, 5) with { AchievedUtcMs = -1 }), "Entry.AchievedUtcMs out of range"];
        yield return [Page() with { YourEntry = Entry(0, 5) }, "Entry.Rank out of range"];
        yield return [Page() with { Refused = "tired" }, "Refused unknown"];
        yield return [Page(Entry(1, 5)) with { Refused = RankedBoardRefusals.Busy }, "a refusal carries no entries"];
        yield return [Page() with { YourEntry = Entry(1, 5), Refused = RankedBoardRefusals.Busy }, "a refusal carries no entries"];
    }

    [Theory, MemberData(nameof(Pages))]
    public void Leaderboard_page_rules(LeaderboardPageMessage message, string? error) =>
        Assert.Equal(error, RankedPayloadLimits.Validate(message));
}
