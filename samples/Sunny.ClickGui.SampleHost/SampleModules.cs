using Sunny.ClickGui.Contracts;

namespace Sunny.ClickGui.SampleHost;

// ── Render (Visual & Surface Controls Showcase) ─────────────────────────

/// <summary>
/// Showcases Float slider, Enum, Bool, nested Group, Color, Gradient, and VisibleWhen.
/// </summary>
[ClickGuiModule("sample.blur", "Surface Blur", Category = "Render", DefaultEnabled = true, DefaultExpanded = true, Order = 1)]
public sealed class SurfaceBlurModule : ModuleBase
{
    public SettingRef<double> Radius { get; private set; } = null!;
    public SettingRef<string> BlendMode { get; private set; } = null!;
    public SettingRef<bool> CustomTint { get; private set; } = null!;
    public SettingRef<RgbaColor> AccentColor { get; private set; } = null!;
    public SettingRef<GradientValue> SurfaceGradient { get; private set; } = null!;

    protected override void DefineSchema(ModuleSchemaBuilder s)
    {
        Radius = s.Float("radius", "Blur Radius", 4.0, 56.0, 34.0, step: 1.0, decimals: 0);
        BlendMode = s.Enum("blend", "Blend Mode", new[] { "Soft Glass", "Frosted", "Crystal", "Matte" }, 0);
        CustomTint = s.Bool("custom_tint", "Custom Tint", true);

        s.Group("palette", "Color Palette", g =>
        {
            AccentColor = g.Color("accent", "Accent Color", "#8FA8FF", 0.88);
            SurfaceGradient = g.Gradient(
                "gradient",
                "Surface Gradient",
                new[]
                {
                    new GradientStopValue(0, RgbaColor.FromHex("#8FA8FF", 1.0)),
                    new GradientStopValue(50, RgbaColor.FromHex("#68D8AD", 1.0)),
                    new GradientStopValue(100, RgbaColor.FromHex("#DFBE82", 1.0))
                },
                defaultAngle: 90);
        }, expanded: true).VisibleWhen(() => CustomTint.Value);
    }
}

[ClickGuiModule("sample.shadow", "Ambient Shadow", Category = "Render", DefaultEnabled = true, Order = 2)]
public sealed class AmbientShadowModule : ModuleBase
{
    protected override void DefineSchema(ModuleSchemaBuilder s)
    {
        s.Float("elevation", "Elevation", 0.0, 48.0, 18.0, step: 1.0, decimals: 0);
        s.Float("opacity", "Opacity", 0.0, 1.0, 0.48, step: 0.02, decimals: 2);
    }
}

[ClickGuiModule("sample.grain", "Glass Grain", Category = "Render", DefaultEnabled = true, Order = 3)]
public sealed class GlassGrainModule : ModuleBase
{
    protected override void DefineSchema(ModuleSchemaBuilder s)
    {
        s.Float("strength", "Grain Strength", 0.01, 0.12, 0.04, step: 0.01, decimals: 2);
    }
}

[ClickGuiModule("sample.motion", "Motion Curves", Category = "Render", Order = 4)]
public sealed class MotionCurvesModule : ModuleBase
{
    protected override void DefineSchema(ModuleSchemaBuilder s)
    {
        s.Enum("curve", "Open Curve", new[] { "Split Tether", "Classic", "Magnetic", "Condense" }, 0);
        s.Float("speed", "Speed Scale", 0.5, 2.0, 1.0, step: 0.05, decimals: 2);
    }
}

[ClickGuiModule("sample.hdr", "HDR Tone Map", Category = "Render", Disabled = true, Order = 5)]
public sealed class HdrToneMapModule : ModuleBase { }

// ── Other (Inputs, Multi-Select, Trigger & Utility Showcase) ────────────

/// <summary>
/// Showcases Multi-select, Text, File, Folder, Process inputs, and searchable long dropdown (>6 items).
/// </summary>
[ClickGuiModule("sample.workspace", "Workspace Paths", Category = "Other", DefaultEnabled = true, DefaultExpanded = true, Order = 1)]
public sealed class WorkspacePathsModule : ModuleBase
{
    protected override void DefineSchema(ModuleSchemaBuilder s)
    {
        s.Multi("layers", "Active Layers", new[] { "Backdrop", "Shadow", "Grain", "Outline" }, new[] { "Backdrop", "Shadow" });
        s.File("config_file", "Config File", @"C:\Users\Public\Documents\sunny-theme.json");
        s.Folder("export_dir", "Export Folder", @"C:\Users\Public\Pictures\captures");
        s.Process("target_proc", "Target Process", "explorer.exe");
        s.Enum(
            "region",
            "Preset Region",
            new[] { "North America", "Europe West", "Europe Central", "Asia Pacific", "Tokyo", "Singapore", "Sydney", "South America" },
            defaultIndex: 4);
    }
}

/// <summary>
/// Showcases one-shot Trigger modules (dual-wave erase animation, never stays enabled) and notifications.
/// </summary>
[ClickGuiModule("sample.action", "Quick Action", Category = "Other", Kind = ModuleKind.Trigger, Order = 2)]
public sealed class QuickActionModule : ModuleBase
{
    public override void OnTrigger(IModuleContext context)
    {
        context.Notify(
            title: "Quick Action",
            kind: "trigger",
            description: "One-shot trigger executed cleanly.",
            key: "sample.action");
    }
}

