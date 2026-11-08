using System.Runtime.InteropServices;
using OmenControl.Hardware;

namespace OmenControl.Services;

public readonly record struct Vitals(int CpuTemp, int GpuTemp, int ChassisTemp, int[] FanRpm, CpuReading Cpu);

/// <summary>
/// Owns all hardware writes: power mode, fan mode/curve, power limits. Polls sensors on a background loop
/// and enforces the thermal failsafe.
/// </summary>
public sealed class HardwareService : IDisposable
{
    // Arrow Lake HX (TjMax 105) spikes into the 90s briefly under normal load, so the failsafe and the fan curve
    // work on a smoothed temperature, like HP's EWMA_CPU_Temp. The failsafe is per fan: a hot CPU only forces the
    // CPU fan to max, a hot GPU (slowdown at 87 C) only the GPU fan. It only acts in Manual; in Auto the BIOS protects.
    const int CpuFailsafeOnC = 98, CpuFailsafeOffC = 88;
    const int GpuFailsafeOnC = 90, GpuFailsafeOffC = 80;
    const double SmoothingAlpha = 0.3;
    // Measured on this unit (tools/fan-floor-test.ps1): both fans hold the requested speed down to level 8
    // (800 RPM); below that they stall and restart. Level 0 must never be sent in manual mode: the BIOS treats it
    // as "return to automatic". HP's app stops at the fan table minimum (2100 RPM for the GPU fan).
    const int StableFloorLevel = 8, StopFloorLevel = 1;
    public int FloorRpm => (Settings.AllowFanStop ? StopFloorLevel : StableFloorLevel) * 100;
    // This BIOS drops manual fan levels ~120 s after the last fan-table read (0x10 / 0x2C / 0x2F), not after the
    // last level write: re-sending levels alone never kept control (verified on this unit, 2026-10-30). So while in
    // Manual the app repeats those reads every 30 s, and a watchdog re-arms control if the measured RPM drifts.
    static readonly TimeSpan ManualResend = TimeSpan.FromSeconds(15);
    static readonly TimeSpan ArmInterval = TimeSpan.FromSeconds(30);
    const int WatchdogToleranceRpm = 800, WatchdogTicks = 5;

    public AppSettings Settings { get; }
    public FanTable? FanTable { get; }
    public bool[] FanCleanCaps { get; }
    public bool BiosAvailable { get; }
    public Vitals Latest { get; private set; }
    public bool CpuFailsafe { get; private set; }
    public bool GpuFailsafe { get; private set; }
    public bool FailsafeActive => Settings.FanMode == FanMode.Manual && (CpuFailsafe || GpuFailsafe);
    public bool FanCleanRunning => _fanCleanUntil > DateTime.Now;

    public event Action<Vitals>? VitalsUpdated;

    readonly CancellationTokenSource _cts = new();
    readonly CpuSensors _cpuSensors = new();
    readonly PowerLimiter _powerLimiter;

    /// <summary>Why PL1 is currently held below the user's value, or empty.</summary>
    public string PowerLimitStatus => _powerLimiter.Status;
    readonly object _gate = new();
    DateTime _lastManualSend = DateTime.MinValue;
    (byte Cpu, byte Gpu) _lastLevels;
    DateTime _fanCleanUntil = DateTime.MinValue;
    double _cpuSmooth = -1, _gpuSmooth = -1;
    int _cpuMisses, _gpuMisses;
    const int MaxStaleTicks = 8; // ~16 s at the 2 s loop
    int _fanCount = 2;
    int _driftTicks;
    int _reassertLogs;

    public HardwareService(AppSettings settings)
    {
        Settings = settings;
        _powerLimiter = new PowerLimiter(settings);
        BiosAvailable = BiosWmi.IsAvailable();
        if (BiosAvailable)
        {
            FanTable = OmenBios.GetFanTable();
            FanCleanCaps = OmenBios.GetFanCleanCapabilities();
            int count = OmenBios.GetFanCount();
            _fanCount = count > 0 ? count : 2;
        }
        else FanCleanCaps = new bool[3];
        _ = Task.Run(() => Loop(_cts.Token));
    }

