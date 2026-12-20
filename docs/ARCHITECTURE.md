# Sunny ClickGUI — 工程架构

> 最后更新：2026-12-21
> 本文描述**当前**桌面端实现：.NET 6 + Vortice 绑定的 Direct3D 11 / Direct2D 1.1 / DirectWrite / DirectComposition 原生叠加层，以及完全解耦的插件化 ClickGUI + HUD Editor + Profile + Notification 框架（Sunny.sln）。
>
> - 视觉与交互唯一事实源：[prototype-gemini/](../prototype-gemini/index.html) 与 [DESIGN-SPEC.md](DESIGN-SPEC.md)
> - 模块与 HUD 插件开发指南：[.agents/skills/sunny-clickgui/SKILL.md](../.agents/skills/sunny-clickgui/SKILL.md)
> - 初版 WPF 自绘引擎的逐帧实测与踩坑记录：[README-implementation.md](../README-implementation.md)（**历史，仅参考**，其中描述的源码文件已不在仓库中）

---

## 1. 分层与依赖方向

```
Sunny.ClickGui.Contracts     纯契约 SDK（net6.0，零 UI / 零 Win32）
        ▲                    ModuleBase / HudModuleBase / IHudWidgetModule / ModuleSchemaBuilder / SettingRef<T>
        │
Sunny.ClickGui               引擎 + 原生渲染 + 插件加载器 + 框架内置模块（net6.0-windows）
        ▲                    ClickGuiHost / ClickGuiEngine(.Draw/.Input/.Notifications/.Profile/.HudEditor/.Transition)
        │                    OverlayWindow（支持被动通知模式真穿透） / ConfigStore / ProfileManager / FrameworkSystemModules
        │
SunnyToolbox                 薄启动宿主（WinExe），只做组装与 CLI 分发
        ▲
Sunny.Modules.BuiltIn        内置功能卡带（net6.0），只引用 Contracts（HUD 实时监控 + Process 内存清理）
plugins/*.dll                外部插件卡带，同样只引用 Contracts（支持普通模块与 IHudWidgetModule）
```

| 项目 | 目标框架 | 关键配置 | 依赖 |
|---|---|---|---|
| [src/Sunny.ClickGui.Contracts/](../src/Sunny.ClickGui.Contracts/) | `net6.0` | MIT 开源包元数据 + XML 文档注释 | 无 |
| [src/Sunny.ClickGui/](../src/Sunny.ClickGui/) | `net6.0-windows` | `AllowUnsafeBlocks=true`；Vortice **2.4.2**；MIT 开源包元数据 | 仅 Contracts |
| [samples/Sunny.ClickGui.SampleHost/](../samples/Sunny.ClickGui.SampleHost/) | `net6.0-windows`、`WinExe` | 开源纯框架最小宿主与中性展示模块 / HUD | ClickGui + Contracts |
| [samples/Sunny.ClickGui.SamplePlugin/](../samples/Sunny.ClickGui.SamplePlugin/) | `net6.0` | 外部插件示例（输出 `SamplePlugin.Hello.dll`，`Private=false`） | 仅 Contracts |
| [src/Sunny.Modules.BuiltIn/](../src/Sunny.Modules.BuiltIn/) | `net6.0` | **私有内置模块**（不进入公开框架仓） | 仅 Contracts |
| [src/SunnyToolbox/](../src/SunnyToolbox/) | `net6.0-windows`、`WinExe` | **私有宿主**（`app.manifest` PerMonitorV2、`InvariantGlobalization`） | ClickGui + Modules.BuiltIn |
| [tests/Sunny.ClickGui.Tests/](../tests/Sunny.ClickGui.Tests/) | `net6.0-windows` | xunit 2.6.6 / Microsoft.NET.Test.Sdk 17.8.0 | Contracts + ClickGui + BuiltIn |

**硬边界**：引擎（Sunny.ClickGui）内不出现任何具体模块名，也不引用任何模块实现。新增能力只有两条合法路径——在 Sunny.Modules.BuiltIn 里加一个 ModuleBase 子类，或交付一个只引用 Contracts 的插件 DLL。想为某个模块写特殊 UI 分支，就是设计走错了。

---

## 2. 运行时模型

### 2.1 进程与线程

单进程、双角色线程：

- **UI 线程**：拥有窗口、D3D/D2D 设备与全部 UI 状态，跑手写消息泵 OverlayWindow.RunMessageLoop(Func<bool> onTick)。泵内是 PeekMessageW + 空闲时 MsgWaitForMultipleObjects(0, IntPtr.Zero, false, 16, QS_ALLINPUT)——空闲让出 CPU，不空转。
- **钩子线程**：HotkeyManager 用 WH_KEYBOARD_LL 观察全局按键。空闲时只置 `_toggleRequested`／`_pendingGlobalKey` 并 `WakeUp()`；无焦点 UI 打开后 `CaptureKeyboard` 捕获按键为 `KeyStroke`（物理 VK、扫描码、左右修饰键、repeat、held 集合），只吞 keydown、始终放行 keyup，把事件入 `ClickGuiHost` 的线程安全队列后唤醒消息泵。所有 UI 状态变更与 `ToUnicodeEx` 字符翻译都在 UI 线程处理，没有后台线程直接改引擎状态。

