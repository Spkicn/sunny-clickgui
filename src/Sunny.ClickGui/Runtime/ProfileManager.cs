using System.Text.Json;

namespace Sunny.ClickGui.Runtime;

public sealed class ProfileEntry
{
    public string Id { get; set; } = string.Empty;
    public string Name { get; set; } = "Default";
    public DateTime UpdatedUtc { get; set; } = DateTime.UtcNow;
    public bool BuiltIn { get; set; }
    public ConfigStore.PersistedConfigDto Snapshot { get; set; } = new();
}

/// <summary>
/// Framework-level Profile Manager persisting full ClickGUI + HUD Editor snapshots
/// to profiles.json without any coupling to concrete modules.
/// </summary>
public sealed class ProfileManager
{
    private readonly string _filePath;
    private readonly ConfigStore _configStore;
    private readonly List<ProfileEntry> _profiles = new();

    public IReadOnlyList<ProfileEntry> Profiles => _profiles;
    public string ActiveProfileId { get; private set; } = "default";

    public ProfileManager(ConfigStore configStore, string? filePath = null)
    {
        _configStore = configStore;
        _filePath = filePath ?? Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData),
            "SunnyToolbox",
            "profiles.json");
    }

    public void LoadOrSeed(ModuleRegistry registry)
    {
        _profiles.Clear();
        try
        {
            if (File.Exists(_filePath))
            {
                var dto = JsonSerializer.Deserialize<ProfilesFileDto>(File.ReadAllText(_filePath));
                if (dto != null && dto.Profiles.Count > 0)
                {
                    _profiles.AddRange(dto.Profiles);
                    ActiveProfileId = !string.IsNullOrWhiteSpace(dto.ActiveProfileId) &&
                                      _profiles.Any(p => string.Equals(p.Id, dto.ActiveProfileId, StringComparison.OrdinalIgnoreCase))
                        ? dto.ActiveProfileId
                        : _profiles[0].Id;
                    return;
                }
            }
        }
        catch (Exception ex)
        {
            GuiLog.Write($"ProfileManager.Load failed: {ex.Message}");
        }

        // Seed built-in Default profile from current registry state
        var baseSnap = _configStore.CaptureSnapshot(registry);
        _profiles.Add(new ProfileEntry
        {
            Id = "default",
            Name = "Default",
            UpdatedUtc = DateTime.UtcNow,
            BuiltIn = true,
            Snapshot = baseSnap
        });
        ActiveProfileId = "default";
        SaveToDisk();
    }

    public ProfileEntry? FindById(string id)
        => _profiles.FirstOrDefault(p => string.Equals(p.Id, id, StringComparison.OrdinalIgnoreCase));

    public ProfileEntry? FindByName(string name)
        => _profiles.FirstOrDefault(p => string.Equals(p.Name, name.Trim(), StringComparison.OrdinalIgnoreCase));

    public ProfileEntry CreateFromCurrent(string rawName, ModuleRegistry registry)
    {
        string name = string.IsNullOrWhiteSpace(rawName) ? $"Profile {_profiles.Count + 1}" : rawName.Trim();
        if (name.Length > 24) name = name[..24];
        var entry = new ProfileEntry
        {
            Id = $"custom-{DateTimeOffset.UtcNow.ToUnixTimeMilliseconds()}",
            Name = name,
            UpdatedUtc = DateTime.UtcNow,
            BuiltIn = false,
            Snapshot = _configStore.CaptureSnapshot(registry)
        };
        _profiles.Add(entry);
        ActiveProfileId = entry.Id;
        SaveToDisk();
        return entry;
    }

    public bool SaveCurrent(string profileId, ModuleRegistry registry)
    {
        var entry = FindById(profileId);
        if (entry == null) return false;
        entry.Snapshot = _configStore.CaptureSnapshot(registry);
        entry.UpdatedUtc = DateTime.UtcNow;
        SaveToDisk();
        return true;
    }

    public bool Rename(string profileId, string newName)
    {
        var entry = FindById(profileId);
        string trimmed = (newName ?? string.Empty).Trim();
        if (entry == null || string.IsNullOrEmpty(trimmed)) return false;
        if (trimmed.Length > 24) trimmed = trimmed[..24];
        entry.Name = trimmed;
        entry.UpdatedUtc = DateTime.UtcNow;
        SaveToDisk();
        return true;
    }

    public (ProfileEntry Entry, int Index)? Delete(string profileId)
    {
        int idx = _profiles.FindIndex(p => string.Equals(p.Id, profileId, StringComparison.OrdinalIgnoreCase));
        if (idx < 0 || _profiles[idx].BuiltIn) return null;
        var removed = _profiles[idx];
        _profiles.RemoveAt(idx);
        if (string.Equals(ActiveProfileId, removed.Id, StringComparison.OrdinalIgnoreCase) && _profiles.Count > 0)
        {
            ActiveProfileId = _profiles[0].Id;
        }
        SaveToDisk();
        return (removed, idx);
    }

    public void RestoreDeleted(int index, ProfileEntry entry)
    {
        int safeIdx = Math.Clamp(index, 0, _profiles.Count);
        _profiles.Insert(safeIdx, entry);
        SaveToDisk();
    }

    public List<ModuleInstance> ApplyProfile(string profileId, ModuleRegistry registry, bool snapRipples = false)
    {
        var entry = FindById(profileId);
        if (entry == null) return new List<ModuleInstance>();
        ActiveProfileId = entry.Id;
        var changed = _configStore.ApplySnapshot(
            entry.Snapshot,
            registry,
            applyAppearance: false,
            applyCategories: false,
            snapRipples: snapRipples,
            notifyLifecycle: true);
        SaveToDisk();
        return changed;
    }

    public ProfileEntry? ImportFromJsonFile(string filePath, ModuleRegistry registry)
    {
        if (string.IsNullOrWhiteSpace(filePath) || !File.Exists(filePath)) return null;
        try
        {
            string raw = File.ReadAllText(filePath);
            using var doc = JsonDocument.Parse(raw);
            var root = doc.RootElement;

            string fallbackName = Path.GetFileNameWithoutExtension(filePath);
            if (string.IsNullOrWhiteSpace(fallbackName)) fallbackName = $"Imported {_profiles.Count + 1}";

            string name = fallbackName;
            if (root.TryGetProperty("name", out var nameProp) && nameProp.ValueKind == JsonValueKind.String)
            {
                string? s = nameProp.GetString()?.Trim();
                if (!string.IsNullOrEmpty(s)) name = s;
            }
            else if (root.TryGetProperty("Name", out var namePropPascal) && namePropPascal.ValueKind == JsonValueKind.String)
            {
                string? s = namePropPascal.GetString()?.Trim();
                if (!string.IsNullOrEmpty(s)) name = s;
            }
            if (name.Length > 24) name = name[..24];

            ConfigStore.PersistedConfigDto snapshot;
            if (root.TryGetProperty("Snapshot", out var snapProp) || root.TryGetProperty("snapshot", out snapProp))
            {
                snapshot = JsonSerializer.Deserialize<ConfigStore.PersistedConfigDto>(snapProp.GetRawText())
                           ?? _configStore.CaptureSnapshot(registry);
            }
            else if (root.TryGetProperty("Modules", out _) || root.TryGetProperty("modules", out _))
            {
                var parsed = JsonSerializer.Deserialize<ConfigStore.PersistedConfigDto>(
                    raw,
                    new JsonSerializerOptions { PropertyNameCaseInsensitive = true });
                snapshot = parsed ?? _configStore.CaptureSnapshot(registry);
            }
            else
            {
                snapshot = _configStore.CaptureSnapshot(registry);
            }

            var entry = new ProfileEntry
            {
                Id = $"imp-{DateTimeOffset.UtcNow.ToUnixTimeMilliseconds()}",
                Name = name,
                UpdatedUtc = DateTime.UtcNow,
                BuiltIn = false,
                Snapshot = snapshot
            };
            _profiles.Add(entry);
            ActiveProfileId = entry.Id;
            SaveToDisk();
            return entry;
        }
        catch (Exception ex)
        {
            GuiLog.Write($"ProfileManager.ImportFromJsonFile failed: {ex.Message}");
            return null;
        }
    }

    public static string FormatRelativeTime(DateTime utc)
    {
        var delta = DateTime.UtcNow - utc;
        if (delta.TotalSeconds < 60) return "Just now";
        if (delta.TotalMinutes < 60) return $"{(int)delta.TotalMinutes}m ago";
        if (delta.TotalHours < 24) return $"{(int)delta.TotalHours}h ago";
        if (delta.TotalDays < 2) return "Yesterday";
        return $"{(int)delta.TotalDays}d ago";
    }

    private void SaveToDisk()
    {
        try
        {
            string? dir = Path.GetDirectoryName(_filePath);
            if (!string.IsNullOrEmpty(dir)) Directory.CreateDirectory(dir);
            var dto = new ProfilesFileDto
            {
                ActiveProfileId = ActiveProfileId,
                Profiles = _profiles
            };
            string json = JsonSerializer.Serialize(dto, new JsonSerializerOptions { WriteIndented = true });
            File.WriteAllText(_filePath, json);
        }
        catch (Exception ex)
        {
            GuiLog.Write($"ProfileManager.SaveToDisk failed: {ex.Message}");
        }
    }

    private sealed class ProfilesFileDto
    {
        public string ActiveProfileId { get; set; } = "default";
        public List<ProfileEntry> Profiles { get; set; } = new();
    }
}