    // ---------- power mode ----------

    public bool ApplyPowerMode(PowerMode mode)
    {
        Settings.PowerMode = mode;
        Settings.Save();
        bool ok;
        lock (_gate)
        {
            ok = OmenBios.SetPowerMode(mode);
            _powerLimiter.Reset();
            _powerLimiter.ApplySmartPerformanceGain();
        }
        if (Settings.ApplyToWindowsPowerMode) ApplyWindowsOverlay(mode);
        ReapplyFans();
        return ok;
    }

    public static void ApplyWindowsOverlay(PowerMode mode)
    {
        Guid g = mode switch
        {
            PowerMode.Eco => new Guid("961cc777-2547-4f9d-8174-7d86181b8a7a"),        // Best power efficiency
            PowerMode.Balanced => Guid.Empty,                                         // Balanced
            _ => new Guid("ded574b5-45a0-4f42-8737-46345c09c238"),                    // Best performance
        };
        try { PowerSetActiveOverlayScheme(ref g); } catch { }
    }

    [DllImport("powrprof.dll")]
    static extern uint PowerSetActiveOverlayScheme(ref Guid scheme);

    // ---------- fans ----------

    public void SetFanMode(FanMode mode)
    {
        Settings.FanMode = mode;
        Settings.Save();
        ReapplyFans();
    }

    public void SetManualPercent(int percent)
    {
        Settings.ManualFanPercent = Math.Clamp(percent, 0, 100);
        Settings.Save();
        if (Settings.FanMode == FanMode.Manual && !Settings.DynamicFanCurve) SendLevels(CurrentManualLevels(), force: true);
    }

    public void ReapplyFans()
    {
        if (!BiosAvailable || FanCleanRunning) return;
        lock (_gate)
        {
            switch (Settings.FanMode)
            {
                case FanMode.Max:
                    OmenBios.SetMaxFan(true);
                    break;
                case FanMode.Auto:
                    OmenBios.SetMaxFan(false);
                    OmenBios.SetFanLevels(0, 0);
                    _lastLevels = (0, 0);
                    break;
                case FanMode.Manual:
                    ArmManualFanControl();
                    OmenBios.SetMaxFan(false);
                    SendLevels(CurrentManualLevels(), force: true);
                    break;
            }
        }
    }

    public int RpmForPercent(int pct, int fan = 0) => LevelFor(pct, fan) * 100;

    /// <summary>Top speed the BIOS fan table lists for a fan (0 = CPU, 1 = GPU).</summary>
    public int MaxRpmOf(int fan)
    {
        int max = FanTable?.MaxLevelOf(fan) ?? 0;
        return (max > 0 ? max : 60) * 100;
    }

    /// <summary>Short description of what is currently setting a fan's speed.</summary>
    public string FanDriver(int fan)
    {
        if (FanCleanRunning) return "Cleaning";
        switch (Settings.FanMode)
        {
            case FanMode.Max: return "Max fan";
            case FanMode.Auto: return "BIOS auto";
        }
        if (fan == 0 ? CpuFailsafe : GpuFailsafe) return $"Failsafe ({(fan == 0 ? "CPU" : "GPU")} hot)";
        if (!Settings.DynamicFanCurve) return "Manual";
        var own = fan == 0 ? CurveSensor.Cpu : CurveSensor.Gpu;
        int ownPct = CurvePercentFor(own, fan == 0 ? Latest.CpuTemp : Latest.GpuTemp);
        int chassisPct = ChassisPercentFor(fan);
        return chassisPct > ownPct ? "Chassis curve" : $"{(fan == 0 ? "CPU" : "GPU")} curve";
    }

