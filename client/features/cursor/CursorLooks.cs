using System.Collections.Generic;
using System.Linq;

namespace PrecisionArena.Client;

/// <summary>The one ordered list of cursor looks. Add a look by adding its class and one entry here.</summary>
public static class CursorLooks
{
    public const string DefaultId = "ring";

    public static IReadOnlyList<ICursorLook> All { get; } = new ICursorLook[]
    {
        new CleanRingLook(),
        new SoftGlowLook(),
        new AccentRingLook(),
    };

    public static IReadOnlySet<string> Ids { get; } = All.Select(l => l.Id).ToHashSet();

    /// <summary>The look with this id, or the default ring look when the id is unknown.</summary>
    public static ICursorLook Resolve(string id) =>
        All.FirstOrDefault(l => l.Id == id) ?? All.First(l => l.Id == DefaultId);
}
