using System.Management;

namespace OmenControl.Hardware;

/// <summary>
/// Raw access to HP's BIOS WMI interface (root\wmi : hpqBIntM). See HARDWARE_SPEC.md section 1.
/// </summary>
public static class BiosWmi
{
    public const uint CmdLegacyRead = 1;
    public const uint CmdLegacyWrite = 2;
    public const uint CmdGaming = 0x20008;
    public const uint CmdLightBar = 0x20009;

    static readonly byte[] Signature = { 0x53, 0x45, 0x43, 0x55 }; // "SECU"
    static readonly object Gate = new();
    static ManagementObject? _bios;

    public readonly record struct Result(int ReturnCode, byte[] Data)
    {
        public bool Ok => ReturnCode == 0;
    }

    public static Result Call(uint command, uint type, byte[]? input = null, int outSize = 4)
    {
        input ??= new byte[4];
        string method = outSize switch
        {
            0 => "hpqBIOSInt0",
            <= 4 => "hpqBIOSInt4",
            <= 128 => "hpqBIOSInt128",
            <= 1024 => "hpqBIOSInt1024",
            _ => "hpqBIOSInt4096",
        };

        lock (Gate)
        {
            try
            {
                _bios ??= GetBiosInstance();
                using var inClass = new ManagementClass(@"root\wmi", "hpqBDataIn", null);
                using var inData = inClass.CreateInstance();
                inData["Sign"] = Signature;
                inData["Command"] = command;
                inData["CommandType"] = type;
                inData["Size"] = (uint)input.Length;
                inData["hpqBData"] = input;

                using var args = _bios.GetMethodParameters(method);
                args["InData"] = inData;
                using var ret = _bios.InvokeMethod(method, args, null);
                var outData = (ManagementBaseObject)ret["OutData"];
                int rc = Convert.ToInt32(outData["rwReturnCode"]);
                byte[] data = Array.Empty<byte>();
                // hpqBIOSInt0's output has no Data property; reading it would throw after a successful call.
                if (outSize > 0) data = outData["Data"] as byte[] ?? data;
                if (rc != 0) Services.Log.WriteOnce($"bios-rc-{command:X}-{type:X}-{rc}", $"BIOS 0x{command:X}/0x{type:X} returned {rc}");
                return new Result(rc, data);
            }
            catch (Exception ex)
            {
                Services.Log.WriteOnce($"bios-ex-{command:X}-{type:X}-{ex.GetType().Name}", $"BIOS 0x{command:X}/0x{type:X} failed: {ex.Message}");
                _bios = null;
                return new Result(-1, Array.Empty<byte>());
            }
        }
    }

    /// <summary>Drops the cached WMI object so the next call opens a fresh connection.</summary>
    public static void Reset()
    {
        lock (Gate) { _bios?.Dispose(); _bios = null; }
    }

    public static bool IsAvailable()
    {
        try { lock (Gate) { _bios ??= GetBiosInstance(); } return true; }
        catch { return false; }
    }

    static ManagementObject GetBiosInstance()
    {
        using var searcher = new ManagementObjectSearcher(@"root\wmi", "SELECT * FROM hpqBIntM");
        foreach (ManagementObject mo in searcher.Get())
            return mo;
        throw new InvalidOperationException("hpqBIntM not found");
    }
}
