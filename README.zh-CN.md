# Sunny ClickGUI

基于 Direct2D / DirectComposition 的 Windows 原生 .NET 覆盖层 UI 与插件框架。

[English](README.md) · [MIT License](LICENSE)

![Sunny ClickGUI](docs/images/preview-overview.png)

## 简介

Sunny ClickGUI 直接通过 **Direct3D 11**、**Direct2D 1.1**、**DirectWrite** 和 **DirectComposition** 在 Windows 桌面上绘制无边框磨砂玻璃覆盖层。

本仓库**仅包含 UI 框架与插件契约 SDK**，不含任何具体业务或游戏模块。所有模块与 HUD 组件只依赖零 UI 依赖的 `Sunny.ClickGui.Contracts`，既可以直接编译进宿主，也可以打包成独立 DLL 放进 `plugins/` 目录热插拔加载。

## 特性

- 实时桌面毛玻璃：抓取桌面像素后走两段 Direct2D 高斯模糊 + 饱和度管线，并带半径容差缓存。
- 按需重绘：没有固定帧率循环，界面静止时 0 帧提交、0% CPU 占用。
- 无焦点覆盖与穿透通知：呼出时使用 `WS_EX_NOACTIVATE` 不抢占前台窗口焦点；GUI 收起后通知层自动切换为真鼠标穿透模式（`WS_EX_LAYERED | WS_EX_TRANSPARENT` + `HTTRANSPARENT`）。
- 解耦插件加载器：通过可回收 `AssemblyLoadContext` 自动加载 `plugins/*.dll`。
- 常用控件与依赖联动：三段刻度滑杆（`Shift` 1/10 微调、双击键入）、开关、支持长列表过滤的单选/多选下拉、`HEX/RGBA/HSB/HSL` 单色与 2–5 色标渐变选择器、文本/文件/文件夹/进程输入框、嵌套折叠分组及 `.VisibleWhen(...)` 条件显隐。
- 内置所见即所得 HUD 编辑器（边缘与中心磁吸、方向键微调）、ClickGUI + HUD 联合 `Profile` 快照与进程内通知叠卡。

## 编译与运行

环境要求：Windows 10/11 (x64)、[.NET 6 SDK](https://dotnet.microsoft.com/download/dotnet/6.0)。

```powershell
git clone https://github.com/Spkicn/sunny-clickgui.git
cd sunny-clickgui
dotnet build Sunny.ClickGui.Framework.sln -c Release
.\samples\Sunny.ClickGui.SampleHost\bin\Release\net6.0-windows\Sunny.ClickGui.SampleHost.exe --show
```

- 按 `Right Shift` 呼出/收起；`Esc` 依次关闭弹层、清空搜索并隐藏界面。
- 左键切换或触发模块，右键展开参数抽屉。
- 顶部切换到 **HUD Editor** 可拖拽与磁吸对齐 HUD 组件。
- 无窗口离屏出图（方便做视觉比对或文档截图）：

```powershell
.\samples\Sunny.ClickGui.SampleHost\bin\Release\net6.0-windows\Sunny.ClickGui.SampleHost.exe --render out.png --size 1400x820 --demo
```

## 使用方式

### 定义模块

仅需引用 `Sunny.ClickGui.Contracts`（`net6.0`）：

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

### 定义 HUD 组件

继承 `HudModuleBase` 即可自动接入 HUD 编辑器和 Profile 快照：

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

### 启动宿主

```csharp
using Sunny.ClickGui;
using Sunny.ClickGui.Runtime;

var registry = new ModuleRegistry();
registry.RegisterFromAssembly(typeof(Program).Assembly);
registry.LoadPluginsFromDirectory(Path.Combine(AppContext.BaseDirectory, "plugins"));

using var host = new ClickGuiHost(registry);
host.Run(autoShow: true);
```

### 外部插件（`plugins/*.dll`）

新建 `net6.0` 类库，引用 `Sunny.ClickGui.Contracts` 时加上 `<Private>false</Private>` 和 `<ExcludeAssets>runtime</ExcludeAssets>`，确保运行时共享宿主的契约程序集（参考 [samples/Sunny.ClickGui.SamplePlugin](samples/Sunny.ClickGui.SamplePlugin/Sunny.ClickGui.SamplePlugin.csproj)）。

将编译出的 `.dll` 放到 `<宿主目录>/plugins/` 即可自动加载。注意文件名不要以 `Sunny.ClickGui` 开头（加载器会跳过该前缀以防重复加载宿主程序集）。

## 架构与目录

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

```text
src/
  Sunny.ClickGui.Contracts/   # 零依赖契约 SDK（ModuleBase、HudModuleBase、Schema Builder）
  Sunny.ClickGui/             # D3D11/D2D/DComp 渲染、布局/输入状态机、插件加载器
samples/
  Sunny.ClickGui.SampleHost/  # 最小宿主与示例模块 / HUD 组件
  Sunny.ClickGui.SamplePlugin/# 外部 DLL 插件示例
docs/                         # DESIGN-SPEC.md、ARCHITECTURE.md
```

## 已知边界

- **独占全屏**：DirectComposition 无法覆盖独占全屏的 DirectX/Vulkan 画面；窗口化与无边框全屏正常可用。
- **输入法（IME）**：覆盖层使用 `WS_EX_NOACTIVATE` 不夺取焦点，因此不支持拉起系统 IME 候选框；常规按键、西文死键及 `Ctrl+V` 剪贴板粘贴均可正常使用。

## 致谢与协议

- DirectX 绑定基于 [Vortice.Windows](https://github.com/amerkoleci/Vortice.Windows)。
- 使用 [MIT License](LICENSE) 开源。
