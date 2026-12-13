using Brutal.ImGuiApi;
using BFloat2 = Brutal.Numerics.float2;
using BFloat4 = Brutal.Numerics.float4;

namespace AmoyFeels.Editor;

/// <summary>
/// Full native Dear ImGui v1.92.2 Docking workspace for AmoyFeels Editor,
/// with programmatic Layout Presets and a dedicated Editor Settings window.
/// </summary>
internal sealed class EditorApp : IDisposable
{
    private sealed record ConsoleLine(string Time, string Level, string Text);

    private readonly AppWindow _window;
    private readonly Renderer _renderer;
    private readonly DebugOverlay _overlay;
    private readonly EditorSettings _settings;
    private readonly string _layoutPath;
    private readonly ProjectStore _projects = new();
    private readonly GameHostSession _session;

    private SdkStatusInfo _sdk;
    private LayoutPresetKind? _pendingLayoutPreset;

    // Zero-copy Game View RenderTarget2D
    private RenderTarget2D? _viewportTarget;
    private ulong _viewportTexId;
    private int2 _desiredViewportSize = new(1280, 720);
    private bool _viewportNearest;
    private bool _viewportFocused;
    private float2? _remappedMouse;

    // 5s-debounced workspace layout save: any ImGui ini mutation (dock drag/snap end,
    // window open/close, preset apply) re-arms the timer; 5 quiet seconds commit it.
    private string? _layoutSignature;
    private float _layoutSaveCountdown;
    private float _layoutSigPoll;
    private const float LayoutSaveDelaySec = 5f;
    private const float LayoutSigPollSec = 0.5f;

    // Window visibility toggles
    private bool _showGameView = true;
    private bool _showProjects = true;
    private bool _showHierarchy = true;
    private bool _showInspector = true;
    private bool _showFiles = true;
    private bool _showProfiler = true;
    private bool _showConsole = true;
    private bool _showShip;
    private bool _showSettings;

    // Hierarchy selection
    private string _selectedNode = "Game";
    private string? _selectedBusName;

    // Project Files state
    private readonly ImGuiInputBuffer _fileFilter = new(128);
    private string? _selectedFilePath;

    // New Project / Settings inputs
    private bool _showNewProjectForm;
    private readonly ImGuiInputBuffer _newProjName = new(128);
    private readonly ImGuiInputBuffer _newProjParent = new(512);
    private readonly ImGuiInputBuffer _manualAddPath = new(512);
    private readonly ImGuiInputBuffer _settingsProjDir = new(512);
    private int _newProjSdkIdx;

    // Ship panel state
    private readonly string[] _rids = ["osx-arm64", "win-x64", "win-arm64", "linux-x64", "linux-arm64"];
    private readonly string[] _ides = ["vscode", "rider", "cursor"];
    private int _shipRidIdx;
    private bool _shipHardened = true;
    private bool _shipping;
    private string _shipStatus = "";

    // Profiler rolling history
    private const int HistLen = 120;
    private readonly float[] _fpsHist = new float[HistLen];
    private readonly float[] _msHist = new float[HistLen];
    private int _histCursor;
    private float _smoothedFps = 60f;
    private float _lastFrameMs = 16.6f;

    // Console log ring
    private readonly object _logGate = new();
    private readonly List<ConsoleLine> _logs = [];
    private bool _logAutoScroll = true;
    private bool _logInfo = true;
    private bool _logWarn = true;
    private bool _logError = true;

    // Inspector selection model: an engine hierarchy node (default) or a project file —
    // the Inspector always shows the LAST selected thing
    private bool _selIsFile;

    // file preview caches — (re)loaded in UpdateBeforeFrame, OUTSIDE BeginFrame/EndFrame
    // (CreateTexture2D / DestroyTexture2D are frame-illegal; audio devices are churny)
    private string? _previewTextPath;
    private string _previewText = "";
    private bool _previewTextTruncated;
    private string? _previewImagePath;
    private Texture2D? _previewImageTexture;
    private ulong _previewImageTex;
    private int2 _previewImageSize;
    private string? _previewImageError;
    private string? _previewAudioPath;
    private Audio? _previewAudioDevice;
    private MusicPlayer? _previewMusic;

    public EditorApp(
        AppWindow window,
        Renderer renderer,
        DebugOverlay overlay,
        EditorSettings settings,
        string layoutPath,
        bool applyInitialLayout)
    {
        _window = window;
        _renderer = renderer;
        _overlay = overlay;
        _settings = settings;
        _layoutPath = layoutPath;

        _viewportNearest = settings.DefaultPixelPerfect;
        _newProjParent.Set(settings.DefaultProjectsDir);
        _settingsProjDir.Set(settings.DefaultProjectsDir);
        if (applyInitialLayout)
            _pendingLayoutPreset = settings.LayoutPreset;

        _sdk = SdkEnvironment.Probe();
        _shipRidIdx = Math.Max(0, Array.IndexOf(_rids, _sdk.HostRid));
        _session = new GameHostSession(window, renderer, AddLog)
        {
            AutoHotReload = settings.AutoHotReload,
            HotReloadDebounceMs = settings.HotReloadDebounceMs,
        };

        AddLog("info", $"AmoyFeels Editor ready | .NET {_sdk.DotnetVersion ?? "missing"} | {_sdk.Versions.Count} SDK(s) installed");

        EnsureViewportTarget(_desiredViewportSize);

        if (_settings.AutoLoadLastProject && _projects.Active is { } active)
        {
            AddLog("info", $"Auto-loading active project '{active.Name}' ({active.EngineVersion})...");
            _session.LoadProject(active, startPlaying: false);
        }
    }

    public void AddLog(string level, string text)
    {
        var entry = new ConsoleLine(DateTime.Now.ToString("HH:mm:ss"), level, text);
        lock (_logGate)
        {
            _logs.Add(entry);
            if (_logs.Count > 500)
                _logs.RemoveRange(0, _logs.Count - 500);
        }
    }

    private readonly Dictionary<string, DateTime> _faultGate = new();

    /// <summary>Editor-side faults survive the frame: throttled Console log + breadcrumb —
    /// the editor must not die with a bad frame.</summary>
    private void EditorFault(string stage, Exception ex)
    {
        var key = $"{stage}|{ex.GetType().Name}|{ex.Message}";
        var now = DateTime.UtcNow;
        if (_faultGate.TryGetValue(key, out var last) && (now - last).TotalSeconds < 5)
            return;
        _faultGate[key] = now;
        AddLog("error", $"[editor/{stage}] {ex.GetType().Name}: {ex.Message}");
        CrashReporter.Current?.Breadcrumb($"editor-fault:{stage}");
    }

    public void UpdateBeforeFrame(float realDelta)
    {
        try
        {
            UpdateBeforeFrameCore(realDelta);
        }
        catch (Exception ex)
        {
            EditorFault("update", ex);
        }
    }

    private void UpdateBeforeFrameCore(float realDelta)
    {
        TickLayoutPersistence(realDelta);
        TickFilePreview();

        if (_viewportTarget is null ||
            _viewportTarget.Width != _desiredViewportSize.X ||
            _viewportTarget.Height != _desiredViewportSize.Y)
        {
            EnsureViewportTarget(_desiredViewportSize);
        }

        _session.UpdateBeforeFrame(realDelta, _desiredViewportSize, _viewportFocused, _remappedMouse);

        var instFps = realDelta > 1e-5f ? 1f / realDelta : 60f;
        _smoothedFps = _smoothedFps * 0.9f + instFps * 0.1f;
        _lastFrameMs = realDelta * 1000f;
        _fpsHist[_histCursor] = _smoothedFps;
        _msHist[_histCursor] = _lastFrameMs;
        _histCursor = (_histCursor + 1) % HistLen;
    }