[ClickGuiModule("sample.autolayout", "Auto Layout", Category = "Other", DefaultEnabled = true, Order = 3)]
public sealed class AutoLayoutModule : ModuleBase
{
    protected override void DefineSchema(ModuleSchemaBuilder s)
    {
        s.Bool("snap", "Magnetic Snap", true);
        s.Float("margin", "Safe Margin", 8.0, 48.0, 16.0, step: 2.0, decimals: 0);
    }
}

[ClickGuiModule("sample.focusguard", "Focus Guard", Category = "Other", Order = 4)]
public sealed class FocusGuardModule : ModuleBase { }

[ClickGuiModule("sample.clipboard", "Clipboard Sync", Category = "Other", Order = 5)]
public sealed class ClipboardSyncModule : ModuleBase { }

// ── Presets (Radio Single-Select Group Showcase) ────────────────────────

[ClickGuiModule("sample.preset.balanced", "Balanced Mode", Category = "Presets", Kind = ModuleKind.Radio, DefaultEnabled = true, Order = 1)]
public sealed class BalancedPresetModule : ModuleBase { }

[ClickGuiModule("sample.preset.focus", "Focus Mode", Category = "Presets", Kind = ModuleKind.Radio, Order = 2)]
public sealed class FocusPresetModule : ModuleBase { }

[ClickGuiModule("sample.preset.minimal", "Minimal Mode", Category = "Presets", Kind = ModuleKind.Radio, Order = 3)]
public sealed class MinimalPresetModule : ModuleBase { }

[ClickGuiModule("sample.preset.cinema", "Cinema Mode", Category = "Presets", Kind = ModuleKind.Radio, Order = 4)]
public sealed class CinemaPresetModule : ModuleBase { }

[ClickGuiModule("sample.preset.contrast", "High Contrast", Category = "Presets", Kind = ModuleKind.Radio, Order = 5)]
public sealed class HighContrastPresetModule : ModuleBase { }

// ── HUD (Decoupled HudModuleBase Widgets Showcase) ──────────────────────

[ClickGuiModule("sample.hud.watermark", "Watermark", Category = "HUD", DefaultEnabled = true, DefaultExpanded = true, Order = 1)]
public sealed class SampleWatermarkHud : HudModuleBase
{
    private SettingRef<string> _title = null!;

    public override HudWidgetLayout DefaultHudLayout => new(20, 20, 148, 28);

    protected override void DefineSchema(ModuleSchemaBuilder s)
    {
        _title = s.Text("title", "Brand Title", "sunny", "Brand title…");
        s.Enum("style", "Chip Style", new[] { "Minimal", "Frosted", "Accent" }, 0);
        s.Bool("show_ver", "Show Version", true);
    }

    public override void OnSettingChanged(IModuleContext context, ISettingRef setting)
    {
        if (setting == _title) context.SetBrandTitle(_title.Value);
    }

    public override HudRenderSnapshot GetHudSnapshot(IModuleContext context)
        => new($"✦ {context.BrandTitle}", "ClickGUI");
}

[ClickGuiModule("sample.hud.active", "Active Modules", Category = "HUD", DefaultEnabled = true, Order = 2)]
public sealed class SampleActiveListHud : HudModuleBase
{
    public override HudWidgetLayout DefaultHudLayout => new(-20, 20, 160, 96);

    public override HudRenderSnapshot GetHudSnapshot(IModuleContext context)
    {
        var enabled = context.GetEnabledModuleNames();
        return new HudRenderSnapshot(
            PrimaryText: "Active Modules",
            Lines: enabled.Count > 0 ? enabled : new[] { "No active modules" },
            MirrorAlignmentOnLeft: true);
    }
}

[ClickGuiModule("sample.hud.status", "Session Card", Category = "HUD", DefaultEnabled = true, Order = 3)]
public sealed class SampleSessionCardHud : HudModuleBase
{
    public override HudWidgetLayout DefaultHudLayout => new(20, -24, 196, 56);

    public override HudRenderSnapshot GetHudSnapshot(IModuleContext context)
        => new(
            PrimaryText: "Sunny Framework",
            SecondaryText: "Direct2D / DComp",
            BarProgress: 0.78,
            AvatarBadge: "SC",
            HasCardSurface: true);
}

[ClickGuiModule("sample.hud.clock", "Clock Chip", Category = "HUD", Order = 4)]
public sealed class SampleClockHud : HudModuleBase
{
    public override HudWidgetLayout DefaultHudLayout => new(20, 60, 116, 26);

    public override HudRenderSnapshot GetHudSnapshot(IModuleContext context)
        => new("TIME", DateTime.Now.ToString("HH:mm:ss"));
}

[ClickGuiModule("sample.hud.graph", "Frame Graph", Category = "HUD", Order = 5)]
public sealed class SampleFrameGraphHud : HudModuleBase
{
    public override HudWidgetLayout DefaultHudLayout => new(-20, -24, 140, 28);

    public override HudRenderSnapshot GetHudSnapshot(IModuleContext context)
        => new("RENDER", "0% idle");
}
