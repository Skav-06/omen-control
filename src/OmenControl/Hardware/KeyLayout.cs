using System.IO;
using System.Text.Json;
using System.Windows;

namespace OmenControl.Hardware;

/// <summary>One physical key and the LED indices (MCU bytes) behind it.</summary>
public sealed record KeyInfo(string Name, Rect Bounds, int[] Leds);

/// <summary>
/// Keyboard layout from HP's DojoKBKeysGlobalData.json: entry i = LED byte i, as [x, y, w, h, name]. Most keys
/// have two LEDs; some keys reuse indices later in the table.
/// </summary>
public static class KeyLayout
{
    static IReadOnlyList<KeyInfo>? _keys;

    public static IReadOnlyList<KeyInfo> Keys => _keys ??= Load();

    static IReadOnlyList<KeyInfo> Load()
    {
        using var s = typeof(KeyLayout).Assembly.GetManifestResourceStream("OmenControl.Data.DojoKeys.json")
                      ?? throw new InvalidOperationException("DojoKeys.json resource missing");
        using var doc = JsonDocument.Parse(s, new JsonDocumentOptions { CommentHandling = JsonCommentHandling.Skip, AllowTrailingCommas = true });

        var byName = new Dictionary<string, (Rect rect, List<int> leds)>();
        var order = new List<string>();
        int index = 0;
        foreach (var e in doc.RootElement.EnumerateArray())
        {
            double x = e[0].GetDouble(), y = e[1].GetDouble(), w = e[2].GetDouble(), h = e[3].GetDouble();
            string name = e[4].GetString() ?? "";
            if (name.Length > 0 && index < KeyboardLighting.LedCount)
            {
                if (!byName.TryGetValue(name, out var entry))
                {
                    entry = (new Rect(x, y, w, h), new List<int>());
                    byName[name] = entry;
                    order.Add(name);
                }
                // Indices 176+ are padding on this board.
                if (index < 176) entry.leds.Add(index);
            }
            index++;
        }
        return order.Select(n => new KeyInfo(n, byName[n].rect, byName[n].leds.Distinct().ToArray())).ToList();
    }

    /// <summary>Keycap label; French AZERTY when the Windows input language is French.</summary>
    public static string Label(string keyName)
    {
        string k = keyName.StartsWith("Key") ? keyName[3..] : keyName;
        if (IsFrench && Azerty.TryGetValue(k, out var fr)) return fr;
        return Labels.TryGetValue(k, out var l) ? l : k;
    }

    // Keycaps are physical, so go by the laptop's SKU country suffix (#ABF = France, #UUG = Belgium), not the
    // Windows typing layout, which can be anything.
    static readonly bool IsFrench = DetectFrench();

    static bool DetectFrench()
    {
        try
        {
            using var key = Microsoft.Win32.Registry.LocalMachine.OpenSubKey(@"HARDWARE\DESCRIPTION\System\BIOS");
            string sku = key?.GetValue("SystemSKU") as string ?? "";
            return sku.EndsWith("#ABF", StringComparison.OrdinalIgnoreCase) || sku.EndsWith("#UUG", StringComparison.OrdinalIgnoreCase);
        }
        catch { return false; }
    }

    static readonly Dictionary<string, string> Labels = new()
    {
        ["Esc"] = "ESC", ["Del"] = "DEL", ["Omen"] = "◆", ["Calc"] = "▦", ["Setting"] = "⚙", ["Power"] = "⏻",
        ["Tilde"] = "`", ["Hyphen"] = "-", ["Equal"] = "=", ["Back"] = "⌫", ["NumPad"] = "NUM", ["NumSlash"] = "/",
        ["NumStar"] = "*", ["NumDash"] = "-", ["Tab"] = "TAB", ["BracketsL"] = "[", ["BracketsR"] = "]",
        ["Backslash"] = "\\", ["NumPlus"] = "+", ["Caps"] = "CAPS", ["Colon"] = ";", ["Quote"] = "'",
        ["Enter"] = "ENTER", ["ShiftL"] = "SHIFT", ["ShiftR"] = "SHIFT", ["Comma"] = ",", ["Dot"] = ".",
        ["Slash"] = "/", ["NumEnter"] = "↵", ["CtrlL"] = "CTRL", ["FNL"] = "FN", ["Win"] = "⊞", ["AltL"] = "ALT",
        ["AltR"] = "ALT", ["Space"] = "", ["Copliot"] = "✦", ["ArrLeft"] = "◀", ["ArrUP"] = "▲", ["ArrDown"] = "▼",
        ["ArrRight"] = "▶", ["NumDel"] = ".",
        ["Num0"] = "0", ["Num1"] = "1", ["Num2"] = "2", ["Num3"] = "3", ["Num4"] = "4", ["Num5"] = "5",
        ["Num6"] = "6", ["Num7"] = "7", ["Num8"] = "8", ["Num9"] = "9",
    };

    static readonly Dictionary<string, string> Azerty = new()
    {
        ["Q"] = "A", ["W"] = "Z", ["A"] = "Q", ["Z"] = "W", ["M"] = ",", ["Colon"] = "M", ["Comma"] = ";",
        ["Dot"] = ":", ["Slash"] = "!", ["Tilde"] = "²", ["Hyphen"] = ")", ["Equal"] = "=", ["BracketsL"] = "^",
        ["BracketsR"] = "$", ["Quote"] = "ù", ["Backslash"] = "*",
        ["1"] = "&", ["2"] = "é", ["3"] = "\"", ["4"] = "'", ["5"] = "(", ["6"] = "-", ["7"] = "è", ["8"] = "_",
        ["9"] = "ç", ["0"] = "à",
    };
}