    public void DrawInsideFrame(float realDelta)
    {
        // 1. Render active game (Edit Preview first-frame OR live Play) zero-copy into _viewportTarget
        if (_viewportTarget is not null)
            _session.DrawInsideFrame(_viewportTarget);

        // 2. Build Dear ImGui v1.92.2 Docking studio workspace
        DrawMainMenuBar();

        var dockId = ImGui.GetID("AmoyFeelsDockSpace");
        if (_pendingLayoutPreset is { } preset)
        {
            _pendingLayoutPreset = null;
            ApplyPresetVisibility(preset);
            LayoutPresets.Apply(dockId, preset);
            _settings.LayoutPreset = preset;
            _settings.Save();
            try { ImGui.SaveIniSettingsToDisk($"{_layoutPath}"); } catch { }
            RefreshLayoutSignature();
            AddLog("info", $"Applied workspace layout preset: {LayoutPresets.Label(preset)}");
        }

        ImGui.DockSpaceOverViewport(dockId, ImGui.GetMainViewport(), ImGuiDockNodeFlags.None);

        if (_showGameView) DrawGameViewWindow();
        if (_showProjects) DrawProjectsWindow();
        if (_showHierarchy) DrawHierarchyWindow();
        if (_showInspector) DrawInspectorWindow();
        if (_showFiles) DrawFilesWindow();
        if (_showProfiler) DrawProfilerWindow();
        if (_showConsole) DrawConsoleWindow();
        if (_showShip) DrawShipWindow();
        if (_showSettings) DrawSettingsWindow();
    }

    private void RequestLayoutPreset(LayoutPresetKind preset) => _pendingLayoutPreset = preset;

    private void ApplyPresetVisibility(LayoutPresetKind preset)
    {
        if (preset == LayoutPresetKind.ProjectsHub)
        {
            _showProjects = true;
            _showShip = true;
            _showConsole = true;
            _showGameView = false;
            _showHierarchy = false;
            _showInspector = false;
            _showFiles = false;
            _showProfiler = false;
        }
        else if (preset == LayoutPresetKind.PlayFocus)
        {
            _showGameView = true;
            _showHierarchy = true;
            _showInspector = true;
            _showConsole = true;
            _showProfiler = true;
            _showProjects = false;
            _showFiles = false;
            _showShip = false;
        }
        else
        {
            // Studio (default): the calm set — everything else stays one click away
            // in the Window menu
            _showGameView = true;
            _showHierarchy = true;
            _showInspector = true;
            _showConsole = true;
            _showProjects = false;
            _showFiles = false;
            _showProfiler = false;
            _showShip = false;
        }
    }

    // ------------------------------------------------------------------ Menu Bar + Transport

    private void DrawMainMenuBar()
    {
        if (!ImGui.BeginMainMenuBar())
            return;

        ImGui.TextColored(EditorTheme.Accent, "AmoyFeels Editor");
        ImGui.SameLine(0, 14);

        if (ImGui.BeginMenu("File"))
        {
            if (ImGui.MenuItem("Open Project Folder..."))
            {
                var picked = SdkEnvironment.BrowseFolder();
                if (!string.IsNullOrEmpty(picked)) OpenAndLoadProject(picked);
            }
            if (ImGui.MenuItem("Refresh SDK Status"))
                _sdk = SdkEnvironment.Probe();
            ImGui.Separator();
            if (ImGui.MenuItem("Editor Settings..."))
                _showSettings = true;
            ImGui.Separator();
            if (ImGui.MenuItem("Quit"))
                _window.RequestClose();
            ImGui.EndMenu();
        }

        if (ImGui.BeginMenu("Play"))
        {
            var isPlay = _session.Mode == SessionMode.Playing;
            var isPause = _session.Mode == SessionMode.Paused;
            if (ImGui.MenuItem(isPlay || isPause ? "Stop" : "Play"))
            {
                if (isPlay || isPause) _session.StopPlay(_desiredViewportSize);
                else _session.EnterPlay();
            }
            if (ImGui.MenuItem(isPause ? "Resume" : "Pause", default, false, isPlay || isPause))
                _session.TogglePause();
            if (ImGui.MenuItem("Step 1 Frame", default, false, isPause))
                _session.StepOneFrame(_desiredViewportSize);
            ImGui.Separator();
            var hot = _session.AutoHotReload;
            if (ImGui.MenuItem("Auto Hot Reload on .cs Save", default, ref hot))
            {
                _session.AutoHotReload = hot;
                _settings.AutoHotReload = hot;
                _settings.Save();
            }
            if (ImGui.MenuItem("Rebuild & Hot Reload Now"))
                _session.TriggerHotReload();
            ImGui.EndMenu();
        }

        if (ImGui.BeginMenu("Layout"))
        {
            foreach (var kind in Enum.GetValues<LayoutPresetKind>())
            {
                if (ImGui.MenuItem(LayoutPresets.Label(kind), default, _settings.LayoutPreset == kind))
                    RequestLayoutPreset(kind);
            }
            ImGui.Separator();
            if (ImGui.MenuItem("Save Current Layout"))
            {
                ImGui.SaveIniSettingsToDisk($"{_layoutPath}");
                AddLog("info", "Saved workspace layout.");
            }
            if (ImGui.MenuItem("Reset to Default Studio Layout"))
                RequestLayoutPreset(LayoutPresetKind.Studio);
            ImGui.EndMenu();
        }

        if (ImGui.BeginMenu("Window"))
        {
            ImGui.MenuItem("Game View", default, ref _showGameView);
            ImGui.MenuItem("Projects & SDK", default, ref _showProjects);
            ImGui.MenuItem("Hierarchy", default, ref _showHierarchy);
            ImGui.MenuItem("Inspector", default, ref _showInspector);
            ImGui.MenuItem("Project Files", default, ref _showFiles);
            ImGui.MenuItem("Profiler", default, ref _showProfiler);
            ImGui.MenuItem("Console", default, ref _showConsole);
            ImGui.MenuItem("Build & Ship", default, ref _showShip);
            ImGui.Separator();
            ImGui.MenuItem("Editor Settings", default, ref _showSettings);
            ImGui.EndMenu();
        }

        // Inline Transport Bar
        ImGui.SameLine(0, 20);
        var playing = _session.Mode == SessionMode.Playing;
        var paused = _session.Mode == SessionMode.Paused;
        var active = _projects.Active;

        if (playing || paused)
        {
            ImGui.PushStyleColor(ImGuiCol.Button, new BFloat4(0.75f, 0.18f, 0.18f, 1f));
            if (ImGui.Button("Stop"))
                _session.StopPlay(_desiredViewportSize);
            ImGui.PopStyleColor();

            ImGui.SameLine();
            if (ImGui.Button(paused ? "Resume" : "Pause"))
                _session.TogglePause();

            if (paused)
            {
                ImGui.SameLine();
                if (ImGui.Button("Step"))
                    _session.StepOneFrame(_desiredViewportSize);
            }
        }
        else
        {
            ImGui.PushStyleColor(ImGuiCol.Button, EditorTheme.AccentDim);
            // ##transport: the Play MENU in this same menu bar owns the id "Play" —
            // sharing it made Dear ImGui 1.92 raise its conflicting-ID modal on hover
            if (ImGui.Button("Play##transport") && active is not null)
                _session.EnterPlay();
            ImGui.PopStyleColor();
        }

        ImGui.SameLine();
        if (ImGui.Button("Reload") && active is not null && !_session.IsBuilding)
            _session.TriggerHotReload();

        ImGui.SameLine();
        if (ImGui.Button("Settings"))
            _showSettings = !_showSettings;

        // Active project & mode status
        ImGui.SameLine(0, 16);
        if (active is not null)
        {
            ImGui.TextColored(EditorTheme.Dim, $"{active.Name} [{active.EngineVersion}]  | ");
            ImGui.SameLine(0, 4);
        }
        var (statusColor, statusLabel) = _session.Mode switch
        {
            SessionMode.Building => (EditorTheme.Warn, "[BUILDING]"),
            SessionMode.EditPreview => (EditorTheme.Accent, "[EDIT PREVIEW]"),
            SessionMode.Playing => (EditorTheme.Ok, "[PLAYING]"),
            SessionMode.Paused => (EditorTheme.Warn, "[PAUSED]"),
            SessionMode.Error => (EditorTheme.Bad, "[ERROR]"),
            _ => (EditorTheme.Dim, "[IDLE]"),
        };
        ImGui.TextColored(statusColor, $"{statusLabel}");

        ImGui.EndMainMenuBar();
    }

    // ------------------------------------------------------------------ Game View (Zero-Copy Vulkan!)

