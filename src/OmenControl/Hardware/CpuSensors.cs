using System.Diagnostics;
using LibreHardwareMonitor.Hardware;
using OmenControl.Services;

namespace OmenControl.Hardware;

public readonly record struct CpuReading(int PackageTemp, double PackagePower, double ClockMhz, double CoreVoltage);

/// <summary>
/// CPU temperature, power, clock and voltage via LibreHardwareMonitorLib (uses the PawnIO driver).
/// HP's own HpReadHWData driver rejects non-HP callers (CreateFile fails with error 87).
/// PawnIO is a demand-start driver that nothing starts after a reboot, so this class starts it, and reconnects
/// whenever the temperature goes missing.
/// </summary>
public sealed class CpuSensors : IDisposable
{
    const int MissesBeforeReopen = 3;
    static readonly TimeSpan ReopenInterval = TimeSpan.FromSeconds(30);

    Computer? _computer;
    IHardware? _cpu;
    LibreHardwareMonitor.PawnIo.IntelMsr? _msr;
    int _misses;
    bool _repairStarted;
    DateTime _lastOpen = DateTime.MinValue;

    public CpuSensors() => Open();

    void Open()
    {
        _lastOpen = DateTime.Now;
        Close();
        StartDriver();
        RepairDriverIfMissing();
        try
        {
            _computer = new Computer { IsCpuEnabled = true };
            _computer.Open();
            _cpu = _computer.Hardware.FirstOrDefault(h => h.HardwareType == HardwareType.Cpu);
            if (_cpu == null) Log.WriteOnce("lhm-nocpu", "LibreHardwareMonitor: no CPU hardware found");
        }
        catch (Exception ex)
        {
            Log.WriteOnce("lhm-open", $"LibreHardwareMonitor open failed: {ex.Message}");
        }
    }

    /// <summary>
    /// PawnIO only works through its device (\Device\PawnIO), which its installer creates. That device and the
    /// install record have disappeared on this PC while the driver file stayed behind (seen 2026-11-04, cause
    /// unknown), so if the device is missing the app reinstalls the package once per run. The app is already elevated.
    /// </summary>
    void RepairDriverIfMissing()
    {
        if (DeviceExists() || _repairStarted) return;
        _repairStarted = true;
        Log.Write("PawnIO device is missing; reinstalling namazso.PawnIO with winget");
        Task.Run(() =>
        {
            try
            {
                var psi = new ProcessStartInfo("winget.exe",
                    "install --id namazso.PawnIO -e --silent --accept-package-agreements --accept-source-agreements --disable-interactivity")
                {
                    CreateNoWindow = true, UseShellExecute = false, RedirectStandardOutput = true, RedirectStandardError = true,
                };
                using var p = Process.Start(psi)!;
                p.StandardOutput.ReadToEndAsync();
                p.StandardError.ReadToEndAsync();
                bool done = p.WaitForExit(180_000);
                Log.Write($"PawnIO reinstall finished: {(done ? $"exit {p.ExitCode}" : "timed out")}, device present: {DeviceExists()}");
            }
            catch (Exception ex)
            {
                Log.Write($"PawnIO reinstall failed: {ex.Message}");
            }
        });
    }

    static bool DeviceExists()
    {
        using var h = CreateFile(@"\\?\GLOBALROOT\Device\PawnIO", 3, 3, IntPtr.Zero, 3, 0x80, IntPtr.Zero);
        return !h.IsInvalid;
    }

    [System.Runtime.InteropServices.DllImport("kernel32.dll", SetLastError = true, CharSet = System.Runtime.InteropServices.CharSet.Unicode)]
    static extern Microsoft.Win32.SafeHandles.SafeFileHandle CreateFile(string name, uint access, uint share, IntPtr sec, uint disp, uint flags, IntPtr tmpl);

    /// <summary>"sc start" is a no-op when the driver is already running; the app is elevated, so it is allowed.</summary>
    static void StartDriver()
    {
        try
        {
            var psi = new ProcessStartInfo("sc.exe", "start PawnIO")
            {
                CreateNoWindow = true, UseShellExecute = false, RedirectStandardOutput = true, RedirectStandardError = true,
            };
            using var p = Process.Start(psi)!;
            p.WaitForExit(5000);
            // 0 = started, 1056 = already running.
            if (p.ExitCode is not (0 or 1056)) Log.WriteOnce($"pawnio-{p.ExitCode}", $"Starting PawnIO failed (sc exit {p.ExitCode})");
        }
        catch (Exception ex)
        {
            Log.WriteOnce("pawnio-ex", $"Starting PawnIO failed: {ex.Message}");
        }
    }

