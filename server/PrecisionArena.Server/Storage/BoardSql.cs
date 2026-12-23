namespace PrecisionArena.Server;

/// <summary>The SQL that reads and writes the board: ties go to the round stored first, and blocked players are left out.</summary>
internal static class BoardSql
{
    // CROSS JOIN keeps boards as the outer loop, so the board index gives the order and nothing is sorted.
    public const string Top = """
        SELECT p.steam_id, b.score, b.misses, b.achieved_utc
        FROM boards b CROSS JOIN players p ON p.id = b.player_id
        WHERE b.board_id = $board AND p.blocked = 0
        ORDER BY b.score DESC, b.misses, b.seq LIMIT $count OFFSET $offset
        """;

    public const string Own = """
        SELECT p.steam_id, b.score, b.misses, b.achieved_utc, b.seq
        FROM boards b JOIN players p ON p.id = b.player_id
        WHERE b.board_id = $board AND b.player_id = $player AND p.blocked = 0
        """;

    public const string Rank = """
        SELECT 1 + COUNT(*) FROM boards b CROSS JOIN players p ON p.id = b.player_id
        WHERE b.board_id = $board AND b.score >= $score AND p.blocked = 0
          AND (b.score > $score OR b.misses < $misses OR (b.misses = $misses AND b.seq < $seq))
        """;

    public const string Friends = """
        WITH ranked AS (
          SELECT p.steam_id, b.score, b.misses, b.achieved_utc,
                 ROW_NUMBER() OVER (ORDER BY b.score DESC, b.misses, b.seq) AS rank
          FROM boards b CROSS JOIN players p ON p.id = b.player_id
          WHERE b.board_id = $board AND p.blocked = 0)
        SELECT rank, steam_id, score, misses, achieved_utc FROM ranked
        WHERE steam_id IN (SELECT value FROM json_each($ids)) ORDER BY rank
        """;

    public const string Upsert = """
        INSERT INTO boards(board_id, player_id, score, misses, seq, achieved_utc)
        VALUES($board, $player, $score, $misses, $seq, $now)
        ON CONFLICT(board_id, player_id) DO UPDATE SET
          score = excluded.score, misses = excluded.misses, seq = excluded.seq, achieved_utc = excluded.achieved_utc
        WHERE excluded.score > boards.score OR (excluded.score = boards.score AND excluded.misses < boards.misses)
        """;

    /// <summary>After deleting a player's entry: puts back their best round that still counts, if any.</summary>
    public const string Recompute = """
        INSERT INTO boards(board_id, player_id, score, misses, seq, achieved_utc)
        SELECT board_id, player_id, score, misses, seq, ended_utc FROM rounds
        WHERE player_id = $player AND board_id = $board AND status = 0 AND invalidated = 0
        ORDER BY score DESC, misses, seq LIMIT 1
        """;
}