    private static readonly string[] PreviewTextExt =
        [".cs", ".csproj", ".md", ".txt", ".json", ".xml", ".csv", ".ini", ".yml", ".yaml",
         ".py", ".sh", ".tmx", ".tmj", ".slnx", ".props", ".gitignore", ".shader"];
    private static readonly string[] PreviewImageExt = [".png", ".jpg", ".jpeg", ".bmp", ".tga", ".gif"];
    private static readonly string[] PreviewAudioExt = [".wav", ".ogg", ".mp3", ".flac"];

    private static readonly (string Label, int W, int H)[] s_aspectTemplates =
    [
        ("16:9", 16, 9), ("16:10", 16, 10), ("21:9", 21, 9), ("3:2", 3, 2),
        ("4:3", 4, 3), ("5:4", 5, 4), ("1:1", 1, 1), ("4:5", 4, 5), ("9:16", 9, 16),
    ];

    private static string AspectModeLabel(GameViewAspectMode m) => m switch
    {
        GameViewAspectMode.GameBase => "Game Base",
        GameViewAspectMode.Ratio => "Ratio",
        GameViewAspectMode.Custom => "Custom",
        _ => "Free",
    };

    /// <summary>The aspect picker: a button opening a cascading menu — Ratio and Custom
    /// carry right-chevron submenus (ratio templates / resolution presets + add-remove).</summary>
    private static uint PackColor(BFloat4 c) =>
        ((uint)(c.W * 255) << 24) | ((uint)(c.Z * 255) << 16) | ((uint)(c.Y * 255) << 8) | (uint)(c.X * 255);

    private void DrawAspectPicker()
    {
        var mode = _settings.GameViewAspect;
        var label = mode switch
        {
            GameViewAspectMode.GameBase => "Game Base",
            GameViewAspectMode.Ratio => $"Ratio: {_settings.AspectRatioW}:{_settings.AspectRatioH}",
            GameViewAspectMode.Custom => $"Custom: {_settings.CustomWidth} x {_settings.CustomHeight}",
            _ => "Free",
        };
        if (ImGui.Button($"{label}##aspect"))
            ImGui.OpenPopup("##aspectMenu");
        if (!ImGui.BeginPopup("##aspectMenu"))
            return;

        void SetMode(GameViewAspectMode m)
        {
            if (_settings.GameViewAspect == m) return;
            _settings.GameViewAspect = m;
            _settings.Save();
        }

        if (ImGui.MenuItem("Free", default, mode == GameViewAspectMode.Free))
            SetMode(GameViewAspectMode.Free);
        if (ImGui.MenuItem("Game Base", default, mode == GameViewAspectMode.GameBase))
            SetMode(GameViewAspectMode.GameBase);

        if (ImGui.BeginMenu("Ratio"))
        {
            foreach (var t in s_aspectTemplates)
            {
                var selected = mode == GameViewAspectMode.Ratio
                    && _settings.AspectRatioW == t.W && _settings.AspectRatioH == t.H;
                if (ImGui.MenuItem(t.Label, default, selected))
                {
                    _settings.GameViewAspect = GameViewAspectMode.Ratio;
                    _settings.AspectRatioW = t.W;
                    _settings.AspectRatioH = t.H;
                    _settings.Save();
                }
            }
            ImGui.EndMenu();
        }

        if (ImGui.BeginMenu("Custom"))
        {
            var current = $"{_settings.CustomWidth}x{_settings.CustomHeight}";
            if (ImGui.MenuItem($"+ add current ({_settings.CustomWidth} x {_settings.CustomHeight})")
                && !_settings.CustomResolutions.Contains(current))
            {
                _settings.CustomResolutions.Add(current);
                _settings.Save();
            }
            ImGui.Separator();
            foreach (var preset in _settings.CustomResolutions)
            {
                if (!ImGui.MenuItem(preset.Replace("x", " x "),
                                    default,
                                    mode == GameViewAspectMode.Custom && current == preset))
                    continue;
                var parts = preset.Split('x');
                if (parts.Length == 2 && int.TryParse(parts[0], out var pw) && int.TryParse(parts[1], out var ph))
                {
                    // picking a preset from any mode switches to Custom — otherwise the
                    // numbers are saved while Free keeps following the pane
                    _settings.GameViewAspect = GameViewAspectMode.Custom;
                    _settings.CustomWidth = Math.Clamp(pw, 16, 4096);
                    _settings.CustomHeight = Math.Clamp(ph, 16, 4096);
                    _settings.Save();
                }
            }
            ImGui.Separator();
            if (ImGui.MenuItem($"- remove current ({_settings.CustomWidth} x {_settings.CustomHeight})")
                && _settings.CustomResolutions.Contains(current))
            {
                _settings.CustomResolutions.Remove(current);
                _settings.Save();
            }
            ImGui.EndMenu();
        }

        ImGui.EndPopup();
    }

    /// <summary>Inline W x H editors, shown on the toolbar row while Custom is active.</summary>
    private void DrawCustomSizeInputs()
    {
        ImGui.TextColored(EditorTheme.Dim, "px");
        ImGui.SameLine(0, 6);
        ImGui.SetNextItemWidth(84f);
        var w = _settings.CustomWidth;
        if (ImGui.InputInt("##aspectW", ref w) && w != _settings.CustomWidth)
        {
            _settings.CustomWidth = Math.Clamp(w, 16, 4096);
            _settings.Save();
        }
        ImGui.SameLine(0, 6);
        ImGui.TextColored(EditorTheme.Dim, "x");
        ImGui.SameLine(0, 6);
        ImGui.SetNextItemWidth(84f);
        var h = _settings.CustomHeight;
        if (ImGui.InputInt("##aspectH", ref h) && h != _settings.CustomHeight)
        {
            _settings.CustomHeight = Math.Clamp(h, 16, 4096);
            _settings.Save();
        }
    }

    private void RefreshLayoutSignature()
    {
        try { _layoutSignature = ImGui.SaveIniSettingsToMemory().ToString(); }
        catch { /* ini serialization unavailable */ }
    }

    private void TickLayoutPersistence(float dt)
    {
        _layoutSigPoll -= dt;
        if (_layoutSigPoll <= 0f)
        {
            _layoutSigPoll = LayoutSigPollSec;
            try
            {
                var sig = ImGui.SaveIniSettingsToMemory().ToString() ?? "";
                if (_layoutSignature is null)
                    _layoutSignature = sig;                     // baseline: never arm on the first poll
                else if (sig != _layoutSignature)
                {
                    _layoutSignature = sig;                     // dock drag/snap end, window open/close,
                    _layoutSaveCountdown = LayoutSaveDelaySec;  // preset apply — (re)arm the 5s timer
                }
            }
            catch { /* ini serialization unavailable */ }
        }

        if (_layoutSaveCountdown > 0f)
        {
            _layoutSaveCountdown -= dt;
            if (_layoutSaveCountdown <= 0f)
            {
                _layoutSaveCountdown = 0f;
                try
                {
                    ImGui.SaveIniSettingsToDisk($"{_layoutPath}");
                    AddLog("info", "Layout auto-saved (5s after the last change).");
                }
                catch { /* best effort */ }
            }
        }
    }

