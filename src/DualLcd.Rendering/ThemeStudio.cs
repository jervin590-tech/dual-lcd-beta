using DualLcd.Core;
using SkiaSharp;

namespace DualLcd.Rendering;

public static class ThemeStudio
{
    public static int FilledBarPixels(double fraction, int width, int height)
    {
        using var bmp = new SKBitmap(width, height, SKColorType.Bgra8888, SKAlphaType.Opaque);
        using var canvas = new SKCanvas(bmp);
        DrawBar(canvas, 0, 0, width, height, fraction, SKColors.White);
        int filled = 0;
        var span = bmp.GetPixelSpan();
        for (int i = 0; i < span.Length; i += 4)
        {
            if (span[i] > 200)
                filled++;
        }
        return filled;
    }

    public static bool RecordText { get; set; }
    [ThreadStatic] private static List<SKRect>? _bounds;
    public static List<SKRect> TextBounds => _bounds ??= [];
    [ThreadStatic] private static List<string>? _log;
    public static List<string> TextLog => _log ??= [];

    public const string ObsidianId = "obsidian";
    public const string GraphiteId = "graphite";
    public const string CrimsonId = "crimson";

    public static SKColor Background => new(0x0F, 0x11, 0x15);
    public static SKColor Card => new(0x16, 0x1A, 0x22);
    public static SKColor Muted => new(0x9A, 0xA4, 0xB5);
    public static SKColor Paper => new(0xE8, 0xEE, 0xF4);
    public static SKColor Amber => new(0xF5, 0xA5, 0x24);
    public static SKColor Crimson => new(0xE1, 0x1D, 0x2E);
    public static SKColor Teal => new(0x3D, 0xDC, 0x97);

    public static SKBitmap Render(
        BuiltInTheme theme,
        SizePx size,
        TelemetrySnapshot sample,
        DateTimeOffset now,
        IReadOnlyList<double> cpuHistory,
        IReadOnlyList<double> gpuHistory,
        SKBitmap? background,
        ScaleMode scale,
        bool hudOnly)
    {
        var bmp = new SKBitmap(size.Width, size.Height, SKColorType.Bgra8888, SKAlphaType.Opaque);
        using var canvas = new SKCanvas(bmp);
        canvas.Clear(theme == BuiltInTheme.Crimson ? SKColors.Black : Background);
        if (hudOnly)
        {
            canvas.Clear(SKColors.Transparent);
            DrawHud(canvas, size, sample);
            return bmp;
        }
        if (theme == BuiltInTheme.Graphite && background != null)
        {
            using var fitted = FrameFit.Fit(background, size, scale, SKColors.Black);
            canvas.DrawBitmap(fitted, 0, 0);
        }
        else if (theme == BuiltInTheme.Graphite)
        {
            DrawGraphiteFallback(canvas, size);
        }

        if (size.IsPortrait)
            DrawPortrait(canvas, theme, size, sample, now, cpuHistory, gpuHistory, theme == BuiltInTheme.Graphite && background != null);
        else
            DrawUltrawide(canvas, theme, size, sample, now, cpuHistory, gpuHistory);
        return bmp;
    }

    public static SKBitmap FoundIt(SizePx size, string name)
    {
        var bmp = new SKBitmap(size.Width, size.Height, SKColorType.Bgra8888, SKAlphaType.Opaque);
        using var canvas = new SKCanvas(bmp);
        canvas.Clear(new SKColor(18, 42, 74));
        using var paint = Text(SKColors.White, Math.Clamp(size.Width / 14f, 16, 48));
        canvas.DrawText(name, 24, size.Height / 2f, paint);
        canvas.DrawText("Do you see this picture?", 24, size.Height / 2f + paint.TextSize + 8, Text(Amber, paint.TextSize * 0.5f));
        return bmp;
    }

    public static SKBitmap Identify(SizePx size, string label, SKColor color)
    {
        var bmp = new SKBitmap(size.Width, size.Height, SKColorType.Bgra8888, SKAlphaType.Opaque);
        using var canvas = new SKCanvas(bmp);
        canvas.Clear(color);
        using var paint = Text(Paper, Math.Clamp(size.Width / 12f, 18, 64));
        canvas.DrawText(label, 24, size.Height / 2f, paint);
        canvas.DrawText(size.ToString(), 24, size.Height / 2f + paint.TextSize + 8, Text(new SKColor(0, 0, 0), paint.TextSize * 0.45f));
        return bmp;
    }

