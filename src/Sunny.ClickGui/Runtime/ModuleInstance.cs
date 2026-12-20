using Sunny.ClickGui.Contracts;

namespace Sunny.ClickGui.Runtime;

public sealed class ModuleInstance
{
    public IClickGuiModule Module { get; }
    public ModuleMetadata Metadata => Module.Metadata;
    public string Id => Metadata.Id;
    public string Name => Metadata.Name;
    public string Category => Metadata.Category;
    public ModuleKind Kind => Metadata.Kind;
    public bool Disabled => Metadata.Disabled;

    public bool Enabled { get; private set; }
    private bool _expanded;
    public bool Expanded
    {
        get => _expanded;
        // Radio modules are a single choice, not a drawer. Enforce the rule here
        // as well as in input handling so restored profiles cannot open one.
        set => _expanded = value && !Disabled && Kind != ModuleKind.Radio;
    }
    public string? Keybind { get; set; }
    // Shared with the category's module list by ModuleRegistry. Only Radio
    // instances receive a group; other module kinds never participate.
    internal List<ModuleInstance>? RadioGroup { get; set; }

    // UI animation state (owned by UI thread)
    public double WellProgress { get; set; }
    public double RippleProgress { get; set; }
    public float RippleOriginX { get; set; } = 0.5f;
    public float RippleOriginY { get; set; } = 0.5f;
    public double TriggerProgress { get; set; }
    public bool IsTriggerAnimating { get; set; }
    public double HoverProgress { get; set; }

    public ModuleInstance(IClickGuiModule module)
    {
        Module = module;
        Enabled = (module.Metadata.Kind is ModuleKind.Toggle or ModuleKind.Radio) && !module.Metadata.Disabled && module.Metadata.DefaultEnabled;
        Expanded = !module.Metadata.Disabled && module.Metadata.DefaultExpanded;
        WellProgress = Expanded ? 1.0 : 0.0;
        RippleProgress = Enabled ? 1.0 : 0.0;
        Keybind = module.Metadata.DefaultKeybind;
    }

    public bool SetEnabled(bool enabled, IModuleContext context, bool notify = true)
    {
        if (Disabled || Kind == ModuleKind.Trigger) return false;
        if (Enabled == enabled) return false;
        if (enabled && Kind == ModuleKind.Radio && RadioGroup != null)
        {
            // Disable the previous choice first so OnEnable observes one selected
            // member. The group list is not modified while iterating.
            foreach (var sibling in RadioGroup)
            {
                if (!ReferenceEquals(sibling, this) && sibling.Kind == ModuleKind.Radio && sibling.Enabled)
                    sibling.SetEnabled(false, context, notify);
            }
        }
        Enabled = enabled;
        if (notify)
        {
            if (Enabled) Module.OnEnable(context);
            else Module.OnDisable(context);
        }
        return true;
    }

    public bool Toggle(IModuleContext context, float originX = 0.5f, float originY = 0.5f)
    {
        if (Disabled) return false;
        RippleOriginX = originX;
        RippleOriginY = originY;
        if (Kind == ModuleKind.Trigger)
        {
            TriggerProgress = 0.0;
            IsTriggerAnimating = true;
            Module.OnTrigger(context);
            return true;
        }
        return SetEnabled(!Enabled, context, notify: true);
    }

    public void ResetParameters(IModuleContext context)
    {
        ResetParamList(Module.Parameters);
        Keybind = Metadata.DefaultKeybind;
        Module.OnReset(context);
    }

    private static void ResetParamList(IReadOnlyList<ParamDescriptor> list)
    {
        foreach (var p in list)
        {
            if (p.Kind == ParamKind.Group)
            {
                p.Expanded = p.DefaultExpanded;
                ResetParamList(p.Children);
            }
            else
            {
                p.Setting?.Reset(notify: true);
            }
        }
    }
}

public sealed class HudWidgetState
{
    public ModuleInstance Instance { get; }
    public IHudWidgetModule HudModule { get; }
    public string Id => Instance.Id;
    public string Label => Instance.Name;
    public bool Enabled => Instance.Enabled;

    public double X { get; set; }
    public double Y { get; set; }
    public double Width { get; set; }
    public double Height { get; set; }
    public bool HasExplicitPosition { get; set; }

    public HudWidgetState(ModuleInstance instance, IHudWidgetModule hudModule)
    {
        Instance = instance;
        HudModule = hudModule;
        Width = Math.Max(40, hudModule.DefaultHudLayout.DefaultWidth);
        Height = Math.Max(20, hudModule.DefaultHudLayout.DefaultHeight);
    }

    public void ResetToDefault(int viewportW, int viewportH)
    {
        var def = HudModule.DefaultHudLayout;
        Width = Math.Max(40, def.DefaultWidth);
        Height = Math.Max(20, def.DefaultHeight);
        X = def.DefaultX < 0 ? Math.Max(8, viewportW + def.DefaultX) : def.DefaultX;
        Y = def.DefaultY < 0 ? Math.Max(8, viewportH + def.DefaultY) : def.DefaultY;
        HasExplicitPosition = true;
    }
}

public sealed class CategoryState
{
    public string Title { get; }
    public bool IsProfilePanel { get; set; }
    public double X { get; set; }
    public double Y { get; set; }
    public int ZOrder { get; set; }
    public bool Collapsed { get; set; }
    public double CollapseProgress { get; set; } = 1.0;
    public double ScrollOffset { get; set; }
    public List<ModuleInstance> Modules { get; } = new();

    public CategoryState(string title) => Title = title;
}
