using System.Reflection;

namespace Sunny.ClickGui.Contracts;

[AttributeUsage(AttributeTargets.Class, Inherited = false, AllowMultiple = false)]
public sealed class ClickGuiModuleAttribute : Attribute
{
    public string Id { get; }
    public string Name { get; }
    public string Category { get; init; } = "Other";
    public ModuleKind Kind { get; init; } = ModuleKind.Toggle;
    public string? DefaultKeybind { get; init; }
    public bool DefaultEnabled { get; init; }
    public bool DefaultExpanded { get; init; }
    public bool Disabled { get; init; }
    public int Order { get; init; }

    public ClickGuiModuleAttribute(string id, string name)
    {
        Id = id;
        Name = name;
    }
}

public sealed record ModuleMetadata(
    string Id,
    string Name,
    string Category,
    ModuleKind Kind,
    string? DefaultKeybind,
    bool DefaultEnabled,
    bool DefaultExpanded,
    bool Disabled,
    int Order);

public sealed record AppearanceSettings(
    RgbaColor StyleColor,
    double UiScale = 1.20,
    double PanelBlur = 34.0,
    bool GlassGrain = true,
    double GrainOpacity = 0.04);

public sealed record NotificationSettings(
    bool Enabled = true,
    string StackMode = "Depth Stack",
    string Motion = "Curtain",
    bool WavefrontFlash = true,
    bool ProximityGlow = true,
    string ProgressStyle = "Backdrop Fill",
    bool SmartCoalesce = true,
    bool ActionButtons = true,
    double DurationSeconds = 2.8,
    int MaxVisible = 5);

public sealed record NotificationRequest(
    string Title,
    string Kind = "trigger",
    string Description = "",
    string? Key = null,
    string? ActionLabel = null,
    Action? ActionCallback = null,
    double? DurationMs = null);

public interface IModuleContext
{
    void Log(string message);
    void SetBrandTitle(string title);
    string BrandTitle { get; }
    bool IsModuleEnabled(string moduleId);
    IReadOnlyList<string> GetEnabledModuleNames(string? excludeCategory = "System");
    NotificationSettings NotificationSettings { get; }
    void SetNotificationSettings(NotificationSettings settings);
    AppearanceSettings AppearanceSettings { get; }
    void SetAppearanceSettings(AppearanceSettings settings);
    void ToggleClickGui();
    void Notify(
        string title,
        string kind = "trigger",
        string description = "",
        string? key = null,
        string? actionLabel = null,
        Action? actionCallback = null,
        double? durationMs = null);
}

public interface IClickGuiModule
{
    ModuleMetadata Metadata { get; }
    IReadOnlyList<ParamDescriptor> Parameters { get; }
    IReadOnlyDictionary<string, ISettingRef> Settings { get; }

    void Initialize(IModuleContext context);
    void OnEnable(IModuleContext context);
    void OnDisable(IModuleContext context);
    void OnTrigger(IModuleContext context);
    void OnSettingChanged(IModuleContext context, ISettingRef setting);
    void OnReset(IModuleContext context);
}

public abstract class ModuleBase : IClickGuiModule
{
    private readonly List<ParamDescriptor> _parameters = new();
    private readonly Dictionary<string, ISettingRef> _settings = new(StringComparer.OrdinalIgnoreCase);
    private bool _schemaBuilt;

    public ModuleMetadata Metadata { get; }
    public IReadOnlyList<ParamDescriptor> Parameters
    {
        get
        {
            EnsureSchema();
            return _parameters;
        }
    }

    public IReadOnlyDictionary<string, ISettingRef> Settings
    {
        get
        {
            EnsureSchema();
            return _settings;
        }
    }

    protected ModuleBase()
    {
        var attr = GetType().GetCustomAttribute<ClickGuiModuleAttribute>()
            ?? throw new InvalidOperationException(
                $"Module type '{GetType().FullName}' must be decorated with [ClickGuiModule(id, name)].");

        Metadata = new ModuleMetadata(
            attr.Id,
            attr.Name,
            attr.Category,
            attr.Kind,
            attr.DefaultKeybind,
            attr.DefaultEnabled,
            attr.DefaultExpanded,
            attr.Disabled,
            attr.Order);
    }

    private void EnsureSchema()
    {
        if (_schemaBuilt) return;
        _schemaBuilt = true;
        var builder = new ModuleSchemaBuilder(_parameters, _settings);
        DefineSchema(builder);
    }

    protected virtual void DefineSchema(ModuleSchemaBuilder schema) { }

    public virtual void Initialize(IModuleContext context) => EnsureSchema();
    public virtual void OnEnable(IModuleContext context) { }
    public virtual void OnDisable(IModuleContext context) { }
    public virtual void OnTrigger(IModuleContext context) { }
    public virtual void OnSettingChanged(IModuleContext context, ISettingRef setting) { }
    public virtual void OnReset(IModuleContext context) { }
}
