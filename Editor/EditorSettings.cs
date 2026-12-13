using System.Text.Json;

namespace AmoyFeels.Editor;

internal enum LayoutPresetKind
{
    Studio,
    PlayFocus,
    Compact,
    ProjectsHub,
}

internal enum GameViewAspectMode
{
    Free,       // fill the pane — the pane defines the aspect
    GameBase,   // the game's declared base size (DefaultWidth/Height)
    Ratio,      // a known template ratio (16:9, 4:3, …)
    Custom,     // explicit pixel W×H (never upscaled past 1:1)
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

    // Game View aspect control (Free = fill the pane; the others letterbox inside it)
    public GameViewAspectMode GameViewAspect { get; set; } = GameViewAspectMode.Free;
    public int AspectRatioW { get; set; } = 16;
    public int AspectRatioH { get; set; } = 9;
    public int CustomWidth { get; set; } = 1280;
    public int CustomHeight { get; set; } = 720;
    public List<string> CustomResolutions { get; set; } =
    [
        "640x360", "1280x720", "1920x1080", "2560x1440", "3840x2160",
        "720x1280", "1080x1920", "1170x2532",
    ];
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
                    loaded.AspectRatioW = Math.Clamp(loaded.AspectRatioW, 1, 64);
                    loaded.AspectRatioH = Math.Clamp(loaded.AspectRatioH, 1, 64);
                    loaded.CustomWidth = Math.Clamp(loaded.CustomWidth, 16, 4096);
                    loaded.CustomHeight = Math.Clamp(loaded.CustomHeight, 16, 4096);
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
        GameViewAspect = GameViewAspectMode.Free;
        AspectRatioW = 16;
        AspectRatioH = 9;
        CustomWidth = 1280;
        CustomHeight = 720;
        CustomResolutions = [
            "640x360", "1280x720", "1920x1080", "2560x1440", "3840x2160",
            "720x1280", "1080x1920", "1170x2532",
        ];
        AutoLoadLastProject = true;
        DefaultIde = "vscode";
        DefaultProjectsDir = Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), "amoyfeels-projects");
        Save();
    }
}
