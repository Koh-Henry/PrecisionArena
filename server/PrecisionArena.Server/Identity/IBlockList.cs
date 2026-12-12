namespace PrecisionArena.Server;

/// <summary>
/// The Steam IDs the server refuses with <c>blocked</c>, checked after Steam accepts a ticket. It's asked on every
/// sign-in, so it must answer at once; it may be called from any thread.
/// </summary>
public interface IBlockList
{
    bool IsBlocked(ulong steamId);
}

/// <summary>Blocks nobody: the list until one is backed by the database.</summary>
public sealed class EmptyBlockList : IBlockList
{
    private EmptyBlockList()
    {
    }

    public static EmptyBlockList Instance { get; } = new();

    public bool IsBlocked(ulong steamId) => false;
}
