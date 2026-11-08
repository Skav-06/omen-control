using System.Runtime.InteropServices;

namespace OmenControl.Hardware;

/// <summary>Minimal NVAPI binding: GPU core temperature.</summary>
public static class NvApi
{
    [DllImport("nvapi64.dll", EntryPoint = "nvapi_QueryInterface", CallingConvention = CallingConvention.Cdecl)]
    static extern IntPtr QueryInterface(uint id);

    [UnmanagedFunctionPointer(CallingConvention.Cdecl)] delegate int InitializeFn();
    [UnmanagedFunctionPointer(CallingConvention.Cdecl)] delegate int EnumPhysicalGpusFn([Out] IntPtr[] handles, out int count);
    [UnmanagedFunctionPointer(CallingConvention.Cdecl)] delegate int GetThermalSettingsFn(IntPtr gpu, int sensorIndex, ref ThermalSettings settings);

    [StructLayout(LayoutKind.Sequential)]
    struct Sensor { public int Controller, DefaultMin, DefaultMax, Current, Target; }

    [StructLayout(LayoutKind.Sequential)]
    struct ThermalSettings
    {
        public uint Version;
        public uint Count;
        [MarshalAs(UnmanagedType.ByValArray, SizeConst = 3)] public Sensor[] Sensors;
    }

    static GetThermalSettingsFn? _getThermal;
    static IntPtr _gpu;
    static bool _initTried;

    static bool Init()
    {
        if (_initTried) return _getThermal != null;
        _initTried = true;
        try
        {
            var init = Fn<InitializeFn>(0x0150E828);
            var enumGpus = Fn<EnumPhysicalGpusFn>(0xE5AC921F);
            _getThermal = Fn<GetThermalSettingsFn>(0xE3640A56);
            if (init == null || enumGpus == null || _getThermal == null || init() != 0) { _getThermal = null; return false; }
            var handles = new IntPtr[64];
            if (enumGpus(handles, out int n) != 0 || n == 0) { _getThermal = null; return false; }
            _gpu = handles[0];
            return true;
        }
        catch { _getThermal = null; return false; }
    }

    public static int GpuTemp()
    {
        if (!Init()) return -1;
        var s = new ThermalSettings
        {
            Version = (uint)(Marshal.SizeOf<ThermalSettings>() | (2 << 16)),
            Sensors = new Sensor[3],
        };
        return _getThermal!(_gpu, 15, ref s) == 0 && s.Count > 0 ? s.Sensors[0].Current : -1;
    }

    static T? Fn<T>(uint id) where T : Delegate
    {
        IntPtr p = QueryInterface(id);
        return p == IntPtr.Zero ? null : Marshal.GetDelegateForFunctionPointer<T>(p);
    }
}
