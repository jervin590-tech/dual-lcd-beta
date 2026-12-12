using System.ComponentModel;
using System.Runtime.CompilerServices;
using DualLcd.Core;

namespace DualLcd.Session;

/// <summary>
/// The two screen cards and the single primary action on the main surface. <see cref="Refresh"/>
/// recomputes them from the desk and raises PropertyChanged only for what changed, so the cards
/// follow the screens live (connect, busy, failed, missing).
/// </summary>
public sealed class DeskSurface : INotifyPropertyChanged
{
    private ScreenCard _jungle = new(CardKind.Searching, "Looking for your screen…", "This takes a few seconds.", null);
    private ScreenCard _trofeo = new(CardKind.Searching, "Looking for your screen…", "This takes a few seconds.", null);
    private ScreenCard _selected = new(CardKind.Searching, "Looking for your screen…", "This takes a few seconds.", null);
    private string _selectedSlot = "jungle";
    private bool _showDemoLink;
    private bool _isDemo;
    private bool _demoSawScreens;

    public event PropertyChangedEventHandler? PropertyChanged;

    public ScreenCard JungleCard => _jungle;
    public ScreenCard TrofeoCard => _trofeo;
    public ScreenCard SelectedCard => _selected;
    public string SelectedSlot => _selectedSlot;
    public string JungleCardTitle => _jungle.Title;
    public string JungleCardBody => _jungle.Body;
    public string TrofeoCardTitle => _trofeo.Title;
    public string TrofeoCardBody => _trofeo.Body;
    public CardKind SelectedKind => _selected.Kind;
    public string PrimaryAction => _selected.Primary ?? "";
    public bool HasPrimary => !string.IsNullOrEmpty(_selected.Primary);
    public bool ShowDemoLink => _showDemoLink;
    public bool IsDemo => _isDemo;
    public bool DemoSawScreens => _demoSawScreens;
    public bool ShowCopySupport => _selected.Kind is CardKind.NotFound or CardKind.CouldNotConnect or CardKind.Unsupported;

    public static string ThemeName(ScreenChannel channel) => channel.Theme switch
    {
        BuiltInTheme.Crimson => "Crimson",
        BuiltInTheme.Graphite when !string.IsNullOrWhiteSpace(channel.BackgroundPath) => "My Photo or GIF",
        BuiltInTheme.Graphite => "Graphite",
        _ => "Obsidian",
    };

    public static DeskFacts Facts(ScreenDesk desk, ScreenChannel channel, DateTimeOffset now) => new(
        desk.IsDemo,
        channel.Hidden,
        channel.Link.Phase,
        channel.Link.Hold,
        channel.NeedsDriver && TrofeoDriverGate.Eligible(channel.Family, channel.EffectiveUsb),
        channel.Family == ScreenFamily.JungleLeopard ? desk.HasJungleCandidate : desk.HasTrofeoCandidate,
        channel.Link.ParkedCycles,
        Math.Max(0, (int)Math.Ceiling((channel.Link.NextAttempt - now).TotalSeconds)),
        now - desk.StartedAt,
        desk.ScanCount);

    public static ScreenCard Present(ScreenDesk desk, ScreenChannel channel, DateTimeOffset now) =>
        ScreenCardPresenter.Present(channel.Family, ThemeName(channel), Facts(desk, channel, now));

    public void Refresh(ScreenDesk desk, ScreenChannel selected, DateTimeOffset now)
    {
        var jungle = Present(desk, desk.Jungle, now);
        var trofeo = Present(desk, desk.Trofeo, now);
        var picked = ReferenceEquals(selected, desk.Trofeo) ? trofeo : jungle;
        if (jungle != _jungle)
        {
            var old = _jungle;
            _jungle = jungle;
            Raise(nameof(JungleCard));
            if (old.Title != jungle.Title)
                Raise(nameof(JungleCardTitle));
            if (old.Body != jungle.Body)
                Raise(nameof(JungleCardBody));
        }
        if (trofeo != _trofeo)
        {
            var old = _trofeo;
            _trofeo = trofeo;
            Raise(nameof(TrofeoCard));
            if (old.Title != trofeo.Title)
                Raise(nameof(TrofeoCardTitle));
            if (old.Body != trofeo.Body)
                Raise(nameof(TrofeoCardBody));
        }
        if (picked != _selected || _selectedSlot != selected.Slot)
        {
            var old = _selected;
            _selected = picked;
            _selectedSlot = selected.Slot;
            Raise(nameof(SelectedCard));
            Raise(nameof(SelectedSlot));
            if (old.Kind != picked.Kind)
            {
                Raise(nameof(SelectedKind));
                Raise(nameof(ShowCopySupport));
            }
            if (old.Primary != picked.Primary)
            {
                Raise(nameof(PrimaryAction));
                Raise(nameof(HasPrimary));
            }
        }
        bool demoLink = !desk.IsDemo && desk.Jungle.Link.Phase != PanelPhase.Streaming && desk.Trofeo.Link.Phase != PanelPhase.Streaming;
        Set(ref _showDemoLink, demoLink, nameof(ShowDemoLink));
        Set(ref _isDemo, desk.IsDemo, nameof(IsDemo));
        Set(ref _demoSawScreens, desk.IsDemo && desk.DemoSawScreens, nameof(DemoSawScreens));
    }

    private void Set(ref bool field, bool value, string name)
    {
        if (field == value)
            return;
        field = value;
        Raise(name);
    }

    private void Raise([CallerMemberName] string? name = null) =>
        PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(name));
}

/// <summary>The 3-step Wallpaper Engine checklist: virtual screen ready, Wallpaper Engine open, picture moving.</summary>
public sealed class WallpaperChecklist
{
    private int _version = -1;
    private DateTimeOffset _versionAt;

    public bool VirtualReady { get; private set; }
    public bool EngineOpen { get; private set; }
    public bool FrameChanged { get; private set; }
    public int Done => (VirtualReady ? 1 : 0) + (EngineOpen ? 1 : 0) + (FrameChanged ? 1 : 0);

    public void Update(bool virtualReady, bool engineOpen, int captureVersion, DateTimeOffset now)
    {
        VirtualReady = virtualReady;
        EngineOpen = engineOpen;
        if (captureVersion != _version)
        {
            if (_version >= 0)
                _versionAt = now;
            _version = captureVersion;
        }
        FrameChanged = virtualReady && engineOpen && _versionAt != default && now - _versionAt <= TimeSpan.FromSeconds(5);
    }
}
