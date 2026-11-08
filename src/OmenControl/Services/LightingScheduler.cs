namespace OmenControl.Services;

/// <summary>
/// Switches lighting presets by time of day or by the Windows Night Light state. Only a change of the preset that
/// should be active triggers a fade, so edits made by hand stay until the next scheduled change.
/// </summary>
public sealed class LightingScheduler : IDisposable
{
    static readonly TimeSpan Interval = TimeSpan.FromSeconds(2);

    readonly AppSettings _settings;
    readonly LightingService _lighting;
    readonly Timer _timer;
    string? _activeId;
    int _busy;

    public LightingScheduler(AppSettings settings, LightingService lighting)
    {
        _settings = settings;
        _lighting = lighting;
        _timer = new Timer(_ => Tick(), null, Timeout.InfiniteTimeSpan, Interval);
    }

    LightingSchedule S => _settings.Schedule;

    public void Start() => _timer.Change(TimeSpan.Zero, Interval);

    /// <summary>Call after the schedule was edited: the right preset is worked out and applied again.</summary>
    public void Reevaluate()
    {
        _activeId = null;
        Task.Run(Tick);
    }

    public Task ApplyPresetAsync(LightingPreset preset) => _lighting.TransitionToAsync(preset.Lighting, S.FadeSeconds);

    /// <summary>The preset that should be on now, or null when the schedule has nothing to say.</summary>
    public LightingPreset? CurrentPreset(DateTime now) => S.Mode switch
    {
        ScheduleMode.Time => S.Find(EntryAt(S.Entries, TimeOnly.FromDateTime(now))?.PresetId),
        ScheduleMode.NightLight => NightLight.IsOn() switch
        {
            true => S.Find(S.NightLightOnPresetId),
            false => S.Find(S.NightLightOffPresetId),
            null => null,
        },
        _ => null,
    };

    /// <summary>The latest entry at or before the time; before the first entry, last night's final entry still runs.</summary>
    public static ScheduleEntry? EntryAt(IEnumerable<ScheduleEntry> entries, TimeOnly now)
    {
        var parsed = entries
            .Select(e => (entry: e, ok: TimeOnly.TryParse(e.Time, out var t), time: t))
            .Where(x => x.ok && x.entry.PresetId != null)
            .OrderBy(x => x.time)
            .ToList();
        if (parsed.Count == 0) return null;
        var earlier = parsed.Where(x => x.time <= now).ToList();
        return (earlier.Count > 0 ? earlier[^1] : parsed[^1]).entry;
    }

    void Tick()
    {
        if (Interlocked.Exchange(ref _busy, 1) == 1) return;
        try
        {
            var preset = CurrentPreset(DateTime.Now);
            if (preset == null || preset.Id == _activeId) return;
            _activeId = preset.Id;
            Log.Write($"Lighting schedule: switching to \"{preset.Name}\"");
            ApplyPresetAsync(preset).Wait();
        }
        catch (Exception ex)
        {
            Log.WriteOnce("schedule", $"Lighting schedule failed: {ex.Message}");
        }
        finally
        {
            Interlocked.Exchange(ref _busy, 0);
        }
    }

    public void Dispose() => _timer.Dispose();
}
