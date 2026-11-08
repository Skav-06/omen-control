using System.Windows.Media;
using OmenControl.Hardware;

namespace OmenControl.Services;

/// <summary>
/// Applies lighting settings to the keyboard and light bar. Keyboard changes are written to its flash only after
/// edits settle (2 s), so painting keys does not wear the flash. The light bar is re-applied at startup.
/// </summary>
public sealed class LightingService
{
    readonly AppSettings _settings;
    readonly Timer _persistTimer;
    readonly ReactiveLighting _reactive = new();

    /// <summary>Fade-back time for the Reactive effect per speed step (slow, medium, fast).</summary>
    public static readonly int[] ReactiveFadeMs = { 1200, 600, 250 };

    /// <summary>Representative colours of the preset themes, for previews and fades.</summary>
    public static readonly Dictionary<LightTheme, string[]> ThemeColors = new()
    {
        [LightTheme.Volcano] = new[] { "#FF2A00", "#FF7A00", "#FFB000", "#C80000" },
        [LightTheme.Jungle] = new[] { "#00C83C", "#7AF000", "#00F0A0", "#2A8A00" },
        [LightTheme.Ocean] = new[] { "#0050FF", "#00B4FF", "#00F0E0", "#3A00C8" },
        [LightTheme.Galaxy] = new[] { "#FF00C8", "#8A00FF", "#0050FF", "#00F0FF" },
    };

    /// <summary>Raised after the active lighting was replaced (preset or schedule), so the page can redraw.</summary>
    public event Action? LightingChanged;

    public LightingService(AppSettings settings)
    {
        _settings = settings;
        _persistTimer = new Timer(_ => { Task.Run(() => KeyboardLighting.Persist()); }, null, Timeout.Infinite, Timeout.Infinite);
    }

    public LightingSettings L => _settings.Lighting;

    public bool KeyboardAvailable => KeyboardLighting.IsAvailable;

    public void Save()
    {
        L.Configured = true;
        _settings.Save();
    }

    // Keyboard applies run one at a time: quick clicks must not start/stop the Reactive renderer concurrently.
    readonly SemaphoreSlim _kbApply = new(1, 1);

    public Task ApplyKeyboardAsync(bool persist = true) => Task.Run(async () =>
    {
        await _kbApply.WaitAsync();
        try { ApplyKeyboard(persist); }
        finally { _kbApply.Release(); }
    });

    void ApplyKeyboard(bool persist)
    {
        bool reactive = L.KeyboardMode == LightMode.Animation && L.KeyboardEffect == KbEffect.Reactive;
        if (!reactive) _reactive.Stop();
        bool ok = L.KeyboardMode switch
        {
            LightMode.Off => KeyboardLighting.Off(),
            LightMode.Static => ApplyStaticKeys(),
            _ when reactive => ApplyReactive(persist),
            _ => ApplyKeyboardEffect(),
        };
        if (!ok) Log.WriteOnce("kb-apply", "Keyboard lighting command failed");
        // Reactive persists its base frame itself; a delayed flash write could catch a key mid-fade.
        if (persist && !reactive) _persistTimer.Change(2000, Timeout.Infinite);
        // The light bar mirrors the keyboard animation, so refresh it when it follows.
        if (L.LightBarFollowsKeyboard) ApplyLightBar();
    }

    public Task ApplyLightBarAsync() => Task.Run(ApplyLightBar);

    public void RestoreAtStartup()
    {
        if (!L.Configured) return;
        ApplyLightBar();
        // Keyboard keeps its own state in flash; re-send without another flash write in case it was reset.
        ApplyKeyboardAsync(persist: false);
    }

    bool ApplyKeyboardEffect()
    {
        var c = L.For(L.KeyboardEffect);
        return KeyboardLighting.SetEffect(L.KeyboardEffect, c.Theme, c.Custom ? Parse(c.Colors) : Array.Empty<Color>(),
            c.Speed, c.Right ? 3 : 2);
    }

    bool ApplyStaticKeys() => SendStatic(L.KeyColors.Select(ParseOne).ToArray());

    static bool SendStatic(Color[] colors)
    {
        var r = new byte[KeyboardLighting.LedCount];
        var g = new byte[KeyboardLighting.LedCount];
        var b = new byte[KeyboardLighting.LedCount];
        for (int i = 0; i < KeyboardLighting.LedCount && i < colors.Length; i++)
        {
            r[i] = colors[i].R; g[i] = colors[i].G; b[i] = colors[i].B;
        }
        return KeyboardLighting.SetStatic(r, g, b);
    }

