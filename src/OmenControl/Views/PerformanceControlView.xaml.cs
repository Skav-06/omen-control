using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using OmenControl.Hardware;
using OmenControl.Services;

namespace OmenControl.Views;

public partial class PerformanceControlView : UserControl, IDisposable
{
    readonly HardwareService _hw = App.Hardware;
    readonly Action<Vitals> _vitalsHandler;
    bool _loading = true;

    Slider _pl1 = null!, _pl2 = null!, _pl4 = null!, _llc = null!, _spg = null!, _drain = null!, _chassisLimit = null!;
    CheckBox _spgToggle = null!;

    public PerformanceControlView()
    {
        InitializeComponent();
        var s = _hw.Settings;

        // Power mode tiles
        var tiles = new Dictionary<PowerMode, RadioButton>
        {
            [PowerMode.Eco] = ModeEco, [PowerMode.Balanced] = ModeBalanced,
            [PowerMode.Performance] = ModePerformance, [PowerMode.Unleashed] = ModeUnleashed,
        };
        tiles[s.PowerMode].IsChecked = true;
        foreach (var (mode, tile) in tiles)
            tile.Checked += (_, _) => { if (!_loading) ShowResult(_hw.ApplyPowerMode(mode), $"{mode} mode applied"); };

        ApplyWindowsMode.IsChecked = s.ApplyToWindowsPowerMode;
        ApplyWindowsMode.Click += (_, _) =>
        {
            s.ApplyToWindowsPowerMode = ApplyWindowsMode.IsChecked == true;
            s.Save();
            if (s.ApplyToWindowsPowerMode) HardwareService.ApplyWindowsOverlay(s.PowerMode);
        };

        TabThermal.Checked += (_, _) => { ThermalPanel.Visibility = Visibility.Visible; PowerPanel.Visibility = Visibility.Collapsed; };
        TabPower.Checked += (_, _) => { ThermalPanel.Visibility = Visibility.Collapsed; PowerPanel.Visibility = Visibility.Visible; };

        // Fan mode
        (s.FanMode switch { FanMode.Max => FanMax, FanMode.Manual => FanManual, _ => FanAuto }).IsChecked = true;
        FanMax.Checked += (_, _) => SetFanMode(FanMode.Max);
        FanAuto.Checked += (_, _) => SetFanMode(FanMode.Auto);
        FanManual.Checked += (_, _) => SetFanMode(FanMode.Manual);

        ManualSlider.Value = s.ManualFanPercent;
        ManualSlider.ValueChanged += (_, e) => UpdateManualRpm();
        ManualSlider.PreviewMouseLeftButtonUp += (_, _) => _hw.SetManualPercent((int)ManualSlider.Value);
        ManualSlider.LostKeyboardFocus += (_, _) => _hw.SetManualPercent((int)ManualSlider.Value);

        DynamicCurve.IsChecked = s.DynamicFanCurve;
        DynamicCurve.Click += (_, _) =>
        {
            s.DynamicFanCurve = DynamicCurve.IsChecked == true;
            s.Save();
            _hw.ReapplyFans();
            UpdateFanUi();
        };
        // Three independent curves; the dropdown only picks which one is shown and edited.
        CurveGraph.CurveChanged += pts => { s.SetCurve(s.SelectedCurve, pts); s.Save(); _hw.ReapplyFans(); };
        RefTemp.SelectedIndex = (int)s.SelectedCurve;
        RefTemp.SelectionChanged += (_, _) =>
        {
            s.SelectedCurve = (CurveSensor)RefTemp.SelectedIndex;
            s.Save();
            ShowSelectedCurve();
            OnVitals(_hw.Latest);
        };
        ResetCurve.Click += (_, _) =>
        {
            s.SetCurve(s.SelectedCurve, AppSettings.DefaultCurve(s.SelectedCurve));
            s.Save();
            ShowSelectedCurve();
            _hw.ReapplyFans();
        };
        ShowSelectedCurve();
        ChassisDrives.SelectedIndex = (int)s.ChassisDrives;
        ChassisDrives.SelectionChanged += (_, _) =>
        {
            s.ChassisDrives = (ChassisTarget)ChassisDrives.SelectedIndex;
            s.Save();
            _hw.ReapplyFans();
            OnVitals(_hw.Latest);
        };

        AllowFanStop.IsChecked = s.AllowFanStop;
        AllowFanStop.Click += (_, _) =>
        {
            s.AllowFanStop = AllowFanStop.IsChecked == true;
            s.Save();
            UpdateFloorText();
            UpdateManualRpm();
            _hw.ReapplyFans();
        };
        UpdateFloorText();

        DisableAutoClean.IsChecked = s.DisableAutoFanClean;
        DisableAutoClean.Click += (_, _) => { s.DisableAutoFanClean = DisableAutoClean.IsChecked == true; s.Save(); };
        FanCleanButton.IsEnabled = _hw.FanCleanCaps.Any(c => c);
        FanCleanButton.Click += (_, _) => ShowResult(_hw.StartFanClean(), "Fan clean running for 20 seconds");

        BuildPowerSettings();

        UpdateManualRpm();
        UpdateFanUi();
        _vitalsHandler = v => Dispatcher.BeginInvoke(() => OnVitals(v));
        _hw.VitalsUpdated += _vitalsHandler;
        OnVitals(_hw.Latest);

        if (!_hw.BiosAvailable)
            StatusText.Text = "HP BIOS interface not reachable. Run as administrator.";
        _loading = false;
    }

