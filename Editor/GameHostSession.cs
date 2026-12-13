using System.Diagnostics;
using System.Reflection;
using System.Runtime.CompilerServices;
using System.Runtime.Loader;
using System.Xml.Linq;

namespace AmoyFeels.Editor;

internal enum SessionMode
{
    None,
    Building,
    EditPreview,
    Playing,
    Paused,
    Error,
}

/// <summary>
/// Collectible <see cref="AssemblyLoadContext"/> that loads user game assemblies from
/// memory (shadow-copied - zero file locks!) while sharing all <c>AmoyFeels.*</c> and
/// <c>Brutal.*</c> engine assemblies with the Editor's default ALC so <see cref="Game"/>,
/// <see cref="Renderer"/>, and <see cref="RenderTarget2D"/> preserve exact type identity.
/// </summary>
internal sealed class GameAssemblyLoadContext : AssemblyLoadContext
{
    private readonly string _outputDir;

    public GameAssemblyLoadContext(string outputDir)
        : base("AmoyFeels.GameSession", isCollectible: true)
    {
        _outputDir = outputDir;
    }

    protected override Assembly? Load(AssemblyName assemblyName)
    {
        var name = assemblyName.Name;
        if (string.IsNullOrEmpty(name))
            return null;

        // Share engine & BRUTAL assemblies from the host Editor ALC so Game/Renderer/Window types match.
        if (name.StartsWith("AmoyFeels.", StringComparison.Ordinal) ||
            name.StartsWith("Brutal.", StringComparison.Ordinal) ||
            name.StartsWith("Ahwoo.", StringComparison.Ordinal))
        {
            return null; // fall back to AssemblyLoadContext.Default
        }

        // Load any extra project-local dependencies from memory to keep disk files unlocked.
        var candidate = Path.Combine(_outputDir, name + ".dll");
        if (File.Exists(candidate))
        {
            using var ms = new MemoryStream(File.ReadAllBytes(candidate));
            var pdb = Path.ChangeExtension(candidate, ".pdb");
            if (File.Exists(pdb))
            {
                using var pms = new MemoryStream(File.ReadAllBytes(pdb));
                return LoadFromStream(ms, pms);
            }
            return LoadFromStream(ms);
        }

        return null;
    }
}

/// <summary>
/// Manages building, loading, hot-reloading, Edit-mode first-frame rendering,
/// and live in-process Play mode for the active AmoyFeels game project.
/// </summary>
internal sealed class GameHostSession : IDisposable
{
    private readonly AppWindow _window;
    private readonly Renderer _renderer;
    private readonly Action<string, string> _log;

    private GameAssemblyLoadContext? _alc;
    private WeakReference? _previousAlcRef;
    private Game? _game;
    private string? _projectDir;
    private string? _csprojPath;
    private string? _outputDir;
    private string? _originalCwd;

    private FileSystemWatcher? _watcher;
    private long _lastFileChangeTicks;
    private bool _pendingAutoReload;
    private bool _resumePlayAfterReload;

    private Task<(bool Ok, string OutputDir, string DllPath, string Log)>? _buildTask;
    private Process? _standaloneProc;

    public SessionMode Mode { get; private set; } = SessionMode.None;
    public string? LastError { get; private set; }
    public bool AutoHotReload { get; set; } = true;
    public int HotReloadDebounceMs { get; set; } = 300;
    public bool IsBuilding => _buildTask is not null && !_buildTask.IsCompleted;
    public Game? ActiveGame => _game;
    public string? ProjectDir => _projectDir;
    public int ReloadCount { get; private set; }
    public double LastBuildSeconds { get; private set; }
    public bool StandaloneRunning => _standaloneProc is not null && !_standaloneProc.HasExited;

    public GameHostSession(AppWindow window, Renderer renderer, Action<string, string> log)
    {
        _window = window;
        _renderer = renderer;
        _log = log;
        _originalCwd = Environment.CurrentDirectory;
    }

