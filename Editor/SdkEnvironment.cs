using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Text.RegularExpressions;
using System.Xml.Linq;

namespace AmoyFeels.Editor;

internal sealed class SdkStatusInfo
{
    public string HostRid { get; init; } = "";
    public string? DotnetVersion { get; init; }
    public string? SdkRoot { get; init; }
    public List<string> Versions { get; init; } = [];
    public string? FeedPath { get; init; }
    public int FeedPackageCount { get; init; }
    public bool FeedRegistered { get; init; }
    public bool FeedMatches { get; init; }
    public bool VulkanOk { get; init; }
    public string VulkanStatus { get; init; } = "";
    public bool AotReady { get; init; }
}

internal static partial class SdkEnvironment
{
    public static string HostRid()
    {
        var arch = RuntimeInformation.ProcessArchitecture switch
        {
            Architecture.Arm64 => "arm64",
            Architecture.X64 => "x64",
            _ => "x64",
        };
        if (OperatingSystem.IsMacOS()) return $"osx-{arch}";
        if (OperatingSystem.IsWindows()) return $"win-{arch}";
        return $"linux-{arch}";
    }

    public static string DefaultSdkPrefix()
    {
        if (OperatingSystem.IsMacOS()) return "/usr/local/amoyfeels";
        if (OperatingSystem.IsWindows())
            return Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "AmoyFeels");
        return "/opt/amoyfeels";
    }

    public static SdkStatusInfo Probe()
    {
        var prefix = DefaultSdkPrefix();
        var sdkDir = Path.Combine(prefix, "sdk");
        var feedDir = Path.Combine(prefix, "feed");

        var versions = new List<string>();
        if (Directory.Exists(sdkDir))
        {
            foreach (var d in Directory.GetDirectories(sdkDir))
                versions.Add(Path.GetFileName(d));
            versions.Sort((a, b) => StringComparer.OrdinalIgnoreCase.Compare(b, a));
        }

        var feedCount = Directory.Exists(feedDir) ? Directory.GetFiles(feedDir, "*.nupkg").Length : 0;
        var dotnetVer = RunCapture("dotnet", ["--version"], 3000)?.Trim();

        var feedReg = false;
        var feedMatches = false;
        var nugetOut = RunCapture("dotnet", ["nuget", "list", "source"], 4000) ?? "";
        var lines = nugetOut.Split('\n');
        for (var i = 0; i < lines.Length; i++)
        {
            if (lines[i].Contains("amoyfeels-local", StringComparison.OrdinalIgnoreCase))
            {
                feedReg = true;
                var next = i + 1 < lines.Length ? lines[i + 1].Trim() : "";
                if (next.Equals(feedDir, StringComparison.OrdinalIgnoreCase))
                    feedMatches = true;
            }
        }

        var vulkanOk = !OperatingSystem.IsMacOS();
        var vulkanStatus = OperatingSystem.IsMacOS() ? "missing" : "native driver";
        if (OperatingSystem.IsMacOS())
        {
            foreach (var v in versions)
            {
                var dylib = Path.Combine(sdkDir, v, "vulkan-runtime", "libvulkan_kosmickrisp.dylib");
                if (File.Exists(dylib) && new FileInfo(dylib).Length > 100_000)
                {
                    vulkanOk = true;
                    vulkanStatus = $"KosmicKrisp ({v})";
                    break;
                }
            }
        }

        var aotReady = OperatingSystem.IsMacOS()
            ? File.Exists("/usr/bin/clang")
            : OperatingSystem.IsLinux()
                ? (File.Exists("/usr/bin/clang") || File.Exists("/usr/bin/gcc"))
                : true;

        return new SdkStatusInfo
        {
            HostRid = HostRid(),
            DotnetVersion = string.IsNullOrWhiteSpace(dotnetVer) ? null : dotnetVer,
            SdkRoot = Directory.Exists(sdkDir) ? sdkDir : null,
            Versions = versions,
            FeedPath = Directory.Exists(feedDir) ? feedDir : null,
            FeedPackageCount = feedCount,
            FeedRegistered = feedReg,
            FeedMatches = feedMatches,
            VulkanOk = vulkanOk,
            VulkanStatus = vulkanStatus,
            AotReady = aotReady,
        };
    }

    public static string? FindCsproj(string projectDir)
    {
        if (!Directory.Exists(projectDir)) return null;
        var files = Directory.GetFiles(projectDir, "*.csproj", SearchOption.TopDirectoryOnly);
        return files.Length > 0 ? files[0] : null;
    }

    public static string ReadEngineVersion(string csprojPath)
    {
        try
        {
            var doc = XDocument.Load(csprojPath);
            var propVer = doc.Descendants().FirstOrDefault(e => e.Name.LocalName == "AmoyFeelsVersion")?.Value?.Trim();
            foreach (var pr in doc.Descendants().Where(e => e.Name.LocalName == "PackageReference"))
            {
                var inc = pr.Attribute("Include")?.Value ?? "";
                if (!inc.StartsWith("AmoyFeels.", StringComparison.Ordinal))
                    continue;
                var ver = pr.Attribute("Version")?.Value?.Trim();
                if (string.IsNullOrEmpty(ver)) continue;
                if (ver.Equals("$(AmoyFeelsVersion)", StringComparison.Ordinal) && !string.IsNullOrEmpty(propVer))
                    return propVer;
                return ver;
            }
            if (!string.IsNullOrEmpty(propVer)) return propVer;
            if (doc.Descendants().Any(e => e.Name.LocalName == "ProjectReference" &&
                (e.Attribute("Include")?.Value?.Contains("AmoyFeels.", StringComparison.Ordinal) ?? false)))
                return "source";
        }
        catch { /* ignore malformed csproj */ }
        return "unknown";
    }

    public static string UpgradeProjectSdk(string projectDir, string newVersion)
    {
        var csproj = FindCsproj(projectDir) ?? throw new InvalidOperationException("No .csproj found in project folder.");
        var text = File.ReadAllText(csproj);
        string updated;
        if (text.Contains("<AmoyFeelsVersion>", StringComparison.Ordinal))
        {
            updated = AmoyVerRegex().Replace(text, $"<AmoyFeelsVersion>{newVersion}</AmoyFeelsVersion>");
        }
        else
        {
            updated = PkgRefRegex().Replace(text, m => $"{m.Groups[1].Value}{newVersion}{m.Groups[3].Value}");
        }
        File.WriteAllText(csproj, updated);
        return newVersion;
    }

    public static string CreateNewProject(string name, string parentDir, string sdkVersion)
    {
        var safeName = Regex.Replace(name.Trim(), @"[^A-Za-z0-9_]", "");
        if (string.IsNullOrWhiteSpace(safeName) || char.IsDigit(safeName[0]))
            throw new ArgumentException("Project name must start with a letter and contain only letters/digits/underscore.");

        var root = string.IsNullOrWhiteSpace(parentDir)
            ? Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), "amoyfeels-projects")
            : parentDir.Trim();
        var dir = Path.Combine(root, safeName);
        if (Directory.Exists(dir) && Directory.EnumerateFileSystemEntries(dir).Any())
            throw new InvalidOperationException($"Folder already exists and is not empty: {dir}");

        Directory.CreateDirectory(dir);

        var csproj = $$"""
<Project Sdk="Microsoft.NET.Sdk">

  <PropertyGroup>
    <OutputType>Exe</OutputType>
    <TargetFramework>net10.0</TargetFramework>
    <Nullable>enable</Nullable>
    <ImplicitUsings>enable</ImplicitUsings>
    <AllowUnsafeBlocks>true</AllowUnsafeBlocks>
    <LangVersion>latest</LangVersion>
    <IsAotCompatible>true</IsAotCompatible>
    <RootNamespace>{{safeName}}</RootNamespace>
    <AmoyFeelsVersion>{{sdkVersion}}</AmoyFeelsVersion>
  </PropertyGroup>

  <ItemGroup>
    <PackageReference Include="AmoyFeels.Hosting" Version="$(AmoyFeelsVersion)" />
    <PackageReference Include="AmoyFeels.Packs" Version="$(AmoyFeelsVersion)" />
    <PackageReference Include="AmoyFeels.CrashLog" Version="$(AmoyFeelsVersion)" />
    <PackageReference Include="AmoyFeels.Generator" Version="$(AmoyFeelsVersion)" PrivateAssets="all" />
    <PackageReference Include="AmoyFeels.VulkanMac" Version="$(AmoyFeelsVersion)" Condition="$([MSBuild]::IsOSPlatform('OSX'))" />
  </ItemGroup>

</Project>
""";

        var gameCs = $$"""
using AmoyFeels;

namespace {{safeName}};

public sealed class {{safeName}}Game : Game
{
    private OrthoCamera2D _camera = null!;
    private Texture2D _pixel = null!;
    private float2 _playerPos = new(0f, 0f);
    private float _elapsed;

    public {{safeName}}Game() : base("{{safeName}}", 1280, 720, resizable: true)
    {
    }

    protected override void Initialize()
    {
        _camera = new OrthoCamera2D
        {
            Position = new float2(0f, 0f),
            Zoom = 1f,
            ViewSize = new float2(640f, 360f),
        };
        _pixel = Renderer.CreateTexture2D(1, 1, [255, 255, 255, 255]);
    }

    protected override void Update(TimeInfo time)
    {
        _elapsed += time.Delta;
        const float speed = 180f;
        if (Input.Held(Key.A) || Input.Held(Key.Left)) _playerPos.X -= speed * time.Delta;
        if (Input.Held(Key.D) || Input.Held(Key.Right)) _playerPos.X += speed * time.Delta;
        if (Input.Held(Key.W) || Input.Held(Key.Up)) _playerPos.Y -= speed * time.Delta;
        if (Input.Held(Key.S) || Input.Held(Key.Down)) _playerPos.Y += speed * time.Delta;
        if (Input.Pressed(Key.Escape)) Window.RequestClose();
    }

    protected override void Draw()
    {
        var pulse = 0.5f + 0.5f * MathF.Sin(_elapsed * 3f);
        Renderer.Begin2D(_camera);
        // Floor backdrop
        Renderer.DrawSprite(_pixel, new Sprite2D
        {
            Position = new float2(-320f, -180f),
            Size = new float2(640f, 360f),
            Color = Color.FromRgb(18, 28, 46),
        });
        // Player square (move with WASD / Arrows in Play mode!)
        Renderer.DrawSprite(_pixel, new Sprite2D
        {
            Position = new float2(_playerPos.X - 24f, _playerPos.Y - 24f),
            Size = new float2(48f, 48f),
            Color = Color.FromRgb((byte)(56 + pulse * 40), 208, 196),
        });
        Renderer.End2D();
    }
}
""";

        File.WriteAllText(Path.Combine(dir, $"{safeName}.csproj"), csproj);
        File.WriteAllText(Path.Combine(dir, $"{safeName}Game.cs"), gameCs);
        return dir;
    }

    public static void OpenIn(string path, string target)
    {
        if (target == "folder")
        {
            if (OperatingSystem.IsMacOS()) Process.Start("open", [path]);
            else if (OperatingSystem.IsWindows()) Process.Start("explorer", [path]);
            else Process.Start("xdg-open", [path]);
        }
        else if (target == "vscode")
        {
            if (OperatingSystem.IsMacOS())
            {
                try { Process.Start("code", [path]); }
                catch { Process.Start("open", ["-a", "Visual Studio Code", path]); }
            }
            else
            {
                Process.Start("code", [path]);
            }
        }
        else if (target == "rider")
        {
            if (OperatingSystem.IsMacOS()) Process.Start("open", ["-a", "Rider", path]);
            else Process.Start("rider", [path]);
        }
        else if (target == "cursor")
        {
            if (OperatingSystem.IsMacOS())
            {
                try { Process.Start("cursor", [path]); }
                catch { Process.Start("open", ["-a", "Cursor", path]); }
            }
            else
            {
                Process.Start("cursor", [path]);
            }
        }
    }

    public static string? BrowseFolder()
    {
        if (OperatingSystem.IsMacOS())
        {
            var outPath = RunCapture("osascript", ["-e", "POSIX path of (choose folder with prompt \"Select AmoyFeels Game Project Folder\")"], 60_000);
            return string.IsNullOrWhiteSpace(outPath) ? null : outPath.Trim().TrimEnd('/');
        }
        return null;
    }

    public static Task<(bool Ok, int ExitCode, string OutputDir, string Log)> ShipProjectAsync(
        string projectDir, string rid, bool hardened, Action<string>? onLine = null)
    {
        return Task.Run(() =>
        {
            var csproj = FindCsproj(projectDir);
            if (csproj is null)
                return (false, -1, "", "No .csproj found in project folder.");

            var outDir = Path.Combine(projectDir, "_publish", rid);
            Directory.CreateDirectory(outDir);

            var args = new List<string>
            {
                "publish", csproj,
                "-c", "Release",
                "-r", rid,
                "--self-contained", "true",
                "-o", outDir,
                "--nologo",
            };
            if (hardened)
            {
                args.Add("-p:PublishAot=true");
                args.Add("-p:StripSymbols=true");
                args.Add("-p:DebugType=none");
                args.Add("-p:DebugSymbols=false");
                args.Add("-p:StackTraceSupport=false");
                args.Add("-p:EventSourceSupport=false");
                args.Add("-p:DebuggerSupport=false");
            }

            var psi = new ProcessStartInfo
            {
                FileName = "dotnet",
                WorkingDirectory = projectDir,
                RedirectStandardOutput = true,
                RedirectStandardError = true,
                UseShellExecute = false,
                CreateNoWindow = true,
            };
            foreach (var a in args) psi.ArgumentList.Add(a);

            using var proc = Process.Start(psi) ?? throw new InvalidOperationException("Failed to launch dotnet publish.");
            var sb = new System.Text.StringBuilder();
            proc.OutputDataReceived += (_, e) => { if (e.Data is not null) { sb.AppendLine(e.Data); onLine?.Invoke(e.Data); } };
            proc.ErrorDataReceived += (_, e) => { if (e.Data is not null) { sb.AppendLine(e.Data); onLine?.Invoke("[err] " + e.Data); } };
            proc.BeginOutputReadLine();
            proc.BeginErrorReadLine();
            proc.WaitForExit();
            return (proc.ExitCode == 0, proc.ExitCode, outDir, sb.ToString());
        });
    }

    private static string? RunCapture(string fileName, IEnumerable<string> args, int timeoutMs)
    {
        try
        {
            var psi = new ProcessStartInfo
            {
                FileName = fileName,
                RedirectStandardOutput = true,
                RedirectStandardError = true,
                UseShellExecute = false,
                CreateNoWindow = true,
            };
            foreach (var a in args) psi.ArgumentList.Add(a);
            using var p = Process.Start(psi);
            if (p is null) return null;
            var stdout = p.StandardOutput.ReadToEnd();
            p.WaitForExit(timeoutMs);
            return p.ExitCode == 0 ? stdout : null;
        }
        catch
        {
            return null;
        }
    }

    [GeneratedRegex(@"<AmoyFeelsVersion>[^<]*</AmoyFeelsVersion>")]
    private static partial Regex AmoyVerRegex();

    [GeneratedRegex(@"(<PackageReference\s+Include=""AmoyFeels\.[^""]+""\s+Version="")([^""]+)("")")]
    private static partial Regex PkgRefRegex();
}
