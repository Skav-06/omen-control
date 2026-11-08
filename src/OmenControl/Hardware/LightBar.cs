using System.Windows.Media;

namespace OmenControl.Hardware;

/// <summary>Light bar animations, numbered as HP's light bar UI (AnimationEffect in DojoLightingBg).</summary>
public enum LbEffect { ColorCycle, Starlight, Breathing, Wave, Raindrop, Confetti, Sun, Swipe }

/// <summary>
/// Front light bar through the BIOS (command 0x20009, type 11), from HP's DojoLightingWmiHelperV2.
/// 128-byte payload: [0]=device 0, [1]=mode (0 static, 1 follow keyboard, else effect), [2]=config bits
/// (speed 0-1, direction 2-3, theme 4-7), [3]=brightness 0-100, [4..5]=treble/bass, [6]=colour count, [7..]=RGB.
/// </summary>
public static class LightBar
{
    const uint Cmd = BiosWmi.CmdLightBar;

    static readonly Dictionary<LbEffect, byte> WireEffect = new()
    {
        [LbEffect.ColorCycle] = 2, [LbEffect.Starlight] = 3, [LbEffect.Breathing] = 4, [LbEffect.Wave] = 6,
        [LbEffect.Raindrop] = 7, [LbEffect.Confetti] = 9, [LbEffect.Sun] = 10, [LbEffect.Swipe] = 11,
    };

    /// <summary>Four static zone colours. Pure white is sent as #FFFFFE (firmware tints #FFFFFF violet).</summary>
    public static bool SetStatic(IReadOnlyList<Color> zones, int brightness)
    {
        var d = new byte[128];
        d[3] = (byte)Math.Clamp(brightness, 0, 100);
        d[6] = 4;
        for (int i = 0; i < 4; i++) WriteColor(d, 7 + i * 3, zones[Math.Min(i, zones.Count - 1)]);
        return BiosWmi.Call(Cmd, 11, d, 4).Ok;
    }

    /// <summary>Theme animation when <paramref name="colors"/> is empty; otherwise custom colours (up to 4).</summary>
    public static bool SetEffect(LbEffect effect, LightTheme theme, IReadOnlyList<Color> colors, int speed, bool right, int brightness)
    {
        var d = new byte[128];
        d[1] = WireEffect[effect];
        int themeBits = colors.Count > 0 ? 5 : theme switch
        {
            LightTheme.Galaxy => 1, LightTheme.Volcano => 2, LightTheme.Jungle => 3, _ => 4,
        };
        d[2] = (byte)((Math.Clamp(speed, 0, 2)) | ((right ? 2 : 1) << 2) | (themeBits << 4));
        d[3] = (byte)Math.Clamp(brightness, 0, 100);
        if (colors.Count > 0)
        {
            d[6] = (byte)Math.Min(colors.Count, 4);
            for (int i = 0; i < Math.Min(colors.Count, 4); i++) WriteColor(d, 7 + i * 3, colors[i]);
        }
        return BiosWmi.Call(Cmd, 11, d, 4).Ok;
    }

    /// <summary>Mirror the keyboard's effect (HP's "lighting sync").</summary>
    public static bool FollowKeyboard(int brightness)
    {
        var d = new byte[128];
        d[1] = 1;
        d[3] = (byte)Math.Clamp(brightness, 0, 100);
        return BiosWmi.Call(Cmd, 11, d, 4).Ok;
    }

    /// <summary>Brightness 0 turns the light bar off.</summary>
    public static bool Off() => BiosWmi.Call(Cmd, 11, new byte[128], 4).Ok;

    static void WriteColor(byte[] d, int at, Color c)
    {
        bool white = c.R == 255 && c.G == 255 && c.B == 255;
        d[at] = c.R;
        d[at + 1] = c.G;
        d[at + 2] = (byte)(white ? 254 : c.B);
    }
}
