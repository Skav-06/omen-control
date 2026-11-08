using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Media;
using OmenControl.Hardware;
using OmenControl.Services;

namespace OmenControl.Views;

public partial class LightingView : UserControl, IDisposable
{
    // HP's palette row.
    static readonly string[] Palette =
    {
        "#EA0029", "#FF3A12", "#FF7A1A", "#F5A623", "#F7D21B", "#F9F21B", "#9BEA1A", "#1AF23C", "#1AF29A",
        "#1AF2DA", "#1AD2F2", "#1A86F2", "#1A3AF2", "#7A1AF2", "#C21AF2", "#F21AE6", "#F21A8A", "#FFFFFF",
    };

    static Dictionary<LightTheme, string[]> ThemeColors => LightingService.ThemeColors;

    static readonly (KbEffect effect, string name)[] KbEffects =
    {
        (KbEffect.ColorCycle, "Color Cycle"), (KbEffect.Starlight, "Starlight"), (KbEffect.Breathing, "Breathing"),
        (KbEffect.Ghosting, "Ghosting"), (KbEffect.Ripple, "Ripple"), (KbEffect.Wave, "Wave"), (KbEffect.OmenX, "OMEN X"),
        (KbEffect.Raindrop, "Raindrop"), (KbEffect.Confetti, "Confetti"), (KbEffect.Sun, "Sun"), (KbEffect.Swipe, "Swipe"),
        (KbEffect.Reactive, "Reactive (custom)"),
    };

    bool IsReactive => IsKeyboard && L.KeyboardEffect == KbEffect.Reactive;

    static readonly (LbEffect effect, string name)[] LbEffects =
    {
        (LbEffect.ColorCycle, "Color Cycle"), (LbEffect.Starlight, "Starlight"), (LbEffect.Breathing, "Breathing"),
        (LbEffect.Wave, "Wave"), (LbEffect.Raindrop, "Raindrop"), (LbEffect.Confetti, "Confetti"), (LbEffect.Sun, "Sun"),
        (LbEffect.Swipe, "Swipe"),
    };

    readonly LightingService _svc = App.Lighting;
    readonly Action _changedHandler;
    LightingSettings L => _svc.L;
    bool _loading;
    bool IsKeyboard => DevKeyboard.IsChecked == true;
    Color _brush = LightingService.ParseOne("#EA002A");
    int _selectedSlot;
    int _selectedZone;

    public void Dispose() => _svc.LightingChanged -= _changedHandler;

