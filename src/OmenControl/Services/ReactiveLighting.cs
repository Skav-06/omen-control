using System.Collections.Concurrent;
using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Windows.Media;
using OmenControl.Hardware;

namespace OmenControl.Services;

/// <summary>
/// App-driven "Reactive" keyboard effect: every LED sits at a base colour; a pressed key jumps to the press colour
/// and fades back. Keys are identified by hardware scan code (physical position), so the Windows layout does not
/// matter. Key presses are only turned into LED indices; nothing is stored. Frames go to the keyboard's RAM
/// (no flash writes), and only the 60-LED pages that changed are re-sent.
/// </summary>
sealed class ReactiveLighting : IDisposable
{
    const int FrameMs = 33;           // ~30 fps
    const int FullRefreshMs = 5000;   // re-send everything now and then (keyboard resets after sleep, etc.)

    readonly ConcurrentQueue<int> _pressed = new();
    readonly Color[] _base = new Color[KeyboardLighting.LedCount];
    Color _press;
    double _fadeMs;
    readonly double[] _heat = new double[KeyboardLighting.LedCount];   // 1 = just pressed, 0 = base
    readonly byte[][] _sent = { new byte[KeyboardLighting.LedCount], new byte[KeyboardLighting.LedCount], new byte[KeyboardLighting.LedCount] };
    readonly object _gate = new();

    Thread? _hookThread, _renderThread;
    uint _hookThreadId;
    volatile bool _running;
    IntPtr _hook;
    LowLevelKeyboardProc? _proc;   // kept alive while the hook is installed

    public bool Running => _running;
    int _writeFailLog = 5;

    public void Start(Color[] baseColors, Color press, int fadeMs)
    {
        Configure(baseColors, press, fadeMs);
        if (_running) return;
        _running = true;
        Array.Clear(_heat);
        _hookThread = new Thread(HookLoop) { IsBackground = true, Name = "Reactive hook" };
        _hookThread.Start();
        _renderThread = new Thread(RenderLoop) { IsBackground = true, Name = "Reactive render", Priority = ThreadPriority.AboveNormal };
        _renderThread.Start();
    }

    public void Configure(Color[] baseColors, Color press, int fadeMs)
    {
        lock (_gate)
        {
            Array.Copy(baseColors, _base, Math.Min(baseColors.Length, _base.Length));
            _press = press;
            _fadeMs = Math.Max(50, fadeMs);
            foreach (var s in _sent) Array.Fill(s, (byte)1); // force a full resend with the new colours
        }
    }

    public void Stop()
    {
        if (!_running) return;
        _running = false;
        if (_hookThreadId != 0) PostThreadMessage(_hookThreadId, 0x0012 /*WM_QUIT*/, IntPtr.Zero, IntPtr.Zero);
        _renderThread?.Join(500);
        _hookThread?.Join(500);
        _hookThreadId = 0;
    }

    public void Dispose() => Stop();

    // ---------- render ----------

    void RenderLoop()
    {
        KeyboardLighting.On();
        var sw = Stopwatch.StartNew();
        long last = sw.ElapsedMilliseconds, lastFull = 0;
        var frame = new[] { new byte[KeyboardLighting.LedCount], new byte[KeyboardLighting.LedCount], new byte[KeyboardLighting.LedCount] };

        while (_running)
        {
            long now = sw.ElapsedMilliseconds;
            double dt = now - last;
            last = now;

            lock (_gate)
            {
                while (_pressed.TryDequeue(out int scan))
                    if (KeyForScan(scan) is { } key)
                        foreach (int led in key.Leds) _heat[led] = 1.0;

                double decay = dt / _fadeMs;
                for (int i = 0; i < KeyboardLighting.LedCount; i++)
                {
                    if (_heat[i] > 0) _heat[i] = Math.Max(0, _heat[i] - decay);
                    double t = _heat[i];
                    var b = _base[i];
                    frame[0][i] = (byte)(b.R + (_press.R - b.R) * t);
                    frame[1][i] = (byte)(b.G + (_press.G - b.G) * t);
                    frame[2][i] = (byte)(b.B + (_press.B - b.B) * t);
                }
                for (int i = 176; i < KeyboardLighting.LedCount; i++) frame[0][i] = frame[1][i] = frame[2][i] = 0;

                // The MCU accepts each page but only shows a new frame once the full R0-2, G0-2, B0-2 sequence
                // arrives (as HP always sends it), so any change re-sends all nine pages in order.
                bool full = now - lastFull >= FullRefreshMs;
                bool changed = full;
                for (int ch = 0; ch < 3 && !changed; ch++)
                    changed = !frame[ch].AsSpan().SequenceEqual(_sent[ch]);
                if (changed)
                {
                    lastFull = now;
                    bool ok = true;
                    for (int ch = 0; ch < 3; ch++)
                        for (int page = 0; page < 3; page++)
                            ok &= KeyboardLighting.WritePage(ch, page, frame[ch].AsSpan(page * 60, 60));
                    if (ok) for (int ch = 0; ch < 3; ch++) frame[ch].CopyTo(_sent[ch], 0);
                    else if (_writeFailLog-- > 0) Log.Write("Reactive: frame write failed");
                }
            }

            int sleep = FrameMs - (int)(sw.ElapsedMilliseconds - now);
            Thread.Sleep(Math.Max(1, sleep));
        }
    }

    // ---------- key hook ----------

