using System.Diagnostics;
using AmoyFeels;
using AmoyFeels.Editor;
using Brutal.ImGuiApi;

// Ensure KosmicKrisp Vulkan loader is preloaded on macOS Apple Silicon before GLFW/Vulkan init.
VulkanBootstrap.EnsureLoaded();

// editor-side diagnostics: panics + breadcrumbs land in ./crash-reports (same law as games)
CrashReporter.AutoAttach("AmoyFeels Editor");

using var window = new AppWindow("AmoyFeels Editor", new int2(1480, 900), resizable: true, appName: "AmoyFeels Editor");
using var renderer = new Renderer(window);
using var overlay = new DebugOverlay(renderer, window, enableDocking: true);
renderer.Overlay = overlay;

var settings = EditorSettings.Load();
EditorTheme.LoadSystemFont(13.5f);
EditorTheme.Apply(settings);

var layoutPath = Path.Combine(
    Environment.GetFolderPath(Environment.SpecialFolder.UserProfile),
    ".amoyfeels",
    "editor-layout.ini");
Directory.CreateDirectory(Path.GetDirectoryName(layoutPath)!);
var hadSavedLayout = File.Exists(layoutPath);
if (hadSavedLayout)
    ImGui.LoadIniSettingsFromDisk($"{layoutPath}");

using var editor = new EditorApp(window, renderer, overlay, settings, layoutPath, applyInitialLayout: !hadSavedLayout);

var clock = Stopwatch.StartNew();
try
{
    while (!window.ShouldClose)
    {
        var realDelta = (float)Math.Clamp(clock.Elapsed.TotalSeconds, 0.0001, 0.25);
        clock.Restart();

        window.PollEvents();

        // Phase 1 (outside BeginFrame/EndFrame): Hot-reload builds, target resizes, and game Update().
        editor.UpdateBeforeFrame(realDelta);

        // Phase 2 (inside BeginFrame/EndFrame): render game into zero-copy RenderTarget2D + draw ImGui workspace.
        renderer.BeginFrame(float4x4.Identity, float4x4.Identity);
        editor.DrawInsideFrame(realDelta);
        renderer.EndFrame();
    }
}
finally
{
    try { ImGui.SaveIniSettingsToDisk($"{layoutPath}"); } catch { /* best effort */ }
    settings.Save();
}
