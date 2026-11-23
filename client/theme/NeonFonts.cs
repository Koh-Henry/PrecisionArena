using System.Collections.Generic;
using Godot;

namespace PrecisionArena.Client;

/// <summary>The bundled variable fonts at a chosen weight: Orbitron for display text, Exo 2 for everything else.</summary>
public static class NeonFonts
{
    private static readonly Dictionary<int, Font> DisplayCache = new();
    private static readonly Dictionary<int, Font> BodyCache = new();
    private static FontFile? _orbitron;
    private static FontFile? _exo2;

    /// <summary>Orbitron at <paramref name="weight"/> (500, 700 or 900 in use); 700 is the default.</summary>
    public static Font Display(int weight = 700) => Cached(DisplayCache, weight, ref _orbitron, "res://assets/fonts/Orbitron-Variable.ttf");

    /// <summary>Exo 2 at <paramref name="weight"/> (400, 600 or 700 in use); 400 is the default.</summary>
    public static Font Body(int weight = 400) => Cached(BodyCache, weight, ref _exo2, "res://assets/fonts/Exo2-Variable.ttf");

    private static Font Cached(Dictionary<int, Font> cache, int weight, ref FontFile? file, string path)
    {
        if (cache.TryGetValue(weight, out Font? cached) && GodotObject.IsInstanceValid(cached))
        {
            return cached;
        }

        file = GodotObject.IsInstanceValid(file) ? file : GD.Load<FontFile>(path);
        var variation = new FontVariation { BaseFont = file };
        variation.VariationOpentype = new Godot.Collections.Dictionary
        {
            [TextServerManager.GetPrimaryInterface().NameToTag("wght")] = weight,
        };
        cache[weight] = variation;
        return variation;
    }
}
