using System.Text.Json;

namespace AmoyFeels.Editor;

internal enum LayoutPresetKind
{
    Studio,
    PlayFocus,
    Compact,
    ProjectsHub,
}

internal enum EditorThemeKind
{
    AmoyFeelsNavy,
    ObsidianDark,
    MidnightSlate,
    WarmGraphite,
}

/// <summary>
/// Persisted user preferences for AmoyFeels Editor (<c>~/.amoyfeels/editor-settings.json</c>).
/// </summary>
internal sealed class EditorSettings
{
    private static readonly JsonSerializerOptions s_json = new() { WriteIndented = true, PropertyNameCaseInsensitive = true };

    public LayoutPresetKind LayoutPreset { get; set; } = LayoutPresetKind.Studio;
    public EditorThemeKind Theme { get; set; } = EditorThemeKind.AmoyFeelsNavy;
    public float UiScale { get; set; } = 1.0f;
    public float WindowRounding { get; set; } = 6.0f;
    public bool AutoHotReload { get; set; } = true;
    public int HotReloadDebounceMs { get; set; } = 300;
    public bool DefaultPixelPerfect { get; set; }
    public bool AutoLoadLastProject { get; set; } = true;
    public string DefaultIde { get; set; } = "vscode";
    public string DefaultProjectsDir { get; set; } = Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), "amoyfeels-projects");

    public static string SettingsFilePath => Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.UserProfile),
        ".amoyfeels",
        "editor-settings.json");

    public static EditorSettings Load()
    {
        try
        {
            if (File.Exists(SettingsFilePath))
            {
                var loaded = JsonSerializer.Deserialize<EditorSettings>(File.ReadAllText(SettingsFilePath), s_json);
                if (loaded is not null)
                {
                    loaded.UiScale = Math.Clamp(loaded.UiScale, 0.80f, 1.75f);
                    loaded.WindowRounding = Math.Clamp(loaded.WindowRounding, 0f, 12f);
                    loaded.HotReloadDebounceMs = Math.Clamp(loaded.HotReloadDebounceMs, 100, 2000);
                    return loaded;
                }
            }
        }
        catch { /* fall back to defaults */ }

        var defaults = new EditorSettings();
        defaults.Save();
        return defaults;
    }

    public void Save()
    {
        try
        {
            Directory.CreateDirectory(Path.GetDirectoryName(SettingsFilePath)!);
            File.WriteAllText(SettingsFilePath, JsonSerializer.Serialize(this, s_json));
        }
        catch { /* best effort */ }
    }

    public void ResetDefaults()
    {
        LayoutPreset = LayoutPresetKind.Studio;
        Theme = EditorThemeKind.AmoyFeelsNavy;
        UiScale = 1.0f;
        WindowRounding = 6.0f;
        AutoHotReload = true;
        HotReloadDebounceMs = 300;
        DefaultPixelPerfect = false;
        AutoLoadLastProject = true;
        DefaultIde = "vscode";
        DefaultProjectsDir = Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), "amoyfeels-projects");
        Save();
    }
}