因此框架里没有跨线程改 UI 状态的路径，也没有定时器驱动的空转帧。

### 2.2 按需重绘

每帧回调只做一件事：TickAnimations() 推进 ScalarAnim 通道与指数阻尼状态，**返回 false 时该帧直接返回**——不重建背景、不提交 D2D 命令、不 Present。只有动画在跑、指针坐标真的变化、有编辑 caret 或配置变更时才走 PrepareBackdrop + RenderFrame。Windows 会重复投递坐标不变的 WM_MOUSEMOVE／WM_NCHITTEST，`HandlePointerMove` 比较坐标后只有 `pointerMoved` 才 MarkDirty；真实移动引起的悬停淡出是合法重绘。这就是静止时接近 0% CPU／0 idle 帧的来源，比固定帧率限速更彻底。

**实时 HUD 的唯一按需例外**：实现 `IHudWidgetModule.RefreshIntervalMs > 0` 的组件（当前内置 `System Monitor`）在可见状态下由其刷新间隔驱动 `MarkDirty()`：HUD Editor 打开时对所有启用且自刷新的组件生效；GUI 关闭后仅对同时声明 `ShowOnDesktop` 的启用组件生效。`TickLiveHud` 记录上次刷新时刻，不满足间隔时不标脏；组件被禁用、隐藏或不再符合可见条件时删除记录，重新启用时立即请求首帧。普通 ClickGUI 视图不采样；没有动画且无到期刷新时仍不渲染。放弃实时卡或禁用组件即回到零刷新基线。

---

## 3. 启动时序

### 3.1 CLI（[src/SunnyToolbox/Program.cs](../src/SunnyToolbox/Program.cs)）

| 参数 | 语义 |
|---|---|
| `--render out.png` | 离屏渲染出图后直接退出（不建窗口、不取单实例锁），用于像素回归 |
| `--size 1400x900` | 离屏尺寸，分隔符支持 `x` / `X` / `,`，下限 `400x300` |
| `--show` / `-s` | 启动即呼出 GUI |
| `--demo` | 仅离屏预览：收起灵动岛 `Config` 弹层并定格，便于与无弹层基线比对；不生成任何演示模块或指标数据 |
| `--render-hud` | 仅离屏：直接渲染 `HUD Editor` 视图（关闭 GUI 面板），并同步静止标签指示动画 |
| `--system-monitor` | 仅离屏预览：启用内置 `hud.systemmonitor` 并预热一次采样计数器，配合 `--render-hud` 检查带实时数值的监控卡片；实际应用默认即启用该模块 |

装配顺序：new ModuleRegistry() → RegisterFromAssembly(typeof(SystemMonitorModule).Assembly)（内置模块）→ LoadPluginsFromDirectory(Path.Combine(AppContext.BaseDirectory, "plugins")) → new ClickGuiHost(registry)。非离屏路径随后取 Mutex(true, @"Local\SunnyToolbox.SingleInstance") 做单实例保护。

### 3.2 宿主启动序列（[src/Sunny.ClickGui/ClickGuiHost.cs](../src/Sunny.ClickGui/ClickGuiHost.cs)）

1. new OverlayWindow() —— 建覆盖整个虚拟屏的合成窗口。
2. SetOwnerWindow(_window.Handle) —— 原生文件/目录对话框的属主。
3. ComputeDefaultPanelPositions(width, height) —— 首次布局，避免首帧从 (0,0) 动画进来。
4. ConfigStore.Load(registry) —— 读 %APPDATA%\SunnyToolbox\config.json。
5. SyncConfigSchemaFromAppearance() —— 把外观配置回灌成 Config 面板参数（notify:false，不回写）。
6. SnapAllAnimationsToCurrentState() —— 所有动画通道硬设到终态。
7. InitializeForHwnd(hwnd, width, height) —— 建 D3D11 / DXGI / DComp / D2D。
8. 绑定 OverlayWindow 的指针 / 滚轮 / 键盘 / 字符事件到 ClickGuiEngine。
9. HotkeyManager.Install() —— 装全局钩子。
10. 若 autoShow，ShowOverlay()。
11. RunMessageLoop(() => _engine.TickAnimations())。
12. 运行时 `_window.DisplayChanged += HandleDisplayChanged`：显示拓扑变更会按新物理尺寸调整 swapchain、重新抓桌面背景并无焦点恢复。

ShowOverlay() 的关键顺序是**先抓帧再显示**：CaptureDesktopSnapshot(_window.ScreenLeft, _window.ScreenTop) → _window.ShowOverlay()（SW_SHOWNOACTIVATE）→ _engine.BeginOpen() → 打开 Hook 的 `CaptureKeyboard` 并复位残留死键。否则第一帧拿不到桌面像素，会退化成合成背景。HideOverlay() 走 BeginClose()，退场完成回调先关闭捕获、ResetTextComposition、ConfigStore.Save()，若仍有活跃通知或启用桌面驻留的实时 HUD 则以鼠标穿透的被动层继续显示（并标脏保证首帧），否则隐藏窗口。

---

## 4. 渲染管线

### 4.1 设备与合成链

