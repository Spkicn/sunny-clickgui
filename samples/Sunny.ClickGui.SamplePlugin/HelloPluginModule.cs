using Sunny.ClickGui.Contracts;

namespace Sunny.ClickGui.SamplePlugin;

/// <summary>
/// Minimal external plugin example.
/// Build this library and drop SamplePlugin.Hello.dll into the host's plugins/ directory.
/// </summary>
[ClickGuiModule("plugin.sample.hello", "Hello Plugin", Category = "Plugins", DefaultEnabled = true, Order = 1)]
public sealed class HelloPluginModule : ModuleBase
{
    public SettingRef<string> Greeting { get; private set; } = null!;
    public SettingRef<double> Delay { get; private set; } = null!;

    protected override void DefineSchema(ModuleSchemaBuilder s)
    {
        Greeting = s.Text("greeting", "Greeting Text", "Loaded from plugins/*.dll");
        Delay = s.Float("delay", "Toast Duration", 1.0, 5.0, 2.8, step: 0.2, decimals: 1);
    }

    public override void OnEnable(IModuleContext context)
    {
        context.Notify(
            title: "Hello Plugin",
            kind: "on",
            description: Greeting.Value,
            durationMs: Delay.Value * 1000.0);
    }
}

[ClickGuiModule("plugin.sample.toast", "Toast Tester", Category = "Plugins", Kind = ModuleKind.Trigger, Order = 2)]
public sealed class ToastTesterPluginModule : ModuleBase
{
    public override void OnTrigger(IModuleContext context)
    {
        context.Notify("Toast Tester", "trigger", "Fired from external plugin DLL.");
    }
}

[ClickGuiModule("plugin.sample.theme", "Theme Sync", Category = "Plugins", Order = 3)]
public sealed class ThemeSyncPluginModule : ModuleBase { }
