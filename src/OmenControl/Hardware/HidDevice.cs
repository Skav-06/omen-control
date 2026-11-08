using System.IO;
using System.Runtime.InteropServices;
using Microsoft.Win32.SafeHandles;

namespace OmenControl.Hardware;

/// <summary>
/// Minimal HID access: finds a device interface by VID/PID and interface ("mi_03"), writes output reports and
/// waits for the MCU's reply report.
/// </summary>
public sealed class HidDevice : IDisposable
{
    readonly FileStream _stream;
    readonly byte[] _readBuf;
    Task<int>? _pendingRead;

    public int OutputLength { get; }
    public string Path { get; }

    HidDevice(string path, SafeFileHandle handle, int outLen, int inLen)
    {
        Path = path;
        OutputLength = outLen;
        _readBuf = new byte[Math.Max(inLen, 1)];
        _stream = new FileStream(handle, FileAccess.ReadWrite, 1, isAsync: true);
    }

    public static HidDevice? Open(ushort vid, ushort pid, string interfaceTag, ushort? usagePage = null)
    {
        string match = $"vid_{vid:x4}&pid_{pid:x4}";
        foreach (string path in EnumeratePaths())
        {
            string lower = path.ToLowerInvariant();
            if (!lower.Contains(match) || !lower.Contains(interfaceTag)) continue;

            var handle = CreateFile(path, 0xC0000000, 3, IntPtr.Zero, 3 /*OPEN_EXISTING*/, 0x40000000 /*OVERLAPPED*/, IntPtr.Zero);
            if (handle.IsInvalid) continue;
            if (!TryGetCaps(handle, out var caps) || caps.OutputReportByteLength == 0 ||
                (usagePage is ushort up && caps.UsagePage != up))
            {
                handle.Dispose();
                continue;
            }
            return new HidDevice(path, handle, caps.OutputReportByteLength, caps.InputReportByteLength);
        }
        return null;
    }

    /// <summary>Writes one output report (padded to the report length) and waits up to <paramref name="ackMs"/> for a reply.</summary>
    public byte[]? Send(byte[] report, int ackMs = 300)
    {
        var buf = new byte[OutputLength];
        Array.Copy(report, buf, Math.Min(report.Length, buf.Length));
        _stream.Write(buf, 0, buf.Length);
        _stream.Flush();

        // Keep at most one read outstanding; a reply that arrives late is consumed by the next Send.
        _pendingRead ??= _stream.ReadAsync(_readBuf, 0, _readBuf.Length);
        if (!_pendingRead.Wait(ackMs)) return null;
        _pendingRead = null;
        return (byte[])_readBuf.Clone();
    }

    public void Dispose()
    {
        try { _stream.Dispose(); } catch { }
    }

    // ---------- native ----------

    static IEnumerable<string> EnumeratePaths()
    {
        HidD_GetHidGuid(out Guid guid);
        IntPtr set = SetupDiGetClassDevs(ref guid, IntPtr.Zero, IntPtr.Zero, 0x12 /*PRESENT|DEVICEINTERFACE*/);
        if (set == new IntPtr(-1)) yield break;
        try
        {
            var data = new SP_DEVICE_INTERFACE_DATA { cbSize = Marshal.SizeOf<SP_DEVICE_INTERFACE_DATA>() };
            for (uint i = 0; SetupDiEnumDeviceInterfaces(set, IntPtr.Zero, ref guid, i, ref data); i++)
            {
                SetupDiGetDeviceInterfaceDetail(set, ref data, IntPtr.Zero, 0, out int size, IntPtr.Zero);
                IntPtr detail = Marshal.AllocHGlobal(size);
                try
                {
                    Marshal.WriteInt32(detail, IntPtr.Size == 8 ? 8 : 6); // SP_DEVICE_INTERFACE_DETAIL_DATA.cbSize
                    if (SetupDiGetDeviceInterfaceDetail(set, ref data, detail, size, out _, IntPtr.Zero))
                    {
                        string? path = Marshal.PtrToStringUni(detail + 4);
                        if (path != null) yield return path;
                    }
                }
                finally { Marshal.FreeHGlobal(detail); }
            }
        }
        finally { SetupDiDestroyDeviceInfoList(set); }
    }

    static bool TryGetCaps(SafeFileHandle h, out HIDP_CAPS caps)
    {
        caps = default;
        if (!HidD_GetPreparsedData(h, out IntPtr pre)) return false;
        try { return HidP_GetCaps(pre, out caps) == 0x00110000; /* HIDP_STATUS_SUCCESS */ }
        finally { HidD_FreePreparsedData(pre); }
    }

    [StructLayout(LayoutKind.Sequential)]
    struct SP_DEVICE_INTERFACE_DATA { public int cbSize; public Guid InterfaceClassGuid; public int Flags; public IntPtr Reserved; }

    [StructLayout(LayoutKind.Sequential)]
    struct HIDP_CAPS
    {
        public ushort Usage, UsagePage, InputReportByteLength, OutputReportByteLength, FeatureReportByteLength;
        [MarshalAs(UnmanagedType.ByValArray, SizeConst = 17)] public ushort[] Reserved;
        public ushort NumberLinkCollectionNodes, NumberInputButtonCaps, NumberInputValueCaps, NumberInputDataIndices,
            NumberOutputButtonCaps, NumberOutputValueCaps, NumberOutputDataIndices,
            NumberFeatureButtonCaps, NumberFeatureValueCaps, NumberFeatureDataIndices;
    }

    [DllImport("hid.dll")] static extern void HidD_GetHidGuid(out Guid guid);
    [DllImport("hid.dll")] static extern bool HidD_GetPreparsedData(SafeFileHandle h, out IntPtr data);
    [DllImport("hid.dll")] static extern bool HidD_FreePreparsedData(IntPtr data);
    [DllImport("hid.dll")] static extern int HidP_GetCaps(IntPtr data, out HIDP_CAPS caps);
    [DllImport("setupapi.dll", CharSet = CharSet.Unicode)] static extern IntPtr SetupDiGetClassDevs(ref Guid g, IntPtr e, IntPtr hwnd, int flags);
    [DllImport("setupapi.dll")] static extern bool SetupDiEnumDeviceInterfaces(IntPtr set, IntPtr info, ref Guid g, uint index, ref SP_DEVICE_INTERFACE_DATA data);
    [DllImport("setupapi.dll", CharSet = CharSet.Unicode)] static extern bool SetupDiGetDeviceInterfaceDetail(IntPtr set, ref SP_DEVICE_INTERFACE_DATA data, IntPtr detail, int size, out int required, IntPtr info);
    [DllImport("setupapi.dll")] static extern bool SetupDiDestroyDeviceInfoList(IntPtr set);
    [DllImport("kernel32.dll", SetLastError = true, CharSet = CharSet.Unicode)]
    static extern SafeFileHandle CreateFile(string name, uint access, uint share, IntPtr sec, uint disp, uint flags, IntPtr tmpl);
}