1. 建 ID3D11Device（硬件，失败回退 WARP）→ QueryInterface<IDXGIDevice> → adapter.GetParent<IDXGIFactory2>()。
2. dxgiFactory.CreateSwapChainForComposition(_d3dDevice, swapDesc)，SwapEffect = FlipSequential、带 alpha。
3. DComp.DCompositionCreateDevice<IDCompositionDevice>(dxgiDevice) 建 _dcompDevice / _dcompTarget / _dcompVisual，把交换链挂上去并 Commit。
4. 窗口 exStyle 带 WS_EX_NOREDIRECTIONBITMAP：窗口没有 GDI 后备位图，像素完全由 DirectComposition 合成——这是「透明、无边框、贴着桌面内容」的物理基础。
5. 每帧 _swapChain.GetBuffer<IDXGISurface>(0) → _dc.CreateBitmapFromDxgiSurface(surface, props) 得到 D2D1 目标位图（D2D1_BITMAP_OPTIONS_TARGET），BeginDraw / EndDraw 后 Present。
6. `D2DRenderHost.Resize(width, height)` 对活动 swapchain 调 `ResizeBuffers(2, width, height, B8G8R8A8_UNorm, None)`，更新尺寸并让 `_backdropRaw`／`_backdropScreenBlur`／`_backdropBlurred` 与模糊缓存失效；离屏路径只更新状态与缓存。D2D context 固定 96 DPI，布局、抓帧与位图均按物理像素，避免混合 DPI 的缩放双重计费。

### 4.2 实时 DWM 毛玻璃（LiveBackdropCompositor）与离屏回退

桌面实时模式不再使用 GDI 静态抓屏，而是直接接入 Windows 10/11 合成器：

1. **窗口层**：[Platform/OverlayWindow.cs](../src/Sunny.ClickGui/Platform/OverlayWindow.cs) 创建窗口后调用 `SetWindowCompositionAttribute(WCA_ACCENT_POLICY, ACCENT_ENABLE_HOSTBACKDROP=5)` 解锁 Win32 HWND 的实时桌面像素采样。
2. **合成树**：[Platform/LiveBackdropCompositor.cs](../src/Sunny.ClickGui/Platform/LiveBackdropCompositor.cs) 通过 `Windows.UI.Composition` 的 `HostBackdropBrush` 与零第三方原生依赖的 `ComWrappers`（暴露 `IGraphicsEffectD2D1Interop`）构建两层实时 GPU 模糊：
   - 全屏轻柔模糊（`_fullscreenVisual`，固定 `sigma = 3.2`）；
   - 卡片/浮层/通知/常驻桌面 HUD 的池化圆角 `SpriteVisual`（`CompositionGeometricClip` + 动态 `Blur.BlurAmount`，`PanelBlur` `0–48` 映射至 `0.5–24.0` sigma，带属性脏检查避免悬停/遥测刷新时触发多余重合成）；
   - 顶层 `ForegroundSwapChainVisual` 承载透明前景 DXGI SwapChain（绘制阴影、tint、噪点、文字、控件与波前动画）。
3. **离屏与兼容回退**：`--render` 离屏通道及不支持 `HostBackdropBrush` 的旧环境自动回退到合成背景 / GDI `BitBlt` + Direct2D `GaussianBlur` 管线，保持像素回归能力不变。

### 4.3 磨砂表面

DrawFrostedSurface(rect, radius, tint, borderColor, grainOpacity, elevated) 是卡片/浮层的统一出口：

1. 圆角几何裁剪；
2. **从 _backdropBlurred 取该矩形对应的子区域**贴上去——所以每张卡片模糊的都是它**正下方**那片桌面内容，拖动时底下内容正确位移；
3. 叠 tint（--panel-bg / --well-bg / --popover-bg 三档）、grain 程序化噪声（Glass Grain + GrainOpacity）、1px Hairline 细边；elevated 决定是否加软投影。

**持久桌面 HUD 的磨砂背景**：`Stats` 统计卡与 Click GUI 卡片共用 `DrawFrostedSurface`（`PopoverBg` 烟熏染色、透明 Hairline、颗粒与柔和阴影），不使用无模糊的平面色块。它复用渲染器缓存的干净桌面抓帧与已算好的模糊位图，和在桌面上保持打开的 Click GUI 使用同一份背景快照。`TickLiveHud` 到期只调用 `MarkDirty()` 重绘卡片内的读数与进度条；不得在定时刷新中隐藏/恢复窗口或重新 BitBlt，否则每轮都会闪烁。桌面抓帧只走正常生命周期：宿主首次准备显示被动层、`DisplayChanged` 等原先就会抓帧的时机；从 GUI 返回桌面保留同一份干净抓帧。读数节奏等于 `Update Interval`（默认 1 秒），禁用监控即停止采样与重绘；未使用 `Stats` 的插件组件仍走各自的通用文本、文本行或卡片分支。

### 4.4 离屏通道

InitializeOffscreen 建无窗口设备，DrawSyntheticBackdropIfOffscreen 在没有桌面可抓时铺合成背景，RenderOffscreenToPng(path, draw) 出图。CLI 的 --render 就是这条路径（ClickGuiHost.RenderOffscreen → SnapOpenForRender 语义 + _engine.Render），保证任何视觉改动都能做像素级对比，不必起窗口。