    private static void DrawPortrait(SKCanvas canvas, BuiltInTheme theme, SizePx size, TelemetrySnapshot s, DateTimeOffset now, IReadOnlyList<double> cpu, IReadOnlyList<double> gpu, bool backgroundDrawn = false)
    {
        float w = size.Width;
        float pad = 28;
        if (theme == BuiltInTheme.Graphite)
        {
            DrawGraphitePortrait(canvas, size, s, now, backgroundDrawn);
            return;
        }
        float y = 36;
        DrawLabel(canvas, s.CpuName, pad, y, 16, Muted);
        y += 28;
        DrawArc(canvas, theme == BuiltInTheme.Crimson ? Crimson : Amber, pad, y, 150, s.CpuTempC, 40, 95);
        DrawValue(canvas, GpuTemperatures.Format(s.CpuTempC), pad + 170, y + 70, 64);
        DrawLabel(canvas, $"{s.CpuUsagePercent:0}%  {s.CpuClockMhz:0} MHz  {s.CpuPowerW:0} W", pad + 170, y + 110, 16, Paper, w - pad - 170);
        y += 170;
        if (theme == BuiltInTheme.Crimson)
            DrawSpark(canvas, cpu, pad, y, w - pad * 2, 70, Crimson);
        else
            DrawBar(canvas, pad, y, w - pad * 2, 14, s.CpuUsagePercent / 100.0, theme == BuiltInTheme.Obsidian ? Amber : Paper);
        y += 90;
        DrawLabel(canvas, s.GpuName, pad, y, 16, Muted);
        y += 28;
        DrawArc(canvas, theme == BuiltInTheme.Crimson ? Amber : Crimson, pad, y, 130, s.GpuTempC, 30, 95);
        DrawValue(canvas, GpuTemperatures.Format(s.GpuTempC), pad + 150, y + 60, 52);
        DrawLabel(canvas, GpuDetail(s), pad, y + 100, 14, Paper, w - pad * 2);
        y += 130;
        DrawBar(canvas, pad, y, w - pad * 2, 14, s.GpuUsagePercent / 100.0, Crimson);
        y += 24;
        if (theme == BuiltInTheme.Crimson)
        {
            DrawSpark(canvas, gpu, pad, y, w - pad * 2, 48, Amber);
            y += 60;
        }
        DrawLabel(canvas, $"RAM {s.RamUsedGb:0.0}/{s.RamTotalGb:0} GB    Fan {s.CpuFanRpm:0} / {s.GpuFanRpm:0}", pad, y, 16, Paper);
        y += 28;
        DrawBar(canvas, pad, y, w - pad * 2, 12, s.RamTotalGb <= 0 ? 0 : s.RamUsedGb / s.RamTotalGb, Teal);
        y += 36;
        DrawLabel(canvas, $"NET  ↑ {s.NetUpMbps:0.0}   ↓ {s.NetDownMbps:0.0} MB/s", pad, y, 16, Paper);
        if (!string.IsNullOrWhiteSpace(s.MediaTitle))
            DrawLabel(canvas, $"{(s.MediaPlaying ? "▶" : "⏸")} {s.MediaTitle}", pad, y + 28, 16, Amber);
        DrawValue(canvas, now.ToString("HH:mm"), pad, size.Height - 36, 42);
    }