    private void DrawGameViewWindow()
    {
        ImGui.PushStyleVar(ImGuiStyleVar.WindowPadding, new BFloat2(6f, 6f));
        if (!ImGui.Begin("Game View", ref _showGameView))
        {
            _viewportFocused = false;
            ImGui.End();
            ImGui.PopStyleVar();
            return;
        }

        // compact row: Pixel-Perfect + the cascading aspect picker (Ratio ▸ / Custom ▸)
        var nearest = _viewportNearest;
        if (ImGui.Checkbox("Pixel-Perfect", ref nearest))
        {
            _viewportNearest = nearest;
            ReRegisterViewportTexture();
        }
        ImGui.SameLine(0, 12);
        DrawAspectPicker();
        if (_settings.GameViewAspect == GameViewAspectMode.Custom)
        {
            ImGui.SameLine(0, 10);
            DrawCustomSizeInputs();
        }

        ImGui.Separator();

        var avail = ImGui.GetContentRegionAvail();
        var availW = Math.Max(64, (int)avail.X);
        var availH = Math.Max(64, (int)avail.Y);

        if (_session.Mode == SessionMode.Error)
        {
            ImGui.TextColored(EditorTheme.Bad, $"{_session.LastError ?? "Unknown error"}");
            if (ImGui.Button("Retry Build & Reload"))
                _session.TriggerHotReload(preservePlayState: false);
            _viewportFocused = false;
            _remappedMouse = null;
        }
        else if (_session.ActiveGame is null)
        {
            if (_session.IsBuilding)
                ImGui.TextColored(EditorTheme.Warn, "Compiling C# game assembly...");
            else
                ImGui.TextColored(EditorTheme.Dim, "Open or create a project in 'Projects & SDK' to render its live first frame here.");
            _viewportFocused = false;
            _remappedMouse = null;
        }
        else
        {
            // 1. Resolve the RENDER TARGET size per mode. GameBase and Custom are EXACT
            //    pixel resolutions ("set pixel w and y" means those pixels render); the
            //    finished frame is then scaled to fit the pane. Ratio fixes only the
            //    aspect (pixels fit the pane); Free follows the pane.
            int tw;
            int th;
            var game = _session.ActiveGame;
            switch (_settings.GameViewAspect)
            {
                case GameViewAspectMode.GameBase:
                    tw = game is not null ? Math.Max(16, game.DefaultWidth) : 1280;
                    th = game is not null ? Math.Max(16, game.DefaultHeight) : 720;
                    break;
                case GameViewAspectMode.Custom:
                    tw = Math.Clamp(_settings.CustomWidth, 16, 4096);
                    th = Math.Clamp(_settings.CustomHeight, 16, 4096);
                    break;
                case GameViewAspectMode.Ratio:
                {
                    var aw = Math.Max(1, _settings.AspectRatioW);
                    var ah = Math.Max(1, _settings.AspectRatioH);
                    var rfit = Math.Min(availW / (float)aw, availH / (float)ah);
                    tw = Math.Clamp((int)MathF.Round(aw * rfit), 160, 2560);
                    th = Math.Clamp((int)MathF.Round(ah * rfit), 120, 1440);
                    break;
                }
                default: // Free
                    tw = availW;
                    th = availH;
                    break;
            }
            var hysteresis = _settings.GameViewAspect is GameViewAspectMode.Ratio or GameViewAspectMode.Free ? 2 : 0;
            if (Math.Abs(tw - _desiredViewportSize.X) > hysteresis || Math.Abs(th - _desiredViewportSize.Y) > hysteresis)
                _desiredViewportSize = new int2(tw, th);

            // 2. Draw rect: the target's aspect fitted into the pane — black bars, never stretch.
            //    For exact modes this is a DOWNSCALED VIEW of the real framebuffer (2560 -> 807
            //    means you are zoomed out; the rendered pixels ARE 2560 wide).
            var exact = _settings.GameViewAspect is GameViewAspectMode.GameBase or GameViewAspectMode.Custom;
            var texFit = MathF.Min(availW / (float)tw, availH / (float)th);
            if (exact)
                texFit = MathF.Min(texFit, 1f);   // true pixels: never upscale — bars when the pane is bigger
            var drawW = Math.Max(64, (int)MathF.Round(tw * texFit));
            var drawH = Math.Max(64, (int)MathF.Round(th * texFit));

            var paneTopLeft = ImGui.GetCursorScreenPos();
            var drawList = ImGui.GetWindowDrawList();
            drawList.AddRectFilled(
                paneTopLeft,
                new BFloat2(paneTopLeft.X + availW, paneTopLeft.Y + availH),
                0xFF2B1B13u);

            if (_viewportTexId != 0 && _viewportTarget is not null)
            {
                var rw = (float)_viewportTarget.Width;
                var rh = (float)_viewportTarget.Height;
                var s = MathF.Min(drawW / rw, drawH / rh);
                var imgW = Math.Max(1, (int)MathF.Round(rw * s));
                var imgH = Math.Max(1, (int)MathF.Round(rh * s));
                var imgX = paneTopLeft.X + (availW - imgW) / 2f;
                var imgY = paneTopLeft.Y + (availH - imgH) / 2f;

                ImGui.SetCursorScreenPos(new BFloat2(imgX, imgY));
                _overlay.Image(_viewportTexId, new float2(imgW, imgH));

                if (_settings.GameViewAspect != GameViewAspectMode.Free)
                {
                    var tag = $"{tw} x {th} · {texFit * 100f:F0}%";
                    drawList.AddText(new BFloat2(paneTopLeft.X + 6f, paneTopLeft.Y + 4f),
                        PackColor(EditorTheme.Dim), tag);
                }

                var mouseScreen = ImGui.GetMousePos();
                var inside = mouseScreen.X >= imgX && mouseScreen.X < imgX + imgW &&
                             mouseScreen.Y >= imgY && mouseScreen.Y < imgY + imgH;
                if (inside)
                {
                    // screen -> TARGET pixels: exact at any zoom, including downscaled views
                    var relX = (mouseScreen.X - imgX) * (rw / imgW);
                    var relY = (mouseScreen.Y - imgY) * (rh / imgH);
                    _remappedMouse = new float2(relX, relY);
                }
                else
                {
                    _remappedMouse = null;
                }

                _viewportFocused = ImGui.IsWindowFocused() || ImGui.IsWindowHovered();
            }
            else
            {
                _viewportFocused = false;
                _remappedMouse = null;
            }
        }

        ImGui.End();
        ImGui.PopStyleVar();
    }

    // ------------------------------------------------------------------ Projects & SDK