### 4.5 显示拓扑与跨屏画布

[Platform/DisplayTopology.cs](../src/Sunny.ClickGui/Platform/DisplayTopology.cs) 用 `EnumDisplayMonitors`／`GetMonitorInfoW`／`GetDpiForMonitor` 采集每块屏的物理矩形、工作区与 DPI；`FromMonitors` 是纯函数，计算含负坐标的物理并集，并把主屏工作区表示为相对虚拟原点的右上界。`OverlayWindow.RefreshDisplayMetrics()` 将这个并集设为弹窗位置／物理画布；`WM_DPICHANGED` 返回 0 拒绝系统建议的缩放矩形，继续使用全幅物理像素。`WM_DISPLAYCHANGE` 或 `WM_SETTINGCHANGE(SPI_SETWORKAREA)` 会重新枚举，只有边界／工作区确实变化才用 `SetWindowPos(SWP_NOZORDER | SWP_NOACTIVATE)` 更新窗口并触发 `DisplayChanged`。

宿主 `HandleDisplayChanged` 用 `D2DRenderHost.Resize(w, h)` 重建交换链尺寸并清背景缓存，重设通知的工作区锚点、调用 `ComputeDefaultPanelPositions`；若可见，先短暂隐藏以避免把自己的旧画面抓进新桌面快照，再 `CaptureDesktopSnapshot(ScreenLeft, ScreenTop)`，按原 active／passive 模式无焦点显示并唤醒重绘。本机只有单块活动屏，异 DPI 混排的真机截图／命中验收仍缺样机；现有证据是纯函数和拓扑单测及真实 D2D/DComp `ResizeBuffers` 探针。

---

## 5. 引擎骨架

[src/Sunny.ClickGui/UI/](../src/Sunny.ClickGui/UI/) 下 ClickGuiEngine 是 partial class，按职责拆成多份（核心三份如下）：

| 文件 | 行数 | 职责 |
|---|---|---|
| [ClickGuiEngine.cs](../src/Sunny.ClickGui/UI/ClickGuiEngine.cs) | 1225 | 状态机：动画通道、布局构建（面板 / 抽屉 / 灵动岛 / 弹层）、默认分类避让与溢出折叠、外观与 Config schema |
| [ClickGuiEngine.Input.cs](../src/Sunny.ClickGui/UI/ClickGuiEngine.Input.cs) | 1783 | 命中测试与交互：指针（含同坐标 no-op）／滚轮／键盘／字符、拖拽与折叠、滑杆拖拽、下拉与选择器交互、内联编辑、Keybind 录制、原生文件 / 目录对话框与进程枚举 |
| [ClickGuiEngine.Draw.cs](../src/Sunny.ClickGui/UI/ClickGuiEngine.Draw.cs) | 1839 | 全部绘制：背景、灵动岛、分类面板、模块行、参数控件、Config 弹层、各类浮层、图标与文本；Radio 共用 Toggle ripple |
| [ClickGuiEngine.SystemHud.cs](../src/Sunny.ClickGui/UI/ClickGuiEngine.SystemHud.cs) | 132 | 实时 HUD 的通用调度与统计卡片：`HasDesktopHud`、按可见性/间隔的 `TickLiveHud`、被动桌面绘制、按 `HudStatRow` 的标签/数值/胶囊进度条；无任何业务模块 ID |

配套：

- [UI/LayoutModel.cs](../src/Sunny.ClickGui/UI/LayoutModel.cs)：纯几何数据（面板、抽屉、灵动岛、浮层、行矩形）。布局与绘制共用同一份坐标，命中测试也读它。
- [Rendering/ThemeTokens.cs](../src/Sunny.ClickGui/Rendering/ThemeTokens.cs)：尺寸唯一入口 Rem(double rem) => rem * 16.0 * Scale，Scale = Clamp(UiScale, 0.90, 1.50)；PanelWidth = Rem(10.75)、PanelHeaderHeight = Rem(2.25)、ModuleRowHeight = Rem(1.75)、PanelRadius = Rem(0.625)、PopoverRadius = Rem(0.5)、ControlRadius = Rem(0.25)、IslandHeight = Rem(2.125)、IslandTop = Rem(0.875)；表面色与设计规范逐项对齐（PanelBg = rgba(20,22,28,0.34) 等）；Accent / AccentInk 由 AppearanceConfig.StyleColor 与其 ContrastInk() 派生。
- [Rendering/MotionCurve.cs](../src/Sunny.ClickGui/Rendering/MotionCurve.cs)：CubicBezier.Eval 用 14 次二分求 t(x)；ScalarAnim.AnimateTo 时长按距离缩放 Math.Max(45, durationMs * Clamp(dist, 0.25, 1.0))；Snap 直接硬设；Step 返回是否仍在动画。
- [UI/ColorMath.cs](../src/Sunny.ClickGui/UI/ColorMath.cs)：RgbToHsv / HsvToRgb / RgbToHsl / HslToRgb、四格式格式化、渐变采样与「最大空隙中点插值加色标」、FormatMiddlePath(path, 24)（路径尾部优先的中间省略）。
- [Platform/NativeDialogs.cs](../src/Sunny.ClickGui/Platform/NativeDialogs.cs)：GetOpenFileNameW / SHBrowseForFolderW / 剪贴板读写。
- [Platform/DisplayTopology.cs](../src/Sunny.ClickGui/Platform/DisplayTopology.cs)：纯物理像素拓扑模型与显示枚举；[Platform/OverlayWindow.cs](../src/Sunny.ClickGui/Platform/OverlayWindow.cs) 消费拓扑并发出 `DisplayChanged`，[Platform/D2DRenderHost.cs](../src/Sunny.ClickGui/Platform/D2DRenderHost.cs) 的 `Resize` 处理活动 swapchain。
- [Runtime/FramePerfRecorder.cs](../src/Sunny.ClickGui/Runtime/FramePerfRecorder.cs)：默认关闭的 opt-in TSV 遥测（只有设置 `SUNNY_PERF_LOG` 才写盘）；记录 host-ready／show／hidden／loop-exit 时间点，以及从帧开始到 RenderFrame 完成的开销与 open／close 阶段。`firstFrameAtMs` 是相对遥测起点的单调时钟时间，不是冷启动成本。

