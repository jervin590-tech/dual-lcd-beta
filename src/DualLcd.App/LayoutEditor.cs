using System.Collections.ObjectModel;
using System.ComponentModel;
using System.Runtime.CompilerServices;
using Avalonia.Media.Imaging;
using DualLcd.Core;
using DualLcd.Rendering;
using DualLcd.Session;

namespace DualLcd.App;

/// <summary>
/// The Layouts row and its inline editor. Every change is applied to the live preview at once and saved
/// silently a moment later; editing a built-in layout first makes the user's own copy of it.
/// </summary>
public sealed class LayoutEditor : INotifyPropertyChanged
{
    public static readonly string[] KindNames = ["Photo or GIF", "Stat cards", "Live graph", "Clock", "Mirror my screen", "Mirror Wallpaper Engine", "Empty"];
    public static readonly string[] ScaleNames = ["Fill", "Fit", "Stretch"];
    public static readonly string[] AccentColors = ["#3DDC97", "#E11D2E", "#F5A524", "#4C8DFF", "#B26BFF", "#E8EEF4"];

    private readonly ScreenDesk _desk;
    private readonly Action _changed;
    private readonly Func<ScreenChannel> _channel;
    private PresetItem? _selected;
    private ZoneItem? _zone;
    private LayoutPreset? _current;
    private bool _dirty;
    private bool _loading;
    private string _name = "";
    private string _status = "";

    public LayoutEditor(ScreenDesk desk, Func<ScreenChannel> channel, Action changed)
    {
        _desk = desk;
        _channel = channel;
        _changed = changed;
        RebuildList();
    }

    public event PropertyChangedEventHandler? PropertyChanged;

    public ObservableCollection<PresetItem> Presets { get; } = [];
    public ObservableCollection<ZoneItem> Zones { get; } = [];
    public IReadOnlyList<string> MetricNames { get; } = MetricText.Choices.Select(Friendly).ToArray();
    public IReadOnlyList<string> Kinds => KindNames;
    public IReadOnlyList<string> Scales => ScaleNames;
    public IReadOnlyList<string> Accents => AccentColors;
    public PresetLibrary Library => _desk.Presets;
    public LayoutPreset? Current => _current;
    public bool HasLayout => _current != null;
    public bool CanEditOwn => _current is { BuiltIn: false };
    public string Status { get => _status; private set => Set(ref _status, value); }
    public string NewName { get => _name; set => Set(ref _name, value); }

    public PresetItem? SelectedPreset
    {
        get => _selected;
        set
        {
            if (ReferenceEquals(_selected, value))
                return;
            Flush();
            _selected = value;
            Raise();
            _channel().LayoutPresetId = value?.Id;
            Load(value == null ? null : Library.Find(value.Id));
            _changed();
        }
    }

    public ZoneItem? SelectedZone { get => _zone; set => Set(ref _zone, value); }

    public double Dim { get => _current?.SafeFilters.Dim ?? 0; set => EditFilters(f => f with { Dim = value }); }
    public double Vignette { get => _current?.SafeFilters.Vignette ?? 0; set => EditFilters(f => f with { Vignette = value }); }
    public double TintAlpha { get => _current?.SafeFilters.TintAlpha ?? 0; set => EditFilters(f => f with { TintAlpha = value, Tint = f.Tint ?? _current?.Accent }); }
    public double TextOpacity { get => _current?.SafeFilters.TextOpacity ?? 1; set => EditFilters(f => f with { TextOpacity = value }); }

    public static string Friendly(MetricBinding metric) => metric switch
    {
        MetricBinding.CpuTemp => "CPU temperature",
        MetricBinding.GpuTemp => "GPU temperature",
        MetricBinding.GpuHotspot => "GPU hotspot",
        MetricBinding.RamUsed => "RAM used",
        MetricBinding.RamPercent => "RAM %",
        MetricBinding.ClockDate => "Time and date",
        MetricBinding.CustomLabel => "My own text",
        _ => MetricText.Label(metric) is { Length: > 0 } label ? char.ToUpperInvariant(label[0]) + label[1..] : metric.ToString(),
    };

