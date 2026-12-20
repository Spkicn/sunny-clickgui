using System.Reflection;
using System.Runtime.Loader;
using Sunny.ClickGui.Contracts;
using Sunny.ClickGui.SystemModules;

namespace Sunny.ClickGui.Runtime;

internal sealed class PluginLoadContext : AssemblyLoadContext
{
    private readonly AssemblyDependencyResolver _resolver;

    public PluginLoadContext(string pluginPath) : base(isCollectible: true)
    {
        _resolver = new AssemblyDependencyResolver(pluginPath);
    }

    protected override Assembly? Load(AssemblyName assemblyName)
    {
        // Share Contracts assembly with the host to preserve type identity
        if (string.Equals(assemblyName.Name, typeof(IClickGuiModule).Assembly.GetName().Name, StringComparison.OrdinalIgnoreCase))
        {
            return typeof(IClickGuiModule).Assembly;
        }

        string? assemblyPath = _resolver.ResolveAssemblyToPath(assemblyName);
        return assemblyPath != null ? LoadFromAssemblyPath(assemblyPath) : null;
    }
}

public sealed class ModuleContext : IModuleContext
{
    private readonly ModuleRegistry _registry;
    public string BrandTitle { get; private set; } = "sunny";
    public NotificationSettings NotificationSettings { get; private set; } = new();
    public AppearanceSettings AppearanceSettings => new(
        _registry.Appearance.StyleColor,
        _registry.Appearance.UiScale,
        _registry.Appearance.PanelBlur,
        _registry.Appearance.GlassGrain,
        _registry.Appearance.GrainOpacity);
    public event Action<string>? BrandTitleChanged;
    public event Action<NotificationSettings>? NotificationSettingsChanged;
    public event Action<AppearanceSettings>? AppearanceSettingsChanged;
    public event Action? ToggleClickGuiRequested;
    public event Action<NotificationRequest>? NotificationRequested;

    internal ModuleContext(ModuleRegistry registry) => _registry = registry;

    public void Log(string message) => GuiLog.Write($"[module] {message}");

    public void SetBrandTitle(string title)
    {
        string next = string.IsNullOrWhiteSpace(title) ? "sunny" : title.Trim();
        if (string.Equals(BrandTitle, next, StringComparison.Ordinal)) return;
        BrandTitle = next;
        BrandTitleChanged?.Invoke(BrandTitle);
    }

    public bool IsModuleEnabled(string moduleId)
        => _registry.FindModule(moduleId)?.Enabled ?? false;

    public IReadOnlyList<string> GetEnabledModuleNames(string? excludeCategory = "System")
    {
        var list = new List<string>();
        foreach (var mod in _registry.AllModules)
        {
            if (!mod.Enabled || mod.Disabled) continue;
            // A Radio selection is configuration of a mode, not an active feature.
            // Keep IsModuleEnabled(id) truthful for feature code, but do not expose
            // the radio labels in Array List-style enabled name lists.
            if (mod.Kind == ModuleKind.Radio) continue;
            if (!string.IsNullOrEmpty(excludeCategory) &&
                string.Equals(mod.Category, excludeCategory, StringComparison.OrdinalIgnoreCase))
            {
                continue;
            }
            list.Add(mod.Name);
        }
        return list;
    }

    public void SetNotificationSettings(NotificationSettings settings)
    {
        NotificationSettings = settings ?? new NotificationSettings();
        NotificationSettingsChanged?.Invoke(NotificationSettings);
    }

    public void SetAppearanceSettings(AppearanceSettings settings)
    {
        if (settings == null) return;
        _registry.Appearance.StyleColor = settings.StyleColor;
        _registry.Appearance.UiScale = Math.Clamp(settings.UiScale, 0.90, 1.50);
        _registry.Appearance.PanelBlur = Math.Clamp(settings.PanelBlur, 12.0, 56.0);
        _registry.Appearance.GlassGrain = settings.GlassGrain;
        _registry.Appearance.GrainOpacity = Math.Clamp(settings.GrainOpacity, 0.01, 0.12);
        AppearanceSettingsChanged?.Invoke(AppearanceSettings);
    }