    public void LoadProject(ProjectEntry project, bool startPlaying = false)
    {
        if (string.IsNullOrEmpty(project.CsprojPath) || !File.Exists(project.CsprojPath))
        {
            Mode = SessionMode.Error;
            LastError = $"No .csproj found in {project.Path}";
            _log("error", LastError);
            return;
        }

        _projectDir = project.Path;
        _csprojPath = project.CsprojPath;
        _resumePlayAfterReload = startPlaying;
        SetupWatcher(project.Path);
        StartAsyncBuild();
    }

    public void TriggerHotReload(bool preservePlayState = true)
    {
        if (_csprojPath is null || IsBuilding)
            return;
        _resumePlayAfterReload = preservePlayState && Mode is SessionMode.Playing or SessionMode.Paused;
        _log("info", "Hot Reload triggered - rebuilding project...");
        CrashReporter.Current?.Breadcrumb("hot-reload");
        StartAsyncBuild();
    }

    public void EnterPlay()
    {
        if (_game is null)
        {
            if (_csprojPath is not null && !IsBuilding)
            {
                _resumePlayAfterReload = true;
                StartAsyncBuild();
            }
            return;
        }
        _game.IsGameplayPaused = false;
        Mode = SessionMode.Playing;
        _log("info", $"Play: Entered Play Mode ({_game.Title})");
        CrashReporter.Current?.Breadcrumb("play");
    }

    public void TogglePause()
    {
        if (_game is null) return;
        if (Mode == SessionMode.Playing)
        {
            _game.IsGameplayPaused = true;
            Mode = SessionMode.Paused;
            _log("info", "Paused: Paused");
        }
        else if (Mode == SessionMode.Paused)
        {
            _game.IsGameplayPaused = false;
            Mode = SessionMode.Playing;
            _log("info", "Play: Resumed");
        }
    }

    public void StepOneFrame(int2 viewportSize)
    {
        if (_game is null || Mode != SessionMode.Paused)
            return;
        try
        {
            _game.StepHosted(1, viewportSize);
        }
        catch (Exception ex)
        {
            HandleCrash("StepHosted", ex);
        }
    }

    private (string Dll, string OutDir)? _pendingRemount;

    public void StopPlay(int2 viewportSize)
    {
        if (_game is null && Mode != SessionMode.Error)
            return;
        _log("info", "Stop: Stopping Play Mode - resetting clean Edit Preview...");
        CrashReporter.Current?.Breadcrumb("stop");
        if (_outputDir is not null && _csprojPath is not null)
        {
            var dll = ResolveGameDll(_csprojPath, _outputDir);
            if (dll is not null && File.Exists(dll))
            {
                // DEFER the unload+remount to UpdateBeforeFrame: StopPlay is clicked inside
                // DrawInsideFrame (BeginFrame/EndFrame), and both Unload's Dispose and the
                // remount's Initialize() create/destroy textures — illegal inside the frame
                // (CreateTexture2D must be called outside BeginFrame/EndFrame).
                _pendingRemount = (dll, _outputDir);
                Mode = SessionMode.None;
                return;
            }
        }
        UnloadCurrentGame();
        Mode = SessionMode.None;
    }

    public void LaunchStandalone(ProjectEntry project)
    {
        if (string.IsNullOrEmpty(project.CsprojPath)) return;
        StopStandalone();
        var psi = new ProcessStartInfo
        {
            FileName = "dotnet",
            WorkingDirectory = project.Path,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            UseShellExecute = false,
            CreateNoWindow = true,
        };
        psi.Environment["AMOY_GAMELINK"] = "1";
        psi.ArgumentList.Add("run");
        psi.ArgumentList.Add("--project");
        psi.ArgumentList.Add(project.CsprojPath);
        _standaloneProc = Process.Start(psi);
        if (_standaloneProc is not null)
        {
            _standaloneProc.OutputDataReceived += (_, e) => { if (e.Data is not null) _log("info", "[standalone] " + e.Data); };
            _standaloneProc.ErrorDataReceived += (_, e) => { if (e.Data is not null) _log("error", "[standalone] " + e.Data); };
            _standaloneProc.BeginOutputReadLine();
            _standaloneProc.BeginErrorReadLine();
            _log("info", $"Launched standalone window (pid {_standaloneProc.Id})");
        }
    }