    /// <summary>Chassis curve demand for a fan, or 0 when the chassis curve is not routed to that fan.</summary>
    int ChassisPercentFor(int fan)
    {
        bool routed = Settings.ChassisDrives switch
        {
            ChassisTarget.CpuFan => fan == 0,
            ChassisTarget.GpuFan => fan == 1,
            _ => true,
        };
        return routed ? CurvePercentFor(CurveSensor.Chassis, Latest.ChassisTemp) : 0;
    }

    /// <summary>Maps 0-100 % from the measured floor up to the fan's top level in the BIOS table (fan 0 = CPU, 1 = GPU).</summary>
    byte LevelFor(int pct, int fan)
    {
        int min = Settings.AllowFanStop ? StopFloorLevel : StableFloorLevel;
        int max = FanTable?.MaxLevelOf(fan) ?? 0;
        if (max <= min) max = 60;
        return (byte)Math.Round(min + (max - min) * Math.Clamp(pct, 0, 100) / 100.0);
    }

    /// <summary>
    /// Manual mode levels for (CPU fan, GPU fan). With the dynamic curve on, each curve is independent:
    /// CPU fan = max(CPU curve, Chassis curve if routed), GPU fan = max(GPU curve, Chassis curve if routed).
    /// The per-fan failsafe then forces only the overheating side's fan to max.
    /// </summary>
    (byte Cpu, byte Gpu) CurrentManualLevels()
    {
        byte cpu, gpu;
        if (!Settings.DynamicFanCurve)
        {
            cpu = LevelFor(Settings.ManualFanPercent, 0);
            gpu = FanTable?.GpuLevelFor(cpu) ?? (byte)Math.Max(0, cpu - 2);
        }
        else
        {
            int cpuPct = CurvePercentFor(CurveSensor.Cpu, Latest.CpuTemp);
            int gpuPct = CurvePercentFor(CurveSensor.Gpu, Latest.GpuTemp);
            cpu = LevelFor(Math.Max(cpuPct, ChassisPercentFor(0)), 0);
            gpu = LevelFor(Math.Max(gpuPct, ChassisPercentFor(1)), 1);
        }
        if (CpuFailsafe) cpu = LevelFor(100, 0);
        if (GpuFailsafe) gpu = LevelFor(100, 1);
        return (cpu, gpu);
    }

    public int CurvePercentFor(CurveSensor sensor, int tempC) =>
        CurvePercent(Settings.CurveFor(sensor), tempC, AppSettings.CurveStartTemp(sensor));

    /// <summary>Linear interpolation over the curve's points, 5 C apart from <paramref name="startC"/>. Unknown temp = full speed.</summary>
    public static int CurvePercent(int[] curve, int tempC, int startC)
    {
        if (tempC < 0) return curve[^1];
        double pos = (tempC - startC) / 5.0;
        if (pos <= 0) return curve[0];
        if (pos >= curve.Length - 1) return curve[^1];
        int i = (int)pos;
        double f = pos - i;
        return (int)Math.Round(curve[i] + (curve[i + 1] - curve[i]) * f);
    }

    void SendLevels((byte Cpu, byte Gpu) levels, bool force = false)
    {
        if (!force && levels == _lastLevels && DateTime.Now - _lastManualSend < ManualResend) return;
        OmenBios.SetFanLevels(levels.Cpu, levels.Gpu);
        _lastLevels = levels;
        _lastManualSend = DateTime.Now;
    }

    /// <summary>The reads HP's app makes regularly; they keep this BIOS in manual fan mode (see ArmInterval).</summary>
    void ArmManualFanControl()
    {
        OmenBios.GetFanCount();
        OmenBios.GetFanCleanCapabilities();
        OmenBios.GetFanTable();
        _lastArm = DateTime.Now;
    }

    DateTime _lastArm = DateTime.MinValue;