    private void DrawProjectsWindow()
    {
        if (!ImGui.Begin("Projects & SDK", ref _showProjects))
        {
            ImGui.End();
            return;
        }

        if (ImGui.Button(_showNewProjectForm ? "Cancel" : "+ New"))
            _showNewProjectForm = !_showNewProjectForm;
        ImGui.SameLine();
        if (ImGui.Button("Open Folder..."))
        {
            var picked = SdkEnvironment.BrowseFolder();
            if (!string.IsNullOrEmpty(picked)) OpenAndLoadProject(picked);
        }
        ImGui.SameLine();
        if (ImGui.Button("Refresh"))
        {
            _sdk = SdkEnvironment.Probe();
            _projects.RefreshMetadata();
        }

        if (_showNewProjectForm)
        {
            ImGui.Separator();
            ImGui.TextColored(EditorTheme.Accent, "Create New AmoyFeels Project");
            ImGui.InputText("Name", _newProjName.Bytes);
            ImGui.InputText("Parent Dir", _newProjParent.Bytes);
            if (_sdk.Versions.Count > 0)
            {
                _newProjSdkIdx = Math.Clamp(_newProjSdkIdx, 0, _sdk.Versions.Count - 1);
                if (ImGui.BeginCombo("SDK", $"{_sdk.Versions[_newProjSdkIdx]}"))
                {
                    for (var i = 0; i < _sdk.Versions.Count; i++)
                    {
                        if (ImGui.Selectable($"{_sdk.Versions[i]}", i == _newProjSdkIdx))
                            _newProjSdkIdx = i;
                    }
                    ImGui.EndCombo();
                }
            }
            if (ImGui.Button("Create & Open"))
            {
                try
                {
                    var sdkVer = _sdk.Versions.Count > 0 ? _sdk.Versions[_newProjSdkIdx] : "0.1.0-ci.25";
                    var dir = SdkEnvironment.CreateNewProject(_newProjName.Value, _newProjParent.Value, sdkVer);
                    _newProjName.Set("");
                    _showNewProjectForm = false;
                    OpenAndLoadProject(dir);
                }
                catch (Exception ex)
                {
                    AddLog("error", $"Create project failed: {ex.Message}");
                }
            }
        }

        ImGui.Separator();
        ImGui.TextColored(EditorTheme.Accent, "Projects");

        ProjectEntry? toRemove = null;
        foreach (var p in _projects.Projects.ToArray())
        {
            var isActive = string.Equals(p.Path, _projects.ActivePath, StringComparison.OrdinalIgnoreCase);
            ImGui.PushID($"{p.Path}");

            if (isActive) ImGui.PushStyleColor(ImGuiCol.Text, EditorTheme.Accent);
            if (ImGui.Selectable($"{(isActive ? "* " : "  ")}{p.Name}  [{p.EngineVersion}]", isActive))
                OpenAndLoadProject(p.Path);
            if (isActive) ImGui.PopStyleColor();

            ImGui.TextColored(EditorTheme.Dim, $"  {p.Path}");

            // row click already loads; the rest lives behind two quiet buttons
            if (ImGui.Button("Standalone")) _session.LaunchStandalone(p);
            ImGui.SameLine();
            if (ImGui.Button("..."))
                ImGui.OpenPopup("rowctx");
            if (ImGui.BeginPopup("rowctx"))
            {
                if (ImGui.MenuItem("Open in IDE"))
                    SdkEnvironment.OpenIn(p.Path, _settings.DefaultIde);
                if (ImGui.MenuItem("Reveal in Finder"))
                    SdkEnvironment.OpenIn(p.Path, "folder");
                ImGui.Separator();
                if (ImGui.MenuItem("Remove from list"))
                    toRemove = p;
                ImGui.EndPopup();
            }

            if (_sdk.Versions.Count > 0 && p.EngineVersion != "source")
            {
                ImGui.SetNextItemWidth(145f);
                if (ImGui.BeginCombo("SDK##ver", $"{p.EngineVersion}"))
                {
                    foreach (var v in _sdk.Versions)
                    {
                        if (ImGui.Selectable($"{v}", v == p.EngineVersion))
                        {
                            try
                            {
                                SdkEnvironment.UpgradeProjectSdk(p.Path, v);
                                _projects.RefreshMetadata();
                                AddLog("info", $"Updated {p.Name} SDK pin -> {v}");
                                if (isActive) _session.TriggerHotReload(preservePlayState: false);
                            }
                            catch (Exception ex)
                            {
                                AddLog("error", $"SDK upgrade failed: {ex.Message}");
                            }
                        }
                    }
                    ImGui.EndCombo();
                }
            }

            ImGui.Separator();
            ImGui.PopID();
        }
        if (toRemove is not null) _projects.Remove(toRemove.Path);

        ImGui.SetNextItemWidth(-55f);
        ImGui.InputText("##addpath", _manualAddPath.Bytes);
        ImGui.SameLine();
        if (ImGui.Button("Add"))
        {
            var raw = _manualAddPath.Value.Trim();
            if (!string.IsNullOrEmpty(raw))
            {
                OpenAndLoadProject(raw);
                _manualAddPath.Set("");
            }
        }

        ImGui.Separator();
        ImGui.TextColored(EditorTheme.Accent, "SDK & Environment Health");
        ImGui.TextColored(_sdk.DotnetVersion is not null ? EditorTheme.Ok : EditorTheme.Bad,
            $".NET SDK: {_sdk.DotnetVersion ?? "missing"}");
        ImGui.TextColored(_sdk.FeedRegistered && _sdk.FeedMatches ? EditorTheme.Ok : EditorTheme.Warn,
            $"NuGet Feed: {(_sdk.FeedRegistered ? $"amoyfeels-local ({_sdk.FeedPackageCount} pkgs)" : "not registered")}");
        ImGui.TextColored(_sdk.VulkanOk ? EditorTheme.Ok : EditorTheme.Bad,
            $"Vulkan: {_sdk.VulkanStatus}");
        ImGui.TextColored(_sdk.AotReady ? EditorTheme.Ok : EditorTheme.Warn,
            $"AOT Toolchain: {(_sdk.AotReady ? "ready" : "missing")} | RID: {_sdk.HostRid}");

        ImGui.End();
    }

    // ------------------------------------------------------------------ Hierarchy

    private void DrawHierarchyWindow()
    {
        if (!ImGui.Begin("Hierarchy", ref _showHierarchy))
        {
            ImGui.End();
            return;
        }

        var g = _session.ActiveGame;
        if (g is null)
        {
            ImGui.TextColored(EditorTheme.Dim, "Load a project to inspect its live runtime hierarchy.");
            ImGui.End();
            return;
        }

        var rootFlags = ImGuiTreeNodeFlags.DefaultOpen | ImGuiTreeNodeFlags.OpenOnArrow | ImGuiTreeNodeFlags.SpanAvailWidth;
        if (_selectedNode == "Game") rootFlags |= ImGuiTreeNodeFlags.Selected;

        var rootOpen = ImGui.TreeNodeEx($"{g.Title}", rootFlags);
        if (ImGui.IsItemClicked()) { _selectedNode = "Game"; _selectedBusName = null; _selIsFile = false; }

        if (rootOpen)
        {
            DrawLeaf("Time");
            DrawLeaf("Renderer");

            var audioFlags = ImGuiTreeNodeFlags.DefaultOpen | ImGuiTreeNodeFlags.OpenOnArrow | ImGuiTreeNodeFlags.SpanAvailWidth;
            if (_selectedNode == "Audio") audioFlags |= ImGuiTreeNodeFlags.Selected;
            var audioOpen = ImGui.TreeNodeEx("Audio", audioFlags);
            if (ImGui.IsItemClicked()) { _selectedNode = "Audio"; _selectedBusName = null; _selIsFile = false; }
            if (audioOpen)
            {
                if (g.ActiveAudio is { } audio)
                {
                    foreach (var bus in audio.Buses)
                    {
                        var leafFlags = ImGuiTreeNodeFlags.Leaf | ImGuiTreeNodeFlags.NoTreePushOnOpen | ImGuiTreeNodeFlags.SpanAvailWidth;
                        if (_selectedNode == "Bus" && _selectedBusName == bus.Name)
                            leafFlags |= ImGuiTreeNodeFlags.Selected;
                        ImGui.TreeNodeEx($"Bus: {bus.Name}", leafFlags);
                        if (ImGui.IsItemClicked()) { _selectedNode = "Bus"; _selectedBusName = bus.Name; _selIsFile = false; }
                    }
                }
                ImGui.TreePop();
            }

            ImGui.TreePop();
        }

        ImGui.End();
    }

    private void DrawLeaf(string name)
    {
        var flags = ImGuiTreeNodeFlags.Leaf | ImGuiTreeNodeFlags.NoTreePushOnOpen | ImGuiTreeNodeFlags.SpanAvailWidth;
        if (_selectedNode == name) flags |= ImGuiTreeNodeFlags.Selected;
        ImGui.TreeNodeEx($"{name}", flags);
        if (ImGui.IsItemClicked()) { _selectedNode = name; _selectedBusName = null; _selIsFile = false; }
    }

    // ------------------------------------------------------------------ Inspector

    private void DrawInspectorWindow()
    {
        if (!ImGui.Begin("Inspector", ref _showInspector))
        {
            ImGui.End();
            return;
        }

        // the Inspector shows the LAST selected thing: a project file or an engine node
        if (_selIsFile && _selectedFilePath is { } file)
            DrawFileInspector(file);
        else
            DrawEngineInspector();

        ImGui.End();
    }

