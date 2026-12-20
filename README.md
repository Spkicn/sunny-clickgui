# Sunny ClickGUI

A native Direct2D / DirectComposition overlay UI and plugin framework for .NET on Windows.

[简体中文](README.zh-CN.md) · [License (MIT)](LICENSE)

![Sunny ClickGUI](docs/images/preview-overview.png)

## Overview

Sunny ClickGUI renders a borderless frosted-glass overlay directly on top of the Windows desktop using **Direct3D 11**, **Direct2D 1.1**, **DirectWrite**, and **DirectComposition**.

This repository contains **only the UI framework and plugin SDK** — no application-specific or game-specific modules are included. Modules and HUD widgets are written against a zero-dependency contract library (`Sunny.ClickGui.Contracts`) and can be either compiled into your host or dropped into `plugins/*.dll` at runtime.

## Features

- Real-time desktop backdrop blur via GDI capture + two-stage Direct2D Gaussian blur and saturation pass, with radius tolerance caching.
- On-demand rendering: no fixed-FPS loop; 0% CPU and 0 frames submitted while idle.
- Non-activating overlay (`WS_EX_NOACTIVATE`) that keeps foreground window focus, plus true click-through passive mode (`WS_EX_LAYERED | WS_EX_TRANSPARENT` + `HTTRANSPARENT`) for toast notifications when the GUI is closed.
- Decoupled plugin loader using collectible `AssemblyLoadContext`s (`plugins/*.dll`).
- Built-in control set: sliders (`Shift` for 1/10 fine-tuning, double-click for direct input), toggles, searchable single/multi-select dropdowns, `HEX/RGBA/HSB/HSL` color & 2–5 stop gradient pickers, text/file/folder/process inputs, collapsible groups, and dynamic `.VisibleWhen(...)` predicates.
- Built-in WYSIWYG HUD Editor (magnetic edge/center snapping, arrow-key nudge), unified ClickGUI + HUD `Profile` snapshots, and an in-process notification stack.

## Build & Run

Requires Windows 10/11 (x64) and the [.NET 6 SDK](https://dotnet.microsoft.com/download/dotnet/6.0).

```powershell
git clone https://github.com/Spkicn/sunny-clickgui.git
cd sunny-clickgui
dotnet build Sunny.ClickGui.Framework.sln -c Release
.\samples\Sunny.ClickGui.SampleHost\bin\Release\net6.0-windows\Sunny.ClickGui.SampleHost.exe --show
```

- `Right Shift` toggles the overlay; `Esc` dismisses popovers, clears search, then hides the UI.
- Left-click toggles/triggers a module; right-click opens its settings drawer.
- Switch to **HUD Editor** in the top bar to drag and snap HUD widgets.
- Offscreen PNG rendering (useful for visual diffs without opening a window):

```powershell
.\samples\Sunny.ClickGui.SampleHost\bin\Release\net6.0-windows\Sunny.ClickGui.SampleHost.exe --render out.png --size 1400x820 --demo
```

## Usage

### Defining a module

Reference only `Sunny.ClickGui.Contracts` (`net6.0`):

```csharp
using Sunny.ClickGui.Contracts;

[ClickGuiModule("my.blur", "Surface Blur", Category = "Render", DefaultEnabled = true)]
public sealed class SurfaceBlurModule : ModuleBase
{
    public SettingRef<double> Radius { get; private set; } = null!;
    public SettingRef<bool> CustomTint { get; private set; } = null!;
    public SettingRef<RgbaColor> Accent { get; private set; } = null!;

    protected override void DefineSchema(ModuleSchemaBuilder s)
    {
        Radius = s.Float("radius", "Blur Radius", 4, 56, 34, step: 1, decimals: 0);
        CustomTint = s.Bool("tint", "Custom Tint", true);
        Accent = s.Color("accent", "Accent Color", "#8FA8FF", 0.88)
            .VisibleWhen(() => CustomTint.Value);
    }

    public override void OnEnable(IModuleContext context)
        => context.Notify("Surface Blur", "on", $"Radius: {Radius.Value:0}");
}
```

### Defining a HUD widget

Inherit `HudModuleBase` to opt into the HUD Editor and Profile snapshots automatically:

```csharp
using Sunny.ClickGui.Contracts;

[ClickGuiModule("my.hud.clock", "Clock", Category = "HUD", DefaultEnabled = true)]
public sealed class ClockHudModule : HudModuleBase
{
    public override HudWidgetLayout DefaultHudLayout => new(20, 20, 120, 28);

    public override HudRenderSnapshot GetHudSnapshot(IModuleContext context)
        => new("TIME", DateTime.Now.ToString("HH:mm:ss"));
}
```

### Hosting

```csharp
using Sunny.ClickGui;
using Sunny.ClickGui.Runtime;

var registry = new ModuleRegistry();
registry.RegisterFromAssembly(typeof(Program).Assembly);
registry.LoadPluginsFromDirectory(Path.Combine(AppContext.BaseDirectory, "plugins"));

using var host = new ClickGuiHost(registry);
host.Run(autoShow: true);
```

### External plugins (`plugins/*.dll`)

Create a `net6.0` class library referencing `Sunny.ClickGui.Contracts` with `<Private>false</Private>` and `<ExcludeAssets>runtime</ExcludeAssets>` so the host's shared Contracts assembly is reused at runtime (see [samples/Sunny.ClickGui.SamplePlugin](samples/Sunny.ClickGui.SamplePlugin/Sunny.ClickGui.SamplePlugin.csproj)).

Drop the built `.dll` into `<HostExeDir>/plugins/`. Note that DLLs whose filenames start with `Sunny.ClickGui` are skipped by the loader to avoid reloading host assemblies.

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

```text
src/
  Sunny.ClickGui.Contracts/   # Zero-dependency SDK (ModuleBase, HudModuleBase, schema builder)
  Sunny.ClickGui/             # D3D11/D2D/DComp renderer, layout/input engine, plugin loader
samples/
  Sunny.ClickGui.SampleHost/  # Minimal host + showcase modules and HUD widgets
  Sunny.ClickGui.SamplePlugin/# External drop-in plugin DLL example
docs/                         # DESIGN-SPEC.md, ARCHITECTURE.md
```

## Known Limitations

- **Exclusive Fullscreen**: DirectComposition cannot overlay exclusive fullscreen DirectX/Vulkan surfaces. Windowed and borderless fullscreen work as expected.
- **IME**: Because the overlay uses `WS_EX_NOACTIVATE`, system IME composition/candidate windows are not supported. Standard keys, Western dead-key composition, and `Ctrl+V` clipboard paste work normally.

## Credits & License

- DirectX bindings via [Vortice.Windows](https://github.com/amerkoleci/Vortice.Windows).
- Licensed under the [MIT License](LICENSE).