    public void ToggleClickGui()
        => ToggleClickGuiRequested?.Invoke();

    public void Notify(
        string title,
        string kind = "trigger",
        string description = "",
        string? key = null,
        string? actionLabel = null,
        Action? actionCallback = null,
        double? durationMs = null)
        => NotificationRequested?.Invoke(new NotificationRequest(
            title,
            kind,
            description,
            key,
            actionLabel,
            actionCallback,
            durationMs));
}

public sealed class ModuleRegistry
{
    private static readonly string[] PreferredCategoryOrder = { "Combat", "Movement", "Render", "Other", "HUD", "World", "System", "Process", "Profile" };

    private readonly Dictionary<string, ModuleInstance> _byId = new(StringComparer.OrdinalIgnoreCase);
    private readonly Dictionary<string, CategoryState> _categories = new(StringComparer.OrdinalIgnoreCase);
    private readonly List<HudWidgetState> _hudWidgets = new();
    private readonly List<PluginLoadContext> _pluginContexts = new();

    public ModuleContext Context { get; }
    public AppearanceConfig Appearance { get; } = new();
    public IReadOnlyList<HudWidgetState> HudWidgets => _hudWidgets;

    public IReadOnlyList<CategoryState> Categories =>
        _categories.Values
            .OrderBy(c =>
            {
                int idx = Array.FindIndex(PreferredCategoryOrder, p => string.Equals(p, c.Title, StringComparison.OrdinalIgnoreCase));
                return idx >= 0 ? idx : PreferredCategoryOrder.Length;
            })
            .ThenBy(c => c.Title, StringComparer.OrdinalIgnoreCase)
            .ToList();

    public IEnumerable<ModuleInstance> AllModules => _byId.Values;

    public event Action<ModuleInstance>? ModuleRegistered;
    public event Action<ModuleInstance, ISettingRef>? SettingChanged;

    public ModuleRegistry()
    {
        Context = new ModuleContext(this);
    }

    public ModuleInstance? FindModule(string id)
        => _byId.TryGetValue(id, out var inst) ? inst : null;

    /// <summary>
    /// Idempotently mounts the framework's built-in System modules (Click GUI, Notifications)
    /// so any host using Sunny.ClickGui has them out of the box without depending on user/plugin modules.
    /// </summary>
    public void RegisterFrameworkModules()
    {
        if (!_byId.ContainsKey("system.clickgui")) Register(new ClickGuiModule());
        if (!_byId.ContainsKey("system.notifications")) Register(new NotificationsModule());
        if (!_categories.ContainsKey("Profile"))
        {
            _categories["Profile"] = new CategoryState("Profile") { IsProfilePanel = true };
        }
    }

    public HudWidgetState? FindHudWidget(string moduleId)
        => _hudWidgets.FirstOrDefault(w => string.Equals(w.Id, moduleId, StringComparison.OrdinalIgnoreCase));

    public void EnsureHudWidgetPositions(int viewportW, int viewportH)
    {
        foreach (var w in _hudWidgets)
        {
            if (!w.HasExplicitPosition) w.ResetToDefault(viewportW, viewportH);
        }
    }

    public void ResetHudWidgetPositions(int viewportW, int viewportH)
    {
        foreach (var w in _hudWidgets)
        {
            w.ResetToDefault(viewportW, viewportH);
        }
    }