    private void DrawEngineInspector()
    {
        var g = _session.ActiveGame;
        if (g is null)
        {
            ImGui.TextColored(EditorTheme.Dim, "No game mounted.");
            ImGui.TextWrapped(_session.Mode == SessionMode.Error
                ? "The last load failed — the reason is in the Console. Press Retry Build & Reload in the Game View."
                : "Open a project in Projects & SDK to mount its live state here.");
            return;
        }

        const float labelX = 96f;
        void Row(string label, string value)
        {
            ImGui.TextColored(EditorTheme.Dim, label);
            ImGui.SameLine(labelX);
            ImGui.Text($"{value}");
        }
        void Head(string title)
        {
            ImGui.TextColored(EditorTheme.Dim, title);
            ImGui.SameLine(0, 8);
            ImGui.Separator();
        }
        void TimeSection()
        {
            var paused = g.IsGameplayPaused;
            if (ImGui.Checkbox("Paused", ref paused))
                g.IsGameplayPaused = paused;
            var scale = g.GameplayTimeScale;
            ImGui.SetNextItemWidth(-1f);
            if (ImGui.SliderFloat("Timescale", ref scale, 0f, 3f, "%.2fx"))
                g.GameplayTimeScale = scale;
            Row("Frame", $"{g.CurrentFrame}");
        }
        void BusControls(Bus bus)
        {
            var gain = bus.Gain;
            ImGui.SetNextItemWidth(-1f);
            if (ImGui.SliderFloat($"##gain{bus.Name}", ref gain, 0f, 1f, "%.2f"))
                bus.Gain = gain;
            var mute = bus.Mute;
            if (ImGui.Checkbox($"Mute##mute{bus.Name}", ref mute))
                bus.Mute = mute;
            ImGui.SameLine();
            var solo = bus.Solo;
            if (ImGui.Checkbox($"Solo##solo{bus.Name}", ref solo))
                bus.Solo = solo;
            ImGui.TextColored(EditorTheme.Dim, $"  effective {bus.EffectiveGain:F2}");
        }

        switch (_selectedNode)
        {
            case "Time":
                ImGui.TextColored(EditorTheme.Accent, "Time | gameplay clock");
                Head("Clock");
                TimeSection();
                break;

            case "Renderer":
                ImGui.TextColored(EditorTheme.Accent, "Renderer | Vulkan stats");
                Head("Last Frame");
                var rs = _renderer.Stats;
                Row("Draw Calls", $"{rs.DrawCalls}");
                Row("Batches", $"{rs.Batches}");
                Row("Sprites", $"{rs.SpritesDrawn}");
                Row("Tex Binds", $"{rs.TextureBinds}");
                Row("Vertices", $"{rs.Vertices}");
                Row("Indices", $"{rs.Indices}");
                Row("Present Mode", _renderer.PresentModeName);
                break;

            case "Audio" or "Bus":
                var inBus = _selectedNode == "Bus" && _selectedBusName is not null;
                ImGui.TextColored(EditorTheme.Accent, inBus ? $"Bus | {_selectedBusName}" : "Audio | mixer");
                Head("Mixer");
                var audio = g.ActiveAudio;
                if (audio is null)
                {
                    ImGui.TextColored(EditorTheme.Dim, "Not touched by the game yet.");
                    break;
                }
                Row("Silent", audio.Silent ? "yes" : "no");
                if (inBus && audio.FindBus(_selectedBusName!) is { } bus)
                    BusControls(bus);
                else
                    foreach (var b in audio.Buses)
                    {
                        ImGui.TextColored(EditorTheme.Dim, b.Name);
                        BusControls(b);
                    }
                break;

            default: // the Game root
                ImGui.TextColored(EditorTheme.Accent, $"Game | {g.Title}");
                Head("Session");
                var (modeCol, modeLbl) = _session.Mode switch
                {
                    SessionMode.Playing => (EditorTheme.Ok, "Playing"),
                    SessionMode.EditPreview => (EditorTheme.Accent, "Edit Preview"),
                    SessionMode.Paused => (EditorTheme.Warn, "Paused"),
                    SessionMode.Building => (EditorTheme.Warn, "Building"),
                    SessionMode.Error => (EditorTheme.Bad, "Error"),
                    _ => (EditorTheme.Dim, "Idle"),
                };
                ImGui.TextColored(EditorTheme.Dim, "Mode");
                ImGui.SameLine(labelX);
                ImGui.TextColored(modeCol, modeLbl);
                Row("Reloads", $"{_session.ReloadCount}");
                Row("Last Build", $"{_session.LastBuildSeconds:F2}s");
                Head("Viewport");
                Row("Design Size", $"{g.DefaultWidth} x {g.DefaultHeight}");
                Row("Viewport", $"{_desiredViewportSize.X} x {_desiredViewportSize.Y}");
                Row("Aspect", _settings.GameViewAspect switch
                {
                    GameViewAspectMode.GameBase => "Game Base",
                    GameViewAspectMode.Ratio => $"{_settings.AspectRatioW}:{_settings.AspectRatioH}",
                    GameViewAspectMode.Custom => $"{_settings.CustomWidth} x {_settings.CustomHeight}",
                    _ => "Free",
                });
                Head("Time");
                TimeSection();
                break;
        }
    }

    private void DrawFileInspector(string file)
    {
        ImGui.TextColored(EditorTheme.Accent, $"File | {Path.GetFileName(file)}");
        ImGui.PushStyleColor(ImGuiCol.Text, EditorTheme.Dim);
        ImGui.TextWrapped($"{file}");
        ImGui.PopStyleColor();

        FileInfo fi;
        try { fi = new FileInfo(file); }
        catch
        {
            ImGui.TextColored(EditorTheme.Bad, "Unreadable path.");
            return;
        }

        const float labelX = 96f;
        void Row(string label, string value)
        {
            ImGui.TextColored(EditorTheme.Dim, label);
            ImGui.SameLine(labelX);
            ImGui.Text($"{value}");
        }

        Row("Size", HumanBytes(fi.Length));
        Row("Modified", fi.LastWriteTime.ToString("yyyy-MM-dd HH:mm"));

        if (ImGui.Button("Open in IDE"))
            SdkEnvironment.OpenIn(file, _settings.DefaultIde);
        ImGui.SameLine();
        if (ImGui.Button("Reveal"))
            SdkEnvironment.OpenIn(file, "folder");
        ImGui.Separator();

        var ext = Path.GetExtension(file).ToLowerInvariant();
        if (PreviewImageExt.Contains(ext))
        {
            if (_previewImageError is not null)
                ImGui.TextColored(EditorTheme.Bad, $"Image failed to load: {_previewImageError}");
            else if (_previewImageTex == 0)
                ImGui.TextColored(EditorTheme.Dim, "Loading image…");
            else
            {
                var avail = ImGui.GetContentRegionAvail();
                var w = (float)_previewImageSize.X;
                var h = (float)_previewImageSize.Y;
                var s = MathF.Min(MathF.Min(avail.X / MathF.Max(1f, w), avail.Y / MathF.Max(1f, h)), 8f);
                _overlay.Image(_previewImageTex, new float2(MathF.Max(1f, w * s), MathF.Max(1f, h * s)));
                ImGui.TextColored(EditorTheme.Dim, $"{_previewImageSize.X} x {_previewImageSize.Y} px");
            }
        }
        else if (PreviewAudioExt.Contains(ext))
        {
            var playing = _previewMusic is { IsPlaying: true };
            if (ImGui.Button(playing ? "Stop" : "Play"))
            {
                if (playing)
                    StopPreviewAudio();
                else
                {
                    _previewAudioDevice ??= new Audio();
                    _previewMusic = _previewAudioDevice.Music;
                    if (_previewMusic is { } m)
                    {
                        _previewAudioPath = file;
                        m.Play(file, loop: false);
                    }
                    else
                        ImGui.TextColored(EditorTheme.Warn, "No audio device available.");
                }
            }
            ImGui.SameLine();
            ImGui.TextColored(EditorTheme.Dim, playing ? "playing…" : "preview");
            if (ext == ".wav" && TryReadWavInfo(file, out var w))
            {
                Row("Channels", $"{w.Channels}");
                Row("Sample Rate", $"{w.Rate} Hz");
                Row("Bits", $"{w.Bits}");
                Row("Duration", w.Duration);
            }
        }
        else if (PreviewTextExt.Contains(ext))
        {
            ImGui.BeginChild("FileTextPreview", new BFloat2(0, 0));
            ImGui.Text($"{_previewText}");
            if (_previewTextTruncated)
                ImGui.TextColored(EditorTheme.Dim, "… truncated at 256 KB");
            ImGui.EndChild();
        }
        else
        {
            ImGui.TextColored(EditorTheme.Dim, $"No preview for {ext} files — use Open in IDE.");
        }
    }

