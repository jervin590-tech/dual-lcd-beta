using DualLcd.Core;
using SkiaSharp;

namespace DualLcd.Rendering;

/// <summary>
/// Draws any <see cref="LayoutPreset"/> on one canvas: media zones (PNG/JPG/GIF with fit, fill, stretch,
/// pan and zoom), polish filters (dim, tint, vignette, frosted cards, accent), telemetry cards, 60 s
/// sparklines, clock/date and custom text. Paints, typefaces and decoded media are cached; a GIF is
/// decoded again only when its frame index changes.
/// </summary>
public sealed class PresetCompositor : IDisposable
{
    private readonly Dictionary<MetricBinding, Sparkline> _history = new();
    private readonly Dictionary<string, MediaEntry> _media = new(StringComparer.OrdinalIgnoreCase);
    private readonly Dictionary<string, SKTypeface> _faces = new(StringComparer.OrdinalIgnoreCase);
    private readonly SKPaint _fill = new() { IsAntialias = true, Style = SKPaintStyle.Fill };
    private readonly SKPaint _stroke = new() { IsAntialias = true, Style = SKPaintStyle.Stroke };
    private readonly SKPaint _text = new() { IsAntialias = true, SubpixelText = true };
    private readonly SKPaint _image = new() { FilterQuality = SKFilterQuality.Medium, IsAntialias = true };
    private readonly SKPath _path = new();
    private long _lastSecond = long.MinValue;
    private bool _disposed;

    public int MediaDecodes { get; private set; }
    public string? LastWarning { get; private set; }

    private sealed class MediaEntry
    {
        public string Key = "";
        public SKBitmap? Bitmap;
        public IReadOnlyList<int> Delays = [];
        public int Frame = -1;
    }

    /// <summary>Records one sample per second for every level metric, so any slot can show a 60 s sparkline.</summary>
    public void Sample(TelemetrySnapshot t, DateTimeOffset now)
    {
        long second = now.ToUnixTimeSeconds();
        if (second == _lastSecond)
            return;
        _lastSecond = second;
        foreach (var metric in MetricText.Choices)
        {
            if (!MetricText.IsLevel(metric))
                continue;
            if (!_history.TryGetValue(metric, out var line))
                _history[metric] = line = new Sparkline(60);
            line.Push(MetricText.Fraction(metric, t));
        }
    }

    public IReadOnlyList<double> History(MetricBinding metric) =>
        _history.TryGetValue(metric, out var line) ? line.Values() : [];

    /// <summary>Changes whenever a GIF zone advances a frame, so the desk knows to redraw.</summary>
    public int MediaFrameKey(LayoutPreset preset, DateTimeOffset now, Func<ZoneSpec, string?>? mediaFor = null)
    {
        var hash = new HashCode();
        foreach (var zone in preset.SafeZones)
        {
            if (zone.Kind != ZoneKind.Media)
                continue;
            var path = mediaFor?.Invoke(zone) ?? zone.MediaPath;
            hash.Add(path);
            if (path != null && _media.TryGetValue(path, out var entry) && entry.Delays.Count > 1)
                hash.Add(Playback.FrameIndex(entry.Delays, now.TimeOfDay));
        }
        return hash.ToHashCode();
    }

    public SKBitmap Render(LayoutPreset preset, SizePx size, TelemetrySnapshot t, DateTimeOffset now,
        Func<ZoneSpec, string?>? mediaFor = null, SKBitmap? mirror = null)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        var bmp = new SKBitmap(Math.Max(1, size.Width), Math.Max(1, size.Height), SKColorType.Bgra8888, SKAlphaType.Opaque);
        using var canvas = new SKCanvas(bmp);
        canvas.Clear(Color(preset.Background, ThemeStudio.Background));
        var accent = Color(preset.Accent, ThemeStudio.Teal);
        var face = Face(preset.Font);
        float fs = PresetLayout.FontScale(size);
        bool narrow = PresetLayout.ShouldReflow(size);
        var filters = preset.SafeFilters;
        byte textAlpha = (byte)Math.Clamp(filters.TextOpacity * 255, 50, 255);
        var placed = PresetLayout.Place(preset, size);
        LastWarning = null;