    public void StopStandalone()
    {
        if (_standaloneProc is null) return;
        try { if (!_standaloneProc.HasExited) _standaloneProc.Kill(entireProcessTree: true); } catch { }
        _standaloneProc.Dispose();
        _standaloneProc = null;
    }

    /// <summary>
    /// Runs BEFORE <c>Renderer.BeginFrame</c>: checks debounced Hot Reload file changes,
    /// finishes completed builds (mounting the new DLL), and ticks <c>Game.UpdateHosted</c>.
    /// </summary>
    public void UpdateBeforeFrame(float realDelta, int2 viewportSize, bool viewportFocused, float2? remappedMouse)
    {
        // deferred StopPlay remount — runs OUTSIDE BeginFrame/EndFrame (the whole point)
        if (_pendingRemount is { } remount)
        {
            _pendingRemount = null;
            UnloadCurrentGame();
            MountGameFromDll(remount.Dll, remount.OutDir, viewportSize, enterPlay: false);
            return;
        }

        // 1. Debounced automatic Hot Reload (~300ms after last .cs save)
        if (_pendingAutoReload && AutoHotReload && !IsBuilding)
        {
            var elapsedMs = (Stopwatch.GetTimestamp() - _lastFileChangeTicks) * 1000.0 / Stopwatch.Frequency;
            if (elapsedMs >= HotReloadDebounceMs)
            {
                _pendingAutoReload = false;
                TriggerHotReload(preservePlayState: true);
            }
        }

        // 2. Finish background build on main thread (outside BeginFrame - safe for CreateTexture2D/PostFx!)
        if (_buildTask is not null && _buildTask.IsCompleted)
        {
            var task = _buildTask;
            _buildTask = null;
            var (ok, outDir, dllPath, buildLog) = task.Result;
            if (!ok)
            {
                Mode = SessionMode.Error;
                LastError = "Build failed - see Console for compiler errors.";
                foreach (var line in buildLog.Split('\n', StringSplitOptions.RemoveEmptyEntries))
                {
                    if (line.Contains("error ", StringComparison.OrdinalIgnoreCase))
                        _log("error", line.Trim());
                }
                _log("error", LastError);
            }
            else
            {
                _outputDir = outDir;
                _log("info", $"Build succeeded ({LastBuildSeconds:F2}s) - mounting {Path.GetFileName(dllPath)}");
                UnloadCurrentGame();
                MountGameFromDll(dllPath, outDir, viewportSize, _resumePlayAfterReload);
            }
        }

        // 3. Tick active hosted game (Edit Preview holds simulation frozen; Play runs FixedUpdate/Update)
        if (_game is not null && Mode is SessionMode.EditPreview or SessionMode.Playing or SessionMode.Paused)
        {
            var simulate = Mode == SessionMode.Playing;
            try
            {
                _game.UpdateHosted(realDelta, viewportSize, simulate, acceptInput: simulate && viewportFocused, remappedMouse);
            }
            catch (Exception ex)
            {
                HandleCrash("Update", ex);
            }
        }
    }

    /// <summary>
    /// Runs INSIDE <c>Renderer.BeginFrame</c>/<c>EndFrame</c>: renders the active game's
    /// live first frame (Edit Preview) or live Play frame zero-copy into <paramref name="viewportTarget"/>.
    /// </summary>
    public void DrawInsideFrame(RenderTarget2D viewportTarget)
    {
        if (_game is null || Mode is not (SessionMode.EditPreview or SessionMode.Playing or SessionMode.Paused))
            return;

        try
        {
            _game.DrawHosted(viewportTarget, clearColor: new float4(0.0745f, 0.1059f, 0.1686f, 1f));   // #131B2B — matches the editor chrome
        }
        catch (Exception ex)
        {
            HandleCrash("Draw", ex);
        }
    }

