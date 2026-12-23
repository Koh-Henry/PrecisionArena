using PrecisionArena.Ranked;
using PrecisionArena.Ranked.TestSupport;
using Xunit;

namespace PrecisionArena.Server.Tests;

public class StoreRecordsTests
{
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void Genuine_records_audit_clean(bool completed) =>
        Assert.Empty(RankedAudit.Verify(StoreRecords.Genuine(completed)).Mismatches);

    [Fact]
    public void Made_up_records_have_their_own_round_id_on_the_current_board()
    {
        RankedRoundRecord first = StoreRecords.Completed(5, 900, 2);
        RankedRoundRecord second = StoreRecords.Completed(5, 900, 2);

        Assert.NotEqual(first.Envelope.RoundId, second.Envelope.RoundId);
        Assert.Equal(RankedBoard.CurrentId, first.Envelope.BoardId);
        Assert.Equal((5UL, 900, 2), (first.Envelope.SteamId, first.Replay.Result.Score, first.Replay.Result.Misses));
    }
}