    private static void DrawUltrawide(SKCanvas canvas, BuiltInTheme theme, SizePx size, TelemetrySnapshot s, DateTimeOffset now, IReadOnlyList<double> cpu, IReadOnlyList<double> gpu)
    {
        float pad = 24;
        float col = (size.Width - pad * 4) / 3f;
        float dockTop = theme == BuiltInTheme.Graphite ? size.Height - 200 : pad;
        if (theme == BuiltInTheme.Graphite)
            DrawDock(canvas, pad, size.Height - 208, size.Width - pad * 2, 196);
        float x0 = pad;
        float x1 = pad * 2 + col;
        float x2 = pad * 3 + col * 2;
        DrawColumn(canvas, theme, x0, dockTop, col, s.CpuName, s.CpuTempC, s.CpuUsagePercent, $"{s.CpuClockMhz:0} MHz · {s.CpuPowerW:0} W", cpu, theme == BuiltInTheme.Crimson ? Crimson : Amber);
        DrawColumn(canvas, theme, x1, dockTop, col, s.GpuName, s.GpuTempC, s.GpuUsagePercent, GpuDetail(s), gpu, theme == BuiltInTheme.Crimson ? Amber : Crimson);
        DrawLabel(canvas, "SYSTEM", x2, dockTop + 8, 14, Muted);
        DrawLabel(canvas, $"RAM {s.RamUsedGb:0.0}/{s.RamTotalGb:0} GB", x2, dockTop + 36, 18, Paper);
        DrawBar(canvas, x2, dockTop + 48, col - 8, 12, s.RamTotalGb <= 0 ? 0 : s.RamUsedGb / s.RamTotalGb, Teal);
        DrawLabel(canvas, $"↑ {s.NetUpMbps:0.0}  ↓ {s.NetDownMbps:0.0}", x2, dockTop + 80, 16, Paper);
        DrawLabel(canvas, $"Fans {s.CpuFanRpm:0} / {s.GpuFanRpm:0}", x2, dockTop + 104, 16, Paper);
        if (theme != BuiltInTheme.Graphite)
            DrawValue(canvas, now.ToString("HH:mm:ss"), x2, size.Height - 28, 28);
        if (!string.IsNullOrWhiteSpace(s.MediaTitle) && theme != BuiltInTheme.Graphite)
            DrawLabel(canvas, s.MediaTitle!, pad, size.Height - 22, 16, Amber);
    }

    private static string GpuDetail(TelemetrySnapshot s)
    {
        var hot = s.GpuHotspotTempC is not null
            ? "Hot " + GpuTemperatures.Format(s.GpuHotspotTempC)
            : GpuTemperatures.Format(s.GpuCoreTempC);
        if (s.GpuMemoryTempC is not null)
            hot += "  mem " + GpuTemperatures.Format(s.GpuMemoryTempC);
        var clocks = s.GpuMemoryClockMhz > 0
            ? $"{s.GpuClockMhz:0}/{s.GpuMemoryClockMhz:0} MHz"
            : $"{s.GpuClockMhz:0} MHz";
        var power = s.GpuPowerW is double watts ? $"  {watts:0} W"
            : s.GpuPowerPct is double pct ? $"  {pct:0}% power" : "";
        return $"{hot}  {s.GpuUsagePercent:0}%  {s.GpuVramUsedMb / 1024:0.0}/{Math.Max(s.GpuVramTotalMb, 1) / 1024:0} GB  {clocks}{power}";
    }

    private static void DrawColumn(SKCanvas canvas, BuiltInTheme theme, float x, float y, float w, string title, double? temp, double usage, string detail, IReadOnlyList<double> history, SKColor accent)
    {
        DrawLabel(canvas, title, x, y + 8, 14, Muted, w - 8);
        DrawArc(canvas, accent, x, y + 28, 86, temp, 30, 95);
        DrawValue(canvas, GpuTemperatures.Format(temp), x + 96, y + 78, 36);
        if (theme == BuiltInTheme.Crimson)
            DrawSpark(canvas, history, x, y + 128, w - 8, 28, accent);
        else
            DrawBar(canvas, x, y + 128, w - 8, 12, usage / 100.0, accent);
        DrawLabel(canvas, detail, x, y + 164, 12, Paper, w - 8);
    }

    public static void DrawHud(SKCanvas canvas, SizePx size, TelemetrySnapshot s)
    {
        float w = Math.Min(size.Width - 16, 280);
        using var bg = new SKPaint { Color = new SKColor(15, 17, 21, 170), IsAntialias = true };
        canvas.DrawRoundRect(new SKRect(8, 8, 8 + w, 52), 10, 10, bg);
        DrawLabel(canvas, $"CPU {GpuTemperatures.Format(s.CpuTempC)}  {s.CpuUsagePercent:0}%", 18, 28, 14, Paper);
        DrawLabel(canvas, $"GPU {GpuTemperatures.Format(s.GpuTempC)}  {s.GpuUsagePercent:0}%", 18, 46, 14, Amber);
    }

    private static void DrawDock(SKCanvas canvas, float x, float y, float w, float h)
    {
        using var paint = new SKPaint { Color = new SKColor(22, 26, 34, 196), IsAntialias = true };
        canvas.DrawRoundRect(new SKRect(x, y, x + w, y + h), 18, 18, paint);
    }