    /// <summary>Picks the item for the screen's saved layout, without marking anything changed.</summary>
    public void SyncFromChannel()
    {
        var id = _channel().LayoutPresetId;
        _selected = Presets.FirstOrDefault(p => string.Equals(p.Id, id, StringComparison.OrdinalIgnoreCase));
        Raise(nameof(SelectedPreset));
        Load(_selected == null ? null : Library.Find(_selected.Id));
    }

    public void UseClassic()
    {
        Flush();
        _selected = null;
        Raise(nameof(SelectedPreset));
        _channel().LayoutPresetId = null;
        Load(null);
        _changed();
    }

    /// <summary>Runs on the UI timer: saves pending edits quietly.</summary>
    public void Tick()
    {
        if (_dirty)
            Flush();
    }

    public void Flush()
    {
        if (!_dirty || _current == null)
            return;
        _dirty = false;
        try
        {
            bool wasBuiltIn = _current.BuiltIn;
            var saved = Library.Save(wasBuiltIn ? _current with { Name = _current.Name + " (custom)" } : _current);
            _current = saved;
            if (wasBuiltIn)
                Select(saved.Id, $"Saved your changes as “{saved.Name}”.");
            else
                Status = "Saved ✓";
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            Status = "Couldn't save the layout: " + ex.Message;
        }
    }

    public void Save()
    {
        if (_current == null)
            return;
        _dirty = true;
        Flush();
    }

    public void SaveAs()
    {
        if (_current == null)
            return;
        _dirty = false;
        var saved = Library.SaveAs(_current, string.IsNullOrWhiteSpace(NewName) ? _current.Name + " copy" : NewName);
        Select(saved.Id, $"Saved as “{saved.Name}”.");
    }

    public void Rename()
    {
        if (_current is not { BuiltIn: false } || string.IsNullOrWhiteSpace(NewName))
        {
            Status = "Type a new name first. Built-in layouts keep their names.";
            return;
        }
        Flush();
        var renamed = Library.Rename(_current.Id, NewName);
        if (renamed != null)
            Select(renamed.Id, $"Renamed to “{renamed.Name}”.");
    }

    public void Duplicate()
    {
        if (_current == null)
            return;
        Flush();
        var copy = Library.Duplicate(_current.Id);
        if (copy != null)
            Select(copy.Id, $"Made “{copy.Name}”.");
    }

    public void Delete()
    {
        if (_current is not { BuiltIn: false })
        {
            Status = "Built-in layouts can't be deleted.";
            return;
        }
        var name = _current.Name;
        _dirty = false;
        Library.Delete(_current.Id);
        RebuildList();
        SelectedPreset = Presets.FirstOrDefault();
        Status = $"Deleted “{name}”.";
    }

    public void Import(string json)
    {
        var imported = Library.Import(json, out var error);
        if (imported == null)
        {
            Status = error ?? "That file is not a Dual LCD layout.";
            return;
        }
        Select(imported.Id, $"Added “{imported.Name}”.");
    }

    public string? ExportJson()
    {
        Flush();
        return _current == null ? null : Library.Export(_current.Id);
    }

    public string ExportName => (_current?.Name ?? "layout").Replace(' ', '-') + ".duallcd-layout.json";

    public void NoteExported(string? path) => Status = path == null ? "Layout exported." : $"Exported to {Path.GetFileName(path)}.";

    public void SetAccent(string color)
    {
        if (_current == null || !LayoutPresetJson.IsColor(color))
            return;
        Edit(_current with { Accent = color });
    }

    public void SetZoneMedia(ZoneItem zone, string? path)
    {
        zone.Spec = zone.Spec with { MediaPath = path, Kind = ZoneKind.Media };
        zone.RaiseAll();
        CommitZones();
    }

    public void AddSlot(ZoneItem zone)
    {
        var slots = (zone.Spec.Slots ?? []).ToList();
        if (slots.Count >= LayoutPreset.MaxSlots)
            return;
        slots.Add(new SlotSpec(MetricBinding.CpuTemp));
        zone.Spec = zone.Spec with { Slots = slots };
        zone.Reload();
        CommitZones();
    }

