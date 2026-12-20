# Sunny ClickGUI

基于 Direct2D / DirectComposition 的 Windows 原生 .NET 覆盖层 UI 与插件框架。

[English](README.md) · [架构文档](docs/ARCHITECTURE.md) · [设计规范](docs/DESIGN-SPEC.md) · [MIT License](LICENSE)

![Sunny ClickGUI](docs/images/preview-overview.png)

> 纯 UI 与插件框架，不包含任何业务或游戏模块。

## 特性

- **实时桌面毛玻璃** — Direct3D 11 + Direct2D 1.1 + DirectComposition，直接模糊卡片正下方的实时桌面像素。
- **按需重绘** — 无固定帧率空转循环，静止时 0 帧提交、0% CPU 占用。
- **无焦点覆盖与穿透通知** — `WS_EX_NOACTIVATE` 不抢占前台焦点；收起后通知层真鼠标穿透。
- **零依赖插件 SDK** — 内置模块与外部 `plugins/*.dll` 仅依赖 `Sunny.ClickGui.Contracts`（`net6.0`）。
- **开箱即用** — 8 类配置控件与 `.VisibleWhen(...)` 条件显隐、所见即所得 HUD 编辑器、`Profile` 联合快照与通知叠卡。

## 快速开始

环境要求：Windows 10/11 (x64)、[.NET 6 SDK](https://dotnet.microsoft.com/download/dotnet/6.0)。

```powershell
git clone https://github.com/Spkicn/sunny-clickgui.git
cd sunny-clickgui
dotnet build Sunny.ClickGui.Framework.sln -c Release
.\samples\Sunny.ClickGui.SampleHost\bin\Release\net6.0-windows10.0.19041.0\Sunny.ClickGui.SampleHost.exe --show
```

`Right Shift` 呼出/收起 · 左键切换/触发 · 右键展开参数 · `Esc` 关闭。

## 最小模块示例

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

宿主启动与 `HudModuleBase` 示例见 [samples/Sunny.ClickGui.SampleHost](samples/Sunny.ClickGui.SampleHost)，外部 `plugins/*.dll` 插件示例见 [samples/Sunny.ClickGui.SamplePlugin](samples/Sunny.ClickGui.SamplePlugin)。

## 架构

```mermaid
flowchart LR
    Host["宿主程序"]
    Engine["Sunny.ClickGui\n(D3D11 / D2D / DComp)"]
    Contracts["Sunny.ClickGui.Contracts\n(零 UI / Win32 依赖)"]
    Plugins["plugins/*.dll\n(外部模块与 HUD 插件)"]

    Host --> Engine
    Host --> Contracts
    Engine --> Contracts
    Plugins -.->|"运行时共享契约"| Contracts
```

## 已知边界

- **独占全屏**：DirectComposition 无法覆盖独占全屏的 DirectX/Vulkan 画面（窗口化与无边框全屏正常）。
- **输入法（IME）**：`WS_EX_NOACTIVATE` 不支持拉起系统 IME 候选框；常规按键、西文死键及 `Ctrl+V` 粘贴正常。

## 许可

MIT License · DirectX 绑定基于 [Vortice.Windows](https://github.com/amerkoleci/Vortice.Windows)。
