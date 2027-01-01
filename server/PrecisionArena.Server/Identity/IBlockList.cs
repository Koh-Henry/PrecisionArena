namespace PrecisionArena.Server;

/// <summary>
/// Optional external block check after Steam accepts a ticket. Answer immediately on any thread.
/// If this check allows the player, the store still checks the persisted block during sign-in.
/// </summary>
public interface IBlockList
{
    bool IsBlocked(ulong steamId);
}

/// <summary>The default host has no external blocks. RankedStore enforces the SQLite decisions.</summary>
public sealed class EmptyBlockList : IBlockList
{
    private EmptyBlockList()
    {
    }

    public static EmptyBlockList Instance { get; } = new();

    public bool IsBlocked(ulong steamId) => false;
}