    public LightingView()
    {
        InitializeComponent();
        BuildSwatches();

        TabLighting.Checked += (_, _) => { LightingPanel.Visibility = Visibility.Visible; SchedulePanel.Visibility = Visibility.Collapsed; };
        TabSchedule.Checked += (_, _) => { LightingPanel.Visibility = Visibility.Collapsed; SchedulePanel.Visibility = Visibility.Visible; };
        // A preset or the schedule replaced the lighting: show it.
        _changedHandler = () => Dispatcher.BeginInvoke(Refresh);
        _svc.LightingChanged += _changedHandler;

        DevKeyboard.Checked += (_, _) => Refresh();
        DevLightBar.Checked += (_, _) => Refresh();
        LinkToggle.IsChecked = L.LightBarFollowsKeyboard;
        LinkToggle.Click += (_, _) =>
        {
            L.LightBarFollowsKeyboard = LinkToggle.IsChecked == true;
            Commit(lightBar: true);
            Refresh();
        };

        ModeStatic.Checked += (_, _) => SetMode(LightMode.Static);
        ModeAnimation.Checked += (_, _) => SetMode(LightMode.Animation);
        ModeOff.Checked += (_, _) => SetMode(LightMode.Off);

        EffectBox.SelectionChanged += (_, _) =>
        {
            if (_loading || EffectBox.SelectedIndex < 0) return;
            if (IsKeyboard) L.KeyboardEffect = KbEffects[EffectBox.SelectedIndex].effect;
            else L.LightBarEffect = LbEffects[EffectBox.SelectedIndex].effect;
            _selectedSlot = 0;
            Commit();
            Refresh();
        };

        SchemeThemes.Checked += (_, _) => { if (!_loading) { Current().Custom = false; Commit(); Refresh(); } };
        SchemeCustom.Checked += (_, _) => { if (!_loading) { Current().Custom = true; Commit(); Refresh(); } };

        SpeedSlider.ValueChanged += (_, _) =>
        {
            UpdateSpeedLabels();
            if (_loading) return;
            Current().Speed = (int)SpeedSlider.Value;
            if (IsReactive) SpeedTitle.Text = $"Fade back  ({LightingService.ReactiveFadeMs[(int)SpeedSlider.Value]} ms)";
            Commit();
        };
        DirLeft.Checked += (_, _) => { if (!_loading) { Current().Right = false; Commit(); } };
        DirRight.Checked += (_, _) => { if (!_loading) { Current().Right = true; Commit(); } };

        BrightnessSlider.ValueChanged += (_, _) =>
        {
            BrightnessLabel.Text = $"Brightness  {BrightnessSlider.Value:0}%";
            if (_loading) return;
            L.LightBarBrightness = (int)BrightnessSlider.Value;
            Commit(lightBar: true);
        };

        ReactivePaint.IsChecked = L.ReactiveBaseIsPaint;
        ReactivePaint.Click += (_, _) =>
        {
            L.ReactiveBaseIsPaint = ReactivePaint.IsChecked == true;
            Commit();
            Refresh();
        };

        PaletteBasic.Checked +=(_, _) => { Swatches.Visibility = Visibility.Visible; AdvancedPicker.Visibility = Visibility.Collapsed; };
        PaletteAdvanced.Checked += (_, _) => { Swatches.Visibility = Visibility.Collapsed; AdvancedPicker.Visibility = Visibility.Visible; SyncPicker(_brush); };
        HexBox.TextChanged += (_, _) =>
        {
            if (TryParse(HexBox.Text, out var c)) { HexPreview.Background = new SolidColorBrush(c); SyncSliders(c); }
        };
        foreach (var s in new[] { RSlider, GSlider, BSlider })
            s.ValueChanged += (_, _) =>
            {
                if (_syncingPicker) return;
                var c = Color.FromRgb((byte)RSlider.Value, (byte)GSlider.Value, (byte)BSlider.Value);
                _syncingPicker = true;
                HexBox.Text = $"#{c.R:X2}{c.G:X2}{c.B:X2}";
                _syncingPicker = false;
                HexPreview.Background = new SolidColorBrush(c);
            };
        UseHex.Click += (_, _) => { if (TryParse(HexBox.Text, out var c)) PickColor(c); };

        FillAll.Click += (_, _) =>
        {
            for (int i = 0; i < L.KeyColors.Length; i++) L.KeyColors[i] = Hex(_brush);
            Commit();
            Preview.Refresh();
        };

        Preview.KeyColor = PreviewColor;
        Preview.KeyPainted += PaintKey;
        Preview.PaintFinished += () => Commit();
        Preview.ZoneClicked += z => { _selectedZone = z; Preview.SelectedZone = z; Preview.Refresh(); };

        ResetButton.Click += (_, _) => ResetToDefault();

        Refresh();
        Task.Run(() => _svc.KeyboardAvailable).ContinueWith(t => Dispatcher.Invoke(() =>
        {
            if (!t.Result) StatusText.Text = "Keyboard lighting interface not found (USB 0d62:54bf). Light bar still works.";
        }));
    }

    bool _syncingPicker;

    EffectConfig Current() => IsKeyboard ? L.For(L.KeyboardEffect) : L.For(L.LightBarEffect);
    LightMode CurrentMode => IsKeyboard ? L.KeyboardMode : L.LightBarMode;

    void SetMode(LightMode mode)
    {
        if (_loading) return;
        if (IsKeyboard) L.KeyboardMode = mode; else L.LightBarMode = mode;
        Commit();
        Refresh();
    }

