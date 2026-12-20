using Sunny.ClickGui.Contracts;

namespace Sunny.ClickGui.SystemModules;

/// <summary>
/// Framework-owned core module (System > Click GUI): manages global appearance,
/// glass surface parameters, and overlay visibility toggle. Completely decoupled from user/plugin modules.
/// </summary>
[ClickGuiModule("system.clickgui", "Click GUI", Category = "System", Kind = ModuleKind.Trigger, Order = 1)]
public sealed class ClickGuiModule : ModuleBase
{
    public SettingRef<RgbaColor> Style { get; private set; } = null!;
    public SettingRef<double> UiScale { get; private set; } = null!;
    public SettingRef<double> PanelBlur { get; private set; } = null!;
    public SettingRef<bool> GlassGrain { get; private set; } = null!;
    public SettingRef<double> GrainOpacity { get; private set; } = null!;

    protected override void DefineSchema(ModuleSchemaBuilder s)
    {
        Style = s.Color("style", "Style", "#EAECEF", 1.0);
        s.Group("glass-grp", "Glass Surface", g =>
        {
            UiScale = g.Float("scale", "UI Scale", 0.90, 1.50, 1.20, 0.05, 2);
            PanelBlur = g.Float("blur", "Panel Blur", 12.0, 56.0, 34.0, 2.0, 0);
            GlassGrain = g.Bool("grain", "Glass Grain", true);
            GrainOpacity = g.Float("grainOpacity", "Grain Opacity", 0.01, 0.12, 0.04, 0.01, 2)
                .VisibleWhen(() => GlassGrain.Value);
        }, expanded: true);
    }

    public override void Initialize(IModuleContext context)
    {
        base.Initialize(context);
        PushAppearance(context);
    }

    public override void OnTrigger(IModuleContext context)
    {
        context.ToggleClickGui();
    }

    public override void OnSettingChanged(IModuleContext context, ISettingRef setting)
    {
        PushAppearance(context);
    }

    public override void OnReset(IModuleContext context)
    {
        PushAppearance(context);
    }

    private void PushAppearance(IModuleContext context)
    {
        context.SetAppearanceSettings(new AppearanceSettings(
            StyleColor: Style.Value,
            UiScale: UiScale.Value,
            PanelBlur: PanelBlur.Value,
            GlassGrain: GlassGrain.Value,
            GrainOpacity: GrainOpacity.Value));
    }
}

/// <summary>
/// Framework-owned notification center module (System > Notifications): configures stack mode,
/// enter/exit motion, wavefront flash, cursor proximity glow, progress style, coalescing, and actions.
/// </summary>
[ClickGuiModule("system.notifications", "Notifications", Category = "System", DefaultEnabled = true, Order = 2)]
public sealed class NotificationsModule : ModuleBase
{
    public SettingRef<string> StackMode { get; private set; } = null!;
    public SettingRef<string> Motion { get; private set; } = null!;
    public SettingRef<bool> WavefrontFlash { get; private set; } = null!;
    public SettingRef<bool> ProximityGlow { get; private set; } = null!;
    public SettingRef<string> ProgressStyle { get; private set; } = null!;
    public SettingRef<bool> SmartCoalesce { get; private set; } = null!;
    public SettingRef<bool> ActionButtons { get; private set; } = null!;
    public SettingRef<double> Duration { get; private set; } = null!;
    public SettingRef<double> MaxVisible { get; private set; } = null!;

    private bool _enabled = true;
    private bool _initialized;

    protected override void DefineSchema(ModuleSchemaBuilder s)
    {
        StackMode = s.Enum("stackMode", "Stack Mode", new[] { "Depth Stack", "Expanded" }, 0);
        Motion = s.Enum("motion", "Motion", new[] { "Curtain", "Rise", "Elastic", "Optical", "Slide" }, 0);
        WavefrontFlash = s.Bool("wavefront", "Wavefront Flash", true);
        ProximityGlow = s.Bool("proximityGlow", "Proximity Glow", true);
        ProgressStyle = s.Enum("progressStyle", "Progress Style", new[] { "Backdrop Fill", "Bottom Bar", "Mono Timer", "Left Rail", "None" }, 0);
        SmartCoalesce = s.Bool("coalesce", "Smart Coalesce", true);
        ActionButtons = s.Bool("actions", "Action Buttons", true);
        Duration = s.Float("duration", "Duration", 1.2, 6.0, 2.8, 0.2, 1);
        MaxVisible = s.Float("maxVisible", "Max Visible", 2.0, 6.0, 5.0, 1.0, 0);
    }

    public override void Initialize(IModuleContext context)
    {
        base.Initialize(context);
        _enabled = Metadata.DefaultEnabled;
        PushSettings(context);
        _initialized = true;
    }

    public override void OnEnable(IModuleContext context)
    {
        _enabled = true;
        PushSettings(context);
    }

    public override void OnDisable(IModuleContext context)
    {
        _enabled = false;
        PushSettings(context);
    }

    public override void OnSettingChanged(IModuleContext context, ISettingRef setting)
    {
        PushSettings(context);
    }

    public override void OnReset(IModuleContext context)
    {
        PushSettings(context);
    }

    private void PushSettings(IModuleContext context)
    {
        bool active = _initialized ? context.IsModuleEnabled(Metadata.Id) : _enabled;
        context.SetNotificationSettings(new NotificationSettings(
            Enabled: active,
            StackMode: StackMode.Value,
            Motion: Motion.Value,
            WavefrontFlash: WavefrontFlash.Value,
            ProximityGlow: ProximityGlow.Value,
            ProgressStyle: ProgressStyle.Value,
            SmartCoalesce: SmartCoalesce.Value,
            ActionButtons: ActionButtons.Value,
            DurationSeconds: Math.Clamp(Duration.Value, 1.2, 6.0),
            MaxVisible: Math.Clamp((int)Math.Round(MaxVisible.Value), 2, 6)));
    }
}