    public void Dispose() => _hw.VitalsUpdated -= _vitalsHandler;

    void SetFanMode(FanMode mode)
    {
        if (_loading) return;
        _hw.SetFanMode(mode);
        UpdateFanUi();
    }

    void UpdateFanUi()
    {
        var mode = _hw.Settings.FanMode;
        var on = (Brush)FindResource("TextPrimary");
        var off = (Brush)FindResource("TextDim");
        LblMax.Foreground = mode == FanMode.Max ? on : off;
        LblAuto.Foreground = mode == FanMode.Auto ? on : off;
        LblManual.Foreground = mode == FanMode.Manual ? on : off;
        LblMax.FontWeight = mode == FanMode.Max ? FontWeights.Bold : FontWeights.Normal;
        LblAuto.FontWeight = mode == FanMode.Auto ? FontWeights.Bold : FontWeights.Normal;
        LblManual.FontWeight = mode == FanMode.Manual ? FontWeights.Bold : FontWeights.Normal;

        bool manual = mode == FanMode.Manual;
        ManualPanel.Visibility = manual ? Visibility.Visible : Visibility.Hidden;
        ManualSlider.IsEnabled = manual && !_hw.Settings.DynamicFanCurve;
        CurvePanel.IsEnabled = manual;
        CurvePanel.Opacity = manual ? 1 : 0.45;
    }

    void ShowSelectedCurve()
    {
        var sensor = _hw.Settings.SelectedCurve;
        int start = AppSettings.CurveStartTemp(sensor);
        CurveGraph.StartTemp = start;
        CurveGraph.Points = _hw.Settings.CurveFor(sensor);
        // The GPU curve drives the GPU fan; CPU and chassis curves are shown against the CPU fan's range.
        int fan = sensor == CurveSensor.Gpu ? 1 : 0;
        CurveGraph.ValueFormatter = pct => $"{pct}%  ·  {_hw.RpmForPercent(pct, fan)} RPM";
    }

    static int TempOf(Vitals v, CurveSensor sensor) => sensor switch
    {
        CurveSensor.Gpu => v.GpuTemp,
        CurveSensor.Chassis => v.ChassisTemp,
        _ => v.CpuTemp,
    };

    void ShowFan(int fan, Vitals v, TextBlock rpmText, Border bar, TextBlock source)
    {
        int rpm = v.FanRpm is { } f && f.Length > fan ? f[fan] : -1;
        rpmText.Text = rpm >= 0 ? rpm.ToString() : "--";
        double frac = rpm > 0 ? Math.Clamp(rpm / (double)_hw.MaxRpmOf(fan), 0, 1) : 0;
        bar.Width = 112 * frac;
        source.Text = _hw.FanDriver(fan);
    }

