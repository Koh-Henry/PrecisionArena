using System.Collections.Generic;

namespace PrecisionArena.Client;

/// <summary>The available target looks. Only Orange glow exists today; a target-colour setting can pick from <see cref="Ids"/> later.</summary>
public static class TargetLooks
{
    public const string DefaultId = "orange";

    private static readonly ITargetLook Orange = new OrangeGlowLook();

    public static IReadOnlyList<ITargetLook> All { get; } = new[] { Orange };

    public static IReadOnlyList<string> Ids { get; } = new[] { Orange.Id };

    /// <summary>The look with this id, or Orange glow when the id is unknown.</summary>
    public static ITargetLook Resolve(string id)
    {
        foreach (ITargetLook look in All)
        {
            if (look.Id == id)
            {
                return look;
            }
        }

        return Orange;
    }
}
