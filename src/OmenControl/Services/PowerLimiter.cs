using System.Runtime.InteropServices;
using OmenControl.Hardware;

namespace OmenControl.Services;

/// <summary>
/// Rebuild of HP's Unleashed-mode background power logic (AdaptivePowerControlV1), using HP's values for this board:
/// - Chassis Temperature Limit: IR sensor at/over the limit cuts Dynamic Boost and lowers PL1 by 5 W every 10 s;
///   it is released 3 C below the limit.
/// - Maximum Battery Drain: on battery, once more than that % has drained, PL1 steps down 1 W per tick.
/// - Smart Performance Gain: combined CPU+GPU budget = BIOS baseline + offset, only on AC power.
/// PL1 never goes below 35 W (NbPL1LowerBound) or above the user's PL1. Only active in Unleashed, like HP.
/// </summary>
sealed class PowerLimiter
{
    const int Pl1Floor = 35, IrStepWatts = 5, IrReleaseOffset = 3, BatteryBuffer = 5;
    const int DefaultPl1 = 160, DefaultConcurrentTdpMax = 145;
    static readonly TimeSpan IrStepInterval = TimeSpan.FromSeconds(10);

    readonly AppSettings _s;
    int _writtenPl1 = -1;
    int _cap = -1;
    bool _boostCut;
    bool? _lastOnAc;
    DateTime _lastIrStep = DateTime.MinValue;

    public PowerLimiter(AppSettings settings) => _s = settings;

    public string Status { get; private set; } = "";

    int BasePl1 => _s.Pl1 ?? DefaultPl1;
    bool Active => _s.PowerMode == PowerMode.Unleashed;

    /// <summary>Called when the user applies power settings or switches mode: start again from the user's PL1.</summary>
    public void Reset()
    {
        _cap = -1;
        _writtenPl1 = -1;
        _lastOnAc = null;
        if (_boostCut && Active) { OmenBios.SetGpuPower(true, true); }
        _boostCut = false;
    }

    public void ApplySmartPerformanceGain()
    {
        if (_s.ConcurrentTdpBase is not int baseline) return;
        if (_s.PowerMode is not (PowerMode.Performance or PowerMode.Unleashed) || !OnAc(out _)) return;
        int watts = _s.SmartPerformanceGain ? Math.Min(baseline + _s.SmartPerformanceGainWatts, DefaultConcurrentTdpMax) : baseline;
        OmenBios.SetConcurrentTdp(watts);
    }

    public void Tick(int chassisTemp)
    {
        if (_s.ConcurrentTdpBase == null && OmenBios.GetPowerData() is { ConcurrentTdp: > 0 } pd)
        {
            _s.ConcurrentTdpBase = pd.ConcurrentTdp;
            _s.Save();
        }

        bool onAc = OnAc(out int battery);
        if (_lastOnAc != onAc)
        {
            _lastOnAc = onAc;
            ApplySmartPerformanceGain();
        }

        if (!Active)
        {
            Status = "";
            return;
        }

        int basePl1 = BasePl1;
        int cap = _cap < 0 ? basePl1 : _cap;
        bool irOver = chassisTemp >= _s.ChassisTempLimit;
        bool irClear = chassisTemp >= 0 && chassisTemp <= _s.ChassisTempLimit - IrReleaseOffset;
        int drainThreshold = 100 - _s.MaxBatteryDrain;
        bool batteryLimit = !onAc && battery >= 0 && battery < drainThreshold;
        bool batteryClear = onAc || battery >= drainThreshold + BatteryBuffer;

        if (irOver)
        {
            if (!_boostCut) { OmenBios.SetGpuPower(true, false); _boostCut = true; }
            if (DateTime.Now - _lastIrStep >= IrStepInterval) { cap -= IrStepWatts; _lastIrStep = DateTime.Now; }
        }
        else if (batteryLimit) cap -= 1;
        else if (irClear && batteryClear) cap += IrStepWatts;

        cap = Math.Clamp(cap, Math.Min(Pl1Floor, basePl1), basePl1);
        if (_boostCut && irClear && cap == basePl1) { OmenBios.SetGpuPower(true, true); _boostCut = false; }

        _cap = cap;
        if (_writtenPl1 < 0) _writtenPl1 = basePl1; // nothing written yet: the BIOS already holds the user's PL1
        if (cap != _writtenPl1)
        {
            OmenBios.SetPowerLimits(cap, null, null);
            _writtenPl1 = cap;
        }

        Status = cap < basePl1
            ? $"PL1 limited to {cap} W ({(irOver || _boostCut ? "chassis temperature" : "battery drain")})"
            : "";
    }

    static bool OnAc(out int batteryPercent)
    {
        batteryPercent = -1;
        if (!GetSystemPowerStatus(out var st)) return true;
        if (st.BatteryLifePercent <= 100) batteryPercent = st.BatteryLifePercent;
        return st.ACLineStatus != 0;
    }

    [StructLayout(LayoutKind.Sequential)]
    struct SystemPowerStatus
    {
        public byte ACLineStatus, BatteryFlag, BatteryLifePercent, SystemStatusFlag;
        public int BatteryLifeTime, BatteryFullLifeTime;
    }

    [DllImport("kernel32.dll")]
    static extern bool GetSystemPowerStatus(out SystemPowerStatus status);
}