    private static void DrawGraphiteFallback(SKCanvas canvas, SizePx size)
    {
        using var paint = new SKPaint
        {
            Shader = SKShader.CreateLinearGradient(
                new SKPoint(0, 0),
                new SKPoint(size.Width, size.Height),
                [new SKColor(20, 24, 32), new SKColor(48, 32, 28), new SKColor(12, 14, 18)],
                [0, 0.5f, 1],
                SKShaderTileMode.Clamp),
        };
        canvas.DrawRect(new SKRect(0, 0, size.Width, size.Height), paint);
    }

    private static void DrawArc(SKCanvas canvas, SKColor color, float x, float y, float diameter, double? value, double min, double max)
    {
        var rect = new SKRect(x, y, x + diameter, y + diameter);
        using var track = new SKPaint { Style = SKPaintStyle.Stroke, StrokeWidth = Math.Max(6, diameter / 14f), Color = new SKColor(40, 48, 60), IsAntialias = true, StrokeCap = SKStrokeCap.Round };
        using var fg = new SKPaint { Style = SKPaintStyle.Stroke, StrokeWidth = track.StrokeWidth, Color = color, IsAntialias = true, StrokeCap = SKStrokeCap.Round };
        canvas.DrawArc(rect, 135, 270, false, track);
        if (value is not double number)
            return;
        double t = Math.Clamp((number - min) / Math.Max(1, max - min), 0, 1);
        canvas.DrawArc(rect, 135, (float)(270 * t), false, fg);
    }

    private static void DrawBar(SKCanvas canvas, float x, float y, float w, float h, double fraction, SKColor color)
    {
        fraction = Math.Clamp(fraction, 0, 1);
        using var track = new SKPaint { Color = new SKColor(32, 40, 52), IsAntialias = false };
        using var fill = new SKPaint { Color = color, IsAntialias = false };
        canvas.DrawRect(new SKRect(x, y, x + w, y + h), track);
        canvas.DrawRect(new SKRect(x, y, x + (float)(w * fraction), y + h), fill);
    }

    private static void DrawSpark(SKCanvas canvas, IReadOnlyList<double> values, float x, float y, float w, float h, SKColor color)
    {
        using var bg = new SKPaint { Color = new SKColor(12, 12, 12), IsAntialias = false };
        canvas.DrawRect(new SKRect(x, y, x + w, y + h), bg);
        var finite = values.Where(static v => double.IsFinite(v)).ToArray();
        if (finite.Length < 2)
            return;
        double min = finite.Min();
        double max = finite.Max();
        if (max - min < 20)
        {
            var mid = (max + min) / 2;
            min = mid - 10;
            max = mid + 10;
        }
        using var paint = new SKPaint { Color = color, Style = SKPaintStyle.Stroke, StrokeWidth = 2, IsAntialias = true };
        using var path = new SKPath();
        bool started = false;
        for (int i = 0; i < values.Count; i++)
        {
            if (!double.IsFinite(values[i]))
            {
                started = false;
                continue;
            }
            float px = x + w * i / Math.Max(1, values.Count - 1);
            double t = Math.Clamp((values[i] - min) / (max - min), 0, 1);
            float py = y + h - (float)(t * (h - 4)) - 2;
            if (!started)
                path.MoveTo(px, py);
            else
                path.LineTo(px, py);
            started = true;
        }
        canvas.DrawPath(path, paint);
    }