    void UpdateFloorText() => CurveMinText.Text = $"Min\n{_hw.FloorRpm}";

    void UpdateManualRpm() => ManualRpmText.Text = $"({_hw.RpmForPercent((int)ManualSlider.Value)} RPM)";

    void OnVitals(Vitals v)
    {
        CpuTempText.Text = Fmt(v.CpuTemp);
        GpuTempText.Text = Fmt(v.GpuTemp);
        ChassisTempText.Text = Fmt(v.ChassisTemp);

        var sel = _hw.Settings.SelectedCurve;
        int refTemp = TempOf(v, sel);
        CurveTempText.Text = $"{NameOf(sel)}: {Fmt(refTemp)}";
        CurveGraph.MarkerTemp = refTemp;

        // What each curve is asking for right now, so the independent curves are visible at a glance.
        CurveOutputText.Text = string.Join("\n", Enum.GetValues<CurveSensor>().Select(c =>
            $"{NameOf(c)} curve: {_hw.CurvePercentFor(c, TempOf(v, c))}% at {Fmt(TempOf(v, c))}"));

        static string NameOf(CurveSensor c) => c == CurveSensor.Chassis ? "Chassis" : c.ToString().ToUpperInvariant();

        ShowFan(0, v, CpuFanRpm, CpuFanBar, CpuFanSource);
        ShowFan(1, v, GpuFanRpm, GpuFanBar, GpuFanSource);
        PowerLimitText.Text = _hw.Settings.PowerMode == PowerMode.Unleashed
            ? _hw.PowerLimitStatus
            : "These settings apply in Unleashed mode.";
        LiveFanText.Text = _hw.FanCleanRunning ? "Fan clean in progress"
                         : !_hw.FailsafeActive ? ""
                         : (_hw.CpuFailsafe ? "CPU over 98°C: CPU fan held at max until below 88°C. " : "") +
                           (_hw.GpuFailsafe ? "GPU over 90°C: GPU fan held at max until below 80°C." : "");

        static string Fmt(int t) => t >= 0 ? $"{t}°C" : "--°C";
    }

    // ---------- Power settings ----------

    void BuildPowerSettings()
    {
        var s = _hw.Settings;
        _pl1 = AddSlider(PowerLeft, "PL1", 35, 160, "W", s.Pl1 ?? 160);
        _pl2 = AddSlider(PowerLeft, "PL2", 35, 160, "W", s.Pl2 ?? 160);
        _pl4 = AddSlider(PowerLeft, "PL4", 169, 240, "W", s.Pl4 ?? OmenBios.GetPowerData()?.Pl4 ?? 240);
        AddSlider(PowerLeft, "IccMax", 200, 300, "A", 263, enabled: false,
            tip: "Not available. Your BIOS rejects IccMax (return code 6); on Intel only HP's own driver can write it, " +
                 "and that driver refuses other apps. The BIOS default is 263 A.");

        var spgToggle = new CheckBox { Content = "ON", IsChecked = s.SmartPerformanceGain, Margin = new Thickness(24, 0, 0, 0) };
        _spg = AddSlider(PowerRight, "Smart Performance Gain", 0, 50, "W", s.SmartPerformanceGainWatts, headerExtra: spgToggle,
            tip: "Extra combined CPU+GPU power budget on top of the BIOS baseline (95 W). Performance and Unleashed, on AC power.");
        _spg.IsEnabled = s.SmartPerformanceGain;
        spgToggle.Click += (_, _) =>
        {
            _spg.IsEnabled = spgToggle.IsChecked == true;
            spgToggle.Content = _spg.IsEnabled ? "ON" : "OFF";
            PowerApply.IsEnabled = true;
        };
        spgToggle.Content = s.SmartPerformanceGain ? "ON" : "OFF";
        _spgToggle = spgToggle;

        _drain = AddSlider(PowerRight, "Maximum Battery Drain", 10, 40, "%", s.MaxBatteryDrain,
            tip: "On battery, full power until this much battery has drained; then PL1 steps down toward 35 W.");
        _chassisLimit = AddSlider(PowerRight, "Chassis Temperature Limit", 45, 60, "°C", s.ChassisTempLimit,
            tip: "When the chassis sensor reaches this, Dynamic Boost is turned off and PL1 drops 5 W every 10 s. Released 3 °C below.");
        int llc = s.LoadLine >= 0 ? s.LoadLine : Math.Max(0, OmenBios.GetLoadLine());
        _llc = AddSlider(PowerRight, "Load Line Calibration", 0, 2, "", llc, showRange: false);

        foreach (var sl in new[] { _pl1, _pl2, _pl4, _llc, _spg, _drain, _chassisLimit })
            sl.ValueChanged += (_, _) => PowerApply.IsEnabled = true;

        PowerApply.Click += (_, _) =>
        {
            if (_pl2.Value < _pl1.Value) _pl2.Value = _pl1.Value; // BIOS rejects PL2 < PL1
            s.SmartPerformanceGain = _spgToggle.IsChecked == true;
            s.SmartPerformanceGainWatts = (int)_spg.Value;
            s.MaxBatteryDrain = (int)_drain.Value;
            s.ChassisTempLimit = (int)_chassisLimit.Value;
            bool ok = _hw.ApplyPowerLimits((int)_pl1.Value, (int)_pl2.Value, (int)_pl4.Value, (int)_llc.Value);
            ShowResult(ok, s.PowerMode == PowerMode.Unleashed
                ? "Power settings applied"
                : "Power settings saved; they take effect in Unleashed mode");
            PowerApply.IsEnabled = false;
        };
        PowerReset.Click += (_, _) =>
        {
            // HP's defaults for this board (Dojo_ARLHX24C_N22X7).
            _pl1.Value = 160; _pl2.Value = 160; _pl4.Value = 240; _llc.Value = 0;
            _spgToggle.IsChecked = true; _spg.IsEnabled = true; _spgToggle.Content = "ON"; _spg.Value = 40;
            _drain.Value = 40; _chassisLimit.Value = 60;
        };
    }

