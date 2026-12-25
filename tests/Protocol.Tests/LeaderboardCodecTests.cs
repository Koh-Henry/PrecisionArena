using System;
using System.Linq;
using System.Text;
using System.Text.Json;
using Xunit;

namespace PrecisionArena.Protocol.Tests;

public sealed class LeaderboardCodecTests
{
    private static LeaderboardMessage Request(int count) => new()
    {
        RequestId = int.MaxValue,
        Kind = "friends",
        Part = 0,
        Last = true,
        FriendIds = Enumerable.Range(0, count).Select(i => ulong.MaxValue - (ulong)i).ToArray(),
    };

    private static LeaderboardEntryDto Entry(int index) => new()
    {
        Rank = int.MaxValue - 20 + index,
        SteamId = ulong.MaxValue - (ulong)index,
        Score = int.MaxValue,
        Misses = int.MaxValue,
        AchievedUtc = "2024-02-29T23:59:59.999Z",
    };

    private static LeaderboardPageMessage Page(int count) => new()
    {
        RequestId = int.MaxValue,
        Kind = "friends",
        BoardId = "chaos_click_v1/0ffca93207c22880/g1/t1",
        Page = 0,
        Last = true,
        Entries = Enumerable.Range(0, count).Select(Entry).ToArray(),
        YourEntry = null,
    };

    [Fact]
    public void Worst_case_frames_round_trip()
    {
        var query = Request(125) with { Last = false };
        var page = Page(20) with { Page = 11, Last = false, YourEntry = Entry(20) };
        var request = RankedCodec.Encode(query);
        var reply = RankedCodec.Encode(page);
        Assert.InRange(request.Length, 1, 4096);
        Assert.InRange(reply.Length, 1, 4096);

        using var clientJson = JsonDocument.Parse(request);
        using var serverJson = JsonDocument.Parse(reply);
        Assert.Equal("leaderboard", clientJson.RootElement.GetProperty("type").GetString());
        Assert.Equal(ulong.MaxValue, clientJson.RootElement.GetProperty("friendIds")[0].GetUInt64());
        Assert.Equal("leaderboardPage", serverJson.RootElement.GetProperty("type").GetString());
        var first = serverJson.RootElement.GetProperty("entries")[0];
        Assert.Equal(ulong.MaxValue, first.GetProperty("steamId").GetUInt64());
        Assert.Equal(new[] { "achievedUtc", "misses", "rank", "score", "steamId" },
            first.EnumerateObject().Select(property => property.Name).Order(StringComparer.Ordinal));

        var client = RankedCodec.DecodeClient(request);
        var server = RankedCodec.DecodeServer(reply);
        Assert.True(client.Ok);
        Assert.True(server.Ok);
        var decodedQuery = Assert.IsType<LeaderboardMessage>(client.Message);
        var decodedPage = Assert.IsType<LeaderboardPageMessage>(server.Message);
        Assert.Equal(query.FriendIds, decodedQuery.FriendIds);
        Assert.Equal(query, decodedQuery with { FriendIds = query.FriendIds });
        Assert.Equal(page.Entries, decodedPage.Entries);
        Assert.Equal(page, decodedPage with { Entries = page.Entries });
    }