        foreach (var p in placed)
        {
            if (p.Zone.Kind == ZoneKind.Media)
                DrawMedia(canvas, p, mediaFor?.Invoke(p.Zone) ?? p.Zone.MediaPath, now, face, fs);
            else if (p.Zone.Kind is ZoneKind.ScreenMirror or ZoneKind.VirtualMonitorMirror)
                DrawMirror(canvas, p, mirror, face, fs);
        }
        ApplyFilters(canvas, size, filters);

        SKImage? backdrop = null;
        try
        {
            foreach (var p in placed)
            {
                switch (p.Zone.Kind)
                {
                    case ZoneKind.TelemetryCards:
                        backdrop ??= NeedsBackdrop(p.Zone) ? SKImage.FromBitmap(bmp) : null;
                        DrawCards(canvas, p, t, now, accent, face, fs, textAlpha, narrow, backdrop);
                        break;
                    case ZoneKind.Sparklines:
                        backdrop ??= NeedsBackdrop(p.Zone) ? SKImage.FromBitmap(bmp) : null;
                        DrawSparklines(canvas, p, t, now, accent, face, fs, textAlpha, backdrop);
                        break;
                    case ZoneKind.Clock:
                        DrawClock(canvas, p, t, now, face, textAlpha);
                        break;
                }
            }
        }
        finally
        {
            backdrop?.Dispose();
        }
        canvas.Flush();
        return bmp;
    }

    private static bool NeedsBackdrop(ZoneSpec zone) => zone.Frosted && zone.CardAlpha > 0;

    private void DrawMedia(SKCanvas canvas, PlacedZone p, string? path, DateTimeOffset now, SKTypeface face, float fs)
    {
        var rect = SKRect.Create(p.X, p.Y, p.W, p.H);
        var bitmap = string.IsNullOrWhiteSpace(path) ? null : Media(path, now);
        canvas.Save();
        canvas.ClipRect(rect);
        if (bitmap == null)
        {
            using var shader = SKShader.CreateLinearGradient(new SKPoint(rect.Left, rect.Top), new SKPoint(rect.Right, rect.Bottom),
                [new SKColor(0x1B, 0x22, 0x30), new SKColor(0x0B, 0x0D, 0x12)], SKShaderTileMode.Clamp);
            _fill.Shader = shader;
            _fill.Color = SKColors.White;
            canvas.DrawRect(rect, _fill);
            _fill.Shader = null;
            var hint = string.IsNullOrWhiteSpace(path) ? "Add a photo or GIF" : "Media missing";
            DrawText(canvas, hint, rect.MidX, rect.MidY, 20 * fs, ThemeStudio.Muted, face, SKTextAlign.Center, rect.Width * 0.9f);
        }
        else
        {
            canvas.DrawBitmap(bitmap, Fit(bitmap.Width, bitmap.Height, rect, p.Zone), _image);
        }
        if (p.Zone.Dim > 0)
        {
            _fill.Color = SKColors.Black.WithAlpha((byte)(Math.Clamp(p.Zone.Dim, 0, 0.8) * 255));
            canvas.DrawRect(rect, _fill);
        }
        canvas.Restore();
    }

    /// <summary>Destination rectangle for fit (Contain), fill (Cover) or stretch, then zoom and pan inside the zone.</summary>
    public static SKRect Fit(int imageW, int imageH, SKRect zone, ZoneSpec spec)
    {
        double zoom = double.IsFinite(spec.Zoom) ? Math.Clamp(spec.Zoom, 1, 3) : 1;
        double sx = zone.Width / Math.Max(1, imageW), sy = zone.Height / Math.Max(1, imageH);
        switch (spec.Scale)
        {
            case ScaleMode.Cover:
                sx = sy = Math.Max(sx, sy);
                break;
            case ScaleMode.Contain:
                sx = sy = Math.Min(sx, sy);
                break;
        }
        double w = imageW * sx * zoom, h = imageH * sy * zoom;
        double px = Math.Clamp(spec.PanX, 0, 1), py = Math.Clamp(spec.PanY, 0, 1);
        double x = zone.Left + (zone.Width - w) * px;
        double y = zone.Top + (zone.Height - h) * py;
        return SKRect.Create((float)x, (float)y, (float)w, (float)h);
    }

    private void DrawMirror(SKCanvas canvas, PlacedZone p, SKBitmap? mirror, SKTypeface face, float fs)
    {
        var rect = SKRect.Create(p.X, p.Y, p.W, p.H);
        if (mirror == null)
        {
            _fill.Color = ThemeStudio.Card;
            canvas.DrawRect(rect, _fill);
            DrawText(canvas, "Choose what to mirror", rect.MidX, rect.MidY, 20 * fs, ThemeStudio.Muted, face, SKTextAlign.Center, rect.Width * 0.9f);
            return;
        }
        var region = p.Zone.MirrorRegion ?? ZoneRect.Full;
        var src = SKRect.Create((float)(region.X * mirror.Width), (float)(region.Y * mirror.Height),
            (float)Math.Max(1, region.W * mirror.Width), (float)Math.Max(1, region.H * mirror.Height));
        canvas.Save();
        canvas.ClipRect(rect);
        var dest = Fit((int)src.Width, (int)src.Height, rect, p.Zone);
        canvas.DrawBitmap(mirror, src, dest, _image);
        canvas.Restore();
    }

    private void ApplyFilters(SKCanvas canvas, SizePx size, FilterSpec f)
    {
        var all = SKRect.Create(size.Width, size.Height);
        if (f.Dim > 0)
        {
            _fill.Color = SKColors.Black.WithAlpha((byte)(Math.Clamp(f.Dim, 0, 0.8) * 255));
            canvas.DrawRect(all, _fill);
        }
        if (f.TintAlpha > 0 && f.Tint != null && SKColor.TryParse(f.Tint, out var tint))
        {
            _fill.Color = tint.WithAlpha((byte)(Math.Clamp(f.TintAlpha, 0, 1) * 255));
            canvas.DrawRect(all, _fill);
        }
        if (f.Vignette > 0)
        {
            float radius = Math.Max(size.Width, size.Height) * 0.75f;
            using var shader = SKShader.CreateRadialGradient(new SKPoint(size.Width / 2f, size.Height / 2f), radius,
                [SKColors.Transparent, SKColors.Black.WithAlpha((byte)(Math.Clamp(f.Vignette, 0, 1) * 230))],
                [0.45f, 1f], SKShaderTileMode.Clamp);
            _fill.Shader = shader;
            _fill.Color = SKColors.White;
            canvas.DrawRect(all, _fill);
            _fill.Shader = null;
        }
    }

    private void DrawCardBackground(SKCanvas canvas, SKRect cell, ZoneSpec zone, SKColor accent, float fs, SKImage? backdrop)
    {
        if (zone.CardAlpha <= 0)
            return;
        float radius = 12 * fs;
        using var round = new SKRoundRect(cell, radius);
        if (zone.Frosted && backdrop != null)
        {
            canvas.Save();
            canvas.ClipRoundRect(round, antialias: true);
            using var blur = SKImageFilter.CreateBlur(14 * fs, 14 * fs);
            _image.ImageFilter = blur;
            canvas.DrawImage(backdrop, 0, 0, _image);
            _image.ImageFilter = null;
            canvas.Restore();
        }
        _fill.Color = ThemeStudio.Card.WithAlpha((byte)(Math.Clamp(zone.CardAlpha, 0, 1) * 255));
        canvas.DrawRoundRect(round, _fill);
        _stroke.Color = accent.WithAlpha(70);
        _stroke.StrokeWidth = Math.Max(1, fs);
        canvas.DrawRoundRect(round, _stroke);
    }

    private void DrawCards(SKCanvas canvas, PlacedZone p, TelemetrySnapshot t, DateTimeOffset now, SKColor accent,
        SKTypeface face, float fs, byte textAlpha, bool narrow, SKImage? backdrop)
    {
        var slots = p.Zone.Slots ?? [];
        var (cols, rows, shown) = PresetLayout.Grid(slots.Count, p.W, p.H, narrow);
        if (shown == 0)
            return;
        float gap = 8 * fs;
        float cw = (p.W - gap * (cols - 1)) / cols;
        float ch = (p.H - gap * (rows - 1)) / rows;
        var paper = ThemeStudio.Paper.WithAlpha(textAlpha);
        var muted = ThemeStudio.Muted.WithAlpha(textAlpha);
        for (int i = 0; i < shown; i++)
        {
            var slot = slots[i];
            var cell = SKRect.Create(p.X + (i % cols) * (cw + gap), p.Y + (i / cols) * (ch + gap), cw, ch);
            DrawCardBackground(canvas, cell, p.Zone, accent, fs, backdrop);
            string label = slot.Label ?? MetricText.Label(slot.Metric);
            string value = MetricText.Value(slot.Metric, t, now, slot.Label);
            float pad = Math.Min(14 * fs, cell.Height * 0.12f);
            if (slot.ShowSparkline)
                DrawLine(canvas, History(slot.Metric), SKRect.Create(cell.Left + pad, cell.MidY, cell.Width - 2 * pad, cell.Height / 2 - pad), accent.WithAlpha(150), fs);
            if (cell.Height < 70 * fs)
            {
                var line = string.IsNullOrEmpty(label) ? value : label + "  " + value;
                DrawText(canvas, line, cell.MidX, cell.MidY + cell.Height * 0.18f, cell.Height * 0.5f, paper, face, SKTextAlign.Center, cell.Width - 2 * pad);
                continue;
            }
            float labelSize = Math.Clamp(cell.Height * 0.16f, 11 * fs, 26 * fs);
            if (!string.IsNullOrEmpty(label))
                DrawText(canvas, label.ToUpperInvariant(), cell.Left + pad, cell.Top + pad + labelSize, labelSize, slot.Metric == MetricBinding.CustomLabel ? paper : muted, face, SKTextAlign.Left, cell.Width - 2 * pad);
            float barSpace = slot.ShowBar ? Math.Max(6 * fs, cell.Height * 0.08f) + pad : 0;
            float valueSize = Math.Min(cell.Height * 0.42f, (cell.Height - labelSize - barSpace - pad) * 0.9f);
            float baseline = cell.Bottom - pad - barSpace - valueSize * 0.12f;
            DrawText(canvas, value, cell.Left + pad, baseline, valueSize, paper, face, SKTextAlign.Left, cell.Width - 2 * pad, bold: true);
            if (slot.ShowBar)
            {
                double fraction = MetricText.Fraction(slot.Metric, t);
                float barH = Math.Max(6 * fs, cell.Height * 0.08f);
                var track = SKRect.Create(cell.Left + pad, cell.Bottom - pad - barH, cell.Width - 2 * pad, barH);
                _fill.Color = SKColors.White.WithAlpha(28);
                canvas.DrawRoundRect(track, barH / 2, barH / 2, _fill);
                if (double.IsFinite(fraction))
                {
                    int filled = ThemeStudio.FilledBarPixels(Math.Clamp(fraction, 0, 1), (int)track.Width, (int)barH);
                    if (filled > 0)
                    {
                        _fill.Color = accent;
                        canvas.DrawRoundRect(SKRect.Create(track.Left, track.Top, filled, barH), barH / 2, barH / 2, _fill);
                    }
                }
            }
        }
    }

    private void DrawSparklines(SKCanvas canvas, PlacedZone p, TelemetrySnapshot t, DateTimeOffset now, SKColor accent,
        SKTypeface face, float fs, byte textAlpha, SKImage? backdrop)
    {
        var rect = SKRect.Create(p.X, p.Y, p.W, p.H);
        DrawCardBackground(canvas, rect, p.Zone, accent, fs, backdrop);
        var slots = p.Zone.Slots ?? [];
        var graphs = slots.Where(s => s.ShowSparkline).ToArray();
        var readouts = slots.Where(s => !s.ShowSparkline).ToArray();
        float pad = Math.Min(16 * fs, rect.Height * 0.08f);
        var inner = SKRect.Create(rect.Left + pad, rect.Top + pad, rect.Width - 2 * pad, rect.Height - 2 * pad);
        var paper = ThemeStudio.Paper.WithAlpha(textAlpha);
        var muted = ThemeStudio.Muted.WithAlpha(textAlpha);
        SKColor[] colors = [accent, ThemeStudio.Paper.WithAlpha(200), ThemeStudio.Amber, ThemeStudio.Teal];
        float legend = Math.Clamp(inner.Height * 0.2f, 12 * fs, 40 * fs);
        float x = inner.Left;
        for (int i = 0; i < graphs.Length; i++)
        {
            var s = graphs[i];
            var text = (s.Label ?? MetricText.Label(s.Metric)) + " " + MetricText.Value(s.Metric, t, now, s.Label);
            _text.TextSize = legend;
            _text.Typeface = face;
            float width = Math.Min(_text.MeasureText(text), inner.Width);
            DrawText(canvas, text, x, inner.Top + legend, legend, colors[i % colors.Length].WithAlpha(textAlpha), face, SKTextAlign.Left, inner.Right - x, bold: i == 0);
            x += width + 20 * fs;
            if (x > inner.Right)
                break;
        }
        float readoutH = readouts.Length > 0 ? Math.Clamp(inner.Height * 0.18f, 12 * fs, 34 * fs) : 0;
        var graph = SKRect.Create(inner.Left, inner.Top + legend + 8 * fs, inner.Width, inner.Height - legend - 8 * fs - (readoutH > 0 ? readoutH + 10 * fs : 0));
        if (graph.Height > 4)
        {
            _stroke.Color = SKColors.White.WithAlpha(22);
            _stroke.StrokeWidth = 1;
            for (int g = 1; g < 4; g++)
            {
                float gy = graph.Top + graph.Height * g / 4f;
                canvas.DrawLine(graph.Left, gy, graph.Right, gy, _stroke);
            }
            for (int i = 0; i < graphs.Length; i++)
                DrawLine(canvas, History(graphs[i].Metric), graph, colors[i % colors.Length], fs);
        }
        if (readouts.Length > 0)
        {
            float cell = inner.Width / readouts.Length;
            for (int i = 0; i < readouts.Length; i++)
            {
                var s = readouts[i];
                var label = s.Label ?? MetricText.Label(s.Metric);
                var value = MetricText.Value(s.Metric, t, now, s.Label);
                float cx = inner.Left + i * cell;
                DrawText(canvas, label.ToUpperInvariant() + "  " + value, cx, inner.Bottom, readoutH, i == 0 ? paper : muted, face, SKTextAlign.Left, cell - 8 * fs);
            }
        }
    }

    private void DrawClock(SKCanvas canvas, PlacedZone p, TelemetrySnapshot t, DateTimeOffset now, SKTypeface face, byte textAlpha)
    {
        var slots = p.Zone.Slots is { Count: > 0 } s ? s : [new SlotSpec(MetricBinding.Clock)];
        float lineH = p.H / slots.Count;
        for (int i = 0; i < slots.Count; i++)
        {
            var slot = slots[i];
            var text = MetricText.Value(slot.Metric, t, now, slot.Label);
            bool big = slot.Metric == MetricBinding.Clock;
            float size = lineH * (big ? 0.95f : 0.8f);
            DrawText(canvas, text, p.X, p.Y + lineH * i + lineH * 0.82f, size, (big ? ThemeStudio.Paper : ThemeStudio.Muted).WithAlpha(textAlpha), face, SKTextAlign.Left, p.W, bold: big);
        }
    }

    private void DrawLine(SKCanvas canvas, IReadOnlyList<double> values, SKRect area, SKColor color, float fs)
    {
        if (values.Count < 2 || area.Width <= 2 || area.Height <= 2)
            return;
        _path.Reset();
        bool started = false;
        float step = area.Width / 59f;
        float x0 = area.Right - step * (values.Count - 1);
        for (int i = 0; i < values.Count; i++)
        {
            var v = values[i];
            if (!double.IsFinite(v))
            {
                started = false;
                continue;
            }
            float px = x0 + step * i;
            float py = area.Bottom - (float)Math.Clamp(v, 0, 1) * area.Height;
            if (!started)
                _path.MoveTo(px, py);
            else
                _path.LineTo(px, py);
            started = true;
        }
        _stroke.Color = color;
        _stroke.StrokeWidth = Math.Max(2, 3 * fs);
        _stroke.StrokeCap = SKStrokeCap.Round;
        _stroke.StrokeJoin = SKStrokeJoin.Round;
        canvas.DrawPath(_path, _stroke);
    }

    private void DrawText(SKCanvas canvas, string text, float x, float y, float size, SKColor color, SKTypeface face,
        SKTextAlign align, float maxWidth, bool bold = false)
    {
        if (string.IsNullOrEmpty(text) || size < 4)
            return;
        _text.Typeface = face;
        _text.TextSize = size;
        _text.Color = color;
        _text.TextAlign = align;
        _text.FakeBoldText = bold;
        float width = _text.MeasureText(text);
        if (maxWidth > 0 && width > maxWidth)
            _text.TextSize = Math.Max(4, size * maxWidth / width);
        canvas.DrawText(text, x, y, _text);
        if (ThemeStudio.RecordText)
            ThemeStudio.TextLog.Add(text);
    }

    private SKBitmap? Media(string path, DateTimeOffset now)
    {
        if (!_media.TryGetValue(path, out var entry))
            _media[path] = entry = new MediaEntry();
        string key;
        try
        {
            var info = new FileInfo(path);
            if (!info.Exists)
            {
                LastWarning = "Media missing: " + Path.GetFileName(path);
                return null;
            }
            key = path + "|" + info.Length + "|" + info.LastWriteTimeUtc.Ticks;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException or NotSupportedException)
        {
            return null;
        }
        int frame = entry.Delays.Count > 1 ? Playback.FrameIndex(entry.Delays, now.TimeOfDay) : 0;
        if (entry.Key == key && entry.Bitmap != null && entry.Frame == frame)
            return entry.Bitmap;
        var loaded = BackgroundLoader.TryLoad(path, now.TimeOfDay, out var warning);
        if (loaded == null)
        {
            LastWarning = warning;
            return entry.Bitmap;
        }
        MediaDecodes++;
        entry.Bitmap?.Dispose();
        entry.Bitmap = loaded.Bitmap;
        entry.Delays = loaded.DelaysMs;
        entry.Key = key;
        entry.Frame = loaded.DelaysMs.Count > 1 ? Playback.FrameIndex(loaded.DelaysMs, now.TimeOfDay) : 0;
        return entry.Bitmap;
    }

    private SKTypeface Face(string? family)
    {
        var name = string.IsNullOrWhiteSpace(family) ? "Segoe UI" : family;
        if (!_faces.TryGetValue(name, out var face))
        {
            var found = SKTypeface.FromFamilyName(name);
            if (found == null || !string.Equals(found.FamilyName, name, StringComparison.OrdinalIgnoreCase))
                found = SKTypeface.FromFamilyName("DejaVu Sans") ?? found ?? SKTypeface.Default;
            _faces[name] = face = found;
        }
        return face;
    }

    private static SKColor Color(string? hex, SKColor fallback) =>
        hex != null && SKColor.TryParse(hex, out var color) ? color : fallback;

    public void Dispose()
    {
        if (_disposed)
            return;
        _disposed = true;
        foreach (var entry in _media.Values)
            entry.Bitmap?.Dispose();
        _media.Clear();
        _fill.Dispose();
        _stroke.Dispose();
        _text.Dispose();
        _image.Dispose();
        _path.Dispose();
    }
}
