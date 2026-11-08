using System.Windows.Media;
using OmenControl.Services;

namespace OmenControl.Hardware;

/// <summary>Built-in keyboard effects, numbered as HP's UI numbers them (KbAnimationDefaultSetting_Voco.json).</summary>
public enum KbEffect
{
    ColorCycle = 1, Starlight = 2, Breathing = 3, Ghosting = 4, Ripple = 5, Wave = 6,
    OmenX = 7, Raindrop = 8, Confetti = 10, Sun = 11, Swipe = 12,
    /// <summary>Not a firmware effect: run by the app (base colour, keys flash on press and fade back).</summary>
    Reactive = 100,
}

/// <summary>Preset colour themes (keyboard ShowMode / light bar theme).</summary>
public enum LightTheme { Volcano = 2, Jungle = 3, Ocean = 4, Galaxy = 5 }

/// <summary>
/// Per-key RGB keyboard MCU (0d62:54bf, interface 3), protocol from HP's McuSDK2 GeneralCommandHelper.
/// Report: [0]=report id 0, [1]=opcode, [2]=sub/page, [3..4]=length (LE), [5..]=payload.
/// </summary>
public static class KeyboardLighting
{
    public const int LedCount = 180;
    const ushort Vid = 0x0D62, Pid = 0x54BF;

    // HP's StarmadeKbLightingEffectCommandHelper.EffectCommandTable: UI effect -> MCU effect id.
    static readonly Dictionary<KbEffect, byte> WireEffect = new()
    {
        [KbEffect.ColorCycle] = 4, [KbEffect.Starlight] = 7, [KbEffect.Breathing] = 2, [KbEffect.Ghosting] = 8,
        [KbEffect.Ripple] = 9, [KbEffect.Wave] = 10, [KbEffect.OmenX] = 13, [KbEffect.Raindrop] = 12,
        [KbEffect.Confetti] = 15, [KbEffect.Sun] = 16, [KbEffect.Swipe] = 17,
    };

    static readonly object Gate = new();
    static HidDevice? _dev;

    public static bool IsAvailable { get { lock (Gate) return Ensure(); } }

    public static bool On() => Send(9, 0, 1, new byte[] { 1 });
    public static bool Off() => Send(9, 0, 1, new byte[] { 0 });

    /// <summary>Writes the current lighting to the keyboard's flash so it survives reboots. Not for loops.</summary>
    public static bool Persist() => Send(10, 0, 2, new byte[] { 0xAC, 0x53 });

    /// <summary>
    /// Animated effect. Theme mode when <paramref name="colors"/> is empty, else 1-4 custom colours.
    /// Speed 0 slow / 1 medium / 2 fast. Direction uses HP's values (2 = left, 3 = right).
    /// </summary>
    public static bool SetEffect(KbEffect effect, LightTheme theme, IReadOnlyList<Color> colors, int speed, int direction)
    {
        var p = new byte[42];
        p[0] = WireEffect[effect];
        if (colors.Count == 0)
        {
            p[1] = (byte)theme;   // ShowMode = theme
            p[2] = 4;             // ColorNumber 4 = preset
        }
        else
        {
            p[1] = (byte)(colors.Count == 1 ? 0 : 1);
            p[2] = (byte)(Math.Min(colors.Count, 4) - 1);
        }
        p[3] = (byte)speed;       // LedSpeed
        p[4] = 0;                 // Brightness (ignored, Fn key controls it)
        p[5] = (byte)direction;
        p[6] = 1;                 // RippleSize
        p[7] = (byte)speed;       // RaindropFrequency must match speed
        for (int i = 0; i < Math.Min(colors.Count, 4); i++)
        {
            p[24 + i * 3] = colors[i].R;
            p[25 + i * 3] = colors[i].G;
            p[26 + i * 3] = colors[i].B;
        }
        return On() && Send(3, 0, 36, p);
    }

    /// <summary>Per-key static colours, one byte per LED index (layout from DojoKeys.json). Sent as 3 x 3 pages.</summary>
    public static bool SetStatic(byte[] r, byte[] g, byte[] b)
    {
        if (!On()) return false;
        bool ok = true;
        foreach (var (op, data) in new[] { ((byte)5, r), ((byte)6, g), ((byte)7, b) })
        {
            var buf = new byte[LedCount];
            Array.Copy(data, buf, Math.Min(data.Length, LedCount));
            for (int i = 176; i < LedCount; i++) buf[i] = 0; // unused bytes on this board (HP SetNullBytes)
            for (int page = 0; page < 3; page++)
                ok &= Send(op, (byte)page, 0, buf.AsSpan(page * 60, 60).ToArray());
        }
        return ok;
    }

    /// <summary>
    /// Streams one 60-LED page of one colour channel (0 = R, 1 = G, 2 = B) into the keyboard's RAM. No flash
    /// write; used by the app-driven Reactive effect. Call <see cref="On"/> once before streaming.
    /// </summary>
    public static bool WritePage(int channel, int page, ReadOnlySpan<byte> leds60) =>
        Send((byte)(5 + channel), (byte)page, 0, leds60.ToArray(), ackMs: 60);

    static bool Send(byte op, byte sub, ushort length, byte[] payload, int ackMs = 300)
    {
        lock (Gate)
        {
            if (!Ensure()) return false;
            var report = new byte[5 + payload.Length];
            report[1] = op;
            report[2] = sub;
            report[3] = (byte)(length & 0xFF);
            report[4] = (byte)(length >> 8);
            payload.CopyTo(report, 5);
            try
            {
                var reply = _dev!.Send(report, ackMs);
                // Reply status (after the report id): EC AC accepted, EC FA refused.
                if (reply is { Length: > 6 } && reply[5] == 0xEC && reply[6] == 0xFA)
                {
                    Log.WriteOnce($"kb-refused-{op}", $"Keyboard refused opcode 0x{op:X2}");
                    return false;
                }
                return true;
            }
            catch (Exception ex)
            {
                Log.WriteOnce("kb-io", $"Keyboard write failed: {ex.Message}");
                _dev?.Dispose();
                _dev = null;
                return false;
            }
        }
    }

    static bool Ensure()
    {
        if (_dev != null) return true;
        _dev = HidDevice.Open(Vid, Pid, "mi_03", 0xFF01) ?? HidDevice.Open(Vid, Pid, "mi_03");
        if (_dev == null) Log.WriteOnce("kb-open", "Keyboard lighting interface (0d62:54bf mi_03) not found");
        else Log.WriteOnce("kb-opened", $"Keyboard lighting opened: {_dev.Path}, report {_dev.OutputLength} bytes");
        return _dev != null;
    }
}