    /// <summary>Saves settings and sends the change to the device(s) it affects.</summary>
    void Commit(bool lightBar = false)
    {
        _svc.Save();
        if (IsKeyboard && !lightBar) _ = _svc.ApplyKeyboardAsync();
        else _ = _svc.ApplyLightBarAsync();
        Preview.Refresh();
    }

    void Refresh()
    {
        _loading = true;
        LinkToggle.IsChecked = L.LightBarFollowsKeyboard;
        bool kb = IsKeyboard;
        var mode = CurrentMode;
        bool following = !kb && L.LightBarFollowsKeyboard;

        ModeStatic.IsChecked = mode == LightMode.Static;
        ModeAnimation.IsChecked = mode == LightMode.Animation;
        ModeOff.IsChecked = mode == LightMode.Off;
        foreach (var m in new ToggleButton[] { ModeStatic, ModeAnimation, ModeOff }) m.IsEnabled = !following;

        EffectBox.Items.Clear();
        if (kb) foreach (var e in KbEffects) EffectBox.Items.Add(e.name);
        else foreach (var e in LbEffects) EffectBox.Items.Add(e.name);
        EffectBox.SelectedIndex = kb
            ? Array.FindIndex(KbEffects, e => e.effect == L.KeyboardEffect)
            : Array.FindIndex(LbEffects, e => e.effect == L.LightBarEffect);
        FnHint.Visibility = kb ? Visibility.Visible : Visibility.Collapsed;

        var cfg = Current();
        SchemeThemes.IsChecked = !cfg.Custom;
        SchemeCustom.IsChecked = cfg.Custom;
        SpeedSlider.Value = cfg.Speed;
        DirLeft.IsChecked = !cfg.Right;
        DirRight.IsChecked = cfg.Right;
        BrightnessSlider.Value = L.LightBarBrightness;
        BrightnessLabel.Text = $"Brightness  {L.LightBarBrightness}%";
        UpdateSpeedLabels();

        bool anim = mode == LightMode.Animation && !following;
        bool stat = mode == LightMode.Static && !following;
        AnimationPanel.Visibility = anim ? Visibility.Visible : Visibility.Collapsed;
        StaticPanel.Visibility = stat || following ? Visibility.Visible : Visibility.Collapsed;
        PalettePanel.Visibility = (stat || (anim && cfg.Custom)) ? Visibility.Visible : Visibility.Collapsed;
        SpeedPanel.Visibility = anim ? Visibility.Visible : Visibility.Collapsed;
        bool directional = kb ? L.KeyboardEffect is KbEffect.Wave or KbEffect.Swipe
                              : L.LightBarEffect is LbEffect.Wave or LbEffect.Swipe;
        DirectionPanel.Visibility = anim && directional ? Visibility.Visible : Visibility.Collapsed;
        BrightnessPanel.Visibility = !kb && mode != LightMode.Off ? Visibility.Visible : Visibility.Collapsed;
        KbBrightnessNote.Visibility = kb ? Visibility.Visible : Visibility.Collapsed;

        StaticHint.Text = following ? "The light bar is following the keyboard (link is on). Turn off the link to set it separately."
                        : kb ? "Pick a colour, then click or drag over keys to paint them, or fill the whole keyboard."
                             : "Click a light bar zone in the preview, then pick its colour.";
        StaticButtons.Visibility = kb && stat ? Visibility.Visible : Visibility.Collapsed;

        // Reactive: always custom, exactly two colours (base, press); the speed slider sets the fade time.
        bool reactive = IsReactive && anim;
        if (reactive) cfg.Custom = true;
        SchemeThemes.Visibility = SchemeCustom.Visibility = reactive ? Visibility.Collapsed : Visibility.Visible;
        ReactivePaint.Visibility = ReactiveNote.Visibility = reactive ? Visibility.Visible : Visibility.Collapsed;
        ReactivePaint.IsChecked = L.ReactiveBaseIsPaint;
        SpeedTitle.Text = reactive ? $"Fade back  ({LightingService.ReactiveFadeMs[Math.Clamp(cfg.Speed, 0, 2)]} ms)" : "Speed";
        FnHint.Text = reactive ? "Fn+1 / Fn+2 switch to the\nkeyboard's built-in effects" : "Fn+1: Previous Effect\nFn+2: Next Effect";
        PalettePanel.Visibility = (stat || (anim && cfg.Custom)) ? Visibility.Visible : Visibility.Collapsed;

        BuildThemeRow(cfg);
        BuildSlotRow(cfg);

        Preview.PaintEnabled = kb && stat;
        Preview.ZonesClickable = !kb && stat;
        Preview.SelectedZone = _selectedZone;
        Preview.LightBarDimmed = kb;
        Preview.ZoneColors = LightBarPreviewColors();
        Preview.Refresh();
        _loading = false;
    }

