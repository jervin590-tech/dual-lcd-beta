using SkiaSharp;

namespace DualLcd.Rendering;

public sealed class LoadedBackground : IDisposable
{
    public SKBitmap Bitmap { get; }
    public IReadOnlyList<int> DelaysMs { get; }
    public string? Warning { get; }

    public LoadedBackground(SKBitmap bitmap, IReadOnlyList<int> delaysMs, string? warning)
    {
        Bitmap = bitmap;
        DelaysMs = delaysMs;
        Warning = warning;
    }

    public void Dispose() => Bitmap.Dispose();
}

public static class BackgroundLoader
{
    public static LoadedBackground? TryLoad(string path, TimeSpan time, out string? warning)
    {
        warning = null;
        try
        {
            if (!File.Exists(path))
            {
                warning = "Background file is missing. Graphite uses its gradient.";
                return null;
            }
            var ext = Path.GetExtension(path);
            if (ext.Equals(".mp4", StringComparison.OrdinalIgnoreCase) || ext.Equals(".webm", StringComparison.OrdinalIgnoreCase))
            {
                warning = "Video backgrounds are not supported yet. Graphite uses its gradient.";
                return null;
            }
            using var stream = File.OpenRead(path);
            using var codec = SKCodec.Create(stream);
            if (codec == null)
            {
                warning = "Background could not be decoded. Graphite uses its gradient.";
                return null;
            }
            var delays = new List<int>();
            if (codec.FrameCount > 1)
            {
                for (int i = 0; i < codec.FrameCount; i++)
                    delays.Add(Math.Max(1, codec.FrameInfo[i].Duration));
            }
            int index = delays.Count == 0 ? 0 : Playback.FrameIndex(delays, time);
            var info = new SKImageInfo(codec.Info.Width, codec.Info.Height, SKColorType.Bgra8888, SKAlphaType.Premul);
            var bitmap = new SKBitmap(info);
            var opts = new SKCodecOptions(index);
            var result = codec.GetPixels(bitmap.Info, bitmap.GetPixels(), opts);
            if (result is not SKCodecResult.Success and not SKCodecResult.IncompleteInput)
            {
                bitmap.Dispose();
                warning = "Background frame could not be read. Graphite uses its gradient.";
                return null;
            }
            return new LoadedBackground(bitmap, delays, null);
        }
        catch (Exception ex) when (ex is IOException or ArgumentException or InvalidOperationException or UnauthorizedAccessException or OutOfMemoryException)
        {
            warning = "Background could not be read (" + ex.Message + "). Graphite uses its gradient.";
            return null;
        }
    }
}