    /// <summary>
    /// Package temperature straight from the CPU's thermal registers through PawnIO: TjMax (MSR 0x1A2) minus the
    /// digital readout (IA32_PACKAGE_THERM_STATUS, MSR 0x1B1). Used when the library's sensor list has no reading.
    /// </summary>
    int ReadPackageTempDirect()
    {
        try
        {
            _msr ??= new LibreHardwareMonitor.PawnIo.IntelMsr();
            if (!_msr.ReadMsr(0x1A2, out ulong target) || !_msr.ReadMsr(0x1B1, out ulong status))
            {
                Log.WriteOnce("msr-direct-fail", "Direct CPU temperature read failed (PawnIO module did not load or MSR read refused)");
                _msr = null;
                return -1;
            }
            // With no PawnIO device the wrapper reports success and returns zeros, so TjMax 0 means "no reading".
            int tjMax = (int)((target >> 16) & 0xFF), below = (int)((status >> 16) & 0x7F);
            if (tjMax == 0) { _msr = null; return -1; }
            Log.WriteOnce("msr-direct-ok", $"Direct CPU temperature read works: TjMax {tjMax}, package {tjMax - below} C");
            return tjMax - below;
        }
        catch (Exception ex)
        {
            Log.WriteOnce("msr-direct-ex", $"Direct CPU temperature read failed: {ex.GetType().Name}: {ex.Message}");
            _msr = null;
            return -1;
        }
    }

    public CpuReading Read()
    {
        var reading = ReadOnce();
        if (reading.PackageTemp < 0)
        {
            int direct = ReadPackageTempDirect();
            if (direct >= 0) reading = reading with { PackageTemp = direct };
        }
        _misses = reading.PackageTemp >= 0 ? 0 : _misses + 1;
        if (_misses >= MissesBeforeReopen && DateTime.Now - _lastOpen >= ReopenInterval)
        {
            Log.WriteOnce("lhm-reopen", "CPU temperature missing; reconnecting to the sensor driver");
            Open();
        }
        return reading;
    }

    CpuReading ReadOnce()
    {
        if (_cpu == null) return new CpuReading(-1, -1, -1, -1);
        try
        {
            _cpu.Update();
            var s = _cpu.Sensors;
            float? temp = Find(s, SensorType.Temperature, "CPU Package") ?? Find(s, SensorType.Temperature, "Core Max");
            float? power = Find(s, SensorType.Power, "CPU Package");
            var clocks = s.Where(x => x.SensorType == SensorType.Clock && x.Name.StartsWith("Core") && x.Value > 0)
                          .Select(x => (double)x.Value!.Value).ToList();
            float? volt = Find(s, SensorType.Voltage, "CPU Core") ?? s.FirstOrDefault(x => x.SensorType == SensorType.Voltage)?.Value;
            if (temp == null)
                Log.WriteOnce("lhm-missing", $"CPU package temperature missing; library lists {s.Length} sensors, " +
                    $"{s.Count(x => x.SensorType == SensorType.Temperature)} temperature, " +
                    $"{s.Count(x => x.SensorType == SensorType.Temperature && x.Value != null)} with a value");
            return new CpuReading(
                temp is float t && !float.IsNaN(t) ? (int)Math.Round(t) : -1,
                power ?? -1,
                clocks.Count > 0 ? clocks.Max() : -1,
                volt ?? -1);
        }
        catch (Exception ex)
        {
            Log.WriteOnce("lhm-read", $"LibreHardwareMonitor read failed: {ex.Message}");
            return new CpuReading(-1, -1, -1, -1);
        }
    }

    static float? Find(IEnumerable<ISensor> sensors, SensorType type, string name) =>
        sensors.FirstOrDefault(x => x.SensorType == type && x.Name == name)?.Value;

    void Close()
    {
        try { _computer?.Close(); } catch { }
        _computer = null;
        _cpu = null;
    }

    public void Dispose() => Close();
}