    void HookLoop()
    {
        _hookThreadId = GetCurrentThreadId();
        _proc = HookProc;
        _hook = SetWindowsHookEx(13 /*WH_KEYBOARD_LL*/, _proc, GetModuleHandle(null), 0);
        if (_hook == IntPtr.Zero) { Log.Write($"Reactive: keyboard hook failed ({Marshal.GetLastWin32Error()})"); return; }
        Log.Write("Reactive: keyboard hook installed");
        while (_running && GetMessage(out _, IntPtr.Zero, 0, 0) > 0) { }
        UnhookWindowsHookEx(_hook);
        _hook = IntPtr.Zero;
    }

    IntPtr HookProc(int code, IntPtr wParam, IntPtr lParam)
    {
        // WM_KEYDOWN / WM_SYSKEYDOWN only; must return quickly, so just queue the scan code.
        if (code >= 0 && (wParam == 0x0100 || wParam == 0x0104))
        {
            var k = Marshal.PtrToStructure<KBDLLHOOKSTRUCT>(lParam);
            bool extended = (k.flags & 1) != 0;
            if ((k.flags & 0x10) == 0) // skip injected input
                _pressed.Enqueue((int)k.scanCode | (extended ? 0xE000 : 0));
        }
        return CallNextHookEx(_hook, code, wParam, lParam);
    }

    // Scan code (set 1, 0xE0xx = extended) -> layout key name.
    static readonly Dictionary<int, string> ScanToKey = BuildScanMap();
    static Dictionary<string, KeyInfo>? _keysByName;

    static KeyInfo? KeyForScan(int scan)
    {
        _keysByName ??= KeyLayout.Keys.ToDictionary(k => k.Name);
        return ScanToKey.TryGetValue(scan, out var name) && _keysByName.TryGetValue(name, out var key) ? key : null;
    }

    static Dictionary<int, string> BuildScanMap()
    {
        var m = new Dictionary<int, string>
        {
            [0x01] = "KeyEsc", [0x0C] = "KeyHyphen", [0x0D] = "KeyEqual", [0x0E] = "KeyBack", [0x0F] = "KeyTab",
            [0x1A] = "KeyBracketsL", [0x1B] = "KeyBracketsR", [0x1C] = "KeyEnter", [0x1D] = "KeyCtrlL",
            [0x27] = "KeyColon", [0x28] = "KeyQuote", [0x29] = "KeyTilde", [0x2A] = "KeyShiftL", [0x2B] = "KeyBackslash",
            [0x33] = "KeyComma", [0x34] = "KeyDot", [0x35] = "KeySlash", [0x36] = "KeyShiftR", [0x37] = "KeyNumStar",
            [0x38] = "KeyAltL", [0x39] = "KeySpace", [0x3A] = "KeyCaps", [0x45] = "KeyNumPad", [0x4A] = "KeyNumDash",
            [0x4E] = "KeyNumPlus", [0x53] = "KeyNumDel", [0x56] = "KeyCopliot", [0x57] = "KeyF11", [0x58] = "KeyF12",
            [0x47] = "KeyNum7", [0x48] = "KeyNum8", [0x49] = "KeyNum9", [0x4B] = "KeyNum4", [0x4C] = "KeyNum5",
            [0x4D] = "KeyNum6", [0x4F] = "KeyNum1", [0x50] = "KeyNum2", [0x51] = "KeyNum3", [0x52] = "KeyNum0",
            [0xE01C] = "KeyNumEnter", [0xE035] = "KeyNumSlash", [0xE038] = "KeyAltR", [0xE01D] = "KeyCopliot",
            [0xE05B] = "KeyWin", [0xE048] = "KeyArrUP", [0xE050] = "KeyArrDown", [0xE04B] = "KeyArrLeft",
            [0xE04D] = "KeyArrRight", [0xE053] = "KeyDel",
        };
        string[] digits = { "Key1", "Key2", "Key3", "Key4", "Key5", "Key6", "Key7", "Key8", "Key9", "Key0" };
        for (int i = 0; i < 10; i++) m[0x02 + i] = digits[i];
        string top = "QWERTYUIOP", home = "ASDFGHJKL", bottom = "ZXCVBNM";
        for (int i = 0; i < top.Length; i++) m[0x10 + i] = "Key" + top[i];
        for (int i = 0; i < home.Length; i++) m[0x1E + i] = "Key" + home[i];
        for (int i = 0; i < bottom.Length; i++) m[0x2C + i] = "Key" + bottom[i];
        for (int i = 0; i < 10; i++) m[0x3B + i] = "KeyF" + (i + 1);
        return m;
    }

    [StructLayout(LayoutKind.Sequential)]
    struct KBDLLHOOKSTRUCT { public uint vkCode, scanCode, flags, time; public IntPtr extra; }

    [StructLayout(LayoutKind.Sequential)]
    struct MSG { public IntPtr hwnd; public uint message; public IntPtr wParam, lParam; public uint time; public int x, y; }

    delegate IntPtr LowLevelKeyboardProc(int code, IntPtr wParam, IntPtr lParam);

    [DllImport("user32.dll", SetLastError = true)] static extern IntPtr SetWindowsHookEx(int id, LowLevelKeyboardProc proc, IntPtr mod, uint thread);
    [DllImport("user32.dll")] static extern bool UnhookWindowsHookEx(IntPtr hook);
    [DllImport("user32.dll")] static extern IntPtr CallNextHookEx(IntPtr hook, int code, IntPtr wParam, IntPtr lParam);
    [DllImport("user32.dll")] static extern int GetMessage(out MSG msg, IntPtr hwnd, uint min, uint max);
    [DllImport("user32.dll")] static extern bool PostThreadMessage(uint thread, uint msg, IntPtr wParam, IntPtr lParam);
    [DllImport("kernel32.dll")] static extern uint GetCurrentThreadId();
    [DllImport("kernel32.dll", CharSet = CharSet.Unicode)] static extern IntPtr GetModuleHandle(string? name);
}
