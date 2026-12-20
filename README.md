# Sunny ClickGUI

A native Direct2D / DirectComposition overlay UI and plugin framework for .NET on Windows.

[简体中文](README.zh-CN.md) · [Architecture](docs/ARCHITECTURE.md) · [Design Spec](docs/DESIGN-SPEC.md) · [MIT License](LICENSE)

![Sunny ClickGUI](docs/images/preview-overview.png)

> Pure UI & plugin framework — no game or application-specific modules included.

## Highlights

- **Real-time desktop blur** — Direct3D 11 + Direct2D 1.1 + DirectComposition frosted glass over live desktop pixels.
- **On-demand rendering** — no fixed-FPS loop; 0% CPU and 0 frames submitted when idle.
- **Non-activating & click-through** — `WS_EX_NOACTIVATE` overlay keeps foreground focus; passive notifications pass mouse clicks through.
- **Zero-dependency plugin SDK** — modules and `plugins/*.dll` cartridges reference only `Sunny.ClickGui.Contracts` (`net6.0`).
- **Batteries included** — 8 setting controls with `.VisibleWhen(...)`, WYSIWYG HUD Editor, ClickGUI + HUD `Profile` snapshots, and toast notifications.

## Quick Start

Requires Windows 10/11 (x64) and [.NET 6 SDK](https://dotnet.microsoft.com/download/dotnet/6.0).

```powershell
git clone https://github.com/Spkicn/sunny-clickgui.git
cd sunny-clickgui
dotnet build Sunny.ClickGui.Framework.sln -c Release
.\samples\Sunny.ClickGui.SampleHost\bin\Release\net6.0-windows10.0.19041.0\Sunny.ClickGui.SampleHost.exe --show
```

`Right Shift` toggles the overlay · `Left-click` toggles/triggers · `Right-click` opens settings · `Esc` closes.

## Minimal Module

```csharp
using Sunny.ClickGui.Contracts;

[ClickGuiModule("my.blur", "Surface Blur", Category = "Render", DefaultEnabled = true)]
public sealed class SurfaceBlurModule : ModuleBase
{
    private SettingRef<double> _radius = null!;
    private SettingRef<bool> _tint = null!;

    protected override void DefineSchema(ModuleSchemaBuilder s)
    {
        _radius = s.Float("radius", "Blur Radius", 4, 56, 34, step: 1, decimals: 0);
        _tint = s.Bool("tint", "Custom Tint", true);
        s.Color("accent", "Accent Color", "#8FA8FF", 0.88).VisibleWhen(() => _tint.Value);
    }

    public override void OnEnable(IModuleContext ctx)
        => ctx.Notify("Surface Blur", "on", $"Radius: {_radius.Value:0}");
}
```

See [samples/Sunny.ClickGui.SampleHost](samples/Sunny.ClickGui.SampleHost) for hosting & `HudModuleBase` widgets, and [samples/Sunny.ClickGui.SamplePlugin](samples/Sunny.ClickGui.SamplePlugin) for drop-in `plugins/*.dll` extensions.

## Architecture

```mermaid
flowchart LR
    Host["Host App"]
    Engine["Sunny.ClickGui\n(D3D11 / D2D / DComp)"]
    Contracts["Sunny.ClickGui.Contracts\n(Zero UI / Win32 deps)"]
    Plugins["plugins/*.dll\n(External Modules & HUD)"]

    Host --> Engine
    Host --> Contracts
    Engine --> Contracts
    Plugins -.->|"shared at runtime"| Contracts
```

## Limitations

- **Exclusive Fullscreen**: DirectComposition cannot overlay exclusive fullscreen DirectX/Vulkan surfaces (windowed & borderless fullscreen work normally).
- **IME**: `WS_EX_NOACTIVATE` does not host system IME candidate windows; standard keys, Western dead keys, and `Ctrl+V` paste are supported.

## License

MIT License · DirectX bindings via [Vortice.Windows](https://github.com/amerkoleci/Vortice.Windows).