阻尼：滚动与滑块不用曲线，用 1 - exp(-18 * dt) 指数逼近，天然与帧率无关。

---

## 6. 状态模型

### 6.1 注册表与实例

- [Runtime/ModuleRegistry.cs](../src/Sunny.ClickGui/Runtime/ModuleRegistry.cs)：扫描带 [ClickGuiModule] 的类型并注册；同一 setting 的 OnChangeCallback 会串上 module.OnSettingChanged(context, setting)，同时对外发 SettingChanged 事件；重复 ID 抛 InvalidOperationException；分类顺序 PreferredCategoryOrder 保留为 { Combat, Movement, Render, Other, HUD, World } 以兼容外部插件分类，World 默认折叠。这个排序表是框架通用 UI 语义，**不代表内置模块仍包含这些分类**；私有内置只注册系统监控与内存清理。
- [Runtime/ModuleInstance.cs](../src/Sunny.ClickGui/Runtime/ModuleInstance.cs)：Enabled / Expanded / Keybind 逻辑态 + UI 动画态（WellProgress、RippleProgress、TriggerProgress、HoverProgress、RippleOriginX/Y）。Toggle(context, originX, originY) 对 ModuleKind.Trigger 只触发 OnTrigger 并起 620ms 动画，Enabled 恒 false，也不计入激活数；被标记 Disabled 的模块拒绝一切状态变更。**Radio** 与 Toggle 共用状态、生命周期和波前反色，但同一分类的 Radio 共享 `RadioGroup`，启用一个会先禁用已启用的兄弟（再点可取消）。`Expanded` setter 对 Radio 恒为 false；`GetEnabledModuleNames` 跳过 Radio，因此单选不计入全局激活数，而 `IsModuleEnabled(id)` 仍可查当前选中项。混合在分类里的 Toggle／Trigger 不参与互斥。
- CategoryState：X / Y / ZOrder / Collapsed / CollapseProgress / ScrollOffset / Modules，拖拽与折叠直接改它，再由 ConfigStore 落盘。

### 6.2 参数体系与条件依赖

八类参数 + 递归 Group，全部由 [Sunny.ClickGui.Contracts/ModuleSchemaBuilder.cs](../src/Sunny.ClickGui.Contracts/ModuleSchemaBuilder.cs) 声明并返回强类型 SettingRef<T>：

| 方法 | UI 控件 |
|---|---|
| Float(id, label, min, max, def, step = 0.05, decimals = 2) | 三段刻度胶囊滑杆（coerce 先 Round(v / step) * step 再 Clamp） |
| Bool | 纯平胶囊开关 |
| Enum | 全宽堆叠下拉，选项 > 6 自动启用过滤框 + 限高滚动 |
| Multi | 全宽多选，选项 > 6 时顶行左 All（含半选态）右 已选/总数 |
| Color / Gradient | 色块 → HSVA + HEX / RGBA / HSB / HSL 四格式联动；渐变 2–5 色标插值 |
| Text / File / Folder / Process | 统一输入框家族（原生对话框 / 进程枚举 / 尾部优先中间省略） |
| Group(id, label, buildChildren, expanded) | 递归可折叠分组，共享同一份 setting 字典 |

**条件依赖**：任意 SettingRef<T> 或 GroupHandle 可链 .VisibleWhen(Func<bool>)，谓词在**每帧布局期**求值（而非变更时缓存），因此跨模块、跨参数的组合条件都成立。ParamDescriptor.IsVisible() 对 Group 的语义是「任一子项可见」，全隐时整组连带隐藏并关闭锚定其上的弹层——这就是窄列里「零残留间隙」的实现方式。

### 6.3 外观

[Runtime/AppearanceConfig.cs](../src/Sunny.ClickGui/Runtime/AppearanceConfig.cs) 默认值：StyleHex = #EAECEF、StyleAlpha = 1.0、UiScale = 1.20、PanelBlur = 30.0（范围 `0–48`）、GlassGrain = true、GrainOpacity = 0.04、GuiKeybind = RShift、ColorFormat = HEX。它们既是渲染输入，也**同时**被暴露在 `System › Click GUI` 与 Config 面板里，改完立即影响画面。

---

## 7. 持久化