    private void TickFilePreview()
    {
        var file = _selIsFile ? _selectedFilePath : null;

        if (_previewAudioPath is { } playing && playing != file)
            StopPreviewAudio();
        if (file is null || !PreviewImageExt.Contains(Path.GetExtension(file).ToLowerInvariant()))
            FreePreviewImage();
        if (file is null)
        {
            _previewTextPath = null;
            return;
        }

        var ext = Path.GetExtension(file).ToLowerInvariant();
        if (PreviewImageExt.Contains(ext) && _previewImagePath != file)
        {
            FreePreviewImage();
            _previewImageError = null;
            try
            {
                var t = TextureLoader.Load(file);
                _previewImageTexture = _renderer.CreateTexture2D(t.Width, t.Height, t.Rgba);
                _previewImageTex = _overlay.RegisterTexture(_previewImageTexture);
                _previewImageSize = new int2(t.Width, t.Height);
                _previewImagePath = file;
            }
            catch (Exception ex)
            {
                _previewImagePath = file;
                _previewImageTexture = null;
                _previewImageTex = 0;
                _previewImageError = ex.Message;
            }
        }

        if (PreviewTextExt.Contains(ext) && _previewTextPath != file)
        {
            try
            {
                const int cap = 256 * 1024;
                using var fs = File.OpenRead(file);
                var len = (int)Math.Min(fs.Length, cap);
                var buf = new byte[len];
                fs.ReadExactly(buf, 0, len);
                _previewText = System.Text.Encoding.UTF8.GetString(buf);
                _previewTextTruncated = fs.Length > cap;
            }
            catch (Exception ex)
            {
                _previewText = $"<unreadable: {ex.Message}>";
                _previewTextTruncated = false;
            }
            _previewTextPath = file;
        }
    }

    private void FreePreviewImage()
    {
        if (_previewImageTexture is { } tex)
        {
            if (_previewImageTex != 0) _overlay.UnregisterTexture(_previewImageTex);
            _renderer.DestroyTexture2D(tex);
            _previewImageTexture = null;
            _previewImageTex = 0;
            _previewImageSize = default;
        }
        _previewImagePath = null;
    }

    private void StopPreviewAudio()
    {
        _previewMusic?.Stop();
        _previewMusic = null;
        _previewAudioPath = null;
    }

    private static bool TryReadWavInfo(string path, out (int Channels, int Rate, int Bits, string Duration) info)
    {
        info = default;
        try
        {
            using var fs = File.OpenRead(path);
            Span<byte> b = stackalloc byte[44];
            if (fs.Read(b) < 44 || b[0] != (byte)'R' || b[1] != (byte)'I') return false;
            var ch = b[22] | (b[23] << 8);
            var rate = b[24] | (b[25] << 8) | (b[26] << 16) | (b[27] << 24);
            var bits = b[34] | (b[35] << 8);
            if (ch == 0 || rate == 0) return false;
            var bytesPerSec = rate * ch * Math.Max(1, bits / 8);
            info = (ch, rate, bits, TimeSpan.FromSeconds((fs.Length - 44) / (double)bytesPerSec).ToString(@"mm\:ss"));
            return true;
        }
        catch { return false; }
    }

    private static string HumanBytes(long n) => n switch
    {
        >= 1 << 20 => $"{n / (1024f * 1024f):F1} MB",
        >= 1 << 10 => $"{n / 1024f:F1} KB",
        _ => $"{n} B",
    };

    // ------------------------------------------------------------------ Project Files

    private void DrawFilesWindow()
    {
        if (!ImGui.Begin("Project Files", ref _showFiles))
        {
            ImGui.End();
            return;
        }

        var active = _projects.Active;
        if (active is null || !Directory.Exists(active.Path))
        {
            ImGui.TextColored(EditorTheme.Dim, "Select a project to browse its files.");
            ImGui.End();
            return;
        }

        ImGui.SetNextItemWidth(-1f);
        ImGui.InputText("##filefilter", _fileFilter.Bytes);
        var filter = _fileFilter.Value.Trim();

        ImGui.BeginChild("FileTree", new BFloat2(0, 0));
        DrawDirectoryNode(active.Path, filter, 0);
        ImGui.EndChild();

        ImGui.End();
    }

    private void DrawDirectoryNode(string dir, string filter, int depth)
    {
        if (depth > 6) return;
        IEnumerable<string> subdirs;
        IEnumerable<string> files;
        try
        {
            subdirs = Directory.EnumerateDirectories(dir).OrderBy(Path.GetFileName, StringComparer.OrdinalIgnoreCase);
            files = Directory.EnumerateFiles(dir).OrderBy(Path.GetFileName, StringComparer.OrdinalIgnoreCase);
        }
        catch { return; }

        foreach (var d in subdirs)
        {
            var name = Path.GetFileName(d);
            if (name is "bin" or "obj" or ".git" or ".vs" or "node_modules") continue;
            if (ImGui.TreeNodeEx($"{name}/", ImGuiTreeNodeFlags.SpanAvailWidth))
            {
                DrawDirectoryNode(d, filter, depth + 1);
                ImGui.TreePop();
            }
        }

        foreach (var f in files)
        {
            var name = Path.GetFileName(f);
            if (!string.IsNullOrEmpty(filter) && !name.Contains(filter, StringComparison.OrdinalIgnoreCase))
                continue;
            var selected = string.Equals(_selectedFilePath, f, StringComparison.OrdinalIgnoreCase);
            if (ImGui.Selectable($"{name}", selected))
            {
                _selectedFilePath = f;
                _selIsFile = true;
            }
        }
    }

    private void DrawProfilerWindow()
    {
        if (!ImGui.Begin("Profiler", ref _showProfiler))
        {
            ImGui.End();
            return;
        }

        var rs = _renderer.Stats;
        var memMb = GC.GetTotalMemory(false) / 1_000_000.0;
        ImGui.TextColored(EditorTheme.Accent, $"{_smoothedFps:F1} FPS  |  {_lastFrameMs:F2} ms  |  Heap {memMb:F1} MB");
        ImGui.Text($"Draws: {rs.DrawCalls}  |  Batches: {rs.Batches}  |  Sprites: {rs.SpritesDrawn}  |  Verts: {rs.Vertices}");

        ImGui.PlotLines("FPS", _fpsHist, _histCursor, $"{_smoothedFps:F0} fps", 0f, 144f, new BFloat2(-1, 64));
        ImGui.PlotLines("Frame ms", _msHist, _histCursor, $"{_lastFrameMs:F1} ms", 0f, 33.3f, new BFloat2(-1, 64));

        ImGui.End();
    }

    // ------------------------------------------------------------------ Console

    private void DrawConsoleWindow()
    {
        if (!ImGui.Begin("Console", ref _showConsole))
        {
            ImGui.End();
            return;
        }

        if (ImGui.Button("Clear"))
        {
            lock (_logGate) _logs.Clear();
        }
        ImGui.SameLine();
        ImGui.Checkbox("Auto-scroll", ref _logAutoScroll);
        ImGui.SameLine(0, 16);
        ImGui.Checkbox("Info", ref _logInfo);
        ImGui.SameLine();
        ImGui.Checkbox("Warn", ref _logWarn);
        ImGui.SameLine();
        ImGui.Checkbox("Error", ref _logError);
        ImGui.Separator();

        ImGui.BeginChild("ConsoleScroll", new BFloat2(0, 0));
        ConsoleLine[] snap;
        lock (_logGate) snap = [.. _logs];
        foreach (var l in snap)
        {
            var show = l.Level switch
            {
                "error" => _logError,
                "warn" => _logWarn,
                _ => _logInfo,
            };
            if (!show) continue;
            var col = l.Level switch
            {
                "error" => EditorTheme.Bad,
                "warn" => EditorTheme.Warn,
                _ => EditorTheme.Dim,
            };
            ImGui.TextColored(EditorTheme.Dim, $"[{l.Time}]");
            ImGui.SameLine();
            ImGui.TextColored(col, $"{l.Text}");
        }
        if (_logAutoScroll && ImGui.GetScrollY() >= ImGui.GetScrollMaxY() - 20f)
            ImGui.SetScrollHereY(1f);
        ImGui.EndChild();

        ImGui.End();
    }

    // ------------------------------------------------------------------ Build & Ship