    public void RemoveSlot(SlotItem slot)
    {
        var zone = slot.Zone;
        var slots = (zone.Spec.Slots ?? []).ToList();
        if (slot.Index < 0 || slot.Index >= slots.Count)
            return;
        slots.RemoveAt(slot.Index);
        zone.Spec = zone.Spec with { Slots = slots };
        zone.Reload();
        CommitZones();
    }

    internal void CommitZones()
    {
        if (_loading || _current == null)
            return;
        Edit(_current with { Zones = Zones.Select(z => z.Spec).ToArray() });
    }

    private void EditFilters(Func<FilterSpec, FilterSpec> change)
    {
        if (_current == null || _loading)
            return;
        Edit(_current with { Filters = change(_current.SafeFilters) });
    }

    /// <summary>Applies an edit; the live preview and the file follow on the next UI tick (400 ms). A built-in becomes the user's copy at once.</summary>
    private void Edit(LayoutPreset next)
    {
        _current = LayoutPresetJson.Normalize(next);
        _dirty = true;
        if (_current.BuiltIn)
            Flush();
        RaiseFilters();
    }

    private void Select(string id, string status)
    {
        RebuildList();
        _selected = Presets.FirstOrDefault(p => p.Id == id);
        Raise(nameof(SelectedPreset));
        _channel().LayoutPresetId = id;
        Load(Library.Find(id));
        _changed();
        Status = status;
    }

    private void Load(LayoutPreset? preset)
    {
        _loading = true;
        try
        {
            _current = preset;
            Zones.Clear();
            if (preset != null)
                foreach (var zone in preset.SafeZones)
                    Zones.Add(new ZoneItem(this, zone));
            SelectedZone = Zones.FirstOrDefault(z => z.Spec.Kind != ZoneKind.Media) ?? Zones.FirstOrDefault();
            NewName = preset?.Name ?? "";
            Raise(nameof(HasLayout));
            Raise(nameof(CanEditOwn));
            RaiseFilters();
        }
        finally
        {
            _loading = false;
        }
    }

    public void RebuildList()
    {
        var thumbs = Presets.Where(p => p.Thumbnail != null).ToDictionary(p => p.Id + "|" + p.Fingerprint, p => p.Thumbnail);
        Presets.Clear();
        foreach (var preset in Library.All)
        {
            int fp = preset.Fingerprint();
            thumbs.TryGetValue(preset.Id + "|" + fp, out var thumb);
            Presets.Add(new PresetItem(preset.Id, preset.Name, preset.BuiltIn, fp, thumb ?? Thumbnail(preset)));
        }
    }

    private Bitmap? Thumbnail(LayoutPreset preset)
    {
        try
        {
            using var compositor = new PresetCompositor();
            var sample = SimulatedTelemetry.Sample(DateTimeOffset.Now, true, _desk.CpuLabel, _desk.GpuLabel);
            using var frame = compositor.Render(preset, new SizePx(384, 88), sample, DateTimeOffset.Now);
            using var png = frame.Encode(SkiaSharp.SKEncodedImageFormat.Png, 90);
            return png == null ? null : new Bitmap(new MemoryStream(png.ToArray()));
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            return null;
        }
    }

    private void RaiseFilters()
    {
        Raise(nameof(Dim));
        Raise(nameof(Vignette));
        Raise(nameof(TintAlpha));
        Raise(nameof(TextOpacity));
        Raise(nameof(Current));
    }

    private void Set<T>(ref T field, T value, [CallerMemberName] string? name = null)
    {
        if (EqualityComparer<T>.Default.Equals(field, value))
            return;
        field = value;
        Raise(name);
    }

    private void Raise([CallerMemberName] string? name = null) =>
        PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(name));
}

public sealed record PresetItem(string Id, string Name, bool BuiltIn, int Fingerprint, Bitmap? Thumbnail)
{
    public string Caption => BuiltIn ? Name : Name + "  ·  mine";
}

/// <summary>One zone in the editor; every setter writes a new ZoneSpec and asks the editor to apply it.</summary>
public sealed class ZoneItem : INotifyPropertyChanged
{
    private readonly LayoutEditor _editor;

    public ZoneItem(LayoutEditor editor, ZoneSpec spec)
    {
        _editor = editor;
        Spec = spec;
        Reload();
    }