[Runtime/ConfigStore.cs](../src/Sunny.ClickGui/Runtime/ConfigStore.cs)：`%APPDATA%\SunnyToolbox\config.json`，`CurrentVersion = 6`（v5 → v6 新增 `HudWidgets`）。

```jsonc
{
  "Version": 6,
  "Appearance": { "StyleHex": "#EAECEF", "StyleAlpha": 1.0, "UiScale": 1.2,
                  "PanelBlur": 34.0, "GlassGrain": true, "GrainOpacity": 0.04,
                  "GuiKeybind": "RShift", "ColorFormat": "HEX" },
  "Categories": { "HUD": { "X": 24, "Y": 79, "Collapsed": false } },
  "Modules": {
    "hud.systemmonitor": {
      "On": true, "Expanded": false, "Keybind": "",
      "Params": { "cpu": true, "gpu": true, "memory": true, "memamount": true, "interval": "1 s" }
    }
  },
  "HudWidgets": { "hud.systemmonitor": { "X": 16.0, "Y": 54.0, "Enabled": true } }
}
```

- Load 逐项夹取（UiScale 0.90–1.50、PanelBlur 12–56、GrainOpacity 0.01–0.12）。`ConfigStore.CurrentVersion = 6`；`Migrations[5]` 幂等补上空 `HudWidgets` 对象，以后每次 schema 变更都追加 N→N+1 节点，不能删除旧迁移。缺失 `Version` 的旧文件按 v5 处理；v1–v4 无迁移路径或 v>6 不猜测、不解析，备份为 `config.json.v<版本>-<时间>-<毫秒>.bak` 并返回 false（`LastLoadOutcome = UnsupportedVersion`）。JSON 损坏、根不是对象或 Version 非整数时同样先写 `config.json.corrupt-…bak`，记录 `LastLoadOutcome = Corrupt` 与 `LastLoadMessage`／`LastBackupPath`，不让异常冲掉 UI。
- 自动测试见 [ConfigStoreMigrationTests.cs](../tests/Sunny.ClickGui.Tests/ConfigStoreMigrationTests.cs)：v5 迁移保留既有外观／分类／模块参数并写入 v6；损坏 JSON、类型错误、未来版本与无迁移路径都会备份、记录且不套用；缺文件只报告 `Missing`，不写日志或备份。加载失败不会改原文件（下一次 Save 才会覆盖，备份仍在）。
- 保存时机：GUI 收起（BeginClose 完成回调）+ 交互过程中的 SaveSoon（防抖落盘）。
- 迁移只做显式、可审计的字段变换，不猜测未知版本；后续 schema 变更必须继续追加相邻版本迁移节点。迁移在 Load 中应用到内存，正常退出或下一次 Save 时写回当前版本。

热键与输入侧：`HotkeyManager` 的 WH_KEYBOARD_LL 用 FormatVirtualKey(vk, scanCode) 规范键名，低层钩子报告的左右专用 VK（例如 0xA2）和通用 VK 通过 down／held 集合合并，保证 Ctrl+F／Ctrl+V 不受侧别影响。覆盖层以 `WS_EX_NOACTIVATE` 创建、`ShowWindow(SW_SHOWNOACTIVATE)` 显示且不调用 `SetForegroundWindow`，鼠标激活返回 `MA_NOACTIVATE`；它仍接收鼠标窗口消息，但不夺走前台焦点。`ClickGuiHost.ShowOverlay` 打开 `HotkeyManager.CaptureKeyboard`，`CapturedKeyDown` 把 `KeyStroke` 入队并唤醒；泵在 `TickAnimations` 之前依次走录制／引擎 `HandleKeyDown`、模块热键、未消费 Esc 和 `HandleCharTyped`，关闭过渡完成后或窗口销毁时关闭捕获。字符翻译用前景窗口键盘布局的 `ToUnicodeEx`，因此无焦点的搜索、文本输入、颜色 Hex 编辑仍工作；原有 WND KeyDown／CharTyped 路径保留作获得焦点时的回退。录制态在 `IsRecordingKeybind` 期间不重复触发刚录的全局键。西文死键的挂起状态由同一个 `ToUnicodeEx` 合成：例如 fr-FR 的 `^` 后按 `E` 得 `ê`；显示、隐藏完成和窗口关闭时 `ResetTextComposition()` 以合成的空格键丢弃 pending，避免关一次后污染下次输入。**边界**：IME 组词／候选未接入无焦点窗口，非文本输入也仍归前台应用；任意 Unicode 文本可在搜索或文本输入用 `Ctrl+V` 粘贴。

---

## 8. 插件装载

1. 目录：Path.Combine(AppContext.BaseDirectory, "plugins")——随 exe 走，调试与发布布局各自独立。
2. 每个 *.dll 用**可回收** AssemblyLoadContext + AssemblyDependencyResolver 装载；单文件失败只记日志，不影响其他插件，也不影响内置模块。
3. Sunny.ClickGui.Contracts 由宿主提供实例（命中已加载程序集就不再重复加载）。这是硬约束：若插件自带一份 Contracts，ModuleBase 在两边就是不同城市的不同类型，所有 is / as 判断全假，模块表现为「加载了但界面里没有」。
4. 跳过以 `Sunny.ClickGui` 开头的 dll，防止把宿主自己当插件再加载一遍——因此外部插件输出程序集名**禁止**以 `Sunny.ClickGui` 开头（参考 `samples/Sunny.ClickGui.SamplePlugin/` 输出 `SamplePlugin.Hello.dll`）。
5. 插件工程要求 `net6.0`，引用 Contracts 时设 `<Private>false</Private>` 与 `<ExcludeAssets>runtime</ExcludeAssets>`（不复制 Contracts.dll 到自己的输出）；产物 dll 丢进 `plugins/` 即生效。

