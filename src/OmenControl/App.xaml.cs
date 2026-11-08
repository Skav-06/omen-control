using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Threading;
using OmenControl.Services;

namespace OmenControl;

public partial class App : Application
{
    const string InstanceName = "OmenControl.SingleInstance";
    const string ShowEventName = "OmenControl.Show";
    const string QuitEventName = "OmenControl.Quit"; // the installer signals this so fans go back to the BIOS cleanly

    public static HardwareService Hardware { get; private set; } = null!;
    public static LightingService Lighting { get; private set; } = null!;
    public static LightingScheduler Scheduler { get; private set; } = null!;

    /// <summary>True once the user chose Exit; the window then really closes instead of hiding to the tray.</summary>
    public static bool IsExiting { get; private set; }

    Mutex? _instance;
    EventWaitHandle? _showEvent, _quitEvent;
    TrayIcon? _tray;
    MainWindow? _window;

    protected override void OnStartup(StartupEventArgs e)
    {
        // One instance only: a second launch just brings the running one to the front.
        _instance = new Mutex(true, InstanceName, out bool first);
        if (!first)
        {
            try { EventWaitHandle.OpenExisting(ShowEventName).Set(); } catch { }
            Shutdown();
            return;
        }
        base.OnStartup(e);

        var settings = AppSettings.Load();
        if (!settings.AutostartConfigured)
        {
            settings.AutostartConfigured = true;
            settings.Save();
            Autostart.Enable();
        }

        Hardware = new HardwareService(settings);
        Lighting = new LightingService(settings);
        Scheduler = new LightingScheduler(settings, Lighting);
        Task.Run(() =>
        {
            try { Lighting.RestoreAtStartup(); } catch (Exception ex) { Log.Write($"Lighting restore: {ex.Message}"); }
            Scheduler.Start();
        });
        _tray = new TrayIcon(ShowWindow, ExitApp);

        _showEvent = new EventWaitHandle(false, EventResetMode.AutoReset, ShowEventName);
        var listener = new Thread(() =>
        {
            while (_showEvent.WaitOne()) Dispatcher.BeginInvoke(ShowWindow);
        }) { IsBackground = true };
        listener.Start();

        _quitEvent = new EventWaitHandle(false, EventResetMode.AutoReset, QuitEventName);
        new Thread(() =>
        {
            _quitEvent.WaitOne();
            Dispatcher.BeginInvoke(ExitApp);
        }) { IsBackground = true }.Start();

        bool startHidden = e.Args.Contains("--tray");
        if (!startHidden) ShowWindow();
    }

    void ShowWindow()
    {
        if (IsExiting) return;
        if (_window == null)
        {
            _window = new MainWindow();
            _window.Closed += (_, _) =>
            {
                _window = null;
                if (!IsExiting) Dispatcher.BeginInvoke(ReleaseMemory, DispatcherPriority.ContextIdle);
            };
#if DEBUG
            DevHooks.Start(_window);
#endif
        }
        _window.Show();
        if (_window.WindowState == WindowState.Minimized) _window.WindowState = WindowState.Normal;
        _window.Activate();
    }

    // WPF lets go of a closed window lazily, so without this the tray process keeps its memory until something forces a GC.
    static void ReleaseMemory()
    {
        GC.Collect();
        GC.WaitForPendingFinalizers();
        GC.Collect(GC.MaxGeneration, GCCollectionMode.Forced, blocking: true, compacting: true);
        SetProcessWorkingSetSize(GetCurrentProcess(), -1, -1);
    }

    [DllImport("kernel32.dll")] static extern IntPtr GetCurrentProcess();
    [DllImport("kernel32.dll")] static extern bool SetProcessWorkingSetSize(IntPtr process, nint minimum, nint maximum);

    public void ExitApp()
    {
        IsExiting = true;
        _window?.Close();
        Shutdown();
    }

    protected override void OnExit(ExitEventArgs e)
    {
        _tray?.Dispose();
        Scheduler?.Dispose();
        Lighting?.Shutdown();
        Hardware?.Dispose();
        base.OnExit(e);
    }
}