    [Fact]
    public void Invalid_shapes_fail_strict_decoding()
    {
        static bool AcceptsIds(string ids) => RankedCodec.DecodeClient(Encoding.UTF8.GetBytes(
            $$"""{"type":"leaderboard","requestId":1,"kind":"friends","part":0,"last":true,"friendIds":{{ids}}}""")).Ok;
        static bool AcceptsPage(string rows) => RankedCodec.DecodeServer(Encoding.UTF8.GetBytes(
            $$"""{"type":"leaderboardPage","requestId":1,"kind":"top","boardId":"b","page":0,"last":true,{{rows}}}""")).Ok;

        Assert.True(AcceptsIds("[1]"));
        Assert.False(AcceptsIds("null"));
        Assert.False(AcceptsIds("[null]"));
        Assert.False(AcceptsIds("[-1]"));
        Assert.False(AcceptsIds("[1,0]"));
        Assert.False(AcceptsIds("[18446744073709551616]"));
        Assert.False(AcceptsIds("""["1"]"""));
        Assert.False(AcceptsIds("[[[[1]]]]"));
        Assert.True(AcceptsPage(""" "entries":[],"yourEntry":null"""));
        Assert.False(AcceptsPage(""" "entries":null,"yourEntry":null"""));
        Assert.False(AcceptsPage(""" "entries":[null],"yourEntry":null"""));
        Assert.False(AcceptsPage(""" "entries":[]"""));
        Assert.False(RankedCodec.DecodeClient(
            """{"type":"leaderboard","requestId":1,"kind":"top","part":0,"last":"true","friendIds":[]}"""u8).Ok);
        Assert.False(RankedCodec.DecodeServer("""{"type":"leaderboardBusy","requestId":1,"requestId":2}"""u8).Ok);
        Assert.False(RankedCodec.DecodeServer("""{"type":"leaderboardBusy","requestId":1,"score":1}"""u8).Ok);
        Assert.False(RankedCodec.DecodeClient(RankedCodec.Encode(Page(0))).Ok);
        Assert.False(RankedCodec.DecodeServer(RankedCodec.Encode(Request(0))).Ok);
    }

    [Fact]
    public void Frames_respect_the_byte_limit_and_header_fields()
    {
        var json = Encoding.UTF8.GetString(RankedCodec.Encode(Request(0)));
        Assert.True(RankedCodec.DecodeClient(Encoding.UTF8.GetBytes(json.PadRight(4096))).Ok);
        Assert.False(RankedCodec.DecodeClient(Encoding.UTF8.GetBytes(json.PadRight(4097))).Ok);
        Assert.False(RankedCodec.DecodeClient(RankedCodec.Encode(Request(0) with { RequestId = 0 })).Ok);
        Assert.False(RankedCodec.DecodeServer(RankedCodec.Encode(Page(0) with { RequestId = -1 })).Ok);
        Assert.False(RankedCodec.DecodeServer(RankedCodec.Encode(new LeaderboardBusyMessage { RequestId = 0 })).Ok);
        Assert.False(RankedCodec.DecodeServer(RankedCodec.Encode(Page(0) with { BoardId = "" })).Ok);
        Assert.False(RankedCodec.DecodeServer(RankedCodec.Encode(Page(0) with { BoardId = "a\nb" })).Ok);
        Assert.False(RankedCodec.DecodeServer(RankedCodec.Encode(Page(0) with { BoardId = new string('a', 65) })).Ok);
    }

    [Theory]
    [InlineData("top", 0, true, 0, true)]
    [InlineData("top", 0, false, 0, false)]
    [InlineData("top", 1, true, 0, false)]
    [InlineData("top", 0, true, 1, false)]
    [InlineData("Top", 0, true, 0, false)]
    [InlineData("friends", -1, true, 1, false)]
    [InlineData("friends", 0, true, 0, true)]
    [InlineData("friends", 0, true, 125, true)]
    [InlineData("friends", 0, true, 126, false)]
    [InlineData("friends", 0, false, 124, false)]
    [InlineData("friends", 0, false, 126, false)]
    [InlineData("friends", 1, false, 125, false)]
    [InlineData("friends", 1, true, 0, false)]
    [InlineData("friends", 1, true, 1, true)]
    [InlineData("friends", 1, true, 125, true)]
    [InlineData("friends", 1, true, 126, false)]
    [InlineData("friends", 2, true, 1, false)]
    public void Requests_enforce_part_bounds(string kind, int part, bool last, int count, bool valid)
    {
        var message = Request(count) with { Kind = kind, Part = part, Last = last };
        Assert.Equal(valid, RankedCodec.DecodeClient(RankedCodec.Encode(message)).Ok);
    }