---

## 9. 构建、测试与验证

```powershell
# 1. 构建（必须 0 warning / 0 error）
dotnet build D:\Repositories\sunny\Sunny.sln -c Release

# 2. 单元测试
dotnet test D:\Repositories\sunny\Sunny.sln -c Release --no-build

# 3. 离屏视觉回归（无需起窗口）
.\src\SunnyToolbox\bin\Release\net6.0-windows\SunnyToolbox.exe --render out.png --size 1400x900 --demo
```

目前 96 项 xUnit 测试。 [FrameworkRuntimeTests.cs](../tests/Sunny.ClickGui.Tests/FrameworkRuntimeTests.cs) 是原有契约／回归的一部分（如 Trigger、ConfigStore 轮转、插件加载、热键名），另有通知、HUD、Profile 等既有测试与新增的回归文件。测试守的是**契约**而不是像素：

1. ConditionalDependencies_AndGroupVisibility_EvaluateDynamically —— VisibleWhen 链路、Group 全隐自动隐藏、VisibleChildCount。
2. TriggerModule_FiresWithoutStayingEnabled —— Trigger 触发后 Enabled == false 且只调一次 OnTrigger。
3. ConfigStore_RoundTripsAllParamTypesAndAppearance —— 全参数类型 + 外观往返。
4. AssemblyDiscovery_FindsDecoratedModulesAutomatically —— 反射发现。
5. HotkeyManager_FormatsStandardKeys —— 热键名格式化。
6. PluginDirectoryLoader_DiscoversExternalAssemblyWithoutCoupling —— 拷一份 BuiltIn.dll 当插件、混入一个坏 dll，断言仅加载 3 个真实功能模块且坏文件被隔离。

新增的持久化、单选、布局与拓扑回归在 [ConfigStoreMigrationTests.cs](../tests/Sunny.ClickGui.Tests/ConfigStoreMigrationTests.cs)（迁移、备份、容错）、[RadioModuleTests.cs](../tests/Sunny.ClickGui.Tests/RadioModuleTests.cs)（互斥／取消／默认选中／持久化隐式切换／Profile 波前）、[DefaultPanelLayoutTests.cs](../tests/Sunny.ClickGui.Tests/DefaultPanelLayoutTests.cs)（额外分类避让／溢出折叠／不重叠）与 [DisplayTopologyTests.cs](../tests/Sunny.ClickGui.Tests/DisplayTopologyTests.cs)（混合 DPI 物理并集、负坐标、本机 Capture）。实时系统监控见 [SystemMonitorTests.cs](../tests/Sunny.ClickGui.Tests/SystemMonitorTests.cs)：CPU 差值计算、GPU 引擎键归一与最忙引擎汇总、格式化/预热/不可用/无指标状态、默认启用与带空格标签、仅一个动态组件、刷新间隔/禁用/重启用调度，以及 Windows 实机采样小子集。

无焦点输入、死键与性能需要真实桌面：见 [tools/README.md](../tools/README.md) 的 `perf-baseline.ps1`、`compare-perf.ps1` 与 [docs/baselines/perf-baseline.json](baselines/perf-baseline.json)。基线 schema 3 写硬件／驱动／电源策略／machineTag、可执行文件 SHA256 与 gitHead；同机同 exe 且捕获有效才做容差回归筛查（`-FailOnRegression` 下回归 exit 1，无判定资格 exit 2），跨机／换构建仅 context-only。`SUNNY_PERF_LOG` 不设时没有遥测开销。脚本会在 idle 意外有帧时诊断真实光标轨迹，静默桌面才可作基线。**新增 System Monitor 后**：默认启用且 `ShowOnDesktop=true`，关掉 GUI 后被动窗口为实时 HUD 常驻并每 1 秒（可调）请求一帧，这是产品行为而非空转回归；测零帧基线应先在 HUD Editor 禁用 System Monitor 再关闭 GUI。`--render` 仍是无窗口的视觉验收入口；prototype-gemini/ 侧走浏览器实测（0 console errors，无卡片重叠、无弹层裁切），改 CSS/JS 要递增 styles.css?v=N / app.js?v=N。

---

## 10. 原型（prototype-gemini/）↔ 原生实现映射