    Slider AddSlider(Panel host, string label, double min, double max, string unit, double value,
                     bool enabled = true, string? tip = null, bool showRange = true, UIElement? headerExtra = null)
    {
        var root = new StackPanel { Margin = new Thickness(0, 0, 0, 30), ToolTip = tip };
        var head = new StackPanel { Orientation = Orientation.Horizontal };
        head.Children.Add(new TextBlock { Text = label, FontSize = 17, Foreground = (Brush)FindResource("TextSecondary") });
        var valueText = new TextBlock { FontSize = 15, Margin = new Thickness(14, 0, 0, 0), VerticalAlignment = VerticalAlignment.Center };
        head.Children.Add(valueText);
        if (headerExtra != null) head.Children.Add(headerExtra);
        root.Children.Add(head);

        var row = new Grid { Margin = new Thickness(0, 8, 0, 0) };
        row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(70) });
        row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(310) });
        row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(80) });
        var slider = new Slider
        {
            Style = (Style)FindResource("GradientSlider"),
            Minimum = min, Maximum = max, Value = Math.Clamp(value, min, max),
            IsEnabled = enabled, Margin = new Thickness(0, 0, 18, 0),
        };
        Grid.SetColumn(slider, 1);
        row.Children.Add(slider);
        if (showRange)
        {
            row.Children.Add(new TextBlock { Text = $"{min}{unit}", FontSize = 15, FontWeight = FontWeights.SemiBold, VerticalAlignment = VerticalAlignment.Center });
            var maxText = new TextBlock { Text = $"{max}{unit}", FontSize = 15, FontWeight = FontWeights.SemiBold, VerticalAlignment = VerticalAlignment.Center };
            Grid.SetColumn(maxText, 2);
            row.Children.Add(maxText);
        }
        root.Children.Add(row);
        if (!enabled) root.Opacity = 0.5;

        void Update() => valueText.Text = unit.Length > 0 ? $"{slider.Value:0}{unit}" : $"Level {slider.Value:0}";
        slider.ValueChanged += (_, _) => Update();
        Update();
        host.Children.Add(root);
        return slider;
    }

    void ShowResult(bool ok, string message) =>
        StatusText.Text = ok ? message : "The BIOS rejected that command.";
}