    public event PropertyChangedEventHandler? PropertyChanged;
    public ZoneSpec Spec { get; set; }
    public ObservableCollection<SlotItem> Slots { get; } = [];
    public string Title => $"{Spec.Id}  ·  {LayoutEditor.KindNames[(int)Spec.Kind]}";
    public bool IsMedia => Spec.Kind == ZoneKind.Media;
    public bool HasSlots => Spec.Kind is ZoneKind.TelemetryCards or ZoneKind.Sparklines or ZoneKind.Clock;
    public bool HasCards => Spec.Kind is ZoneKind.TelemetryCards or ZoneKind.Sparklines;
    public string MediaName => string.IsNullOrWhiteSpace(Spec.MediaPath) ? "Uses your photo or GIF" : Path.GetFileName(Spec.MediaPath);

    public int KindIndex { get => (int)Spec.Kind; set => Change(Spec with { Kind = (ZoneKind)Math.Clamp(value, 0, LayoutEditor.KindNames.Length - 1) }, all: true); }
    public int ScaleIndex { get => (int)Spec.Scale; set => Change(Spec with { Scale = (ScaleMode)Math.Clamp(value, 0, 2) }); }
    public double Zoom { get => Spec.Zoom; set => Change(Spec with { Zoom = value }); }
    public double PanX { get => Spec.PanX; set => Change(Spec with { PanX = value }); }
    public double PanY { get => Spec.PanY; set => Change(Spec with { PanY = value }); }
    public double Dim { get => Spec.Dim; set => Change(Spec with { Dim = value }); }
    public double CardAlpha { get => Spec.CardAlpha; set => Change(Spec with { CardAlpha = value }); }
    public bool Frosted { get => Spec.Frosted; set => Change(Spec with { Frosted = value }); }

    public void Reload()
    {
        Slots.Clear();
        var slots = Spec.Slots ?? [];
        for (int i = 0; i < slots.Count; i++)
            Slots.Add(new SlotItem(this, i, slots[i]));
    }

    internal void SlotChanged(int index, SlotSpec slot)
    {
        var slots = (Spec.Slots ?? []).ToArray();
        if (index < 0 || index >= slots.Length)
            return;
        slots[index] = slot;
        Spec = Spec with { Slots = slots };
        _editor.CommitZones();
    }

    private void Change(ZoneSpec next, bool all = false)
    {
        if (next == Spec)
            return;
        Spec = next;
        if (all)
            RaiseAll();
        _editor.CommitZones();
    }

    public void RaiseAll()
    {
        foreach (var name in new[] { nameof(Title), nameof(IsMedia), nameof(HasSlots), nameof(HasCards), nameof(MediaName), nameof(KindIndex), nameof(ScaleIndex), nameof(Zoom), nameof(PanX), nameof(PanY), nameof(Dim), nameof(CardAlpha), nameof(Frosted) })
            PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(name));
    }
}

public sealed class SlotItem(ZoneItem zone, int index, SlotSpec spec) : INotifyPropertyChanged
{
    private SlotSpec _spec = spec;

    public event PropertyChangedEventHandler? PropertyChanged;
    public ZoneItem Zone { get; } = zone;
    public int Index { get; } = index;

    public int MetricIndex
    {
        get => Math.Max(0, MetricText.Choices.ToList().IndexOf(_spec.Metric));
        set
        {
            if (value < 0 || value >= MetricText.Choices.Count)
                return;
            Update(_spec with { Metric = MetricText.Choices[value] });
            PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(IsCustom)));
        }
    }

    public bool ShowBar { get => _spec.ShowBar; set => Update(_spec with { ShowBar = value }); }
    public bool ShowSparkline { get => _spec.ShowSparkline; set => Update(_spec with { ShowSparkline = value }); }
    public string Label { get => _spec.Label ?? ""; set => Update(_spec with { Label = string.IsNullOrWhiteSpace(value) ? null : value }); }
    public bool IsCustom => _spec.Metric == MetricBinding.CustomLabel;

    private void Update(SlotSpec next)
    {
        if (next == _spec)
            return;
        _spec = next;
        Zone.SlotChanged(Index, next);
    }
}