    [Theory]
    [InlineData("top", 0, true, 0, true)]
    [InlineData("top", 0, false, 19, false)]
    [InlineData("top", 0, true, 21, false)]
    [InlineData("top", 1, true, 0, false)]
    [InlineData("top", 1, true, 1, true)]
    [InlineData("top", 3, false, 20, true)]
    [InlineData("top", 4, false, 20, false)]
    [InlineData("top", 4, true, 20, true)]
    [InlineData("top", 5, true, 1, false)]
    [InlineData("friends", 0, true, 0, true)]
    [InlineData("friends", -1, true, 1, false)]
    [InlineData("friends", 12, true, 10, true)]
    [InlineData("friends", 12, true, 11, false)]
    [InlineData("friends", 12, false, 20, false)]
    [InlineData("friends", 13, true, 1, false)]
    [InlineData("friends", int.MaxValue, true, 1, false)]
    [InlineData("unknown", 0, true, 1, false)]
    public void Pages_enforce_row_and_page_bounds(string kind, int page, bool last, int count, bool valid)
    {
        var message = Page(count) with { Kind = kind, Page = page, Last = last };
        Assert.Equal(valid, RankedCodec.DecodeServer(RankedCodec.Encode(message)).Ok);
    }

    [Fact]
    public void Entries_and_own_row_must_be_valid()
    {
        var entry = Entry(1);
        var zero = entry with { Rank = 1, SteamId = 1, Score = 0, Misses = 0 };
        Assert.True(RankedCodec.DecodeServer(RankedCodec.Encode(Page(0) with { YourEntry = zero })).Ok);
        LeaderboardEntryDto[] invalid =
        [
            entry with { Rank = 0 },
            entry with { SteamId = 0 },
            entry with { Score = -1 },
            entry with { Misses = -1 },
            entry with { AchievedUtc = "2023-02-29T23:59:59.999Z" },
            entry with { AchievedUtc = "2024-02-29T23:59:59.99Z" },
            entry with { AchievedUtc = "2024-02-29T23:59:59.999+00:00" },
            entry with { AchievedUtc = "2024-02-29T23:59:59.999z" },
            entry with { AchievedUtc = "2024-02-29T23:59:59.999Z\0" },
        ];
        foreach (var row in invalid)
        {
            Assert.False(RankedCodec.DecodeServer(RankedCodec.Encode(Page(0) with { Entries = [Entry(0), row] })).Ok);
            Assert.False(RankedCodec.DecodeServer(RankedCodec.Encode(Page(0) with { YourEntry = row })).Ok);
        }
    }

    [Fact]
    public void Validation_handles_nulls_without_throwing()
    {
        Assert.NotNull(RankedPayloadLimits.Validate(Request(0) with { FriendIds = null! }));
        Assert.NotNull(RankedPayloadLimits.Validate(Page(0) with { Entries = null! }));
        Assert.NotNull(RankedPayloadLimits.Validate(Page(0) with { Entries = [null!] }));
        Assert.NotNull(RankedPayloadLimits.Validate(Page(0) with { YourEntry = Entry(0) with { AchievedUtc = null! } }));
    }

    [Fact]
    public void Busy_and_save_errors_round_trip()
    {
        var busy = new LeaderboardBusyMessage { RequestId = int.MaxValue };
        Assert.Equal(busy, RankedCodec.DecodeServer("""{"type":"leaderboardBusy","requestId":2147483647}"""u8).Message);
        Assert.Equal(busy, RankedCodec.DecodeServer(RankedCodec.Encode(busy)).Message);
        foreach (var code in new[] { "saveFailed", "saveUnconfirmed" })
        {
            var error = new ServerErrorMessage { Code = code, Message = "Save error" };
            Assert.Equal(error, RankedCodec.DecodeServer(RankedCodec.Encode(error)).Message);
        }
    }
}