    private void StartAsyncBuild()
    {
        if (_csprojPath is null || _projectDir is null) return;
        var csproj = _csprojPath;
        var projDir = _projectDir;
        Mode = SessionMode.Building;
        LastError = null;
        _log("info", $"Building {Path.GetFileName(csproj)}...");

        var sw = Stopwatch.StartNew();
        _buildTask = Task.Run(() =>
        {
            var psi = new ProcessStartInfo
            {
                FileName = "dotnet",
                WorkingDirectory = projDir,
                RedirectStandardOutput = true,
                RedirectStandardError = true,
                UseShellExecute = false,
                CreateNoWindow = true,
            };
            psi.ArgumentList.Add("build");
            psi.ArgumentList.Add(csproj);
            psi.ArgumentList.Add("-c");
            psi.ArgumentList.Add("Debug");
            psi.ArgumentList.Add("--nologo");

            using var proc = Process.Start(psi) ?? throw new InvalidOperationException("Failed to start dotnet build.");
            var stdout = proc.StandardOutput.ReadToEnd();
            var stderr = proc.StandardError.ReadToEnd();
            proc.WaitForExit();
            sw.Stop();
            LastBuildSeconds = sw.Elapsed.TotalSeconds;

            var combined = stdout + "\n" + stderr;
            if (proc.ExitCode != 0)
                return (false, "", "", combined);

            var outDir = Path.Combine(projDir, "bin", "Debug", "net10.0");
            var dll = ResolveGameDll(csproj, outDir);
            if (dll is null || !File.Exists(dll))
                return (false, outDir, "", combined + $"\nCould not locate built game DLL under {outDir}");

            return (true, outDir, dll, combined);
        });
    }

    private static string? ResolveGameDll(string csprojPath, string outDir)
    {
        if (!Directory.Exists(outDir)) return null;
        string? asmName = null;
        try
        {
            var doc = XDocument.Load(csprojPath);
            asmName = doc.Descendants().FirstOrDefault(e => e.Name.LocalName == "AssemblyName")?.Value?.Trim();
        }
        catch { /* fall back to csproj name */ }
        asmName ??= Path.GetFileNameWithoutExtension(csprojPath);
        var direct = Path.Combine(outDir, asmName + ".dll");
        return File.Exists(direct) ? direct : null;
    }

    [MethodImpl(MethodImplOptions.NoInlining)]
    private void MountGameFromDll(string dllPath, string outDir, int2 viewportSize, bool enterPlay)
    {
        try
        {
            // Point cwd at the build output dir (where CopyToOutputDirectory assets live) or project dir.
            Environment.CurrentDirectory = Directory.Exists(Path.Combine(outDir, "assets")) ? outDir : (_projectDir ?? outDir);

            var alc = new GameAssemblyLoadContext(outDir);
            Assembly asm;
            using (var dllStream = new MemoryStream(File.ReadAllBytes(dllPath)))
            {
                var pdbPath = Path.ChangeExtension(dllPath, ".pdb");
                if (File.Exists(pdbPath))
                {
                    using var pdbStream = new MemoryStream(File.ReadAllBytes(pdbPath));
                    asm = alc.LoadFromStream(dllStream, pdbStream);
                }
                else
                {
                    asm = alc.LoadFromStream(dllStream);
                }
            }

            var gameType = asm.GetTypes()
                .FirstOrDefault(t => !t.IsAbstract && typeof(Game).IsAssignableFrom(t) && t.GetConstructor(Type.EmptyTypes) is not null);
            if (gameType is null)
            {
                alc.Unload();
                throw new InvalidOperationException($"No public parameterless AmoyFeels.Game subclass found in {Path.GetFileName(dllPath)}.");
            }

            if (Activator.CreateInstance(gameType) is not Game instance)
            {
                alc.Unload();
                throw new InvalidOperationException($"Failed to instantiate {gameType.FullName}.");
            }

            _alc = alc;
            _game = instance;
            _game.AttachEditorHost(_window, _renderer, onRequestClose: () =>
            {
                // Pressing Escape in-game stops Play mode cleanly instead of closing the Editor!
                if (Mode is SessionMode.Playing or SessionMode.Paused)
                    Mode = SessionMode.EditPreview;
            });
            _game.InitializeHosted(viewportSize);

            ReloadCount++;
            LastError = null;
            Mode = enterPlay ? SessionMode.Playing : SessionMode.EditPreview;
            _log("info", $"Loaded '{_game.Title}' (reload #{ReloadCount}) - {(enterPlay ? "Playing" : "Edit Preview active")}");
        }
        catch (Exception ex)
        {
            UnloadCurrentGame();
            HandleCrash("Load/Initialize", ex);
        }
    }

