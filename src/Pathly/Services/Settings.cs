using System.Text.Json;
using System.Text.Json.Serialization;

namespace Pathly.Services;

public enum AppTheme { System, Light, Dark }

/// <summary>Preferences only. Paths, URLs and history are never written here.</summary>
public sealed class Settings
{
    public AppTheme Theme { get; set; } = AppTheme.System;
    public bool CheckAfterPaste { get; set; } = true;
    public double Width { get; set; } = 1080;
    public double Height { get; set; } = 700;
    public bool Maximized { get; set; }

    // Overridable so tests never touch real preferences.
    private static string FilePath => Path.Combine(
        Environment.GetEnvironmentVariable("PATHLY_SETTINGS_DIR") is { Length: > 0 } custom ? custom
            : Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Pathly"), "settings.json");

    public static Settings Load()
    {
        try { return JsonSerializer.Deserialize(File.ReadAllText(FilePath), SettingsJson.Default.Settings) ?? new(); }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or JsonException) { return new(); }
    }

    public void Save()
    {
        try
        {
            Directory.CreateDirectory(Path.GetDirectoryName(FilePath)!);
            File.WriteAllText(FilePath, JsonSerializer.Serialize(this, SettingsJson.Default.Settings));
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { } // losing a preference is harmless
    }
}

[JsonSourceGenerationOptions(WriteIndented = true, UseStringEnumConverter = true)]
[JsonSerializable(typeof(Settings))]
internal sealed partial class SettingsJson : JsonSerializerContext;