| 原型（Web） | 原生（C#） |
|---|---|
| backdrop-filter: blur() saturate() | GaussianBlur + 饱和度效果，见 §4.2 |
| --ui-scale（0.90–1.50） | AppearanceConfig.UiScale → ThemeTokens.Scale |
| --panel-bg / --well-bg / --popover-bg / --strip-bg | ThemeTokens.PanelBg / WellBg / PopoverBg / StripBg（数值逐项对齐） |
| rem 等比尺寸 | ThemeTokens.Rem(rem) |
| clip-path: circle() 波前反色 | RippleProgress + RippleOriginX/Y（点击坐标或正中 50% / 50%） |
| @property + 径向 mask-image 双波（620ms） | TriggerProgress，固定 /620.0 |
| cubic-bezier(...) 系列 | MotionCurve 五条曲线 + 1-exp(-18*dt) 阻尼 |
| CSS 过渡时长（220 / 170 / 180 / 240 / 340ms…） | 同名通道的 ScalarAnim 时长 |
| JS 交互（命中测试 / 拖拽 / 浮层） | ClickGuiEngine.Input.cs 的事件处理 |

---

## 11. 工程不变量

1. **布局与绘制分离**：几何在布局阶段算好放进 LayoutModel，命中测试与绘制读同一份坐标，不允许各自推导。
2. **弹层双份状态**：关闭时立即清逻辑目标（恢复点击穿透），渲染对象留到退场动画播完；每帧用 FindLiveAnchorRect 重取锚点，拖动卡片时弹层跟随。
3. **弹层生命周期跟随容器**：收起参数抽屉 / 折叠分类 / 隐藏 GUI，必须同步关闭归属弹层，避免下次呼出残留。
4. **首帧不抽搐**：打开 GUI 前 SnapAllAnimationsToCurrentState，离屏渲染前 SnapOpenForRender，任何动画通道都不允许从 0 冷启动。
5. **按需重绘**：没有动画就没有帧，禁止用固定帧率循环刷；唯一例外是可见的实时 HUD 按其声明的刷新间隔标脏，隐藏/禁用时不得继续请求帧。
6. **离屏通道常驻**：--render 是视觉重构的验收手段，不允许因为改动某个绘制路径而失效。
7. **解耦不变式**：引擎不出现具体模块名；模块不引用 UI / 平台层。

---

## 12. 历史与开放项

- 初版实现是 **.NET 6 + WPF 全自绘单画布**（GuiSurface.OnRender 闭环布局 / 命中 / 绘制 / 动画、AllowsTransparency 透明窗口、BlurEffect 预烘阴影）。该实现已被本节所述原生管线整体替换，源码不在当前仓库，仅 [README-implementation.md](../README-implementation.md) 保留实测数据与踩坑记录。
- **2026-12-21 去占位清理**：删除私有内置的 5 个占位玩法源码文件（全部为空壳模块）与 6 个伪造 HUD 组件（含硬编码 CPU/FPS/坐标/内存数据），移除只服务于假水印的 `BrandTitle`／`SetBrandTitle` 契约通道；保留并默认启用真实采样的 `System Monitor` 与真实清理进程内存的 `Memory Reducer`／`Memory Clean`。通用 HUD 文本行、卡片、统计行等能力仍向外部插件开放。
- **2026-12-21 新增实时系统监控**：`Contracts` 扩展通用 `HudStatRow` 行、`RefreshIntervalMs` 与 `ShowOnDesktop` 默认接口成员；内置 `Sunny.Modules.BuiltIn/Hud/SystemMetricsSampler.cs` 用 `GetSystemTimes` 差值、PDH `\GPU Engine(*)\Utilization Percentage` 与 `GlobalMemoryStatusEx` 读取真实数据；热点只在显示时按间隔采样并在同一帧布局/绘制间合并。桌面驻留与 HUD Editor 共用原生磨砂统计卡，复用干净桌面抓帧与缓存的模糊层，定时刷新只重绘读数、不重抓背景，见 §4.3。
- **已关闭的旧缺口（2026-12-20）**：无焦点覆盖（真实前台窗口句柄不变、搜索与 Esc 逐层、死键组合及跨开关状态复位）、ConfigStore v5→v6 迁移／坏文件备份、Radio 单选、Toast／键位冲突通知、重复同坐标指针消息导致的空闲重绘均已修复并验证。工具从 59 个脚本收敛到 [tools/README.md](../tools/README.md) 列出的 6 个入口；在真实桌面上捕获到基线之外偶发 idle 帧时，临时 trace 确认是真实指针逐像素移动后的合法悬停重绘，不是定时器泄漏或同坐标消息回归。
- 当前**开放项／边界**：
  - **独占全屏（Exclusive Fullscreen）游戏无法覆盖**：桌面合成层对独占全屏无效，属方案边界；窗口化／无边框全屏不等同于此路径。
  - **混合 DPI 缺实机混排验收**：`DisplayTopology`／`Resize` 已落地并有合成拓扑单测与真实单屏 `ResizeBuffers` 探针，但本机只有一块活动 1920×1080 屏，未宣称跑过 100%/125%/150% 异 DPI 多屏的截图和命中。
  - **无焦点输入不包含 IME 组词／候选**：西文死键已实机验证并复位；任意 Unicode 可用 `Ctrl+V` 粘贴。它不是替代前台应用的完整文本编辑器。
  - **性能跨机比较仅作背景**：没有第二台物理机的采集验收；`compare-perf.ps1` 只给同机同 exe 的阈值筛查，不是统计显著性检验，跨机／换构建／无效捕获是 context-only。
  - 原型与原生各有一套布局／动画常数，两边需同步；离屏视觉回归尚未做成一条自动像素 diff 命令。