    void UpdateSpeedLabels()
    {
        int s = (int)SpeedSlider.Value;
        SpeedSlow.Foreground = s == 0 ? Brushes.White : Brushes.Gray;
        SpeedMedium.Foreground = s == 1 ? Brushes.White : Brushes.Gray;
        SpeedFast.Foreground = s == 2 ? Brushes.White : Brushes.Gray;
        SpeedSlow.FontWeight = s == 0 ? FontWeights.Bold : FontWeights.Normal;
        SpeedMedium.FontWeight = s == 1 ? FontWeights.Bold : FontWeights.Normal;
        SpeedFast.FontWeight = s == 2 ? FontWeights.Bold : FontWeights.Normal;
    }

    // ---------- themes and custom colour slots ----------

    void BuildThemeRow(EffectConfig cfg)
    {
        ThemeRow.Children.Clear();
        ThemeRow.Visibility = cfg.Custom ? Visibility.Collapsed : Visibility.Visible;
        foreach (var theme in new[] { LightTheme.Volcano, LightTheme.Jungle, LightTheme.Ocean, LightTheme.Galaxy })
        {
            var stops = new GradientStopCollection();
            var cols = ThemeColors[theme];
            for (int i = 0; i < cols.Length; i++) stops.Add(new GradientStop(LightingService.ParseOne(cols[i]), i / 3.0));
            bool selected = cfg.Theme == theme;
            var tile = new Border
            {
                Width = 110, Height = 42, Margin = new Thickness(0, 0, 10, 0), CornerRadius = new CornerRadius(2),
                Background = new LinearGradientBrush(stops, 0),
                BorderBrush = selected ? Brushes.White : Brushes.Transparent, BorderThickness = new Thickness(2.5),
                Cursor = Cursors.Hand,
                Child = new TextBlock
                {
                    Text = theme.ToString().ToUpperInvariant(), FontSize = 13, FontWeight = FontWeights.Bold,
                    Foreground = Brushes.White, HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center,
                },
            };
            tile.MouseLeftButtonUp += (_, _) => { cfg.Theme = theme; Commit(); Refresh(); };
            ThemeRow.Children.Add(tile);
        }
    }

