using OmenControl.Hardware;

namespace OmenControl.Services;

public enum LightMode { Static, Animation, Off }

/// <summary>Per-effect choices, remembered separately for each effect like HP does.</summary>
public sealed class EffectConfig
{
    public bool Custom { get; set; }
    public LightTheme Theme { get; set; } = LightTheme.Volcano;
    public List<string> Colors { get; set; } = new() { "#EA002A" };
    public int Speed { get; set; } = 1;
    public bool Right { get; set; } = true;
}

public sealed class LightingSettings
{
    /// <summary>False until the user changes lighting here; until then startup leaves HP's lighting alone.</summary>
    public bool Configured { get; set; }

    public LightMode KeyboardMode { get; set; } = LightMode.Animation;
    public KbEffect KeyboardEffect { get; set; } = KbEffect.Ghosting;
    public Dictionary<KbEffect, EffectConfig> KeyboardEffects { get; set; } = new();
    /// <summary>Reactive effect: use the painted static layout as the base instead of the single base colour.</summary>
    public bool ReactiveBaseIsPaint { get; set; }
    /// <summary>Static colour per LED index (180), "#RRGGBB".</summary>
    public string[] KeyColors { get; set; } = Enumerable.Repeat("#EA002A", KeyboardLighting.LedCount).ToArray();

    public LightMode LightBarMode { get; set; } = LightMode.Static;
    public LbEffect LightBarEffect { get; set; } = LbEffect.ColorCycle;
    public Dictionary<LbEffect, EffectConfig> LightBarEffects { get; set; } = new();
    public string[] LightBarZones { get; set; } = Enumerable.Repeat("#EA002A", 4).ToArray();
    public int LightBarBrightness { get; set; } = 100;
    /// <summary>The link button: light bar mirrors the keyboard animation.</summary>
    public bool LightBarFollowsKeyboard { get; set; }

    public EffectConfig For(KbEffect e)
    {
        if (!KeyboardEffects.TryGetValue(e, out var c)) KeyboardEffects[e] = c = DefaultFor(e);
        return c;
    }

    public EffectConfig For(LbEffect e)
    {
        if (!LightBarEffects.TryGetValue(e, out var c)) LightBarEffects[e] = c = new EffectConfig { Theme = LightTheme.Galaxy };
        return c;
    }

    /// <summary>HP's defaults for this keyboard (KbAnimationDefaultSetting_Voco.json).</summary>
    public static EffectConfig DefaultFor(KbEffect e) => e switch
    {
        KbEffect.Starlight or KbEffect.Ripple => new EffectConfig { Theme = LightTheme.Ocean },
        KbEffect.Ghosting => new EffectConfig { Theme = LightTheme.Jungle },
        KbEffect.Wave or KbEffect.Confetti => new EffectConfig { Theme = LightTheme.Galaxy },
        KbEffect.Breathing => new EffectConfig { Custom = true, Speed = 0 },
        KbEffect.Raindrop => new EffectConfig { Custom = true, Speed = 2, Colors = new() { "#0FFA36" } },
        KbEffect.Swipe => new EffectConfig { Custom = true, Colors = new() { "#FF0000", "#0000FF" } },
        // Colours = { base, press }; Speed = fade time (slow / medium / fast).
        KbEffect.Reactive => new EffectConfig { Custom = true, Colors = new() { "#1AF23C", "#EA0029" } },
        _ => new EffectConfig(),
    };
}
