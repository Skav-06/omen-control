using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Threading;
using OmenControl.Services;

namespace OmenControl.Views;

public partial class LightingScheduleView : UserControl
{
    readonly LightingService _lighting = App.Lighting;
    readonly LightingScheduler _scheduler = App.Scheduler;
    readonly AppSettings _settings = App.Hardware.Settings;
    readonly DispatcherTimer _statusTimer = new() { Interval = TimeSpan.FromSeconds(2) };
    bool _loading;

    LightingSchedule S => _settings.Schedule;

    public LightingScheduleView()
    {
        InitializeComponent();

        ModeOff.Checked += (_, _) => SetMode(ScheduleMode.Off);
        ModeTime.Checked += (_, _) => SetMode(ScheduleMode.Time);
        ModeNight.Checked += (_, _) => SetMode(ScheduleMode.NightLight);

        SavePreset.Click += (_, _) => SaveCurrent();
        AddTime.Click += (_, _) =>
        {
            S.Entries.Add(new ScheduleEntry { Time = "08:00", PresetId = S.Presets.FirstOrDefault()?.Id });
            Changed();
            Refresh();
        };
        NightOn.SelectionChanged += (_, _) => PickNight(NightOn, id => S.NightLightOnPresetId = id);
        NightOff.SelectionChanged += (_, _) => PickNight(NightOff, id => S.NightLightOffPresetId = id);

        FadeSlider.ValueChanged += (_, _) =>
        {
            FadeLabel.Text = $"Transition length: {FadeSlider.Value:0} seconds";
            if (_loading) return;
            S.FadeSeconds = (int)FadeSlider.Value;
            _settings.Save();
        };

        _statusTimer.Tick += (_, _) => UpdateStatus();
        IsVisibleChanged += (_, _) =>
        {
            if (IsVisible) { Refresh(); _statusTimer.Start(); }
            else _statusTimer.Stop();
        };
        Refresh();
    }

    void SetMode(ScheduleMode mode)
    {
        if (_loading) return;
        S.Mode = mode;
        Changed();
        Refresh();
    }

    /// <summary>Saves, and lets the scheduler apply whatever should now be active.</summary>
    void Changed()
    {
        _settings.Save();
        _scheduler.Reevaluate();
    }

    void PickNight(ComboBox box, Action<string?> set)
    {
        if (_loading) return;
        set(PresetAt(box.SelectedIndex));
        Changed();
        UpdateStatus();
    }

    string? PresetAt(int index) => index >= 0 && index < S.Presets.Count ? S.Presets[index].Id : null;

    void SaveCurrent()
    {
        string name = PresetName.Text.Trim();
        if (name.Length == 0) name = $"Preset {S.Presets.Count + 1}";
        S.Presets.Add(new LightingPreset { Name = name, Lighting = LightingSchedule.Clone(_lighting.L) });
        PresetName.Text = "";
        _settings.Save();
        Refresh();
    }

    void Refresh()
    {
        _loading = true;
        ModeOff.IsChecked = S.Mode == ScheduleMode.Off;
        ModeTime.IsChecked = S.Mode == ScheduleMode.Time;
        ModeNight.IsChecked = S.Mode == ScheduleMode.NightLight;
        TimePanel.Visibility = S.Mode == ScheduleMode.Time ? Visibility.Visible : Visibility.Collapsed;
        NightPanel.Visibility = S.Mode == ScheduleMode.NightLight ? Visibility.Visible : Visibility.Collapsed;
        PickMode.Visibility = S.Mode == ScheduleMode.Off ? Visibility.Visible : Visibility.Collapsed;
        FadeSlider.Value = Math.Clamp(S.FadeSeconds, 1, 10);
        FadeLabel.Text = $"Transition length: {FadeSlider.Value:0} seconds";

        BuildPresetRows();
        BuildTimeRows();
        FillPresetBox(NightOn, S.NightLightOnPresetId);
        FillPresetBox(NightOff, S.NightLightOffPresetId);
        _loading = false;
        UpdateStatus();
    }

    void FillPresetBox(ComboBox box, string? selectedId)
    {
        box.Items.Clear();
        foreach (var p in S.Presets) box.Items.Add(p.Name);
        box.SelectedIndex = S.Presets.FindIndex(p => p.Id == selectedId);
    }

