using System.Collections.Generic;
using System.Linq;

namespace PrecisionArena.Client;

/// <summary>The one ordered list of cursor looks. Add a look by adding its class and one entry here.</summary>
public static class CursorLooks
{
    public const string DefaultId = "ring";

    private static readonly CustomImageLook Custom = new();

    public static IReadOnlyList<ICursorLook> All { get; } = new ICursorLook[]
    {
        new CleanRingLook(),
        new SoftGlowLook(),
        new AccentRingLook(),
        Custom,
    };

    public static IReadOnlySet<string> Ids { get; } = All.Select(l => l.Id).ToHashSet();

    private static readonly Dictionary<string, ICursorLook> ById = All.ToDictionary(l => l.Id);

    /// <summary>Hooks the custom look to its image; called once at startup, before any look is resolved.</summary>
    public static void Init(CustomCursorImage custom) => Custom.Source = custom;

    /// <summary>The look with this id, or the default ring look when the id is unknown or the custom image is not loaded. Not for per-frame use.</summary>
    public static ICursorLook Resolve(string id) =>
        ById.TryGetValue(id, out ICursorLook? look) && (look != Custom || Custom.HasImage) ? look : ById[DefaultId];
}
