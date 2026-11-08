using System.IO;
using System.Text.Json;
using OmenControl.Hardware;

namespace OmenControl.Services;

public enum FanMode { Max, Auto, Manual }

/// <summary>The three independent fan curves, one per reference temperature.</summary>
public enum CurveSensor { Cpu, Gpu, Chassis }

/// <summary>Which fan(s) the chassis curve is allowed to speed up.</summary>
public enum ChassisTarget { BothFans, CpuFan, GpuFan }

public sealed class AppSettings
{
    public PowerMode PowerMode { get; set; } = PowerMode.Balanced;
    /// <summary>Set after the first run turns on start-at-logon, so turning it off in the tray menu sticks.</summary>
    public bool AutostartConfigured { get; set; }
    public bool ApplyToWindowsPowerMode { get; set; }

    public FanMode FanMode { get; set; } = FanMode.Auto;
    public int ManualFanPercent { get; set; } = 60;
    public bool DynamicFanCurve { get; set; }
    /// <summary>Which curve the Reference Temp dropdown is showing.</summary>
    public CurveSensor SelectedCurve { get; set; } = CurveSensor.Cpu;
    /// <summary>Fan % per point, 5 C apart from <see cref="CurveStartTemp"/>: CPU/GPU 13 points, chassis 9.</summary>
    public int[] CpuCurve { get; set; } = DefaultCurve(CurveSensor.Cpu);
    public int[] GpuCurve { get; set; } = DefaultCurve(CurveSensor.Gpu);
    public int[] ChassisCurve { get; set; } = DefaultCurve(CurveSensor.Chassis);
    public ChassisTarget ChassisDrives { get; set; } = ChassisTarget.BothFans;
    /// <summary>Let 0% go below the lowest stable speed, down to a near stop.</summary>
    public bool AllowFanStop { get; set; }
    public bool DisableAutoFanClean { get; set; }

    public int? Pl1 { get; set; }
    public int? Pl2 { get; set; }
    public int? Pl4 { get; set; }
    public int LoadLine { get; set; } = -1;

    // Unleashed power settings beyond PL/LLC. Ranges and defaults from HP's Dojo_ARLHX24C_N22X7 config.
    public bool SmartPerformanceGain { get; set; } = true;
    /// <summary>Watts added on top of the BIOS baseline combined CPU+GPU budget (0..50).</summary>
    public int SmartPerformanceGainWatts { get; set; } = 40;
    /// <summary>% of battery that may drain at full power before PL1 is stepped down (10..40).</summary>
    public int MaxBatteryDrain { get; set; } = 40;
    /// <summary>Chassis (IR sensor) temperature at which PL1 is reduced and Dynamic Boost cut (45..60).</summary>
    public int ChassisTempLimit { get; set; } = 60;
    /// <summary>BIOS baseline combined budget, captured once from 0x2A before we change it.</summary>
    public int? ConcurrentTdpBase { get; set; }

    public LightingSettings Lighting { get; set; } = new();
    public LightingSchedule Schedule { get; set; } = new();

    public static int[] DefaultCurve(CurveSensor sensor) => sensor switch
    {
        CurveSensor.Chassis => new[] { 0, 0, 10, 20, 35, 50, 70, 85, 100 },
        _ => new[] { 0, 5, 10, 15, 20, 25, 30, 40, 50, 60, 75, 90, 100 },
    };

    /// <summary>Points per curve: CPU/GPU 30..90 C (13), chassis 30..70 C (9).</summary>
    public static int CurvePoints(CurveSensor sensor) => sensor == CurveSensor.Chassis ? 9 : 13;

    /// <summary>First curve point: 30 C for all curves.</summary>
    public static int CurveStartTemp(CurveSensor sensor) => 30;

    /// <summary>
    /// Older settings stored CPU/GPU curves as 9 points from 50 C. Prepend the four new points (30..45 C) at the
    /// old 50 C value so the curve keeps its shape.
    /// </summary>
    void MigrateCurves()
    {
        foreach (var sensor in new[] { CurveSensor.Cpu, CurveSensor.Gpu, CurveSensor.Chassis })
        {
            var c = CurveFor(sensor);
            int want = CurvePoints(sensor);
            if (c.Length == want) continue;
            if (c.Length == 9 && want == 13) SetCurve(sensor, Enumerable.Repeat(c[0], 4).Concat(c).ToArray());
            else SetCurve(sensor, DefaultCurve(sensor));
        }
    }

    public int[] CurveFor(CurveSensor sensor) => sensor switch
    {
        CurveSensor.Gpu => GpuCurve,
        CurveSensor.Chassis => ChassisCurve,
        _ => CpuCurve,
    };

    public void SetCurve(CurveSensor sensor, int[] points)
    {
        switch (sensor)
        {
            case CurveSensor.Gpu: GpuCurve = points; break;
            case CurveSensor.Chassis: ChassisCurve = points; break;
            default: CpuCurve = points; break;
        }
    }

    static string Path => System.IO.Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "OmenControl", "settings.json");

    public static AppSettings Load()
    {
        try
        {
            if (File.Exists(Path) && JsonSerializer.Deserialize<AppSettings>(File.ReadAllText(Path)) is { } s)
            {
                s.MigrateCurves();
                return s;
            }
        }
        catch (Exception ex) { Log.Write($"Loading settings failed, using defaults: {ex.Message}"); }
        return new AppSettings();
    }

    public void Save()
    {
        try
        {
            Directory.CreateDirectory(System.IO.Path.GetDirectoryName(Path)!);
            // Write to a temp file first so a crash mid-write never leaves a truncated settings file.
            string tmp = Path + ".tmp";
            File.WriteAllText(tmp, JsonSerializer.Serialize(this, new JsonSerializerOptions { WriteIndented = true }));
            File.Move(tmp, Path, overwrite: true);
        }
        catch (Exception ex) { Log.WriteOnce("settings-save", $"Saving settings failed: {ex.Message}"); }
    }
}
