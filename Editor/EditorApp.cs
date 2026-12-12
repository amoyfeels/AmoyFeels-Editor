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
    private string _selectedFilePreview = "";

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

    public void UpdateBeforeFrame(float realDelta)
    {
        TickLayoutPersistence(realDelta);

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

    private void DrawAspectToolbar()
    {
        ImGui.SameLine(0, 14);
        ImGui.SetNextItemWidth(132f);
        var mode = _settings.GameViewAspect;
        if (ImGui.BeginCombo("##aspectMode", AspectModeLabel(mode)))
        {
            foreach (var m in Enum.GetValues<GameViewAspectMode>())
            {
                if (ImGui.Selectable(AspectModeLabel(m), m == mode) && m != mode)
                {
                    _settings.GameViewAspect = m;
                    _settings.Save();
                }
            }
            ImGui.EndCombo();
        }

        if (mode == GameViewAspectMode.Ratio)
        {
            ImGui.SetNextItemWidth(118f);
            var idx = Array.FindIndex(s_aspectTemplates, t => t.W == _settings.AspectRatioW && t.H == _settings.AspectRatioH);
            var cur = idx >= 0 ? s_aspectTemplates[idx].Label : $"{_settings.AspectRatioW}:{_settings.AspectRatioH}";
            if (ImGui.BeginCombo("##aspectRatio", cur))
            {
                foreach (var t in s_aspectTemplates)
                {
                    var selected = t.W == _settings.AspectRatioW && t.H == _settings.AspectRatioH;
                    if (ImGui.Selectable(t.Label, selected) && !selected)
                    {
                        _settings.AspectRatioW = t.W;
                        _settings.AspectRatioH = t.H;
                        _settings.Save();
                    }
                }
                ImGui.EndCombo();
            }
        }
        else if (mode == GameViewAspectMode.Custom)
        {
            ImGui.TextColored(EditorTheme.Dim, "px");
            ImGui.SameLine(0, 6);
            ImGui.SetNextItemWidth(84f);
            var w = _settings.CustomWidth;
            if (ImGui.InputInt("##aspectW", ref w) && w != _settings.CustomWidth)
            {
                _settings.CustomWidth = Math.Clamp(w, 16, 8192);
                _settings.Save();
            }
            ImGui.SameLine(0, 6);
            ImGui.TextColored(EditorTheme.Dim, "x");
            ImGui.SameLine(0, 6);
            ImGui.SetNextItemWidth(84f);
            var h = _settings.CustomHeight;
            if (ImGui.InputInt("##aspectH", ref h) && h != _settings.CustomHeight)
            {
                _settings.CustomHeight = Math.Clamp(h, 16, 8192);
                _settings.Save();
            }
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

        var modeText = _session.Mode switch
        {
            SessionMode.EditPreview => "EDIT PREVIEW (First Frame | Audio Muted)",
            SessionMode.Playing => "PLAYING LIVE (Click viewport for input | Esc to Stop)",
            SessionMode.Paused => "PAUSED (Use Step or Resume)",
            SessionMode.Building => "BUILDING PROJECT...",
            SessionMode.Error => "CRASH / BUILD ERROR",
            _ => "NO PROJECT LOADED",
        };
        var modeCol = _session.Mode switch
        {
            SessionMode.Playing => EditorTheme.Ok,
            SessionMode.EditPreview => EditorTheme.Accent,
            SessionMode.Paused or SessionMode.Building => EditorTheme.Warn,
            SessionMode.Error => EditorTheme.Bad,
            _ => EditorTheme.Dim,
        };
        ImGui.TextColored(modeCol, $"{modeText}");

        ImGui.SameLine(0, 14);
        var nearest = _viewportNearest;
        if (ImGui.Checkbox("Pixel-Perfect", ref nearest))
        {
            _viewportNearest = nearest;
            ReRegisterViewportTexture();
        }
        DrawAspectToolbar();

        ImGui.SameLine(0, 10);
        if (_viewportTarget is not null)
        {
            ImGui.TextColored(EditorTheme.Dim, $"{_viewportTarget.Width}x{_viewportTarget.Height} | {_smoothedFps:F0} FPS");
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
            // 1. Resolve the aspect the viewport must honor (W,H in arbitrary units).
            int aw;
            int ah;
            var game = _session.ActiveGame;
            switch (_settings.GameViewAspect)
            {
                case GameViewAspectMode.GameBase:
                    aw = game is not null ? Math.Max(1, game.DefaultWidth) : 1280;
                    ah = game is not null ? Math.Max(1, game.DefaultHeight) : 720;
                    break;
                case GameViewAspectMode.Ratio:
                    aw = Math.Max(1, _settings.AspectRatioW);
                    ah = Math.Max(1, _settings.AspectRatioH);
                    break;
                case GameViewAspectMode.Custom:
                    aw = Math.Max(16, _settings.CustomWidth);
                    ah = Math.Max(16, _settings.CustomHeight);
                    break;
                default: // Free — the pane itself defines the aspect (legacy behavior)
                    aw = availW;
                    ah = availH;
                    break;
            }

            // 2. Fit the aspect inside the pane (letterbox; Custom never upscales past 1:1).
            var fit = Math.Min(availW / (float)aw, availH / (float)ah);
            if (_settings.GameViewAspect == GameViewAspectMode.Custom)
                fit = Math.Min(fit, 1f);
            var drawW = Math.Max(64, (int)MathF.Round(aw * fit));
            var drawH = Math.Max(64, (int)MathF.Round(ah * fit));

            // 3. The game renders into a target of the drawn size (clamped to sane bounds).
            var targetW = Math.Clamp(drawW, 160, 2560);
            var targetH = Math.Clamp(drawH, 120, 1440);
            if (Math.Abs(targetW - _desiredViewportSize.X) >= 2 || Math.Abs(targetH - _desiredViewportSize.Y) >= 2)
                _desiredViewportSize = new int2(targetW, targetH);

            var paneTopLeft = ImGui.GetCursorScreenPos();
            var drawList = ImGui.GetWindowDrawList();
            drawList.AddRectFilled(
                paneTopLeft,
                new BFloat2(paneTopLeft.X + availW, paneTopLeft.Y + availH),
                0xFF000000u);

            if (_viewportTexId != 0 && _viewportTarget is not null)
            {
                // 4. Draw at the TARGET's true aspect (a one-frame-lagged target letterboxes
                //    instead of stretching), centred inside the fitted rect.
                var tw = _viewportTarget.Width;
                var th = _viewportTarget.Height;
                var texFit = Math.Min(drawW / (float)tw, drawH / (float)th);
                var imgW = Math.Max(1, (int)MathF.Round(tw * texFit));
                var imgH = Math.Max(1, (int)MathF.Round(th * texFit));
                var imgX = paneTopLeft.X + (availW - imgW) / 2f;
                var imgY = paneTopLeft.Y + (availH - imgH) / 2f;

                ImGui.SetCursorScreenPos(new BFloat2(imgX, imgY));
                _overlay.Image(_viewportTexId, new float2(imgW, imgH));

                var mouseScreen = ImGui.GetMousePos();
                var inside = mouseScreen.X >= imgX && mouseScreen.X < imgX + imgW &&
                             mouseScreen.Y >= imgY && mouseScreen.Y < imgY + imgH;
                if (inside)
                {
                    var relX = (mouseScreen.X - imgX) * (tw / (float)imgW);
                    var relY = (mouseScreen.Y - imgY) * (th / (float)imgH);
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
        if (ImGui.IsItemClicked()) { _selectedNode = "Game"; _selectedBusName = null; }

        if (rootOpen)
        {
            DrawLeaf("Time");
            DrawLeaf("Renderer");

            var audioFlags = ImGuiTreeNodeFlags.DefaultOpen | ImGuiTreeNodeFlags.OpenOnArrow | ImGuiTreeNodeFlags.SpanAvailWidth;
            if (_selectedNode == "Audio") audioFlags |= ImGuiTreeNodeFlags.Selected;
            var audioOpen = ImGui.TreeNodeEx("Audio", audioFlags);
            if (ImGui.IsItemClicked()) { _selectedNode = "Audio"; _selectedBusName = null; }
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
                        if (ImGui.IsItemClicked()) { _selectedNode = "Bus"; _selectedBusName = bus.Name; }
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
        if (ImGui.IsItemClicked()) { _selectedNode = name; _selectedBusName = null; }
    }

    // ------------------------------------------------------------------ Inspector

    private void DrawInspectorWindow()
    {
        if (!ImGui.Begin("Inspector", ref _showInspector))
        {
            ImGui.End();
            return;
        }

        var g = _session.ActiveGame;
        if (g is null)
        {
            // cause + next action, never a dead end
            ImGui.TextColored(EditorTheme.Dim, "No game mounted.");
            ImGui.TextWrapped(_session.Mode == SessionMode.Error
                ? "The last load failed — the reason is in the Console. Press Retry Build & Reload in the Game View."
                : "Open a project in Projects & SDK to mount its live state here.");
            ImGui.End();
            return;
        }

        const float labelX = 96f;   // the value column: dim labels left, bright values right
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

        ImGui.TextColored(EditorTheme.Accent, $"Game | {g.Title}");   // the one accent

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
        ImGui.TextColored(modeCol, modeLbl);   // colored = a real state signal
        Row("Reloads", $"{_session.ReloadCount}");
        Row("Last Build", $"{_session.LastBuildSeconds:F2}s");
        Row("Frame", $"{g.CurrentFrame}");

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
        var paused = g.IsGameplayPaused;
        if (ImGui.Checkbox("Paused", ref paused))
            g.IsGameplayPaused = paused;
        var scale = g.GameplayTimeScale;
        ImGui.SetNextItemWidth(-1f);
        if (ImGui.SliderFloat("Timescale", ref scale, 0f, 3f, "%.2fx"))
            g.GameplayTimeScale = scale;

        Head("Audio");
        var audio = g.ActiveAudio;
        if (audio is null)
            ImGui.TextColored(EditorTheme.Dim, "Not touched by the game yet.");
        else
        {
            Row("Silent", audio.Silent ? "yes" : "no");
            Row("Buses", $"{audio.Buses.Count()}");

            if (_selectedNode == "Bus" && _selectedBusName is not null &&
                g.ActiveAudio?.FindBus(_selectedBusName) is { } bus)
            {
                ImGui.TextColored(EditorTheme.Dim, $"bus | {bus.Name}");
                var gain = bus.Gain;
                ImGui.SetNextItemWidth(-1f);
                if (ImGui.SliderFloat("Gain", ref gain, 0f, 1f, "%.2f"))
                    bus.Gain = gain;
                var mute = bus.Mute;
                if (ImGui.Checkbox("Mute", ref mute))
                    bus.Mute = mute;
                var solo = bus.Solo;
                if (ImGui.Checkbox("Solo", ref solo))
                    bus.Solo = solo;
                Row("Effective", $"{bus.EffectiveGain:F2}");
            }
        }

        ImGui.End();
    }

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

        ImGui.BeginChild("FileTree", new BFloat2(0, _selectedFilePath is null ? 0 : 180));
        DrawDirectoryNode(active.Path, filter, 0);
        ImGui.EndChild();

        if (_selectedFilePath is not null)
        {
            ImGui.Separator();
            ImGui.TextColored(EditorTheme.Accent, $"{Path.GetFileName(_selectedFilePath)}");
            ImGui.SameLine();
            if (ImGui.Button("Open in IDE"))
                SdkEnvironment.OpenIn(_selectedFilePath, _settings.DefaultIde);
            ImGui.BeginChild("FilePreview", new BFloat2(0, 0));
            ImGui.TextWrapped($"{_selectedFilePreview}");
            ImGui.EndChild();
        }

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
                LoadFilePreview(f);
            }
        }
    }

    private void LoadFilePreview(string path)
    {
        try
        {
            var ext = Path.GetExtension(path).ToLowerInvariant();
            if (ext is ".cs" or ".csproj" or ".md" or ".txt" or ".json" or ".xml" or ".csv" or ".ini" or ".yml" or ".yaml" or ".py" or ".sh" or ".tmx" or ".tmj")
            {
                var info = new FileInfo(path);
                if (info.Length > 128 * 1024)
                    _selectedFilePreview = $"({info.Length / 1024} KB - too large for inline preview)";
                else
                    _selectedFilePreview = File.ReadAllText(path);
            }
            else
            {
                var info = new FileInfo(path);
                _selectedFilePreview = $"Binary file ({info.Length:N0} bytes)";
            }
        }
        catch (Exception ex)
        {
            _selectedFilePreview = $"Error reading file: {ex.Message}";
        }
    }

    // ------------------------------------------------------------------ Profiler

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
            _selectedFilePreview = "";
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
