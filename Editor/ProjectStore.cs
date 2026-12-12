using System.Text.Json;

namespace AmoyFeels.Editor;

internal sealed class ProjectEntry
{
    public string Name { get; set; } = "";
    public string Path { get; set; } = "";
    public string EngineVersion { get; set; } = "unknown";
    public string? CsprojPath { get; set; }
}

/// <summary>
/// Persists the user's AmoyFeels game projects in <c>~/.amoyfeels/editor-projects.json</c>
/// (and automatically imports any projects previously added in <c>~/.amoyfeels/projects.json</c>).
/// </summary>
internal sealed class ProjectStore
{
    private sealed class DiskModel
    {
        public List<string> Paths { get; set; } = [];
        public string? Active { get; set; }
    }

    private static readonly JsonSerializerOptions s_json = new() { WriteIndented = true, PropertyNameCaseInsensitive = true };

    private readonly string _storePath;
    private readonly List<string> _paths = [];

    public List<ProjectEntry> Projects { get; } = [];
    public string? ActivePath { get; private set; }

    public ProjectEntry? Active =>
        ActivePath is null ? null : Projects.FirstOrDefault(p => string.Equals(p.Path, ActivePath, StringComparison.OrdinalIgnoreCase));

    public ProjectStore()
    {
        var dir = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), ".amoyfeels");
        Directory.CreateDirectory(dir);
        _storePath = Path.Combine(dir, "editor-projects.json");
        Load();
    }

    public void Load()
    {
        _paths.Clear();
        ActivePath = null;

        if (File.Exists(_storePath))
        {
            try
            {
                var m = JsonSerializer.Deserialize<DiskModel>(File.ReadAllText(_storePath), s_json);
                if (m is not null)
                {
                    foreach (var p in m.Paths) AddUniquePath(p);
                    ActivePath = m.Active;
                }
            }
            catch { /* start fresh if corrupt */ }
        }
        else
        {
            // One-time import from legacy Hub ~/.amoyfeels/projects.json if present.
            var legacy = Path.Combine(Path.GetDirectoryName(_storePath)!, "projects.json");
            if (File.Exists(legacy))
            {
                try
                {
                    using var doc = JsonDocument.Parse(File.ReadAllText(legacy));
                    if (doc.RootElement.TryGetProperty("roots", out var roots) && roots.ValueKind == JsonValueKind.Array)
                    {
                        foreach (var el in roots.EnumerateArray())
                        {
                            var p = el.GetString();
                            if (!string.IsNullOrWhiteSpace(p)) AddUniquePath(p);
                        }
                    }
                    if (doc.RootElement.TryGetProperty("active", out var act) && act.ValueKind == JsonValueKind.String)
                        ActivePath = act.GetString();
                }
                catch { /* ignore */ }
            }
        }

        RefreshMetadata();
        if (ActivePath is null && Projects.Count > 0)
            ActivePath = Projects[0].Path;
        Save();
    }

    public void RefreshMetadata()
    {
        Projects.Clear();
        foreach (var raw in _paths)
        {
            if (!Directory.Exists(raw)) continue;
            var csproj = SdkEnvironment.FindCsproj(raw);
            var name = csproj is not null
                ? Path.GetFileNameWithoutExtension(csproj)
                : Path.GetFileName(raw.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar));
            var ver = csproj is not null ? SdkEnvironment.ReadEngineVersion(csproj) : "none";
            Projects.Add(new ProjectEntry
            {
                Name = name,
                Path = raw,
                EngineVersion = ver,
                CsprojPath = csproj,
            });
        }
    }

    public ProjectEntry AddProject(string dirPath)
    {
        var full = Path.GetFullPath(dirPath.Trim());
        if (!Directory.Exists(full))
            throw new DirectoryNotFoundException($"Directory not found: {full}");
        AddUniquePath(full);
        ActivePath = full;
        RefreshMetadata();
        Save();
        return Projects.First(p => string.Equals(p.Path, full, StringComparison.OrdinalIgnoreCase));
    }

    public void SetActive(string dirPath)
    {
        ActivePath = Path.GetFullPath(dirPath);
        Save();
    }

    public void Remove(string dirPath)
    {
        _paths.RemoveAll(p => string.Equals(p, dirPath, StringComparison.OrdinalIgnoreCase));
        if (string.Equals(ActivePath, dirPath, StringComparison.OrdinalIgnoreCase))
            ActivePath = _paths.FirstOrDefault();
        RefreshMetadata();
        Save();
    }

    private void AddUniquePath(string path)
    {
        var full = Path.GetFullPath(path.Trim());
        if (!_paths.Any(p => string.Equals(p, full, StringComparison.OrdinalIgnoreCase)))
            _paths.Add(full);
    }

    private void Save()
    {
        try
        {
            var m = new DiskModel { Paths = _paths, Active = ActivePath };
            File.WriteAllText(_storePath, JsonSerializer.Serialize(m, s_json));
        }
        catch { /* ignore */ }
    }
}
