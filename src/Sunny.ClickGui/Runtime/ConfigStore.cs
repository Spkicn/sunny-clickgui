using System.Text.Json;
using System.Text.Json.Nodes;
using Sunny.ClickGui.Contracts;

namespace Sunny.ClickGui.Runtime;

public enum ConfigLoadOutcome
{
    NotLoaded,
    Missing,
    Loaded,
    Migrated,
    Corrupt,
    UnsupportedVersion
}

public sealed class ConfigStore
{
    public const int CurrentVersion = 6;

    // Each entry migrates a JSON document from version N to N+1. Never remove an entry:
    // configs written by any shipped build must keep moving forward through this chain.
    private static readonly Dictionary<int, Action<JsonObject>> Migrations = new()
    {
        // v5 -> v6: HUD Editor screens added persisted HUD widget positions/enabled flags.
        [5] = static root =>
        {
            if (!HasProperty(root, "HudWidgets")) root["HudWidgets"] = new JsonObject();
        }
    };

    private readonly string _filePath;
    private readonly Action<string> _log;

    public ConfigLoadOutcome LastLoadOutcome { get; private set; } = ConfigLoadOutcome.NotLoaded;
    public string? LastLoadMessage { get; private set; }
    public string? LastBackupPath { get; private set; }

    public ConfigStore(string? filePath = null, Action<string>? log = null)
    {
        _filePath = filePath ?? Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData),
            "SunnyToolbox",
            "config.json");
        _log = log ?? GuiLog.Write;
    }

    public PersistedConfigDto CaptureSnapshot(ModuleRegistry registry)
    {
        var dto = new PersistedConfigDto
        {
            Version = CurrentVersion,
            Appearance = new AppearanceDto
            {
                StyleHex = registry.Appearance.StyleColor.Hex,
                StyleAlpha = registry.Appearance.StyleColor.ClampedAlpha,
                UiScale = registry.Appearance.UiScale,
                PanelBlur = registry.Appearance.PanelBlur,
                GlassGrain = registry.Appearance.GlassGrain,
                GrainOpacity = registry.Appearance.GrainOpacity,
                GuiKeybind = registry.Appearance.GuiKeybind,
                ColorFormat = registry.Appearance.ColorFormat
            }
        };

        foreach (var cat in registry.Categories)
        {
            dto.Categories[cat.Title] = new CategoryDto
            {
                X = Math.Round(cat.X, 1),
                Y = Math.Round(cat.Y, 1),
                Collapsed = cat.Collapsed
            };
        }

        foreach (var mod in registry.AllModules)
        {
            var mDto = new ModuleDto
            {
                On = mod.Enabled,
                Expanded = mod.Expanded,
                Keybind = mod.Keybind
            };
            SerializeParams(mod.Module.Parameters, mDto.Params);
            dto.Modules[mod.Id] = mDto;
        }

        foreach (var hud in registry.HudWidgets)
        {
            dto.HudWidgets[hud.Id] = new HudWidgetDto
            {
                X = Math.Round(hud.X, 1),
                Y = Math.Round(hud.Y, 1),
                Enabled = hud.Enabled
            };
        }

        return dto;
    }

    public List<ModuleInstance> ApplySnapshot(
        PersistedConfigDto dto,
        ModuleRegistry registry,
        bool applyAppearance = true,
        bool applyCategories = true,
        bool snapRipples = true,
        bool notifyLifecycle = false)
    {
        var changedModules = new List<ModuleInstance>();
        // Enabling one Radio disables its previous sibling. Capture the full before
        // state so callers (especially the unified profile wave) also learn about
        // that implicit OnDisable transition.
        var beforeEnabled = registry.AllModules.ToDictionary(m => m, m => m.Enabled);

        if (applyAppearance && dto.Appearance != null)
        {
            var a = registry.Appearance;
            a.StyleColor = RgbaColor.FromHex(dto.Appearance.StyleHex, dto.Appearance.StyleAlpha);
            a.UiScale = Math.Clamp(dto.Appearance.UiScale, 0.90, 1.50);
            a.PanelBlur = Math.Clamp(dto.Appearance.PanelBlur, 12.0, 56.0);
            a.GlassGrain = dto.Appearance.GlassGrain;
            a.GrainOpacity = Math.Clamp(dto.Appearance.GrainOpacity, 0.01, 0.12);
            a.GuiKeybind = string.IsNullOrWhiteSpace(dto.Appearance.GuiKeybind) ? null : dto.Appearance.GuiKeybind;
            if (!string.IsNullOrWhiteSpace(dto.Appearance.ColorFormat))
            {
                a.ColorFormat = dto.Appearance.ColorFormat;
            }
        }

        if (applyCategories && dto.Categories != null)
        {
            foreach (var cat in registry.Categories)
            {
                if (dto.Categories.TryGetValue(cat.Title, out var cDto))
                {
                    cat.X = cDto.X;
                    cat.Y = cDto.Y;
                    cat.Collapsed = cDto.Collapsed;
                    cat.CollapseProgress = cDto.Collapsed ? 0.0 : 1.0;
                }
            }
        }

        if (dto.Modules != null)
        {
            foreach (var mod in registry.AllModules)
            {
                if (!dto.Modules.TryGetValue(mod.Id, out var mDto)) continue;
                mod.SetEnabled(mDto.On, registry.Context, notify: notifyLifecycle);
                if (applyCategories && !mod.Disabled)
                {
                    mod.Expanded = mDto.Expanded;
                    mod.WellProgress = mod.Expanded ? 1.0 : 0.0;
                }
                if (applyCategories)
                {
                    mod.Keybind = string.IsNullOrWhiteSpace(mDto.Keybind) ? null : mDto.Keybind;
                }
                HydrateParams(mod.Module.Parameters, mDto.Params);
            }
        }

        if (dto.HudWidgets != null)
        {
            foreach (var hud in registry.HudWidgets)
            {
                if (!dto.HudWidgets.TryGetValue(hud.Id, out var hDto)) continue;
                hud.X = hDto.X;
                hud.Y = hDto.Y;
                hud.HasExplicitPosition = true;
                hud.Instance.SetEnabled(hDto.Enabled, registry.Context, notify: notifyLifecycle);
            }
        }

        foreach (var mod in registry.AllModules)
        {
            // Snap every final state, including a Radio sibling turned off implicitly.
            if (snapRipples) mod.RippleProgress = mod.Enabled ? 1.0 : 0.0;
            if (beforeEnabled.TryGetValue(mod, out bool wasOn) && wasOn != mod.Enabled)
                changedModules.Add(mod);
        }

        return changedModules;
    }

    public void Save(ModuleRegistry registry)
    {
        var dto = CaptureSnapshot(registry);
        try
        {
            string? dir = Path.GetDirectoryName(_filePath);
            if (!string.IsNullOrEmpty(dir)) Directory.CreateDirectory(dir);
            string json = JsonSerializer.Serialize(dto, new JsonSerializerOptions { WriteIndented = true });
            File.WriteAllText(_filePath, json);
        }
        catch (Exception ex)
        {
            GuiLog.Write($"ConfigStore.Save failed: {ex.Message}");
        }
    }

    public bool Load(ModuleRegistry registry)
    {
        LastLoadOutcome = ConfigLoadOutcome.Missing;
        LastLoadMessage = null;
        LastBackupPath = null;

        try
        {
            if (!File.Exists(_filePath)) return false;

            string text = File.ReadAllText(_filePath);
            if (JsonNode.Parse(text) is not JsonObject root)
            {
                return RejectCorrupt($"ConfigStore.Load failed: config root is not a JSON object ({_filePath})");
            }

            int originalVersion = ReadVersion(root);
            int version = originalVersion;
            if (version > CurrentVersion)
            {
                LastLoadOutcome = ConfigLoadOutcome.UnsupportedVersion;
                LastBackupPath = TryBackup($"v{version}");
                LastLoadMessage = $"ConfigStore.Load skipped: config version {version} is newer than supported version {CurrentVersion} ({_filePath}); backup: {LastBackupPath ?? "failed"}";
                _log(LastLoadMessage);
                return false;
            }

            // Files written before the Version marker existed are treated as the oldest schema we know.
            if (version < 1) version = 5;

            while (version < CurrentVersion)
            {
                if (!Migrations.TryGetValue(version, out var migrate))
                {
                    LastLoadOutcome = ConfigLoadOutcome.UnsupportedVersion;
                    LastBackupPath = TryBackup($"v{version}");
                    LastLoadMessage = $"ConfigStore.Load skipped: no migration path from config version {version} to {CurrentVersion} ({_filePath}); backup: {LastBackupPath ?? "failed"}";
                    _log(LastLoadMessage);
                    return false;
                }

                migrate(root);
                version++;
                SetProperty(root, "Version", version);
            }

            var dto = root.Deserialize<PersistedConfigDto>(new JsonSerializerOptions { PropertyNameCaseInsensitive = true });
            if (dto == null) return RejectCorrupt($"ConfigStore.Load failed: config produced no data ({_filePath})");
            ApplySnapshot(dto, registry, applyAppearance: true, applyCategories: true, snapRipples: true, notifyLifecycle: false);
            LastLoadOutcome = version != originalVersion ? ConfigLoadOutcome.Migrated : ConfigLoadOutcome.Loaded;
            if (version != originalVersion)
            {
                LastLoadMessage = $"ConfigStore.Load migrated config v{originalVersion} -> v{version} ({_filePath})";
                _log(LastLoadMessage);
            }
            return true;
        }
        catch (Exception ex)
        {
            return RejectCorrupt($"ConfigStore.Load failed: {ex.Message} ({_filePath})");
        }
    }

    private bool RejectCorrupt(string message)
    {
        LastLoadOutcome = ConfigLoadOutcome.Corrupt;
        LastBackupPath = TryBackup("corrupt");
        LastLoadMessage = $"{message}; backup: {LastBackupPath ?? "failed"}";
        _log(LastLoadMessage);
        return false;
    }

    private string? TryBackup(string reason)
    {
        try
        {
            string stamp = DateTime.Now.ToString("yyyyMMdd-HHmmss-fff");
            string backup = $"{_filePath}.{reason}-{stamp}.bak";
            int suffix = 1;
            while (File.Exists(backup)) backup = $"{_filePath}.{reason}-{stamp}-{suffix++}.bak";
            File.Copy(_filePath, backup, overwrite: false);
            return backup;
        }
        catch (Exception ex)
        {
            _log($"ConfigStore backup failed: {ex.Message}");
            return null;
        }
    }

    private static int ReadVersion(JsonObject root)
    {
        foreach (var pair in root)
        {
            if (!string.Equals(pair.Key, "Version", StringComparison.OrdinalIgnoreCase)) continue;
            if (pair.Value is JsonValue value && value.TryGetValue<int>(out int version)) return version;
            throw new JsonException("Config Version is not an integer.");
        }
        return 0;
    }

    private static bool HasProperty(JsonObject root, string name)
    {
        foreach (var pair in root)
        {
            if (string.Equals(pair.Key, name, StringComparison.OrdinalIgnoreCase)) return true;
        }
        return false;
    }

    private static void SetProperty(JsonObject root, string name, JsonNode? value)
    {
        string? existing = null;
        foreach (var pair in root)
        {
            if (string.Equals(pair.Key, name, StringComparison.OrdinalIgnoreCase)) { existing = pair.Key; break; }
        }
        if (existing != null && existing != name) root.Remove(existing);
        root[name] = value;
    }

    private static void SerializeParams(IReadOnlyList<ParamDescriptor> list, Dictionary<string, JsonElement> target)
    {
        foreach (var p in list)
        {
            if (p.Kind == ParamKind.Group)
            {
                var nested = new Dictionary<string, JsonElement>();
                SerializeParams(p.Children, nested);
                target[p.Id] = JsonSerializer.SerializeToElement(new GroupDto { Expanded = p.Expanded, Params = nested });
                continue;
            }

            if (p.Setting == null) continue;
            switch (p.Kind)
            {
                case ParamKind.Color when p.Setting.BoxedValue is RgbaColor c:
                    target[p.Id] = JsonSerializer.SerializeToElement(new ColorDto { Hex = c.Hex, Alpha = c.ClampedAlpha });
                    break;
                case ParamKind.Gradient when p.Setting.BoxedValue is GradientValue g:
                    target[p.Id] = JsonSerializer.SerializeToElement(new GradientDto
                    {
                        Angle = g.Angle,
                        Stops = g.Stops.Select(s => new GradientStopDto { Pos = s.Position, Hex = s.Color.Hex, Alpha = s.Color.ClampedAlpha }).ToList()
                    });
                    break;
                default:
                    target[p.Id] = JsonSerializer.SerializeToElement(p.Setting.BoxedValue);
                    break;
            }
        }
    }

    private static void HydrateParams(IReadOnlyList<ParamDescriptor> list, Dictionary<string, JsonElement> source)
    {
        foreach (var p in list)
        {
            if (!source.TryGetValue(p.Id, out var elem)) continue;
            try
            {
                if (p.Kind == ParamKind.Group)
                {
                    var gDto = elem.Deserialize<GroupDto>();
                    if (gDto != null)
                    {
                        p.Expanded = gDto.Expanded;
                        HydrateParams(p.Children, gDto.Params);
                    }
                    continue;
                }

                if (p.Setting == null) continue;
                switch (p.Kind)
                {
                    case ParamKind.Float when elem.ValueKind == JsonValueKind.Number:
                        p.Setting.SetBoxedValue(elem.GetDouble(), notify: true);
                        break;
                    case ParamKind.Bool when elem.ValueKind is JsonValueKind.True or JsonValueKind.False:
                        p.Setting.SetBoxedValue(elem.GetBoolean(), notify: true);
                        break;
                    case ParamKind.Enum or ParamKind.Input when elem.ValueKind == JsonValueKind.String:
                        p.Setting.SetBoxedValue(elem.GetString() ?? string.Empty, notify: true);
                        break;
                    case ParamKind.Multi when elem.ValueKind == JsonValueKind.Array:
                        var items = elem.Deserialize<List<string>>();
                        if (items != null) p.Setting.SetBoxedValue(items, notify: true);
                        break;
                    case ParamKind.Color:
                        var cDto = elem.Deserialize<ColorDto>();
                        if (cDto != null) p.Setting.SetBoxedValue(RgbaColor.FromHex(cDto.Hex, cDto.Alpha), notify: true);
                        break;
                    case ParamKind.Gradient:
                        var gradDto = elem.Deserialize<GradientDto>();
                        if (gradDto != null && gradDto.Stops.Count >= 2)
                        {
                            var gv = new GradientValue(
                                gradDto.Angle,
                                gradDto.Stops.Select(s => new GradientStopValue(s.Pos, RgbaColor.FromHex(s.Hex, s.Alpha))));
                            p.Setting.SetBoxedValue(gv, notify: true);
                        }
                        break;
                }
            }
            catch
            {
                // Keep default value on malformed entry
            }
        }
    }

    public sealed class PersistedConfigDto
    {
        public int Version { get; set; }
        public AppearanceDto? Appearance { get; set; }
        public Dictionary<string, CategoryDto> Categories { get; set; } = new();
        public Dictionary<string, ModuleDto> Modules { get; set; } = new();
        public Dictionary<string, HudWidgetDto> HudWidgets { get; set; } = new();
    }

    public sealed class HudWidgetDto
    {
        public double X { get; set; }
        public double Y { get; set; }
        public bool Enabled { get; set; }
    }

    public sealed class AppearanceDto
    {
        public string StyleHex { get; set; } = AppearanceConfig.DefaultStyleHex;
        public double StyleAlpha { get; set; } = AppearanceConfig.DefaultStyleAlpha;
        public double UiScale { get; set; } = AppearanceConfig.DefaultUiScale;
        public double PanelBlur { get; set; } = AppearanceConfig.DefaultPanelBlur;
        public bool GlassGrain { get; set; } = AppearanceConfig.DefaultGlassGrain;
        public double GrainOpacity { get; set; } = AppearanceConfig.DefaultGrainOpacity;
        public string? GuiKeybind { get; set; } = AppearanceConfig.DefaultGuiKeybind;
        public string ColorFormat { get; set; } = "HEX";
    }

    public sealed class CategoryDto
    {
        public double X { get; set; }
        public double Y { get; set; }
        public bool Collapsed { get; set; }
    }

    public sealed class ModuleDto
    {
        public bool On { get; set; }
        public bool Expanded { get; set; }
        public string? Keybind { get; set; }
        public Dictionary<string, JsonElement> Params { get; set; } = new();
    }

    private sealed class GroupDto
    {
        public bool Expanded { get; set; }
        public Dictionary<string, JsonElement> Params { get; set; } = new();
    }

    private sealed class ColorDto
    {
        public string Hex { get; set; } = "#8FA8FF";
        public double Alpha { get; set; } = 1.0;
    }

    private sealed class GradientDto
    {
        public int Angle { get; set; } = 90;
        public List<GradientStopDto> Stops { get; set; } = new();
    }

    private sealed class GradientStopDto
    {
        public double Pos { get; set; }
        public string Hex { get; set; } = "#8FA8FF";
        public double Alpha { get; set; } = 1.0;
    }
}
