using Microsoft.Win32;

namespace OmenControl.Services;

/// <summary>
/// Reads whether Windows Night Light is on right now. Windows has no public API for this; the state lives in a
/// CloudStore blob, where byte 18 is 0x15 while Night Light is active and 0x13 when it is not.
/// </summary>
public static class NightLight
{
    const string StateKey = @"Software\Microsoft\Windows\CurrentVersion\CloudStore\Store\DefaultAccount\Current\" +
        @"default$windows.data.bluelightreduction.bluelightreductionstate\windows.data.bluelightreduction.bluelightreductionstate";

    /// <summary>True / false, or null if the state can't be read.</summary>
    public static bool? IsOn()
    {
        try
        {
            using var key = Registry.CurrentUser.OpenSubKey(StateKey);
            if (key?.GetValue("Data") is not byte[] data || data.Length < 19) return null;
            return data[18] == 0x15;
        }
        catch (Exception ex)
        {
            Log.WriteOnce("nightlight", $"Reading Night Light failed: {ex.Message}");
            return null;
        }
    }
}
