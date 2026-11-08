namespace OmenControl.Hardware;

public enum PowerMode { Eco, Balanced, Performance, Unleashed }

public enum GraphicsMode { Hybrid = 0, Discrete = 1, Optimus = 2, IntegratedOnly = 3, Unknown = -1 }

/// <summary>
/// Typed OMEN BIOS commands. Command/type numbers and byte layouts come from HARDWARE_SPEC.md.
/// </summary>
public static class OmenBios
{
    const uint GM = BiosWmi.CmdGaming;

    // ---- Power mode (spec section 2) ----

    /// <summary>Thermal policy V1 values: ECO/Balanced 0x30, Performance 0x31, Unleashed 0x04.</summary>
    public static bool SetPowerMode(PowerMode mode)
    {
        byte code = mode switch
        {
            PowerMode.Performance => 0x31,
            PowerMode.Unleashed => 0x04,
            _ => 0x30,
        };
        bool ok = BiosWmi.Call(GM, 0x1A, new byte[] { 0xFF, code, 0, 0 }).Ok;

        // GPU power: {cTGP, Dynamic Boost (ppab), dState, slowdown temp}; slowdown temp is kept as read.
        var (ctgp, ppab) = mode switch
        {
            PowerMode.Eco => (0, 0),
            PowerMode.Balanced => (0, 1),
            _ => (1, 1),
        };
        var gpu = GetGpuPower();
        byte slowdown = gpu?.SlowdownTemp ?? 87;
        ok &= BiosWmi.Call(GM, 0x22, new byte[] { (byte)ctgp, (byte)ppab, 1, slowdown }).Ok;
        return ok;
    }

    public readonly record struct GpuPower(bool CustomTgp, bool DynamicBoost, byte DState, byte SlowdownTemp);

    public static GpuPower? GetGpuPower()
    {
        var r = BiosWmi.Call(GM, 0x21, new byte[4], 4);
        if (!r.Ok || r.Data.Length < 4) return null;
        return new GpuPower(r.Data[0] != 0, r.Data[1] != 0, r.Data[2], r.Data[3]);
    }

    // ---- Fans ----

    public static int GetFanCount()
    {
        var r = BiosWmi.Call(GM, 0x10, new byte[4], 4);
        return r.Ok && r.Data.Length > 0 ? r.Data[0] : 0;
    }

    /// <summary>Fan speeds in RPM (BIOS reports units of 100 RPM). A stopped fan reads 0, so take exactly fanCount values.</summary>
    public static int[] GetFanRpm(int fanCount)
    {
        var r = BiosWmi.Call(GM, 0x2D, new byte[4], 128);
        if (!r.Ok) return Array.Empty<int>();
        return r.Data.Take(Math.Clamp(fanCount, 0, 3)).Select(b => b * 100).ToArray();
    }

    // Writes use the 4-byte-output method like HP's OmenHsaClient.BiosWmiCmd_Set.
    public static bool SetMaxFan(bool on) => BiosWmi.Call(GM, 0x27, new byte[] { (byte)(on ? 1 : 0), 0, 0, 0 }, 4).Ok;

    public static bool GetMaxFan()
    {
        var r = BiosWmi.Call(GM, 0x26, new byte[4], 4);
        return r.Ok && r.Data.Length > 0 && r.Data[0] != 0;
    }

    /// <summary>Levels are in units of 100 RPM. 0 hands control back to the BIOS. Bit 7 set = reverse (fan clean).</summary>
    public static bool SetFanLevels(byte cpu, byte gpu)
    {
        var data = new byte[128];
        data[0] = cpu;
        data[1] = gpu;
        return BiosWmi.Call(GM, 0x2E, data, 4).Ok;
    }

    public static FanTable? GetFanTable()
    {
        var r = BiosWmi.Call(GM, 0x2F, new byte[4], 128);
        return r.Ok ? FanTable.Parse(r.Data) : null;
    }

    /// <summary>Byte 8 of 0x2C: bit per fan, set when that fan can spin in reverse.</summary>
    public static bool[] GetFanCleanCapabilities()
    {
        var r = BiosWmi.Call(GM, 0x2C, new byte[4], 128);
        if (!r.Ok || r.Data.Length < 9) return new bool[3];
        byte caps = r.Data[8];
        return new[] { (caps & 1) != 0, (caps & 2) != 0, (caps & 4) != 0 };
    }

    // ---- Sensors ----

    /// <summary>0 = IR (chassis), 1 = ambient, 2 = PCH, 3 = VR. Degrees C.</summary>
    public static int GetSensor(byte index)
    {
        var r = BiosWmi.Call(GM, 0x23, new byte[] { index, 0, 0, 0 }, 4);
        return r.Ok && r.Data.Length > 0 ? r.Data[0] : -1;
    }