    public ModuleInstance Register(IClickGuiModule module)
    {
        ArgumentNullException.ThrowIfNull(module);
        if (_byId.ContainsKey(module.Metadata.Id))
        {
            throw new InvalidOperationException($"Duplicate module ID '{module.Metadata.Id}'.");
        }

        module.Initialize(Context);
        var instance = new ModuleInstance(module);

        foreach (var setting in module.Settings.Values)
        {
            var captured = setting;
            var prev = captured.Descriptor.OnChangeCallback;
            captured.Descriptor.OnChangeCallback = val =>
            {
                prev?.Invoke(val);
                module.OnSettingChanged(Context, captured);
                SettingChanged?.Invoke(instance, captured);
            };
        }

        _byId[instance.Id] = instance;

        if (!_categories.TryGetValue(instance.Category, out var cat))
        {
            cat = new CategoryState(instance.Category);
            if (string.Equals(cat.Title, "World", StringComparison.OrdinalIgnoreCase))
            {
                cat.Collapsed = true;
                cat.CollapseProgress = 0.0;
            }
            _categories[instance.Category] = cat;
        }

        cat.Modules.Add(instance);
        if (instance.Kind == ModuleKind.Radio)
        {
            instance.RadioGroup = cat.Modules;
            // DefaultEnabled radio declarations in one category still describe one
            // selection. The most recently registered default wins; later config,
            // profile and user actions can select any other member.
            if (instance.Enabled)
            {
                foreach (var sibling in cat.Modules)
                {
                    if (ReferenceEquals(sibling, instance) || sibling.Kind != ModuleKind.Radio || !sibling.Enabled) continue;
                    sibling.SetEnabled(false, Context, notify: false);
                    sibling.RippleProgress = 0.0;
                }
            }
        }
        cat.Modules.Sort((a, b) =>
        {
            int cmp = a.Metadata.Order.CompareTo(b.Metadata.Order);
            return cmp != 0 ? cmp : string.Compare(a.Name, b.Name, StringComparison.OrdinalIgnoreCase);
        });

        if (module is IHudWidgetModule hudMod)
        {
            var widget = new HudWidgetState(instance, hudMod);
            _hudWidgets.Add(widget);
            _hudWidgets.Sort((a, b) =>
            {
                int cmp = a.Instance.Metadata.Order.CompareTo(b.Instance.Metadata.Order);
                return cmp != 0 ? cmp : string.Compare(a.Label, b.Label, StringComparison.OrdinalIgnoreCase);
            });
        }

        ModuleRegistered?.Invoke(instance);
        return instance;
    }

    public int RegisterFromAssembly(Assembly assembly)
    {
        int count = 0;
        Type[] types;
        try
        {
            types = assembly.GetTypes();
        }
        catch (ReflectionTypeLoadException ex)
        {
            types = ex.Types.Where(t => t != null).Cast<Type>().ToArray();
        }

        foreach (var type in types)
        {
            if (type.IsAbstract || type.IsInterface) continue;
            if (!typeof(IClickGuiModule).IsAssignableFrom(type)) continue;
            if (type.GetCustomAttribute<ClickGuiModuleAttribute>() == null) continue;

            try
            {
                if (Activator.CreateInstance(type) is IClickGuiModule mod)
                {
                    if (!_byId.ContainsKey(mod.Metadata.Id))
                    {
                        Register(mod);
                        count++;
                    }
                }
            }
            catch (Exception ex)
            {
                GuiLog.Write($"Failed to instantiate module '{type.FullName}': {ex.Message}");
            }
        }
        return count;
    }

    public int LoadPluginsFromDirectory(string pluginsDirectory)
    {
        if (string.IsNullOrWhiteSpace(pluginsDirectory) || !Directory.Exists(pluginsDirectory))
        {
            return 0;
        }

        int loadedCount = 0;
        foreach (string dllPath in Directory.EnumerateFiles(pluginsDirectory, "*.dll", SearchOption.TopDirectoryOnly))
        {
            string fileName = Path.GetFileName(dllPath);
            if (fileName.StartsWith("Sunny.ClickGui", StringComparison.OrdinalIgnoreCase)) continue;

            try
            {
                string fullPath = Path.GetFullPath(dllPath);
                var alc = new PluginLoadContext(fullPath);
                var asm = alc.LoadFromAssemblyPath(fullPath);
                int added = RegisterFromAssembly(asm);
                if (added > 0)
                {
                    _pluginContexts.Add(alc);
                    loadedCount += added;
                    GuiLog.Write($"Loaded {added} module(s) from plugin '{fileName}'");
                }
                else
                {
                    alc.Unload();
                }
            }
            catch (Exception ex)
            {
                GuiLog.Write($"Failed to load plugin '{fileName}': {ex.Message}");
            }
        }
        return loadedCount;
    }
}