    void BuildPresetRows()
    {
        PresetRows.Children.Clear();
        NoPresets.Visibility = S.Presets.Count == 0 ? Visibility.Visible : Visibility.Collapsed;
        foreach (var preset in S.Presets.ToList())
        {
            var row = new Grid { Margin = new Thickness(0, 0, 0, 8) };
            row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            row.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            row.Children.Add(new TextBlock { Text = preset.Name, FontSize = 17, VerticalAlignment = VerticalAlignment.Center, TextTrimming = TextTrimming.CharacterEllipsis });

            var buttons = new StackPanel { Orientation = Orientation.Horizontal };
            Grid.SetColumn(buttons, 1);
            buttons.Children.Add(SmallButton("APPLY", "Fade to this preset now", () => _ = _scheduler.ApplyPresetAsync(preset)));
            buttons.Children.Add(SmallButton("UPDATE", "Replace this preset with the current lighting", () =>
            {
                preset.Lighting = LightingSchedule.Clone(_lighting.L);
                _settings.Save();
                StatusText.Text = $"\"{preset.Name}\" updated.";
            }));
            buttons.Children.Add(SmallButton("✕", "Delete this preset", () =>
            {
                S.Presets.Remove(preset);
                S.Entries.RemoveAll(e => e.PresetId == preset.Id);
                if (S.NightLightOnPresetId == preset.Id) S.NightLightOnPresetId = null;
                if (S.NightLightOffPresetId == preset.Id) S.NightLightOffPresetId = null;
                Changed();
                Refresh();
            }));
            row.Children.Add(buttons);
            PresetRows.Children.Add(row);
        }
    }

    void BuildTimeRows()
    {
        TimeRows.Children.Clear();
        foreach (var entry in S.Entries.OrderBy(e => TimeOnly.TryParse(e.Time, out var t) ? t : TimeOnly.MaxValue).ToList())
        {
            var row = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(0, 0, 0, 8) };

            var time = new TextBox { Text = entry.Time, Width = 90, Height = 36, Style = (Style)FindResource("DarkBox") };
            time.LostFocus += (_, _) =>
            {
                if (TimeOnly.TryParse(time.Text.Trim(), out var t))
                {
                    entry.Time = t.ToString("HH:mm");
                    Changed();
                    Refresh();
                }
                else time.Text = entry.Time; // not a valid time: put the old one back
            };
            row.Children.Add(time);

            var box = new ComboBox { Width = 240, Margin = new Thickness(12, 0, 8, 0) };
            FillPresetBox(box, entry.PresetId);
            box.SelectionChanged += (_, _) =>
            {
                if (_loading) return;
                entry.PresetId = PresetAt(box.SelectedIndex);
                Changed();
                UpdateStatus();
            };
            row.Children.Add(box);

            row.Children.Add(SmallButton("✕", "Remove this time", () =>
            {
                S.Entries.Remove(entry);
                Changed();
                Refresh();
            }));
            TimeRows.Children.Add(row);
        }
    }

    Button SmallButton(string text, string tip, Action click)
    {
        var b = new Button
        {
            ToolTip = tip, Margin = new Thickness(6, 0, 0, 0), Cursor = System.Windows.Input.Cursors.Hand, Focusable = false,
            Foreground = Brushes.White, Background = new SolidColorBrush(Color.FromRgb(0x2E, 0x2E, 0x2E)), BorderThickness = new Thickness(0),
            Padding = new Thickness(12, 7, 12, 7), FontSize = 13, FontWeight = FontWeights.SemiBold, Content = text,
        };
        b.Click += (_, _) => click();
        return b;
    }

    void UpdateStatus()
    {
        bool? night = NightLight.IsOn();
        NightState.Text = night switch
        {
            true => "Night Light is ON right now.",
            false => "Night Light is OFF right now.",
            null => "Couldn't read the Night Light state.",
        };

        var active = _scheduler.CurrentPreset(DateTime.Now);
        StatusText.Text = S.Mode switch
        {
            ScheduleMode.Off => "",
            _ when S.Presets.Count == 0 => "Save a preset first.",
            _ when active == null => "No preset chosen for right now.",
            _ => $"Active preset: {active.Name}",
        };
    }
}
