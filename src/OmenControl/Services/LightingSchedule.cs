using System.Text.Json;

namespace OmenControl.Services;

public enum ScheduleMode { Off, Time, NightLight }

/// <summary>A saved snapshot of all lighting settings (keyboard and light bar).</summary>
public sealed class LightingPreset
{
    public string Id { get; set; } = Guid.NewGuid().ToString("N");
    public string Name { get; set; } = "";
    public LightingSettings Lighting { get; set; } = new();
}

public sealed class ScheduleEntry
{
    /// <summary>24-hour "HH:mm".</summary>
    public string Time { get; set; } = "08:00";
    public string? PresetId { get; set; }
}

public sealed class LightingSchedule
{
    public ScheduleMode Mode { get; set; } = ScheduleMode.Off;
    public List<LightingPreset> Presets { get; set; } = new();
    public List<ScheduleEntry> Entries { get; set; } = new();
    public string? NightLightOnPresetId { get; set; }
    public string? NightLightOffPresetId { get; set; }
    /// <summary>Length of the fade between presets.</summary>
    public int FadeSeconds { get; set; } = 4;

    public LightingPreset? Find(string? id) => Presets.FirstOrDefault(p => p.Id == id);

    public static LightingSettings Clone(LightingSettings s) =>
        JsonSerializer.Deserialize<LightingSettings>(JsonSerializer.Serialize(s))!;
}