    void BuildSlotRow(EffectConfig cfg)
    {
        SlotRow.Children.Clear();
        SlotRow.Visibility = cfg.Custom ? Visibility.Visible : Visibility.Collapsed;
        if (!cfg.Custom) return;
        bool reactive = IsReactive;
        if (cfg.Colors.Count == 0) cfg.Colors.Add("#EA002A");
        if (reactive) while (cfg.Colors.Count < 2) cfg.Colors.Add("#EA0029");
        _selectedSlot = Math.Min(_selectedSlot, cfg.Colors.Count - 1);

        for (int i = 0; i < cfg.Colors.Count; i++)
        {
            int slot = i;
            bool sel = slot == _selectedSlot;
            var panel = new StackPanel { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center };
            string label = reactive ? (slot == 0 ? "BASE" : "PRESS") : (slot + 1).ToString();
            panel.Children.Add(new TextBlock { Text = label, FontSize = reactive ? 14 : 18, FontWeight = reactive ? FontWeights.SemiBold : FontWeights.Normal,
                Foreground = sel ? Brushes.Black : Brushes.White, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(0, 0, 10, 0) });
            panel.Children.Add(new Border { Width = 22, Height = 22, Background = new SolidColorBrush(LightingService.ParseOne(cfg.Colors[slot])),
                BorderBrush = Brushes.Gray, BorderThickness = new Thickness(1) });
            var box = new Border
            {
                Width = 92, Height = 44, Margin = new Thickness(0, 0, 2, 0), Cursor = Cursors.Hand,
                Background = sel ? Brushes.WhiteSmoke : new SolidColorBrush(Color.FromRgb(0x1C, 0x1C, 0x1C)),
                BorderBrush = new SolidColorBrush(Color.FromRgb(0x55, 0x55, 0x55)), BorderThickness = new Thickness(1),
                Child = panel,
                ToolTip = reactive ? "Click, then pick a colour below." : cfg.Colors.Count > 1 ? "Click to select. Right-click to remove." : "Click to select.",
            };
            if (reactive) box.Width = 120;
            box.MouseLeftButtonUp += (_, _) => { _selectedSlot = slot; _brush = LightingService.ParseOne(cfg.Colors[slot]); Refresh(); };
            box.MouseRightButtonUp += (_, _) =>
            {
                if (cfg.Colors.Count <= 1 || reactive) return;
                cfg.Colors.RemoveAt(slot);
                _selectedSlot = 0;
                Commit();
                Refresh();
            };
            SlotRow.Children.Add(box);
        }
        if (cfg.Colors.Count < 4 && !reactive)
        {
            var add = new Border
            {
                Width = 92, Height = 44, Cursor = Cursors.Hand, Background = new SolidColorBrush(Color.FromRgb(0x1C, 0x1C, 0x1C)),
                BorderBrush = new SolidColorBrush(Color.FromRgb(0x55, 0x55, 0x55)), BorderThickness = new Thickness(1),
                Child = new TextBlock { Text = "+", FontSize = 26, Foreground = Brushes.White, HorizontalAlignment = HorizontalAlignment.Center,
                    VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(0, -4, 0, 0) },
                ToolTip = "Add a colour (up to 4)",
            };
            add.MouseLeftButtonUp += (_, _) =>
            {
                cfg.Colors.Add(Hex(_brush));
                _selectedSlot = cfg.Colors.Count - 1;
                Commit();
                Refresh();
            };
            SlotRow.Children.Add(add);
        }
    }

    // ---------- palette ----------

    void BuildSwatches()
    {
        foreach (var hex in Palette)
        {
            var c = LightingService.ParseOne(hex);
            var sw = new Border
            {
                Width = 46, Height = 46, Margin = new Thickness(0, 0, 5, 5), Background = new SolidColorBrush(c),
                Cursor = Cursors.Hand, BorderBrush = Brushes.Transparent, BorderThickness = new Thickness(2),
            };
            sw.MouseLeftButtonUp += (_, _) => PickColor(c);
            Swatches.Children.Add(sw);
        }
    }

    /// <summary>A colour was chosen in the palette: what it does depends on the device and mode.</summary>
    void PickColor(Color c)
    {
        _brush = c;
        foreach (Border sw in Swatches.Children)
            sw.BorderBrush = sw.Background is SolidColorBrush b && b.Color == c ? Brushes.White : Brushes.Transparent;

        if (CurrentMode == LightMode.Animation)
        {
            var cfg = Current();
            if (!cfg.Custom) return;
            if (cfg.Colors.Count == 0) cfg.Colors.Add(Hex(c));
            else cfg.Colors[Math.Min(_selectedSlot, cfg.Colors.Count - 1)] = Hex(c);
            Commit();
            Refresh();
        }
        else if (CurrentMode == LightMode.Static && !IsKeyboard)
        {
            L.LightBarZones[_selectedZone] = Hex(c);
            _selectedZone = (_selectedZone + 1) % 4; // next zone, so four clicks colour the whole bar
            Commit();
            Refresh();
        }
        // Keyboard static: the colour becomes the paint brush (and FILL ALL KEYS uses it).
    }