    /// <summary>Spin capable fans in reverse to blow dust out, then restore the user's fan mode.</summary>
    public bool StartFanClean(int seconds = 20)
    {
        if (!BiosAvailable || CpuFailsafe || GpuFailsafe || !FanCleanCaps.Any(c => c)) return false;
        lock (_gate)
        {
            byte rev = (byte)(LevelFor(50, 0) | 0x80);
            OmenBios.SetMaxFan(false);
            OmenBios.SetFanLevels(FanCleanCaps[0] ? rev : (byte)0xFF, FanCleanCaps[1] ? rev : (byte)0xFF);
            _fanCleanUntil = DateTime.Now.AddSeconds(seconds);
        }
        return true;
    }

    // ---------- power limits ----------

    /// <summary>Applies the Unleashed power settings. The caller has already stored the other sliders in Settings.</summary>
    public bool ApplyPowerLimits(int pl1, int pl2, int pl4, int loadLine)
    {
        Settings.Pl1 = pl1; Settings.Pl2 = pl2; Settings.Pl4 = pl4; Settings.LoadLine = loadLine;
        Settings.Save();
        lock (_gate)
        {
            bool ok = OmenBios.SetPowerLimits(pl1, pl2, pl4);
            if (loadLine >= 0) ok &= OmenBios.SetLoadLine(loadLine);
            _powerLimiter.Reset();
            _powerLimiter.ApplySmartPerformanceGain();
            return ok;
        }
    }

    // ---------- loop ----------

    async Task Loop(CancellationToken ct)
    {
        bool first = true;
        while (!ct.IsCancellationRequested)
        {
            try { Tick(); } catch { }
            // Once temperatures are known, restore the saved state (after a reboot the BIOS starts in its defaults):
            // power mode, Unleashed power limits, then fans. This also clears a BIOS max-fan flag left behind by
            // an earlier version or by HP's app.
            if (first)
            {
                first = false;
                try { RestoreSavedState(); } catch (Exception ex) { Log.Write($"Restore failed: {ex.Message}"); }
            }
            try { await Task.Delay(2000, ct); } catch (TaskCanceledException) { }
        }
    }

    void Tick()
    {
        var cpuReading = _cpuSensors.Read();
        int cpu = Smooth(ref _cpuSmooth, ref _cpuMisses, cpuReading.PackageTemp);
        int gpu = Smooth(ref _gpuSmooth, ref _gpuMisses, NvApi.GpuTemp());
        int chassis = BiosAvailable ? OmenBios.GetSensor(0) : -1;
        int[] fans = BiosAvailable ? OmenBios.GetFanRpm(_fanCount) : Array.Empty<int>();
        Latest = new Vitals(cpu, gpu, chassis, fans, cpuReading);
        VitalsUpdated?.Invoke(Latest);
        if (!BiosAvailable) return;

        lock (_gate)
        {
            // Hysteresis per side; an unreadable sensor keeps the current state.
            if (cpu >= CpuFailsafeOnC) CpuFailsafe = true;
            else if (cpu >= 0 && cpu < CpuFailsafeOffC) CpuFailsafe = false;
            if (gpu >= GpuFailsafeOnC) GpuFailsafe = true;
            else if (gpu >= 0 && gpu < GpuFailsafeOffC) GpuFailsafe = false;

            try { _powerLimiter.Tick(chassis); } catch (Exception ex) { Log.WriteOnce("limiter", $"Power limiter error: {ex.Message}"); }

            if (_fanCleanUntil != DateTime.MinValue && DateTime.Now >= _fanCleanUntil)
            {
                _fanCleanUntil = DateTime.MinValue;
                OmenBios.SetFanLevels(0, 0);
                ReapplyFans();
                return;
            }
            if (FanCleanRunning) return;

            if (Settings.FanMode == FanMode.Manual)
            {
                if (DateTime.Now - _lastArm >= ArmInterval) ArmManualFanControl();
                SendLevels(CurrentManualLevels());
                WatchFanDrift(fans);
            }
        }
    }