    private void DrawShipWindow()
    {
        if (!ImGui.Begin("Build & Ship", ref _showShip))
        {
            ImGui.End();
            return;
        }

        var active = _projects.Active;
        if (active is null)
        {
            ImGui.TextColored(EditorTheme.Dim, "No active project.");
            ImGui.TextWrapped("Open or create one in Projects & SDK (Window menu) — then ship it from here.");
            ImGui.End();
            return;
        }

        ImGui.TextColored(EditorTheme.Accent, $"Publish {active.Name}");
        ImGui.TextColored(EditorTheme.Dim, $"{active.Path}");
        ImGui.Separator();

        if (ImGui.BeginCombo("Target RID", $"{_rids[_shipRidIdx]}"))
        {
            for (var i = 0; i < _rids.Length; i++)
            {
                if (ImGui.Selectable($"{_rids[i]}", i == _shipRidIdx))
                    _shipRidIdx = i;
            }
            ImGui.EndCombo();
        }
        ImGui.Checkbox("Hardened NativeAOT (zero IL, stripped symbols)", ref _shipHardened);

        if (!_shipping && ImGui.Button("Build & Ship Release"))
        {
            _shipping = true;
            var rid = _rids[_shipRidIdx];
            var hardened = _shipHardened;
            _shipStatus = $"Publishing {active.Name} for {rid}...";
            AddLog("info", _shipStatus);
            _ = SdkEnvironment.ShipProjectAsync(active.Path, rid, hardened, line => AddLog("info", "[ship] " + line))
                .ContinueWith(t =>
                {
                    var (ok, code, outDir, _) = t.Result;
                    _shipStatus = ok ? $"Succeeded -> {outDir}" : $"Failed (exit {code}) - see Console";
                    AddLog(ok ? "info" : "error", _shipStatus);
                    _shipping = false;
                });
        }
        else if (_shipping)
        {
            ImGui.TextColored(EditorTheme.Warn, "Publishing NativeAOT release... (check Console)");
        }

        if (!string.IsNullOrEmpty(_shipStatus))
            ImGui.TextWrapped($"{_shipStatus}");

        ImGui.End();
    }

    // ------------------------------------------------------------------ Editor Settings

    private void DrawSettingsWindow()
    {
        if (!ImGui.Begin("Editor Settings", ref _showSettings))
        {
            ImGui.End();
            return;
        }

        var dirty = false;

        ImGui.TextColored(EditorTheme.Accent, "Workspace Layout Presets");
        ImGui.TextColored(EditorTheme.Dim, "Switch docked window arrangements instantly:");
        foreach (var preset in Enum.GetValues<LayoutPresetKind>())
        {
            var active = _settings.LayoutPreset == preset;
            if (active) ImGui.PushStyleColor(ImGuiCol.Button, EditorTheme.AccentDim);
            if (ImGui.Button(LayoutPresets.Label(preset)))
                RequestLayoutPreset(preset);
            if (active) ImGui.PopStyleColor();
            if (preset != LayoutPresetKind.ProjectsHub)
                ImGui.SameLine();
        }
        if (ImGui.Button("Save Custom Layout"))
        {
            ImGui.SaveIniSettingsToDisk($"{_layoutPath}");
            AddLog("info", "Saved current layout to editor-layout.ini.");
        }

        ImGui.Separator();
        ImGui.TextColored(EditorTheme.Accent, "Appearance");

        if (ImGui.BeginCombo("Theme", $"{_settings.Theme}"))
        {
            foreach (var t in Enum.GetValues<EditorThemeKind>())
            {
                if (ImGui.Selectable($"{t}", _settings.Theme == t))
                {
                    _settings.Theme = t;
                    EditorTheme.Apply(_settings);
                    dirty = true;
                }
            }
            ImGui.EndCombo();
        }

        var scale = _settings.UiScale;
        if (ImGui.SliderFloat("UI Scale", ref scale, 0.85f, 1.65f))
        {
            _settings.UiScale = scale;
            EditorTheme.Apply(_settings);
            dirty = true;
        }

        var rounding = _settings.WindowRounding;
        if (ImGui.SliderFloat("Corner Rounding", ref rounding, 0f, 10f))
        {
            _settings.WindowRounding = rounding;
            EditorTheme.Apply(_settings);
            dirty = true;
        }

        ImGui.Separator();
        ImGui.TextColored(EditorTheme.Accent, "Workflow & Hot Reload");

        var hot = _settings.AutoHotReload;
        if (ImGui.Checkbox("Auto Hot Reload when .cs files are saved", ref hot))
        {
            _settings.AutoHotReload = hot;
            _session.AutoHotReload = hot;
            dirty = true;
        }

        var debounceF = (float)_settings.HotReloadDebounceMs;
        if (ImGui.SliderFloat("Hot Reload Debounce (ms)", ref debounceF, 100f, 1500f))
        {
            _settings.HotReloadDebounceMs = (int)debounceF;
            _session.HotReloadDebounceMs = (int)debounceF;
            dirty = true;
        }

        var pixel = _settings.DefaultPixelPerfect;
        if (ImGui.Checkbox("Default Game View to Pixel-Perfect filtering", ref pixel))
        {
            _settings.DefaultPixelPerfect = pixel;
            _viewportNearest = pixel;
            ReRegisterViewportTexture();
            dirty = true;
        }

        var autoLoad = _settings.AutoLoadLastProject;
        if (ImGui.Checkbox("Auto-load active project on Editor startup", ref autoLoad))
        {
            _settings.AutoLoadLastProject = autoLoad;
            dirty = true;
        }

        ImGui.Separator();
        ImGui.TextColored(EditorTheme.Accent, "External Tools");

        if (ImGui.BeginCombo("Default Code Editor", $"{_settings.DefaultIde}"))
        {
            foreach (var ide in _ides)
            {
                if (ImGui.Selectable($"{ide}", _settings.DefaultIde == ide))
                {
                    _settings.DefaultIde = ide;
                    dirty = true;
                }
            }
            ImGui.EndCombo();
        }

        ImGui.InputText("Default Projects Dir", _settingsProjDir.Bytes);
        if (ImGui.Button("Apply Projects Dir"))
        {
            _settings.DefaultProjectsDir = _settingsProjDir.Value.Trim();
            _newProjParent.Set(_settings.DefaultProjectsDir);
            dirty = true;
        }

        ImGui.Separator();
        if (ImGui.Button("Reset All Settings & Layout"))
        {
            _settings.ResetDefaults();
            _settingsProjDir.Set(_settings.DefaultProjectsDir);
            _newProjParent.Set(_settings.DefaultProjectsDir);
            _session.AutoHotReload = _settings.AutoHotReload;
            _session.HotReloadDebounceMs = _settings.HotReloadDebounceMs;
            _viewportNearest = _settings.DefaultPixelPerfect;
            ReRegisterViewportTexture();
            EditorTheme.Apply(_settings);
            RequestLayoutPreset(LayoutPresetKind.Studio);
            AddLog("info", "Reset Editor Settings and workspace layout to defaults.");
        }

        if (dirty)
            _settings.Save();

        ImGui.End();
    }

    // ------------------------------------------------------------------ Helpers

    private void OpenAndLoadProject(string path)
    {
        try
        {
            var entry = _projects.AddProject(path);
            _selectedFilePath = null;
            _selIsFile = false;
            _session.LoadProject(entry, startPlaying: false);
        }
        catch (Exception ex)
        {
            AddLog("error", $"Failed to open project: {ex.Message}");
        }
    }

    private void EnsureViewportTarget(int2 size)
    {
        if (_viewportTexId != 0)
        {
            _overlay.UnregisterTexture(_viewportTexId);
            _viewportTexId = 0;
        }
        if (_viewportTarget is not null)
        {
            _renderer.DestroyRenderTarget(_viewportTarget);
            _viewportTarget = null;
        }

        _viewportTarget = _renderer.CreateRenderTarget(Math.Max(16, size.X), Math.Max(16, size.Y));
        _viewportTexId = _overlay.RegisterTexture(_viewportTarget, nearest: _viewportNearest);
    }

    private void ReRegisterViewportTexture()
    {
        if (_viewportTarget is null) return;
        if (_viewportTexId != 0) _overlay.UnregisterTexture(_viewportTexId);
        _viewportTexId = _overlay.RegisterTexture(_viewportTarget, nearest: _viewportNearest);
    }

    public void Dispose()
    {
        StopPreviewAudio();
        _previewAudioDevice?.Dispose();
        _previewAudioDevice = null;
        FreePreviewImage();
        _session.Dispose();
        if (_viewportTexId != 0)
        {
            _overlay.UnregisterTexture(_viewportTexId);
            _viewportTexId = 0;
        }
        if (_viewportTarget is not null)
        {
            _renderer.DestroyRenderTarget(_viewportTarget);
            _viewportTarget = null;
        }
    }
}