    void PaintKey(string keyName)
    {
        var key = KeyLayout.Keys.FirstOrDefault(k => k.Name == keyName);
        if (key == null) return;
        string hex = Hex(_brush);
        bool changed = false;
        foreach (int led in key.Leds)
            if (L.KeyColors[led] != hex) { L.KeyColors[led] = hex; changed = true; }
        if (changed) Preview.Refresh();
    }

    Color? PreviewColor(string keyName)
    {
        if (L.KeyboardMode == LightMode.Off) return null;
        bool reactiveBase = L.KeyboardMode == LightMode.Animation && L.KeyboardEffect == KbEffect.Reactive;
        if (reactiveBase && !L.ReactiveBaseIsPaint)
            return LightingService.ParseOne(L.For(KbEffect.Reactive).Colors.FirstOrDefault() ?? "#1AF23C");
        if (L.KeyboardMode == LightMode.Static || reactiveBase)
        {
            var key = KeyLayout.Keys.FirstOrDefault(k => k.Name == keyName);
            return key is { Leds.Length: > 0 } ? LightingService.ParseOne(L.KeyColors[key.Leds[0]]) : null;
        }
        // Animation: tint the keys with the effect's colours, spread left to right.
        var cfg = L.For(L.KeyboardEffect);
        var cols = cfg.Custom ? cfg.Colors : ThemeColors[cfg.Theme].ToList();
        if (cols.Count == 0) return null;
        var k = KeyLayout.Keys.First(x => x.Name == keyName);
        int idx = (int)Math.Clamp(k.Bounds.X / 830.0 * cols.Count, 0, cols.Count - 1);
        return LightingService.ParseOne(cols[idx]);
    }

    Color[] LightBarPreviewColors()
    {
        if (L.LightBarFollowsKeyboard && L.KeyboardMode == LightMode.Animation)
        {
            var cfg = L.For(L.KeyboardEffect);
            var cols = cfg.Custom ? cfg.Colors : ThemeColors[cfg.Theme].ToList();
            return Enumerable.Range(0, 4).Select(i => LightingService.ParseOne(cols[i % cols.Count])).ToArray();
        }
        return L.LightBarMode switch
        {
            LightMode.Off => new Color[4],
            LightMode.Static => L.LightBarZones.Select(LightingService.ParseOne).ToArray(),
            _ => Enumerable.Range(0, 4).Select(i =>
            {
                var c = L.For(L.LightBarEffect);
                var cols = c.Custom ? c.Colors : ThemeColors[c.Theme].ToList();
                return LightingService.ParseOne(cols[i % cols.Count]);
            }).ToArray(),
        };
    }

    void ResetToDefault()
    {
        if (IsKeyboard)
        {
            L.KeyboardMode = LightMode.Animation;
            L.KeyboardEffect = KbEffect.Ghosting;
            L.KeyboardEffects.Clear();
            L.KeyColors = Enumerable.Repeat("#EA002A", KeyboardLighting.LedCount).ToArray();
        }
        else
        {
            L.LightBarMode = LightMode.Static;
            L.LightBarEffect = LbEffect.ColorCycle;
            L.LightBarEffects.Clear();
            L.LightBarZones = Enumerable.Repeat("#EA002A", 4).ToArray();
            L.LightBarBrightness = 100;
        }
        _selectedSlot = 0;
        Commit();
        Refresh();
    }

    // ---------- helpers ----------

    void SyncPicker(Color c)
    {
        _syncingPicker = true;
        HexBox.Text = Hex(c);
        SyncSliders(c);
        _syncingPicker = false;
    }

    void SyncSliders(Color c)
    {
        bool was = _syncingPicker;
        _syncingPicker = true;
        RSlider.Value = c.R; GSlider.Value = c.G; BSlider.Value = c.B;
        _syncingPicker = was;
    }

    static bool TryParse(string text, out Color c)
    {
        c = default;
        string t = text.Trim();
        if (!t.StartsWith('#')) t = "#" + t;
        if (t.Length != 7) return false;
        try { c = (Color)ColorConverter.ConvertFromString(t); return true; }
        catch { return false; }
    }

    static string Hex(Color c) => $"#{c.R:X2}{c.G:X2}{c.B:X2}";
}