    // ---- Power limits (spec section 3) ----

    public readonly record struct PowerData(int Pl4, int ConcurrentTdp);

    public static PowerData? GetPowerData()
    {
        var r = BiosWmi.Call(GM, 0x2A, Array.Empty<byte>(), 128);
        if (!r.Ok || r.Data.Length < 8) return null;
        return new PowerData(r.Data[6], r.Data[7]);
    }

    /// <summary>Two-byte power limit command (0x37 sub 0x20). 0xFFFF leaves a limit unchanged.</summary>
    public static bool SetPowerLimits(int? pl1, int? pl2, int? pl4)
    {
        var d = new byte[128];
        d[0] = 0x20;
        WriteLe(d, 2, pl4);
        WriteLe(d, 6, pl2);
        WriteLe(d, 10, pl1);
        return BiosWmi.Call(GM, 0x37, d, 4).Ok;

        static void WriteLe(byte[] buf, int at, int? watts)
        {
            ushort v = watts is int w ? (ushort)w : (ushort)0xFFFF;
            buf[at] = (byte)(v & 0xFF);
            buf[at + 1] = (byte)(v >> 8);
        }
    }

    /// <summary>
    /// Combined CPU+GPU power budget ("Smart Performance Gain", HP's TPP). 0x29 {FF, FF, FF, watts}; the 0xFF bytes
    /// leave PL2 / PL1 / PL4 alone. On this board the BIOS baseline is 95 W and HP allows up to 145 W.
    /// </summary>
    public static bool SetConcurrentTdp(int watts) =>
        BiosWmi.Call(GM, 0x29, new byte[] { 0xFF, 0xFF, 0xFF, (byte)Math.Clamp(watts, 0, 254) }, 4).Ok;

    /// <summary>GPU power flags: custom TGP and Dynamic Boost (ppab). Keeps dState 1 and the slowdown temperature.</summary>
    public static bool SetGpuPower(bool customTgp, bool dynamicBoost)
    {
        byte slowdown = GetGpuPower()?.SlowdownTemp ?? 87;
        return BiosWmi.Call(GM, 0x22, new byte[] { (byte)(customTgp ? 1 : 0), (byte)(dynamicBoost ? 1 : 0), 1, slowdown }).Ok;
    }

    public static int GetLoadLine()
    {
        var r = BiosWmi.Call(GM, 0x36, new byte[] { 0, 13, 0, 0 }, 128);
        return r.Ok && r.Data.Length > 2 ? r.Data[2] : -1;
    }

    public static bool SetLoadLine(int level)
    {
        var d = new byte[128];
        d[1] = 13;
        d[2] = (byte)level;
        return BiosWmi.Call(GM, 0x37, d, 4).Ok;
    }

    // ---- Graphics switcher (spec section 6) ----

    public static GraphicsMode GetGraphicsMode()
    {
        var r = BiosWmi.Call(BiosWmi.CmdLegacyRead, 0x52, Array.Empty<byte>(), 4);
        return r.Ok && r.Data.Length > 0 ? (GraphicsMode)(r.Data[0] & 0x7F) : GraphicsMode.Unknown;
    }
}

/// <summary>BIOS fan table (0x2F): [numFans, ?, then rows of (fan1..fanN levels, dB)].</summary>
public sealed class FanTable
{
    public int FanCount { get; private init; }
    public List<byte[]> Rows { get; } = new();

    public int MinLevel => MinLevelOf(0);
    public int MaxLevel => MaxLevelOf(0);

    /// <summary>Lowest / highest level the table lists for a fan (0 = CPU fan, 1 = GPU fan).</summary>
    public int MinLevelOf(int fan) => Rows.Count > 0 && fan < FanCount ? Rows.Min(r => r[fan]) : 0;
    public int MaxLevelOf(int fan) => Rows.Count > 0 && fan < FanCount ? Rows.Max(r => r[fan]) : 0;

    public static FanTable? Parse(byte[] raw)
    {
        if (raw.Length < 2 || raw[0] == 0) return null;
        var t = new FanTable { FanCount = raw[0] };
        int rowLen = t.FanCount + 1;
        for (int i = 2; i + rowLen <= raw.Length; i += rowLen)
        {
            var row = raw.AsSpan(i, rowLen).ToArray();
            if (row.All(b => b == 0)) break;
            t.Rows.Add(row);
        }
        return t.Rows.Count > 0 ? t : null;
    }

    /// <summary>GPU fan level paired with a CPU level, as HP does (table row, else cpu - 2).</summary>
    public byte GpuLevelFor(byte cpuLevel)
    {
        var row = Rows.FirstOrDefault(r => r[0] == cpuLevel);
        if (row != null && FanCount > 1) return row[1];
        return (byte)Math.Max(0, cpuLevel - 2);
    }
}