    /// <summary>
    /// If a fan runs far from the level we set for several ticks, the BIOS has taken control back: re-assert it.
    /// Targets below the stable floor are skipped, since a stalling fan reads erratically anyway.
    /// </summary>
    void WatchFanDrift(int[] fans)
    {
        bool drift = false;
        int[] targets = { _lastLevels.Cpu * 100, _lastLevels.Gpu * 100 };
        for (int i = 0; i < Math.Min(fans.Length, 2); i++)
            if (targets[i] >= StableFloorLevel * 100 && Math.Abs(fans[i] - targets[i]) > WatchdogToleranceRpm)
                drift = true;

        if (!drift)
        {
            if (_reassertStep > 0)
            {
                Log.Write($"Fan watchdog: manual control restored by step {_reassertStep} ({ReassertNames[_reassertStep - 1]})");
                _reassertStep = 0;
            }
            _driftTicks = 0;
            return;
        }
        if (++_driftTicks < WatchdogTicks) return;
        _driftTicks = 0;

        // Escalate through ways of taking control back; the log records which one works on this BIOS.
        int step = _reassertStep % ReassertNames.Length;
        _reassertStep = step + 1;
        if (_reassertLogs++ < 60)
            Log.Write($"Fan watchdog: BIOS took over (target {targets[0]}/{targets[1]} RPM, measured " +
                      $"{string.Join("/", fans)} RPM); trying step {step + 1} ({ReassertNames[step]})");
        switch (step)
        {
            case 0: // fan-table reads re-arm manual control (this is what works on this BIOS)
                ArmManualFanControl();
                OmenBios.SetMaxFan(false);
                break;
            case 1: // same on a fresh WMI connection, plus the power mode
                BiosWmi.Reset();
                ArmManualFanControl();
                OmenBios.SetPowerMode(Settings.PowerMode);
                OmenBios.SetMaxFan(false);
                break;
            case 2: // hand back to auto, then manual again
                OmenBios.SetFanLevels(0, 0);
                Thread.Sleep(300);
                ArmManualFanControl();
                break;
        }
        SendLevels(_lastLevels, force: true);
    }

    static readonly string[] ReassertNames = { "re-arm with fan-table reads", "re-arm on fresh WMI + power mode", "auto then re-arm" };
    int _reassertStep;

    void RestoreSavedState()
    {
        if (!BiosAvailable) return;
        lock (_gate)
        {
            OmenBios.SetPowerMode(Settings.PowerMode);
            if (Settings.PowerMode == PowerMode.Unleashed && Settings.Pl1 is int pl1)
            {
                OmenBios.SetPowerLimits(pl1, Settings.Pl2, Settings.Pl4);
                if (Settings.LoadLine >= 0) OmenBios.SetLoadLine(Settings.LoadLine);
            }
            _powerLimiter.Reset();
            _powerLimiter.ApplySmartPerformanceGain();
        }
        ReapplyFans();
    }

    /// <summary>
    /// Smooths a temperature. A brief gap keeps the last value, but after MaxStaleTicks the value is dropped: a
    /// frozen reading must not keep driving the fan curve and failsafe (unknown means full speed instead).
    /// </summary>
    static int Smooth(ref double state, ref int misses, int raw)
    {
        if (raw < 0)
        {
            if (++misses > MaxStaleTicks) state = -1;
            return state < 0 ? -1 : (int)Math.Round(state);
        }
        misses = 0;
        state = state < 0 ? raw : state + SmoothingAlpha * (raw - state);
        return (int)Math.Round(state);
    }

    public void Dispose()
    {
        _cts.Cancel();
        _cpuSensors.Dispose();
        // Never leave the fans pinned at a manual level when the app exits.
        if (BiosAvailable && Settings.FanMode == FanMode.Manual)
        {
            OmenBios.SetFanLevels(0, 0);
        }
    }
}
