using System.Text.Json;
using System.Text.Json.Serialization;

namespace Pathly.Services;

public enum AppTheme { System, Light, Dark }

/// <summary>Preferences only. Checked paths and URLs are never written here.</summary>
public sealed class Settings
{
    public AppTheme Theme { get; set; } = AppTheme.System;
    public bool CheckAfterPaste { get; set; } = true;
    public bool CollapseInput { get; set; } = true;
    public bool RememberDestinations { get; set; }
    /// <summary>Written only while <see cref="RememberDestinations"/> is on.</summary>
    public List<string> Destinations { get; set; } = [];
    public bool ShortcutEnabled { get; set; }
    public string Shortcut { get; set; } = "Ctrl+Alt+P";
    public bool ShowLocation { get; set; } = true;
    public bool ShowSize { get; set; } = true;
    public bool ShowModified { get; set; } = true;
    /// <summary>Widths the user chose, by column name. Other columns size themselves.</summary>
    public Dictionary<string, double> ColumnWidths { get; set; } = [];
    public double Width { get; set; } = 1080;
    public double Height { get; set; } = 700;
    public bool Maximized { get; set; }

    // Overridable so tests never touch real preferences.
    private static string FilePath => Path.Combine(
        Environment.GetEnvironmentVariable("PATHLY_SETTINGS_DIR") is { Length: > 0 } custom ? custom
            : Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Pathly"), "settings.json");

    public static Settings Load()
    {
        try { return JsonSerializer.Deserialize(File.ReadAllText(FilePath), SettingsJson.Default.Settings)?.Validated() ?? new(); }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or JsonException) { return new(); }
    }

    private Settings Validated()
    {
        // The file can be edited by hand.
        Destinations ??= [];
        ColumnWidths ??= [];
        if (!RememberDestinations) Destinations = [];
        if (!Enum.IsDefined(Theme)) Theme = AppTheme.System;
        if (string.IsNullOrWhiteSpace(Shortcut)) Shortcut = "Ctrl+Alt+P";
        if (!(Width >= 400 && Width < 20000)) Width = 1080;
        if (!(Height >= 300 && Height < 20000)) Height = 700;
        return this;
    }

    public void Save()
    {
        try
        {
            Directory.CreateDirectory(Path.GetDirectoryName(FilePath)!);
            var (path, json) = (FilePath, JsonSerializer.Serialize(this, SettingsJson.Default.Settings));
            Task.Run(() => Core.Operations.SafeFile.WriteTextAsync(path, json, new System.Text.UTF8Encoding(false))).GetAwaiter().GetResult();
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { } // losing a preference is harmless
    }
}

[JsonSourceGenerationOptions(WriteIndented = true, UseStringEnumConverter = true)]
[JsonSerializable(typeof(Settings))]
internal sealed partial class SettingsJson : JsonSerializerContext;