    [MethodImpl(MethodImplOptions.NoInlining)]
    public void UnloadCurrentGame()
    {
        if (_game is not null)
        {
            _game.DetachEditorHost();
            _game = null;
        }

        if (_alc is not null)
        {
            _previousAlcRef = new WeakReference(_alc, trackResurrection: true);
            _alc.Unload();
            _alc = null;
            GC.Collect();
            GC.WaitForPendingFinalizers();
            GC.Collect();
            if (_previousAlcRef.IsAlive)
                _log("warn", "Previous game AssemblyLoadContext still awaiting GC (will collect on next cycle).");
        }
    }

    private void HandleCrash(string stage, Exception ex)
    {
        var inner = ex is TargetInvocationException tie && tie.InnerException is not null ? tie.InnerException : ex;
        Mode = SessionMode.Error;
        CrashReporter.Current?.Breadcrumb($"crash:{stage}");
        LastError = $"[{stage}] {inner.GetType().Name}: {inner.Message}";
        _log("error", LastError);
        if (!string.IsNullOrWhiteSpace(inner.StackTrace))
        {
            foreach (var line in inner.StackTrace.Split('\n').Take(8))
                _log("error", "  " + line.Trim());
        }
    }

    private void SetupWatcher(string projectDir)
    {
        _watcher?.Dispose();
        _watcher = null;
        try
        {
            var w = new FileSystemWatcher(projectDir, "*.cs")
            {
                IncludeSubdirectories = true,
                NotifyFilter = NotifyFilters.LastWrite | NotifyFilters.FileName | NotifyFilters.CreationTime,
                EnableRaisingEvents = true,
            };
            void OnFsEvent(object _, FileSystemEventArgs e)
            {
                var rel = e.FullPath;
                if (rel.Contains($"{Path.DirectorySeparatorChar}obj{Path.DirectorySeparatorChar}", StringComparison.Ordinal) ||
                    rel.Contains($"{Path.DirectorySeparatorChar}bin{Path.DirectorySeparatorChar}", StringComparison.Ordinal))
                    return;
                _lastFileChangeTicks = Stopwatch.GetTimestamp();
                _pendingAutoReload = true;
            }
            w.Changed += OnFsEvent;
            w.Created += OnFsEvent;
            w.Renamed += (s, e) => OnFsEvent(s, e);
            _watcher = w;
        }
        catch (Exception ex)
        {
            _log("warn", $"File watcher unavailable: {ex.Message}");
        }
    }

    public void Dispose()
    {
        _watcher?.Dispose();
        StopStandalone();
        UnloadCurrentGame();
        if (_originalCwd is not null && Directory.Exists(_originalCwd))
            Environment.CurrentDirectory = _originalCwd;
    }
}