    /// <summary>
    /// App-driven Reactive effect. The base frame is also sent as a normal static frame, so the flash write that
    /// follows stores the base colours: after a reboot the keyboard shows the base until the app takes over.
    /// </summary>
    bool ApplyReactive(bool persist)
    {
        var cfg = L.For(KbEffect.Reactive);
        while (cfg.Colors.Count < 2) cfg.Colors.Add(cfg.Colors.Count == 0 ? "#1AF23C" : "#EA0029");
        Color baseColor = ParseOne(cfg.Colors[0]), press = ParseOne(cfg.Colors[1]);
        var baseFrame = L.ReactiveBaseIsPaint
            ? L.KeyColors.Select(ParseOne).ToArray()
            : Enumerable.Repeat(baseColor, KeyboardLighting.LedCount).ToArray();
        int fade = ReactiveFadeMs[Math.Clamp(cfg.Speed, 0, 2)];
        // Write the base frame (and store it to flash) while the renderer is paused, then (re)start streaming.
        _reactive.Stop();
        bool ok = SendStatic(baseFrame);
        _persistTimer.Change(Timeout.Infinite, Timeout.Infinite);
        if (persist) KeyboardLighting.Persist();
        _reactive.Start(baseFrame, press, fade);
        return ok;
    }

    // ---------- fades between lighting states ----------

    const int KeyFrameMs = 33, BarFrameMs = 100;

    // Firmware effects that are mostly dark between sparks; a fade treats them as black.
    static readonly HashSet<KbEffect> DarkEffects = new()
        { KbEffect.Ghosting, KbEffect.Ripple, KbEffect.Raindrop, KbEffect.Starlight, KbEffect.Confetti };

    /// <summary>
    /// Fades keyboard and light bar to <paramref name="target"/>, then applies it. The app streams the blended
    /// colours itself. Firmware animations can't be read back, so they fade from and to their representative colours.
    /// Scheduled changes skip the flash write to spare it; the app re-applies lighting at startup.
    /// </summary>
    public Task TransitionToAsync(LightingSettings target, int seconds) => Task.Run(async () =>
    {
        await _kbApply.WaitAsync();
        try
        {
            var fromKeys = KeyFrame(L);
            var (fromZones, fromBright) = BarFrame(L);
            var next = LightingSchedule.Clone(target);
            var toKeys = KeyFrame(next);
            var (toZones, toBright) = BarFrame(next);

            _reactive.Stop();
            _persistTimer.Change(Timeout.Infinite, Timeout.Infinite);
            next.Configured = true;
            _settings.Lighting = next;
            _settings.Save();
            LightingChanged?.Invoke();

            if (seconds > 0)
            {
                var ms = seconds * 1000;
                await Task.WhenAll(
                    Task.Run(() => FadeKeys(fromKeys, toKeys, ms)),
                    Task.Run(() => FadeBar(fromZones, fromBright, toZones, toBright, ms)));
            }
            ApplyKeyboard(persist: false);
            ApplyLightBar();
        }
        finally { _kbApply.Release(); }
    });

    static double Ease(double t) => t * t * (3 - 2 * t);

    static byte Mix(byte a, byte b, double t) => (byte)Math.Round(a + (b - a) * t);

    static void FadeKeys(Color[] from, Color[] to, int ms)
    {
        if (from.SequenceEqual(to)) return;
        KeyboardLighting.On();
        var channels = new[] { new byte[KeyboardLighting.LedCount], new byte[KeyboardLighting.LedCount], new byte[KeyboardLighting.LedCount] };
        var clock = System.Diagnostics.Stopwatch.StartNew();
        int frames = 0;
        while (true)
        {
            long start = clock.ElapsedMilliseconds;
            double t = Ease(Math.Min(1, start / (double)ms));
            for (int i = 0; i < 176; i++)
            {
                channels[0][i] = Mix(from[i].R, to[i].R, t);
                channels[1][i] = Mix(from[i].G, to[i].G, t);
                channels[2][i] = Mix(from[i].B, to[i].B, t);
            }
            // The keyboard only shows a frame once it has all nine pages, in order.
            for (int ch = 0; ch < 3; ch++)
                for (int page = 0; page < 3; page++)
                    KeyboardLighting.WritePage(ch, page, channels[ch].AsSpan(page * 60, 60));
            frames++;
            if (start >= ms)
            {
                Log.WriteOnce("fade-keys", $"Keyboard fade: {frames} frames in {clock.ElapsedMilliseconds} ms");
                return;
            }
            Thread.Sleep(Math.Max(1, KeyFrameMs - (int)(clock.ElapsedMilliseconds - start)));
        }
    }