    private static void DrawGraphitePortrait(SKCanvas canvas, SizePx size, TelemetrySnapshot s, DateTimeOffset now, bool backgroundDrawn)
    {
        if (!backgroundDrawn)
            DrawGraphiteFallback(canvas, size);
        float pad = 16;
        float dockY = Math.Max(pad, size.Height - 500);
        float inner = size.Width - pad * 2 - 24;
        DrawDock(canvas, pad, dockY, size.Width - pad * 2, Math.Min(490, size.Height - dockY - 8));
        float y = dockY + 28;
        DrawLabel(canvas, s.CpuName, pad + 12, y, 15, Paper, inner);
        DrawArc(canvas, Amber, pad + 12, y + 8, 72, s.CpuTempC, 30, 100);
        DrawValue(canvas, GpuTemperatures.Format(s.CpuTempC), pad + 96, y + 52, 28);
        DrawLabel(canvas, $"{s.CpuUsagePercent:0}%  {s.CpuClockMhz:0} MHz  {s.CpuPowerW:0} W", pad + 12, y + 96, 14, Paper, inner);
        y += 118;
        DrawLabel(canvas, s.GpuName, pad + 12, y, 15, Paper, inner);
        DrawArc(canvas, Crimson, pad + 12, y + 8, 72, s.GpuCoreTempC ?? s.GpuTempC, 30, 100);
        DrawValue(canvas, GpuTemperatures.Format(s.GpuCoreTempC ?? s.GpuTempC), pad + 96, y + 52, 28);
        DrawLabel(canvas, GpuDetail(s), pad + 12, y + 100, 13, Paper, inner);
        DrawBar(canvas, pad + 12, y + 112, inner, 12, s.GpuUsagePercent / 100.0, Crimson);
        y += 150;
        DrawLabel(canvas, $"RAM {s.RamUsedGb:0.0}/{s.RamTotalGb:0} GB", pad + 12, y, 15, Paper, inner);
        DrawLabel(canvas, $"NET ↑ {s.NetUpMbps:0.0}  ↓ {s.NetDownMbps:0.0} MB/s", pad + 12, y + 24, 15, Paper, inner);
        DrawLabel(canvas, $"Fans {s.CpuFanRpm:0} / {s.GpuFanRpm:0}", pad + 12, y + 48, 14, Paper, inner);
        if (!string.IsNullOrWhiteSpace(s.MediaTitle))
            DrawLabel(canvas, s.MediaTitle!, pad + 12, y + 72, 14, Amber, inner);
        DrawLabel(canvas, now.ToString("HH:mm"), pad + 12, dockY + 22, 14, Amber);
    }

    private static void DrawLabel(SKCanvas canvas, string text, float x, float y, float size, SKColor color, float maxWidth = 0)
    {
        using var paint = Text(color, size);
        if (maxWidth > 0)
        {
            while (text.Length > 1 && paint.MeasureText(text) > maxWidth)
                text = text[..^2] + "…";
        }
        if (RecordText)
        {
            TextBounds.Add(new SKRect(x, y - size, x + paint.MeasureText(text), y + 2));
            TextLog.Add(text);
        }
        canvas.DrawText(text, x, y, paint);
    }

    private static void DrawValue(SKCanvas canvas, string text, float x, float y, float size)
    {
        using var paint = Text(Paper, size);
        if (RecordText)
        {
            TextBounds.Add(new SKRect(x, y - size, x + paint.MeasureText(text), y + 2));
            TextLog.Add(text);
        }
        canvas.DrawText(text, x, y, paint);
    }

    private static readonly SKTypeface CachedFace = SKTypeface.FromFamilyName("DejaVu Sans") ?? SKTypeface.Default;

    private static SKPaint Text(SKColor color, float size) => new()
    {
        Color = color,
        TextSize = size,
        IsAntialias = true,
        Typeface = CachedFace,
    };
}

public static class SimulatedTelemetry
{
    public static TelemetrySnapshot Sample(DateTimeOffset now, bool media, string cpuName = "CPU", string gpuName = "GPU")
    {
        double phase = now.TimeOfDay.TotalSeconds;
        double cpu = 64 + 8 * Math.Sin(phase / 6.0);
        double gpu = 58 + 6 * Math.Sin(phase / 5.0 + 1);
        return new TelemetrySnapshot(
            now,
            string.IsNullOrWhiteSpace(cpuName) ? "CPU" : cpuName,
            cpu,
            42 + 20 * (0.5 + 0.5 * Math.Sin(phase / 3.0)),
            4850 + 150 * Math.Sin(phase / 7.0),
            68 + 8 * Math.Sin(phase / 4.0),
            string.IsNullOrWhiteSpace(gpuName) ? "GPU" : gpuName,
            gpu,
            gpu + 11,
            55 + 25 * (0.5 + 0.5 * Math.Sin(phase / 2.5)),
            6400 + 400 * Math.Sin(phase / 8.0),
            16384,
            2480 + 80 * Math.Sin(phase / 3.5),
            14.2,
            32,
            1.4 + Math.Abs(Math.Sin(phase / 9.0)),
            18.6 + 4 * Math.Abs(Math.Sin(phase / 4.0)),
            1280,
            1760,
            media ? "Midnight Canyon" : null,
            media ? "Northline" : null,
            media,
            "simulated")
        {
            GpuCoreTempC = gpu,
            GpuHotspotTempC = gpu + 11,
        };
    }
}
