using System.Text.Json;
using System.Text.Json.Serialization;

namespace DualLcd.Core;

public sealed class ScreenProfile
{
    public string Slot { get; set; } = "";
    public string PanelId { get; set; } = "";
    public string ThemeId { get; set; } = "";
    public int Brightness { get; set; } = 80;
    public MountRotation Rotation { get; set; } = MountRotation.Deg0;
    public ScaleMode BackgroundScale { get; set; } = ScaleMode.Cover;
    public ScreenMode Mode { get; set; } = ScreenMode.Custom;
    public bool OverlayOnCapture { get; set; }
    public bool ForceFullHeight { get; set; }
    public int Trofeo113Height { get; set; } = 440;
    public bool ForceTrofeo686 { get; set; }
    public string? BackgroundPath { get; set; }
    public string? ThemeJson { get; set; }
    public string? UserUsb { get; set; }
    public string? SerialProfile { get; set; }
    public string? InstanceHash { get; set; }
    public bool Hidden { get; set; }

    public static ScreenProfile CreateDefault(string slot, PanelModel panel, string themeId) => new()
    {
        Slot = slot,
        PanelId = panel.Id,
        ThemeId = themeId,
        Brightness = panel.Family == ScreenFamily.JungleLeopard ? 80 : 100,
    };
}

public static class ProfileStore
{
    private static readonly JsonSerializerOptions Options = new()
    {
        WriteIndented = true,
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        Converters = { new JsonStringEnumConverter(JsonNamingPolicy.CamelCase) },
    };

    public static bool AllowedSlot(string slot) => slot is "jungle" or "trofeo";

    public static void SaveDocument(string directory, string name, string json)
    {
        if (name.Contains("..", StringComparison.Ordinal) || name.Contains('/', StringComparison.Ordinal) || name.Contains('\\', StringComparison.Ordinal))
            throw new InvalidOperationException("Document name is not a single file.");
        Directory.CreateDirectory(directory);
        var path = Path.Combine(directory, name);
        var tmp = path + ".tmp";
        File.WriteAllText(tmp, json);
        File.Move(tmp, path, overwrite: true);
    }

    public static string? TryReadDocument(string directory, string name)
    {
        var path = Path.Combine(directory, name);
        if (!File.Exists(path))
            return null;
        try
        {
            var text = File.ReadAllText(path);
            System.Text.Json.JsonDocument.Parse(text).Dispose();
            return text;
        }
        catch (Exception ex) when (ex is System.Text.Json.JsonException or IOException)
        {
            try
            {
                File.Move(path, path + ".bad-" + DateTimeOffset.UtcNow.ToUnixTimeSeconds(), overwrite: true);
            }
            catch (IOException)
            {
            }
            return null;
        }
    }

    public static void Save(string directory, ScreenProfile profile)
    {
        if (!AllowedSlot(profile.Slot))
            throw new InvalidOperationException("Profiles are stored only as jungle.json or trofeo.json.");
        Directory.CreateDirectory(directory);
        var path = Path.Combine(directory, profile.Slot + ".json");
        var tmp = path + ".tmp";
        var json = JsonSerializer.Serialize(profile, Options);
        File.WriteAllText(tmp, json);
        File.Move(tmp, path, overwrite: true);
    }

    public static ScreenProfile? TryLoad(string directory, string slot)
    {
        if (!AllowedSlot(slot))
            return null;
        var path = Path.Combine(directory, slot + ".json");
        if (!File.Exists(path))
            return null;
        try
        {
            return JsonSerializer.Deserialize<ScreenProfile>(File.ReadAllText(path), Options);
        }
        catch (Exception ex) when (ex is JsonException or NotSupportedException or IOException)
        {
            var bad = path + ".bad-" + DateTimeOffset.UtcNow.ToUnixTimeSeconds();
            try
            {
                File.Move(path, bad, overwrite: true);
            }
            catch (IOException)
            {
            }
            return null;
        }
    }
}