    static void FadeBar(Color[] from, int fromBright, Color[] to, int toBright, int ms)
    {
        if (fromBright == toBright && from.SequenceEqual(to)) return;
        if (!BiosWmi.IsAvailable()) return;
        var clock = System.Diagnostics.Stopwatch.StartNew();
        var zones = new Color[4];
        int frames = 0;
        while (true)
        {
            long start = clock.ElapsedMilliseconds;
            double t = Ease(Math.Min(1, start / (double)ms));
            for (int i = 0; i < 4; i++)
                zones[i] = Color.FromRgb(Mix(from[i].R, to[i].R, t), Mix(from[i].G, to[i].G, t), Mix(from[i].B, to[i].B, t));
            LightBar.SetStatic(zones, (int)Math.Round(fromBright + (toBright - fromBright) * t));
            frames++;
            if (start >= ms)
            {
                Log.WriteOnce("fade-bar", $"Light bar fade: {frames} frames in {clock.ElapsedMilliseconds} ms");
                return;
            }
            Thread.Sleep(Math.Max(1, BarFrameMs - (int)(clock.ElapsedMilliseconds - start)));
        }
    }

    /// <summary>What the keyboard looks like in this state, per LED.</summary>
    static Color[] KeyFrame(LightingSettings s)
    {
        var frame = new Color[KeyboardLighting.LedCount];
        if (s.KeyboardMode == LightMode.Off) return frame;
        if (s.KeyboardMode == LightMode.Static) return s.KeyColors.Select(ParseOne).ToArray();

        if (s.KeyboardEffect == KbEffect.Reactive)
        {
            if (s.ReactiveBaseIsPaint) return s.KeyColors.Select(ParseOne).ToArray();
            Array.Fill(frame, ParseOne(s.For(KbEffect.Reactive).Colors.FirstOrDefault() ?? "#1AF23C"));
            return frame;
        }
        if (DarkEffects.Contains(s.KeyboardEffect)) return frame;

        var cols = EffectColors(s.For(s.KeyboardEffect));
        foreach (var key in KeyLayout.Keys)
        {
            int idx = (int)Math.Clamp(key.Bounds.X / 830.0 * cols.Length, 0, cols.Length - 1);
            foreach (int led in key.Leds) frame[led] = cols[idx];
        }
        return frame;
    }

    /// <summary>What the light bar looks like in this state: four zones and a brightness.</summary>
    static (Color[] zones, int brightness) BarFrame(LightingSettings s)
    {
        if (s.LightBarFollowsKeyboard && s.KeyboardMode == LightMode.Animation)
            return (Spread(EffectColors(s.For(s.KeyboardEffect))), s.LightBarBrightness);
        return s.LightBarMode switch
        {
            LightMode.Off => (new Color[4], 0),
            LightMode.Static => (Parse(s.LightBarZones), s.LightBarBrightness),
            _ => (Spread(EffectColors(s.For(s.LightBarEffect))), s.LightBarBrightness),
        };
    }

    static Color[] EffectColors(EffectConfig c)
    {
        var cols = c.Custom ? Parse(c.Colors) : Parse(ThemeColors[c.Theme]);
        return cols.Length > 0 ? cols : new[] { Colors.Black };
    }

    static Color[] Spread(Color[] cols) => Enumerable.Range(0, 4).Select(i => cols[i % cols.Length]).ToArray();

    public void Shutdown() => _reactive.Stop();

    void ApplyLightBar()
    {
        if (!BiosWmi.IsAvailable()) return;
        if (L.LightBarFollowsKeyboard && L.KeyboardMode == LightMode.Animation)
        {
            LightBar.FollowKeyboard(L.LightBarBrightness);
            return;
        }
        switch (L.LightBarMode)
        {
            case LightMode.Off:
                LightBar.Off();
                break;
            case LightMode.Static:
                LightBar.SetStatic(Parse(L.LightBarZones), L.LightBarBrightness);
                break;
            default:
                var c = L.For(L.LightBarEffect);
                LightBar.SetEffect(L.LightBarEffect, c.Theme, c.Custom ? Parse(c.Colors) : Array.Empty<Color>(),
                    c.Speed, c.Right, L.LightBarBrightness);
                break;
        }
    }

    public static Color ParseOne(string hex)
    {
        try { return (Color)ColorConverter.ConvertFromString(hex); }
        catch { return Colors.Black; }
    }

    static Color[] Parse(IEnumerable<string> hex) => hex.Select(ParseOne).ToArray();
}
