# SharpEngine 保留态 C# UI 实战制作手册

> **端到端实战案例**：`Examples/UiShowcase`（**Aether Command // Retained UI** —— 科幻指挥与装备管理控制台）
>
> 本手册以 `Examples/UiShowcase` 为唯一贯穿案例，从零拆解 SharpEngine 纯 C# 保留态 UI（`SharpEngine.UI`）的全部核心能力：项目配置、主题与五态样式、声明式布局与 DPI 缩放、内置控件与 500 项虚拟化列表、`WidgetUse` 组件复用、编译期零反射 MVVM、`[UiController]` 与 `[UiBehavior]` 扩展、拖拽交互、`[UiWidget]` 自定义矢量自绘、声明式动画与模态屏栈、UI 资产编辑器可视化制作、`ProjectCook` 发布，以及 OpenGL/Vulkan 双后端实测与性能调优。

---

## 先看重点：4 层决策树 & 零代码 vs 必写代码总表

初次接触 SharpEngine 保留态 UI 时，最常问的问题是：**“我现在要做的 UI 效果，该改 JSON、做组件、写 Behavior，还是写自定义 Widget/Controller？”**

记住一条黄金原则：**尽量留在更低层级解决，只有下层表达不了时才上升一层。** 以游戏里最常见的**“可复用按钮”**为例，这 4 层能力像梯子一样逐级递进：

| 层级 | 核心手段 | 以“可复用按钮”为例怎么用？ | 需要 C# 代码吗？ |
| --- | --- | --- | --- |
| **第 1 层：换皮与子部件样式** | `.suitheme` + `.suistyle`（含专属状态 `checked`/`selected` 与子部件 `parts`） | 定义 `showcase-btn-primary` 五态样式（`normal`/`hovered`/`pressed`/`disabled`/`focused`），全项目按钮只需填 `"styleId"`；滑条、复选框、列表等复杂控件直接用 `parts` 定制滑块、勾选框、滚动条 | **0 行 C#** |
| **第 2 层：结构化复用组件** | 子 `.sui` + `WidgetUse` + `parameterOverrides` + 具名 `Slot` | 做一个“左侧图标 + 中间文案 + 右侧角标插槽”的复合按钮或 KPI 卡片（如 `StatCard.sui`），在任意界面用 `WidgetUse` 复用并覆写参数、向 `Slot` 注入徽标或迷你进度条 | **0 行 C#**（纯绑定参数）或极简属性同步 |
| **第 3 层：跨控件附加交互** | `[UiBehavior]`（挂在任意节点 `"behaviors"` 数组） | 给按钮、装备卡片、图标统一叠加“悬停弹性放大 + 呼吸边框”或“拖拽源/放置目标”，写一次 `InteractiveAccentBehavior` / `InventoryItemDragBehavior`，在 `.sui` 中即插即用 | **写一次 Behavior，全项目复用** |
| **第 4 层：自绘图形 & 页面编排** | `[UiWidget]` + `[UiViewModel]` + `[UiController]` | 需要内置控件拼不出的矢量图形（如环形仪表盘 `RadialGaugeWidget`、波形图）写 `[UiWidget]`；业务状态/命令写 `[UiViewModel]`；动态列表行工厂、技能树投影、模态屏栈编排写 `[UiController]` | **按业务需求编写** |

### 30 秒选型决策树

```mermaid
flowchart TD
    Start["要实现一个 UI 需求"] --> Q1{"只是改配色、字体、圆角、\n悬停/选中态或控件子部件(parts)?"}
    Q1 -- 是 --> T1["第 1 层：.suitheme + .suistyle\n(0 行 C#，支持 Host.SetTheme 自动热切)"]
    Q1 -- 否 --> Q2{"要复用固定子控件结构，\n并通过参数/Slot 定制内容?"}
    Q2 -- 是 --> T2["第 2 层：子 .sui + WidgetUse + Slot\n(零代码或极简子控制器)"]
    Q2 -- 否 --> Q3{"要给任意控件附加通用微交互\n(悬停缩放/音效/拖拽)?"}
    Q3 -- 是 --> T3["第 3 层：[UiBehavior]\n(写一次，.sui behaviors 随处挂)"]
    Q3 -- 否 --> Q4{"需要自定义 2D 矢量/图表自绘\n(圆/弧/扇形/波形)?"}
    Q4 -- 是 --> T4A["第 4A 层：[UiWidget] + UiCanvasDrawList\n(原生矢量图元，统一图集合批)"]
    Q4 -- 否 --> T4B["第 4B 层：[UiViewModel] + [UiController]\n(零反射 MVVM 状态绑定 + 复杂控件编排)"]
```

### 零代码 vs 必写代码总表

| 需求场景 | 是否需要写 C# | 推荐落点 / 关键入口 |
| --- | --- | --- |
| 响应式三栏/栅格布局与 `referenceSize` DPI 等比缩放 | **零代码** | `.sui` 布局容器（`Overlay` / `VerticalStack` / `HorizontalStack` / `Canvas` / `ScrollView` / `WrapStack` / `UniformGrid` / `SplitPanel`）+ `UiLayoutSlot` |
| 五态按钮、复选框 `checked`、列表/树 `selected`、滑条/滚动条 `parts` 换肤 | **零代码** | `.suitheme` + `.suistyle`（Style 编辑器可视化编辑 17 类控件状态与 Sub-Parts） |
| 界面入场淡入/位移/缩放/脉冲边框关键帧动效 | **零代码** | `.sui` 顶层 `"animations"`（`autoPlay: true` 自动播放，或由控制器按需 `Play()`） |
| 复用的卡片/复合按钮结构 + 参数覆写 + 插槽注入 | **零代码** | 子 `.sui` + `parameters` + `Slot` + 父 `.sui` 中的 `WidgetUse` |
| 设计期多状态排版检查（常规 vs 超长文案/高负载） | **零代码** | `.sui` `"designSamples"` + UI 编辑器分辨率预设预览（`ProjectCook` 自动剥离） |
| 页面数据模型、表单双向同步与按钮业务命令 | **必写 C#** | `[UiViewModel]` + `SetField` + `[UiCommand]`（编译期零反射源码生成） |
| 运行时深浅主题一键热切换 | **1 行 C#** | `Host.SetTheme(LightTokens)`（自动级联全部 Preset、`localStyle`、`ListView` 行与模态弹窗） |
| 虚拟化 `ListView` 复合行工厂、`TreeView` 节点投影、右键菜单、多屏模态栈 | **必写 C#** | `[UiController]` + `[UiBindWidget]` / `[UiBindController]` / `[UiBindAnimation]` + `IUiRuntime.PushScreen/PopScreen` |
| 悬停弹性微动效、跨容器 `Drag & Drop` 拖拽校验 | **必写 C#** | `[UiBehavior]`（`OnHoverChanged` / `OnTick` / `TryBeginDrag` / `CanAcceptDrop` / `OnDrop`） |
| 环形仪表盘、冷却扇区、实时波形图等自定义矢量图形 | **必写 C#** | `[UiWidget]` 覆写 `Paint(UiCanvasDrawList)`（使用 `AddArcStroke` / `AddCircleFilled` / `AddSectorFilled` / `AddConvexPolyFilled`） |
| 无窗口自动化回归测试与 120 帧性能基准 | **必写 C#** | 公开零反射测试 API：`UiHost.SimulatePointer` / `SimulateKey` / `ForceLayoutAndPaint` / `ActivePopup` / `LastDrawCommandCount` / `UiScreenStackPresenter` |

---

## 目录

- [先看重点：4 层决策树 & 零代码 vs 必写代码总表](#先看重点4-层决策树--零代码-vs-必写代码总表)
- [第 0 章：成品效果与整体架构全景](#第-0-章成品效果与整体架构全景)
- [第 1 章：项目配置、资产清单与入口挂载](#第-1-章项目配置资产清单与入口挂载)
- [第 2 章：主题 Token（`.suitheme`）、专属状态与子部件样式（`.suistyle`）](#第-2-章主题-tokensuitheme专属状态与子部件样式suistyle)
- [第 3 章：声明式界面树与布局系统（`.sui` v2）](#第-3-章声明式界面树与布局系统sui-v2)
- [第 4 章：内置控件全家桶实战](#第-4-章内置控件全家桶实战)
- [第 5 章：组件化复用——`WidgetUse`、`parameterOverrides` 与 `Slot` 插槽](#第-5-章组件化复用widgetuseparameteroverrides-与-slot-插槽)
- [第 6 章：编译期零反射 MVVM——`[UiViewModel]` 双向绑定与 `[UiCommand]`](#第-6-章编译期零反射-mvvmuiviewmodel-双向绑定与-uicommand)
- [第 7 章：控制器耦合——`[UiController]` 与 `[UiBindWidget]`](#第-7-章控制器耦合uicontroller-与-uibindwidget)
- [第 8 章：可扩展行为组件——`[UiBehavior]` 与 `UiDragDrop` 拖拽系统](#第-8-章可扩展行为组件uibehavior-与-uidragdrop-拖拽系统)
- [第 9 章：自定义矢量自绘控件——`[UiWidget]` 与 `UiCanvasDrawList`](#第-9-章自定义矢量自绘控件uiwidget-与-uicanvasdrawlist)
- [第 10 章：声明式动画（`UiAnimations`）与多屏栈/模态弹窗（`UiScreenStackPresenter`）](#第-10-章声明式动画uianimations与多屏栈模态弹窗uiscreenstackpresenter)
- [第 11 章：UI 编辑器可视化制作、`designSamples` 预览与 `ProjectCook` 发布](#第-11-章ui-编辑器可视化制作designsamples-预览与-projectcook-发布)
- [第 12 章：测试、真机运行与性能/避坑指南](#第-12-章测试真机运行与性能避坑指南)

---

## 第 0 章：成品效果与整体架构全景

### 0.1 成品效果预览

下图是 `Examples/UiShowcase` 在独立游戏运行时（OpenGL 后端、`1280x720`、Cyber Dark 主题）下的真实运行截图。画面中**所有**卡片渐变、阴影、圆角、矢量环形仪表盘、实时波形图、500 项虚拟化装备库、拖拽装备槽与神经技能树，全部由纯 C# 保留态控件树生成顶点批次并经原生渲染后端直接光栅化：

![Aether Command 保留态 UI 成品效果（OpenGL 1280x720 深色主题）](Images/UiTutorial/01-dark-dashboard-opengl.png)

### 0.2 保留态 UI 架构全景

SharpEngine 的游戏运行时 UI 不再使用 HTML/CSS 或 RmlUi 级联选择器，而是采用**数据驱动资产 + 编译期零反射绑定 + 保留态控件树 + 统一矢量画布批次**的四层架构：

```mermaid
flowchart LR
    subgraph Authoring["1. 版本化声明式资产 (JSON)"]
        Theme[".suitheme 主题 Token"]
        Style[".suistyle 五态样式集"]
        Doc[".sui v2 界面树 / 动画 / designSamples"]
        Theme --> Style
        Style --> Doc
    end

    subgraph CompileTime["2. 项目 C# 扩展 + 编译期源码生成"]
        VM["[UiViewModel] 状态与 [UiCommand]"]
        Ctrl["[UiController] 界面编排与槽位绑定"]
        Beh["[UiBehavior] 微交互与拖拽组件"]
        Custom["[UiWidget] 自定义矢量自绘控件"]
        Gen["Roslyn Source Generator (零反射访问器)"]
        VM --> Gen
        Ctrl --> Gen
        Beh --> Gen
    end

    subgraph Runtime["3. 保留态控件运行时 (SharpEngine.UI)"]
        Inst["UiScreenInstantiator"]
        Stack["UiScreenStackPresenter (多屏栈与模态遮罩)"]
        Host["UiHost (布局 / 命中 / DPI 缩放 / 焦点)"]
        Draw["UiCanvasDrawList (2D 顶点与指令合批)"]
        Doc --> Inst
        Gen --> Inst
        Custom --> Inst
        Inst --> Stack
        Stack --> Host
        Host --> Draw
    end

    subgraph Native["4. 原生光栅化后端 (NativeUiCanvas)"]
        GL["OpenGL 后端 + FreeType 图集"]
        VK["Vulkan 后端 + FreeType 图集"]
        Draw --> GL
        Draw --> VK
    end
```

### 0.3 实战案例目录结构速览

打开 `Examples/UiShowcase`，整个 UI 项目的结构非常清晰，资产与代码各司其职：

```text
Examples/UiShowcase/
├── UiShowcase.sharpproject                     # 项目清单（schema v3，声明模块、后端与资产清单）
├── Content/
│   ├── Assets/
│   │   └── assets.json                         # 资产注册表（schema v2，注册所有 UI 与场景资产 URI）
│   ├── UI/
│   │   ├── ShowcaseDark.suitheme               # 深色主题 Token（Cyber Dark）
│   │   ├── ShowcaseLight.suitheme              # 浅色主题 Token（Daylight Paper）
│   │   ├── ShowcaseStyles.suistyle             # 无级联五态命名样式集
│   │   ├── StatCard.sui                        # 可复用 KPI 卡片子组件（带参数与 Slot 插槽）
│   │   ├── ShowcaseDashboard.sui               # 主控制台屏幕（完整布局、绑定与动画）
│   │   └── ConfirmModal.sui                    # 模态确认弹窗（带入场动画）
│   └── Worlds/
│       └── Showcase.sworld                     # 3D 展示背景场景
└── Source/
    ├── UiShowcase.Runtime/                     # 游戏运行时模块
    │   ├── UiShowcase.Runtime.csproj
    │   ├── UiShowcaseRuntimeModule.cs          # 模块入口：注册 ViewModel 与挂载主屏幕
    │   ├── ShowcaseModels.cs                   # 领域数据、资产 URI 常量与主题热切换工具
    │   ├── ShowcaseViewModels.cs               # [UiViewModel] 控制台与弹窗 ViewModel
    │   ├── ShowcaseControllers.cs              # [UiController] StatCard / Modal / Dashboard 控制器
    │   ├── InteractiveAccentBehavior.cs        # [UiBehavior] 悬停缩放与脉冲边框微交互
    │   ├── DragDropBehaviors.cs                # [UiBehavior] 背包拖拽源与装备槽放置目标
    │   ├── RadialGaugeWidget.cs                # [UiWidget] 自定义环形仪表盘控件
    │   └── SparklineChartWidget.cs             # [UiWidget] 自定义实时遥测波形图控件
    └── UiShowcase.Editor/                      # 编辑器扩展模块
        ├── UiShowcase.Editor.csproj
        └── UiShowcaseEditorModule.cs
```

---

## 第 1 章：项目配置、资产清单与入口挂载

SharpEngine 遵循**“代码决定呈现哪个屏幕，资产决定屏幕长什么样”**的原则。在编写任何界面之前，需要完成三步基础设施配置。

### 1.1 配置 `.sharpproject` 项目清单

在 `Examples/UiShowcase/UiShowcase.sharpproject` 中声明运行时模块、渲染后端和资产清单路径：

```json
{
  "$schema": "https://sharpengine.dev/schemas/project-v3.json",
  "schemaVersion": 3,
  "projectId": "ui-showcase",
  "displayName": "Retained UI Showcase",
  "renderBackends": "Both",
  "targets": [
    "Editor",
    "Game"
  ],
  "engine": {
    "id": "SharpEngine",
    "version": "0.2.0-dev",
    "association": "SharpEngine",
    "manifest": "engine.json"
  },
  "modules": [
    "Source/UiShowcase.Runtime/UiShowcase.Runtime.csproj",
    "Source/UiShowcase.Editor/UiShowcase.Editor.csproj"
  ],
  "assets": {
    "manifest": "Content/Assets/assets.json",
    "root": "Content/Assets"
  },
  "world": {
    "startup": "Content/Worlds/Showcase.sworld"
  }
}
```

- `"renderBackends": "Both"` 表示同时支持 OpenGL 与 Vulkan 运行时后端。
- `"assets.manifest"` 指向 `Content/Assets/assets.json`，所有 `project://...` 逻辑 URI 都由此清单解析。

### 1.2 在 `Content/Assets/assets.json` 中注册 UI 资产

每个 `.suitheme`、`.suistyle` 与 `.sui` 文件都必须在 `assets.json` 中注册类型（`type`）与导入器（`importer`）：

```json
{
  "$schema": "https://sharpengine.dev/schemas/assets-v2.json",
  "schemaVersion": 2,
  "assets": [
    {
      "id": "ui/showcase-dark-theme",
      "type": "UiTheme",
      "name": "Showcase Cyber Dark Theme",
      "path": "UI/ShowcaseDark.suitheme",
      "importer": "SharpEngine.UiThemeJson",
      "tags": ["ui", "theme", "dark"]
    },
    {
      "id": "ui/showcase-light-theme",
      "type": "UiTheme",
      "name": "Showcase Daylight Paper Theme",
      "path": "UI/ShowcaseLight.suitheme",
      "importer": "SharpEngine.UiThemeJson",
      "tags": ["ui", "theme", "light"]
    },
    {
      "id": "ui/showcase-styles",
      "type": "UiStyle",
      "name": "Showcase Dashboard Styles",
      "path": "UI/ShowcaseStyles.suistyle",
      "importer": "SharpEngine.UiStyleJson",
      "tags": ["ui", "style"]
    },
    {
      "id": "ui/stat-card",
      "type": "UiDocument",
      "name": "Reusable Stat Card Component",
      "path": "UI/StatCard.sui",
      "importer": "SharpEngine.UiDocumentJson",
      "tags": ["ui", "component"]
    },
    {
      "id": "ui/showcase-dashboard",
      "type": "UiDocument",
      "name": "Aether Command UI Showcase",
      "path": "UI/ShowcaseDashboard.sui",
      "importer": "SharpEngine.UiDocumentJson",
      "tags": ["ui", "dashboard", "showcase"]
    },
    {
      "id": "ui/confirm-modal",
      "type": "UiDocument",
      "name": "Deploy Loadout Confirmation Modal",
      "path": "UI/ConfirmModal.sui",
      "importer": "SharpEngine.UiDocumentJson",
      "tags": ["ui", "modal"]
    }
  ]
}
```

> **资产 URI 约定**：`id` 为 `ui/showcase-dashboard` 的项目资产，在代码与 JSON 中统一通过 `project://ui/showcase-dashboard` 引用；`path` 相对于项目 `Content/` 目录。

### 1.3 运行时模块入口与屏幕挂载

在 `UiShowcaseRuntimeModule.cs` 中实现 `ISharpEngineModule`。启动时注册 ViewModel 契约并调用 `Context.Ui.ShowScreen`：

```csharp
using SharpEngine.Modules;
using SharpEngine.UI;

[assembly: SharpEngineModule("UiShowcase.Runtime", "Runtime")]

namespace UiShowcase.Runtime;

public sealed class UiShowcaseRuntimeModule : ISharpEngineModule
{
    private IDisposable? DashboardContract;
    private IDisposable? ConfirmModalContract;
    private ShowcaseDashboardViewModel? DashboardViewModel;

    public static ShowcaseDashboardViewModel? ActiveDashboardViewModel { get; private set; }
    public static IUiRuntime? ActiveUiRuntime { get; private set; }
    public static string? ProjectRootPath { get; private set; }

    public void Startup(ModuleContext Context)
    {
        ProjectRootPath = Context.ProjectRoot;
        DashboardViewModel = new ShowcaseDashboardViewModel();
        ActiveDashboardViewModel = DashboardViewModel;

        // 显式引用动态加载的 UI 资产 URI，确保 ProjectCook 静态可达性分析全部收录
        _ = ShowcaseAssetUris.DarkTheme;
        _ = ShowcaseAssetUris.LightTheme;
        _ = ShowcaseAssetUris.Styles;
        _ = ShowcaseAssetUris.StatCard;
        _ = ShowcaseAssetUris.ConfirmModal;

#if !SHARPENGINE_SERVER
        if (Context.Ui is not null)
        {
            ActiveUiRuntime = Context.Ui;
            DashboardContract = Context.Ui.RegisterViewModel<ShowcaseDashboardViewModel>("showcase.dashboard", 1);
            ConfirmModalContract = Context.Ui.RegisterViewModel<ConfirmModalViewModel>("showcase.confirm-modal", 1);
            _ = Context.Ui.ShowScreen(ShowcaseAssetUris.Dashboard, DashboardViewModel);
        }
#endif
        Context.Logger.Info("UiShowcase.Runtime module started");
    }

    public void Shutdown()
    {
        if (ReferenceEquals(ActiveDashboardViewModel, DashboardViewModel))
        {
            ActiveDashboardViewModel = null;
        }
        ActiveUiRuntime = null;
        DashboardContract?.Dispose();
        DashboardContract = null;
        ConfirmModalContract?.Dispose();
        ConfirmModalContract = null;
        DashboardViewModel = null;
    }
}
```

#### 进阶用法：通过 `UiScreenRequest` 传入代码侧 `WidgetSlots`

如果主界面中存在需要由代码直接注入的动态控件插槽，可使用完整重载 `ShowScreen(UiScreenRequest)`：

```csharp
Context.Ui.ShowScreen(new UiScreenRequest(
    ShowcaseAssetUris.Dashboard,
    ViewModel: DashboardViewModel,
    WidgetSlots: new Dictionary<string, UiWidget>
    {
        ["CustomOverlaySlot"] = MyDynamicWidget,
    },
    Layer: UiScreenLayer.Hud,
    ScreenKey: "hud-main"));
```

> **服务端编译隔离**：Dedicated Server 目标会定义 `SHARPENGINE_SERVER` 且不提供 UI 宿主，因此务必用 `#if !SHARPENGINE_SERVER` 保护屏幕呈现逻辑，并在 `Shutdown()` 中释放注册句柄。

---

## 第 2 章：主题 Token（`.suitheme`）、专属状态与子部件样式（`.suistyle`）

### 2.1 为什么放弃 CSS 级联选择器？

传统游戏 UI 或 Web CSS 的后代选择器（如 `.panel > div.active button:hover`）在大型项目中常引发三大顽疾：**跨模块样式污染、难预测的权重冲突、以及运行时重算选择器开销**。

SharpEngine 采用**完全结构化、零级联**的三层设计：

1. **`.suitheme`（语义 Token 层）**：只定义语义化的颜色、字号、圆角和间距常量，不涉及任何具体控件。
2. **`.suistyle`（命名样式 Preset 层）**：每个样式以唯一 `styleId` 命名，按 `targetKind`（全部 17 类内置控件的权威能力矩阵由 `UiControlStyleCapabilities` 定义）显式声明合法状态（基础五态 `normal` / `hovered` / `pressed` / `disabled` / `focused`，以及 `CheckBox` 的 `checked`、`ListView`/`TreeView` 的 `selected`）与内部子部件 `parts`，并按名引用 `.suitheme` 中的 Token（100% 保持 schema v1 向后兼容）。
3. **`.sui` 节点层**：控件仅声明 `"styleId": "showcase-btn-primary"`，按需叠加少量受控 `localStyle` 局部覆盖（同样支持引用主题 Token 名并在切主题时自动联动）。

### 2.2 定义深浅双主题（`.suitheme`）

对比 `ShowcaseDark.suitheme` 与 `ShowcaseLight.suitheme`，二者拥有**完全一致的 Token 键名集合**（28 个语义颜色 + 6 档字号 + 5 档圆角 + 5 档间距），区别仅在于色值：

```json
{
  "$schema": "https://sharpengine.dev/schemas/ui-theme-v1.json",
  "schemaVersion": 1,
  "name": "Showcase Cyber Dark Theme",
  "colors": {
    "bg.canvas": "#070C15E6",
    "bg.panel": "#0F1726F2",
    "bg.elevated": "#162236FA",
    "bg.card": "#101B2DF0",
    "bg.cardEnd": "#0B1320F2",
    "bg.header": "#132238F5",
    "bg.headerEnd": "#0C1524F5",
    "bg.input": "#0A111EFF",
    "bg.hover": "#1D304AFF",
    "bg.pressed": "#122136FF",
    "bg.disabled": "#0D131ECC",
    "border.subtle": "#243650FF",
    "border.accent": "#22D3EE88",
    "border.focus": "#38BDF8FF",
    "text.primary": "#F1F5F9FF",
    "text.secondary": "#A5B8D0FF",
    "text.muted": "#6E85A3FF",
    "text.onAccent": "#06111CFF",
    "accent.primary": "#22D3EEFF",
    "accent.secondary": "#F59E0BFF",
    "accent.hover": "#67E8F9FF",
    "accent.pressed": "#0891B2FF",
    "danger": "#F43F5EFF",
    "warning": "#F59E0BFF",
    "success": "#10B981FF",
    "shadow.card": "#00000099"
  },
  "fontSizes": { "xs": 11.0, "sm": 12.5, "md": 14.0, "lg": 18.0, "xl": 24.0, "2xl": 28.0 },
  "radii": { "none": 0.0, "sm": 4.0, "md": 8.0, "lg": 12.0, "pill": 999.0 },
  "spacing": { "xs": 4.0, "sm": 8.0, "md": 12.0, "lg": 16.0, "xl": 24.0 }
}
```

> **设计建议**：颜色字符串统一使用 `#RRGGBBAA` 8 位十六进制格式（例如 `#070C15E6` 表示带透明度的深蓝画布背景，透出底层 3D 场景）。

### 2.3 编写专属状态与子部件样式（`.suistyle` `parts`）

在 `ShowcaseStyles.suistyle` 中，容器卡片可以使用**线性渐变 + 圆角 + 投影**，交互按钮可以定义完整的 **5 态视觉反馈**与平滑过渡时间（`transitionSeconds`），而像 `Slider`、`CheckBox`、`ProgressBar`、`ListView`、`TreeView`、`ScrollView` 和 `TextInput` 这类复合控件，更可以通过 **`checked` / `selected` 专属状态**和 **`parts` 子部件块**精确控制轨道、填充条、滑块、勾选框、选中行与滚动条，同时全部绑定主题 Token，确保深浅双主题同样锐利清晰：

```json
{
  "$schema": "https://sharpengine.dev/schemas/ui-style-v1.json",
  "schemaVersion": 1,
  "name": "Showcase Dashboard Styles",
  "theme": "project://ui/showcase-dark-theme",
  "styles": {
    "showcase-btn-primary": {
      "targetKind": "Button",
      "normal":   { "background": "accent.primary", "borderColor": "accent.primary", "textColor": "text.onAccent" },
      "hovered":  { "background": "accent.hover",   "borderColor": "accent.hover",   "textColor": "text.onAccent" },
      "pressed":  { "background": "accent.pressed", "borderColor": "accent.pressed", "textColor": "text.primary" },
      "disabled": { "background": "bg.disabled",    "borderColor": "border.subtle",  "textColor": "text.muted", "opacity": 0.55 },
      "focused":  { "borderColor": "border.focus" },
      "transitionSeconds": 0.08,
      "padding": [14, 7, 14, 7],
      "cornerRadius": "md",
      "borderThickness": 1,
      "fontRole": "Bold",
      "fontSize": "sm"
    },
    "showcase-slider": {
      "targetKind": "Slider",
      "normal":  { "background": "bg.input", "borderColor": "border.subtle", "textColor": "text.primary" },
      "hovered": { "borderColor": "accent.primary" },
      "pressed": { "borderColor": "accent.hover" },
      "focused": { "borderColor": "border.focus" },
      "parts": {
        "track": { "background": "bg.input", "borderColor": "border.subtle", "cornerRadius": "pill", "borderThickness": 1, "size": 6 },
        "fill":  { "background": "accent.primary", "gradientEnd": "accent.hover", "gradientAngle": 0, "cornerRadius": "pill" },
        "thumb": { "background": "bg.elevated", "borderColor": "accent.primary", "cornerRadius": "pill", "borderThickness": 2, "size": 16 }
      }
    },
    "showcase-checkbox": {
      "targetKind": "CheckBox",
      "normal":  { "background": "bg.input", "borderColor": "border.subtle", "textColor": "text.primary" },
      "hovered": { "borderColor": "accent.primary" },
      "checked": { "background": "accent.primary", "borderColor": "accent.primary", "textColor": "text.primary" },
      "parts": {
        "box":       { "background": "bg.input", "borderColor": "border.subtle", "cornerRadius": "sm", "borderThickness": 1.5, "size": 16 },
        "checkmark": { "textColor": "text.onAccent", "size": 2 }
      }
    },
    "showcase-listview": {
      "targetKind": "ListView",
      "normal":   { "background": "bg.input", "borderColor": "border.subtle", "textColor": "text.primary" },
      "selected": { "background": "bg.badge", "borderColor": "accent.primary", "textColor": "text.primary" },
      "parts": {
        "row":            { "background": "bg.slot", "borderColor": "border.subtle", "cornerRadius": "sm", "borderThickness": 1 },
        "selectedRow":    { "background": "bg.badge", "borderColor": "accent.primary", "cornerRadius": "sm", "borderThickness": 1.5 },
        "scrollbarTrack": { "background": "bg.panel", "cornerRadius": "pill", "size": 8 },
        "scrollbarThumb": { "background": "border.subtle", "borderColor": "border.accent", "cornerRadius": "pill", "size": 6 }
      }
    }
  }
}
```

#### 17 类控件专属状态与子部件（`parts`）能力速查表

| 控件类别（`targetKind`） | 支持状态 | 支持子部件（`parts`） |
| --- | --- | --- |
| `Panel`、`Text`、`Image`、`WrapStack`、`UniformGrid` | `Normal` | — |
| `Button` | `Normal`、`Hovered`、`Pressed`、`Disabled`、`Focused` | — |
| `TextInput`、`NumberInput` | `Normal`、`Hovered`、`Focused`、`Disabled` | `selection`、`caret`（支持 `size`）、`placeholder`（支持 `textColor`） |
| `CheckBox` | `Normal`、`Hovered`、`Pressed`、`Disabled`、`Focused`、`Checked` | `box`（支持 `size`）、`checkmark`（支持 `size` / `textColor`） |
| `Select` | `Normal`、`Hovered`、`Pressed`、`Disabled`、`Focused` | `dropdown`、`arrow`（支持 `size` / `textColor`） |
| `Slider` | `Normal`、`Hovered`、`Pressed`、`Disabled`、`Focused` | `track`（支持 `size`）、`fill`、`thumb`（支持 `size`） |
| `ProgressBar` | `Normal`、`Disabled` | `track`、`fill`（支持 `textColor`） |
| `ColorPicker` | `Normal`、`Hovered`、`Pressed`、`Disabled`、`Focused` | `swatch`、`dropdown` |
| `TreeView` | `Normal`、`Hovered`、`Selected`、`Disabled`、`Focused` | `row`、`selectedRow`、`chevron`（均支持 `textColor`） |
| `ListView` | `Normal`、`Hovered`、`Selected`、`Disabled`、`Focused` | `row`、`selectedRow`、`scrollbarTrack`（支持 `size`）、`scrollbarThumb`（支持 `size`） |
| `ScrollView` | `Normal` | `scrollbarTrack`（支持 `size`）、`scrollbarThumb`（支持 `size`） |
| `SplitPanel` | `Normal`、`Hovered`、`Pressed` | `splitter`（支持 `size`）、`grip`（支持 `size`） |

> **零硬编码暗色兜底**：即使未给控件显式指定 `parts`，所有内置控件（滚动条、滑块、勾选框、进度条、选区、拖拽预览浮层与右键菜单）也会自动按 `parts -> 当前 Host.Theme 语义 Token` 顺序解析颜色，在浅色主题下同样自然清晰。

### 2.4 一行代码实现运行时主题自动热切换（`Host.SetTheme`）

SharpEngine 保留态 UI 引擎原生支持**主题自动实时级联**。你**不再需要**手写递归控件树重新解析 `.suistyle`，也**不需要**在弹窗压栈/弹栈时手写主题同步补丁！

在 `ShowcaseDashboardController.ToggleLiveTheme()`（位于 `ShowcaseControllers.cs`）中，切主题只需加载目标 `.suitheme` 并调用一次 **`Host.SetTheme(Tokens)`**：

```csharp
public bool ToggleLiveTheme()
{
    var Vm = GetViewModel<ShowcaseDashboardViewModel>();
    var Host = Root?.Host;
    if (Vm is null || Host is null)
    {
        return false;
    }
    var NextLight = !Vm.IsLightTheme;
    var ResolvedRoot = ThemeProjectRoot ?? UiShowcaseRuntimeModule.ProjectRootPath;
    var Tokens = ShowcaseThemeCatalog.TryLoadThemeTokens(ResolvedRoot, ThemeAssetRegistry, NextLight);
    if (Tokens is null)
    {
        return false;
    }
    Vm.IsLightTheme = NextLight;
    Host.SetTheme(Tokens);
    ThemeSwitchCount++;
    StatusPulseAnimation?.Play(Restart: true);
    return true;
}
```

调用 `Host.SetTheme(Tokens)` 后，引擎内部自动完成四件事：
1. **自动重算所有 `.suistyle` 预设与子部件**：每个由 `UiScreenInstantiator` 挂载的控件都会记住自身绑定的原始 `UiStylePresetData`（若代码层显式覆盖了 `Widget.Style`，则尊重代码覆盖），切主题时自动用新 Token 重算全部状态与 `parts`。
2. **自动重算 Token 化 `localStyle`**：在 `.sui` 中写的 `"backgroundColor": "bg.elevated"` 等局部 Token 同样自动更新。
3. **自动触发 `OnThemeChanged(UiThemeTokens)`**：`ListViewWidget` 覆写了 `OnThemeChanged` 自动调用 `RefreshItems()`，动态工厂构造的 500 项装备行自动适配新主题墨色与稀有度高亮，无需控制器手动补刷！
4. **多屏模态栈自动保活并级联**：`UiScreenStackPresenter` 会识别“当前 `Host.Theme` 已被运行时动态切换”，在压入新的模态弹窗（即便该弹窗的源 `.sui` 默认绑定了深色主题）或弹出模态窗时，**自动保留当前浅色主题并把浅色主题级联进新弹窗**！

下图展示了点击 **Switch to Light** 后，同时完成装备拖拽（`Plasma Lance`）和关键词搜索（`Plasma`）的实机浅色效果：

![实时热切换至 Daylight Paper 浅色主题 + 拖拽装备 + 搜索过滤](Images/UiTutorial/03-light-theme-drag-filter.png)

---

## 第 3 章：声明式界面树与布局系统（`.sui` v2）

### 3.1 `.sui` v2 文档顶层结构

每个 `.sui` 文件是一个自描述的 JSON 文档，顶层声明参考分辨率、主题、样式表、ViewModel 契约、控制器、预览样本、动画和根节点树：

```json
{
  "$schema": "https://sharpengine.dev/schemas/ui-document-v2.json",
  "schemaVersion": 2,
  "name": "Aether Command UI Showcase",
  "referenceSize": { "width": 1280, "height": 720 },
  "theme": "project://ui/showcase-dark-theme",
  "styles": [ "project://ui/showcase-styles" ],
  "viewModelContract": "showcase.dashboard@1",
  "controller": "showcase.dashboard-ctrl",
  "designSamples": { "...": {} },
  "animations": [ ],
  "root": { "...": {} }
}
```

### 3.2 封闭 5 类核心布局容器

为了避免布局语义膨胀和不可控的嵌套重排，`.sui` v2 推荐围绕 5 类语义清晰的核心容器搭建界面骨架（同时运行时也提供 `WrapStack`、`UniformGrid`、`SplitPanel` 等辅助布局容器）：

| 容器类型 | 布局语义 | 常用属性 | 在 `ShowcaseDashboard.sui` 中的应用 |
| --- | --- | --- | --- |
| `Overlay` | 子项重叠堆叠，按声明顺序与 `zOrder` 绘制 | 无特殊间距属性，靠子项对齐定位 | 根画布 `showcase-root`、模态弹窗根节点 `modal-overlay` |
| `VerticalStack` | 沿垂直方向线性顺序排列子项 | `gap`、`padding` | 整页主壳 `dashboard-shell`、左/中/右三列内部面板 |
| `HorizontalStack` | 沿水平方向线性顺序排列子项 | `gap`、`padding` | 顶栏 `header-row`、KPI 卡片条 `kpi-strip`、主工作区三栏 `main-workspace` |
| `Canvas` | 自由锚点绝对定位（适合小地图、血条、HUD 浮标） | 子项通过 `anchorX` / `anchorY` / `offsetX` / `offsetY` 定位 | 自由布局 HUD 或画布编辑器拖放区域 |
| `ScrollView` | 超出可视区域时自动裁剪并提供滚动条 | `padding`、`clipContent` | 长表单或可滚动属性面板 |

`ShowcaseDashboard.sui` 的整页骨架一目了然：

```mermaid
flowchart TD
    Root["Overlay: showcase-root"] --> Shell["VerticalStack: dashboard-shell (gap=10, padding=14)"]
    Shell --> Header["Panel: top-header (Height: Fixed 58)"]
    Shell --> Kpi["HorizontalStack: kpi-strip (Height: Fixed 78)"]
    Shell --> Work["HorizontalStack: main-workspace (Height: Fill 1)"]
    Shell --> Status["Panel: status-banner (Height: Fixed 34)"]
    Work --> Left["Panel: left-telemetry-col (Width: Fixed 324)"]
    Work --> Center["Panel: center-inventory-col (Width: Fill 1)"]
    Work --> Right["Panel: right-loadout-col (Width: Fixed 334)"]
```

### 3.3 `UiLayoutSlot` 四种尺寸模式与对齐规则

每个节点通过 `slot` 字段向父容器声明自身的尺寸策略（对应 C# 中的 `UiLayoutSlot`）：

| `widthMode` / `heightMode` | 含义 | `width` / `height` 数值含义 | 典型场景 |
| --- | --- | --- | --- |
| `Auto` | 由控件自身 `MeasureCore` 计算期望内容尺寸 | 忽略 | 文本标签、徽标胶囊、自适应高度弹窗 |
| `Fixed` | 固定逻辑像素尺寸 | 像素值（如 `324`） | 侧边栏列宽、顶部标题栏高度、固定尺寸按钮 |
| `Fill` | 按权重平分父容器剩余空间（类似 Flex `flex-grow`） | 权重值（如 `1`、`2`） | 中间自适应装备列表列、三等分 KPI 卡片 |
| `Percent` | 占父容器可用尺寸的百分比 | `0.0 ~ 1.0` 比例值 | 半宽分栏、弹窗最大宽度约束 |

常用附加槽位属性：
- `horizontalAlignment` / `verticalAlignment`：`Start` / `Center` / `End` / `Stretch`
- `margin`：外边距（支持标量或 `[Left, Top, Right, Bottom]`）
- `clipContent`：`true` 时启用硬件 Scissor 裁剪，防止子项绘制溢出
- `zOrder`：在同级节点中调整绘制与命中测试层级
- `anchorX` / `anchorY` / `offsetX` / `offsetY`：供 `Canvas` 容器精确定位

> **弹簧占位技巧**：在顶栏 `header-row` 中，左侧放置标题和徽标，右侧放置 3 个操作按钮，中间插入一个 `widthMode: "Fill"` 且 `backgroundColor: "transparent"` 的 `header-spacer` 面板，即可稳定实现左右两端对齐。

### 3.4 `ReferenceSize` 分辨率无关 DPI 等比缩放

`.sui` 顶层的 `"referenceSize": { "width": 1280, "height": 720 }` 决定了逻辑坐标系。当游戏运行在任意窗口分辨率时，`UiHost` 自动计算统一缩放系数：

$$\text{EffectiveScale} = \min\left(\frac{\text{ViewportWidth}}{\text{RefWidth}},\; \frac{\text{ViewportHeight}}{\text{RefHeight}}\right)$$

- 在 `1280x720` 下：`EffectiveScale = 1.000`
- 在 `800x600` 下：`EffectiveScale = min(800/1280, 600/720) = 0.625`
- 在 `1920x1080` 下：`EffectiveScale = min(1920/1280, 1080/720) = 1.500`

引擎会同步缩放**物理绘制顶点、FreeType 字形光栅化字号（不会把低分位图拉糊）、硬件裁剪矩形以及鼠标输入坐标反向映射**，且三列布局在所有分辨率下都保持清晰无重叠：

![800x600 视口下的 DPI 等比缩放效果（EffectiveScale = 0.625）](Images/UiTutorial/05-dpi-800x600.png)

![1920x1080 高分视口下的 DPI 等比缩放效果（EffectiveScale = 1.500，矢量与字形清晰锐利）](Images/UiTutorial/06-dpi-1920x1080.png)

---

## 第 4 章：内置控件全家桶实战

`Examples/UiShowcase` 覆盖了 SharpEngine 几乎全部内置交互控件。下面先给出速查表，再拆解三个最具代表性的高阶控件：**500 项虚拟化 `ListView`**、**层级 `TreeView`** 与 **`UiPopupMenu` 弹出菜单**。

### 4.1 内置控件属性与事件速查表

| `.sui` 类型 | C# 类名 | 核心 `props` 属性 | 常用可绑定属性 | 核心 C# 事件 |
| --- | --- | --- | --- | --- |
| `Panel` | `PanelWidget` | `padding` | `visible` / `enabled` | 指针与 Behavior 钩子 |
| `Text` | `TextWidget` | `text` | `text`（OneWay） | 无 |
| `Image` | `ImageWidget` | `imageAsset` / `tint` / `preserveAspect` | `imageAsset` | 无 |
| `Button` | `ButtonWidget` | `text` / `tooltip` | `text` / `command` | `Clicked`、`DoubleClicked` |
| `TextInput` | `TextInputWidget` | `text` / `placeholder` | `text`（TwoWay） | `TextChanged`、`TextCommitted`、`Submitted`、`EditCancelled` |
| `NumberInput` | `NumberInputWidget` | `value` / `min` / `max` / `step` | `value`（TwoWay） | `NumberChanged`、`NumberCommitted` |
| `CheckBox` | `CheckBoxWidget` | `text` / `checked` | `checked`（TwoWay） | `CheckedChanged` |
| `Select` | `SelectWidget` | `text` / `placeholder` / `options` | `value`（TwoWay） | `SelectionChanged` |
| `Slider` | `SliderWidget` | `min` / `max` / `step` / `value` / `showValueText` | `value`（TwoWay） | `ValueChanged`、`ValueCommitted` |
| `ProgressBar` | `ProgressBarWidget` | `min` / `max` / `value` / `showPercentage` | `value`（OneWay） | 无 |
| `ColorPicker` | `ColorPickerWidget` | `text` / `allowAlpha` | `color` | `ColorChanged`、`ColorCommitted` |
| `TreeView` | `TreeViewWidget` | 行数据通过 `SetRows(...)` 驱动 | — | `RowSelected`、`RowToggled` |
| `ListView` | `ListViewWidget` | `itemHeight` / `gap` / `padding` / `itemsPath` | `itemsPath`（集合绑定） | `SelectionChanged`、`ItemInvoked`、`ItemDoubleClicked` |
| `PopupMenu` | `UiPopupMenuWidget` | 通过 `Host.ShowContextMenu(...)` 动态弹出 | — | 每项 `UiPopupMenuItem.OnInvoke` |

### 4.2 500 项虚拟化 `ListView` + 搜索 + 分类筛选

在 `ShowcaseDashboard.sui` 中，仅需几行 JSON 即可将 `ListView` 绑定到 ViewModel 的 `filteredInventory` 集合，并声明单行固定高度 `itemHeight` 以开启视口虚拟化：

```json
{
  "id": "inventory-list-view",
  "type": "ListView",
  "name": "ArsenalListView",
  "styleId": "showcase-listview",
  "slot": { "widthMode": "Fill", "width": 1, "heightMode": "Fill", "height": 1 },
  "props": {
    "itemHeight": 36,
    "gap": 4,
    "padding": 6,
    "itemsPath": "filteredInventory"
  }
}
```

随后在 `ShowcaseDashboardController.OnMount()` 中为 `InventoryList` 指定自定义行工厂 `ItemFactory`：

```csharp
if (InventoryList is not null)
{
    InventoryList.ItemFactory = BuildInventoryRowWidget;
    InventoryList.SelectionChanged += OnInventorySelectionChanged;
    InventoryList.RefreshItems();
}
```

`BuildInventoryRowWidget` 为**仅处于当前可见视口内的条目**构建带稀有度色条、名称、类别、战力和拖拽行为的复合行控件。即使数据集中有 **500 条**装备，运行时实际物化的子控件行仅约 **12 行**（实测见第 12 章性能数据），滚动与过滤依然保持丝滑。

### 4.3 层级 `TreeView`（神经技能树）

`TreeViewWidget` 采用扁平化的 `UiTreeRow` 投影协议，使控制器可以自由决定折叠状态、缩进层级和详情文案：

```csharp
private void AppendSkillRows(List<SkillTreeNode> Nodes, int Depth, List<UiTreeRow> Output)
{
    for (var Index = 0; Index < Nodes.Count; Index++)
    {
        var Node = Nodes[Index];
        var HasChildren = Node.Children.Count > 0;
        Output.Add(new UiTreeRow(
            Key: Node.Key,
            Name: Node.Name,
            Detail: Node.BonusText,
            Icon: string.Empty,
            Depth: Depth,
            Selected: string.Equals(Node.Key, SelectedSkillKey, StringComparison.Ordinal),
            HasChildren: HasChildren,
            Expanded: Node.Expanded,
            SelectAction: "skill.select:" + Node.Key,
            ToggleAction: "skill.toggle:" + Node.Key,
            ElementId: "skill-" + Node.Key,
            ToggleId: "skill-toggle-" + Node.Key));
        if (HasChildren && Node.Expanded)
        {
            AppendSkillRows(Node.Children, Depth + 1, Output);
        }
    }
}
```

订阅 `SkillTreeView.RowToggled` 翻转 `Node.Expanded` 后调用 `SkillTreeView.SetRows(Rows)`，即可完成展开/折叠；订阅 `RowSelected` 更新 ViewModel 的 `SelectedSkillText`。

### 4.4 `UiPopupMenu` 右键菜单与下拉按钮菜单

SharpEngine 原生支持两种菜单触发入口，并自动处理快捷键展示、分隔线、禁用项、方向键导航与 `Escape` 关闭：

1. **右键上下文菜单**：给任意容器设置 `Root.ContextMenuRequested = BuildContextMenuItems;`。
2. **按钮下拉菜单**：在按钮 `Clicked` 回调中调用 `Host.ShowContextMenu(x, y, items)`：

```csharp
private IReadOnlyList<UiPopupMenuItem>? BuildContextMenuItems(float X, float Y)
{
    var Vm = GetViewModel<ShowcaseDashboardViewModel>();
    return
    [
        new UiPopupMenuItem("Equip Recommended Loadout", () => { ContextMenuActionCount++; Vm?.EquipRecommended(); }, Shortcut: "Ctrl+E"),
        new UiPopupMenuItem("Reset Equipment Slots", () => { ContextMenuActionCount++; Vm?.ResetEquipment(); }, Shortcut: "Ctrl+R"),
        new UiPopupMenuItem(string.Empty, IsSeparator: true),
        new UiPopupMenuItem("Toggle Dark / Light Theme", () => { ContextMenuActionCount++; ToggleLiveTheme(); }, Shortcut: "Ctrl+T"),
        new UiPopupMenuItem("Open Deploy Modal...", () => { ContextMenuActionCount++; Vm?.OpenDeployModal(); }, Shortcut: "Ctrl+D"),
        new UiPopupMenuItem(string.Empty, IsSeparator: true),
        new UiPopupMenuItem("Kernel Diagnostics (Locked)", Enabled: false),
    ];
}
```

---

## 第 5 章：组件化复用——`WidgetUse`、`parameterOverrides` 与 `Slot` 插槽

主控制台顶部的三张 KPI 指标卡（**COMBAT POWER**、**SHIELD INTEGRITY**、**ARSENAL INDEX**）样式结构一致，但标题、主数值、趋势标签、左侧色条颜色**以及右上角附加控件**（文本胶囊 vs 迷你进度条）各不相同。

这正是 SharpEngine 组件复用三件套——**子 `.sui` 定义 + `parameterOverrides` + 具名 `Slot` 插槽**的典型场景。

### 5.1 定义可复用子组件 `StatCard.sui`

在 `Content/UI/StatCard.sui` 中声明 4 个可配置参数 `parameters`，并在右上角预留一个 `type: "Slot"`、`"slotName": "extra"` 的具名插槽：

```json
{
  "$schema": "https://sharpengine.dev/schemas/ui-document-v2.json",
  "schemaVersion": 2,
  "name": "Reusable Stat Card Component",
  "referenceSize": { "width": 360, "height": 80 },
  "styles": [ "project://ui/showcase-styles" ],
  "controller": "showcase.stat-card-ctrl",
  "parameters": [
    { "name": "label",     "type": "string", "defaultValue": "METRIC" },
    { "name": "metric",    "type": "string", "defaultValue": "0" },
    { "name": "delta",     "type": "string", "defaultValue": "STABLE" },
    { "name": "accentHex", "type": "string", "defaultValue": "#22D3EEFF" }
  ],
  "root": {
    "id": "stat-card-root",
    "type": "Panel",
    "styleId": "showcase-stat-card",
    "children": [
      {
        "id": "stat-card-row",
        "type": "HorizontalStack",
        "props": { "gap": 10 },
        "children": [
          { "id": "stat-accent-bar", "type": "Panel", "slot": { "widthMode": "Fixed", "width": 4, "heightMode": "Fill", "height": 1 } },
          {
            "id": "stat-body-stack",
            "type": "VerticalStack",
            "children": [
              {
                "id": "stat-top-row",
                "type": "HorizontalStack",
                "children": [
                  { "id": "stat-label", "type": "Text", "bindings": { "text": { "path": "label", "mode": "OneWay" } } },
                  {
                    "id": "card-extra-slot",
                    "type": "Slot",
                    "name": "ExtraSlot",
                    "slot": { "widthMode": "Auto", "heightMode": "Fill", "height": 1, "verticalAlignment": "Center" },
                    "props": { "slotName": "extra" }
                  }
                ]
              },
              {
                "id": "stat-bottom-row",
                "type": "HorizontalStack",
                "children": [
                  { "id": "stat-metric", "type": "Text", "bindings": { "text": { "path": "metric", "mode": "OneWay" } } },
                  { "id": "stat-delta",  "type": "Text", "bindings": { "text": { "path": "delta",  "mode": "OneWay" } } }
                ]
              }
            ]
          }
        ]
      }
    ]
  }
}
```

### 5.2 编写子组件控制器 `StatCardController`

`StatCardController` 使用 `[UiProperty(Name = "...")]` 承接父级传入的参数覆写和运行时动态更新，并将 `accentHex` 实时同步到左侧竖条的 `LocalStyle.BackgroundColor`：

```csharp
[UiController("showcase.stat-card-ctrl", "Stat Card Controller")]
public sealed partial class StatCardController : UiControllerBase
{
    [UiBindWidget("stat-label")]      private TextWidget? LabelWidget;
    [UiBindWidget("stat-metric")]     private TextWidget? MetricWidget;
    [UiBindWidget("stat-delta")]      private TextWidget? DeltaWidget;
    [UiBindWidget("stat-accent-bar")] private PanelWidget? AccentBarWidget;

    [UiProperty(Name = "label")]     public string Label { get => LabelValue; set { if (SetProperty(ref LabelValue, value ?? string.Empty)) SyncVisuals(); } }
    [UiProperty(Name = "metric")]    public string Metric { get => MetricValue; set { if (SetProperty(ref MetricValue, value ?? string.Empty)) SyncVisuals(); } }
    [UiProperty(Name = "delta")]     public string Delta { get => DeltaValue; set { if (SetProperty(ref DeltaValue, value ?? string.Empty)) SyncVisuals(); } }
    [UiProperty(Name = "accentHex")] public string AccentHex { get => AccentHexValue; set { if (SetProperty(ref AccentHexValue, string.IsNullOrWhiteSpace(value) ? "#22D3EEFF" : value)) SyncVisuals(); } }

    protected override void OnMount()
    {
        SyncVisuals();
    }
}
```

### 5.3 在父界面用 `WidgetUse` 实例化并注入 `Slot`

在 `ShowcaseDashboard.sui` 中复用 `project://ui/stat-card` 三次。注意：**向 `extra` 插槽注入不同控件，只需把子节点的 `props.slotName` 设为 `"extra"`**！

```json
{
  "id": "stat-card-shield",
  "type": "WidgetUse",
  "name": "ShieldIntegrityStatCard",
  "slot": { "widthMode": "Fill", "width": 1, "heightMode": "Fill", "height": 1 },
  "props": {
    "componentAsset": "project://ui/stat-card",
    "parameterOverrides": {
      "label": "SHIELD INTEGRITY",
      "metric": "94.5%",
      "delta": "NOMINAL",
      "accentHex": "#10B981FF"
    }
  },
  "children": [
    {
      "id": "stat-shield-slot-bar",
      "type": "ProgressBar",
      "name": "ShieldSlotBar",
      "styleId": "showcase-progress",
      "slot": { "widthMode": "Fixed", "width": 72, "heightMode": "Fixed", "height": 10, "verticalAlignment": "Center" },
      "props": { "slotName": "extra", "min": 0, "max": 100, "value": 94.5, "showPercentage": false }
    }
  ]
}
```

- 第一张卡 `stat-card-power` 注入了 `Text` 徽标（`TIER IV`）
- 第二张卡 `stat-card-shield` 注入了 `ProgressBar` 进度条（`94.5%`）
- 第三张卡 `stat-card-sync` 注入了琥珀色 `Text` 徽标（`LIVE`）

---

## 第 6 章：编译期零反射 MVVM——`[UiViewModel]` 双向绑定与 `[UiCommand]`

### 6.1 编写 ViewModel（`ShowcaseViewModels.cs`）

使用 `[UiViewModel("showcase.dashboard", 1)]` 标注一个继承自 `UiViewModelBase` 的 `public sealed partial class`：

```csharp
[UiViewModel("showcase.dashboard", 1)]
public sealed partial class ShowcaseDashboardViewModel : UiViewModelBase
{
    private double ReactorOutputValue = 74.0;
    private double OverclockCapValue = 100.0;
    private string SearchQueryValue = string.Empty;

    public event Action? ThemeToggleRequested;
    public event Action? OpenDeployModalRequested;

    public double ReactorOutput
    {
        get { return ReactorOutputValue; }
        set
        {
            var Clamped = Math.Clamp(value, 0.0, OverclockCapValue);
            if (SetField(ref ReactorOutputValue, Clamped))
            {
                RecalculateCombatMetrics();
            }
        }
    }

    public string SearchQuery
    {
        get { return SearchQueryValue; }
        set
        {
            var Next = value ?? string.Empty;
            if (SetField(ref SearchQueryValue, Next))
            {
                RebuildFilteredInventory();
            }
        }
    }

    [UiCommand("toggleTheme")]
    public void ToggleTheme()
    {
        ThemeToggleRequested?.Invoke();
    }

    [UiCommand("openDeployModal")]
    public void OpenDeployModal()
    {
        OpenDeployModalRequested?.Invoke();
    }
}
```

关键约定：
- **必须标记 `partial`**，且为非泛型顶层 `public` 类，否则 Roslyn 分析器会直接报编译错误 `SEUIVM001`。
- 属性变更通过 `SetField(ref BackingField, value)` 自动比较去重并触发 `PropertyChanged`。
- JSON 绑定路径使用 **camelCase**（例如 C# 的 `ReactorOutput` 对应 `.sui` 中的 `"path": "reactorOutput"`），集合属性 `FilteredInventory` 对应 `"itemsPath": "filteredInventory"`。
- 按钮/交互命令通过 `[UiCommand("toggleTheme")]` 声明，支持无参或单参数命令。

### 6.2 `.sui` 中的 `bindings` 与 `command` 写法

- **单向绑定（`OneWay`）**：ViewModel -> UI，适合文本、进度条、自定义仪表盘只读显示：

```json
"bindings": {
  "value": { "path": "reactorOutput", "mode": "OneWay" },
  "maxValue": { "path": "overclockCap", "mode": "OneWay" }
}
```

- **双向绑定（`TwoWay`）**：UI <-> ViewModel，适合 `Slider`、`TextInput`、`NumberInput`、`CheckBox`、`Select`：

```json
"bindings": {
  "value": { "path": "reactorOutput", "mode": "TwoWay" }
}
```

- **命令绑定（`command`）**：点击按钮直接调用 ViewModel 的 `[UiCommand]` 方法：

```json
"command": {
  "name": "toggleTheme"
}
```

### 6.3 编译期零反射原理（`UiViewModelGenerator`）

构建项目时，`SharpEngine.ComponentGenerator` 中的 `UiViewModelGenerator`（`IIncrementalGenerator`）会扫描所有 `[UiViewModel]` 类型，在编译期自动生成对应的 `partial` 实现代码：

1. 自动实现 `IUiGeneratedViewModel` 接口（包含强类型 `switch` 分发的 `TryGetProperty`、`TrySetProperty` 与 `TryInvokeCommand`）。
2. 自动生成 `[ModuleInitializer]`，在程序集加载时将 ViewModel 的 JSON Schema 契约与默认工厂写入 `UiViewModelRegistry`。
3. 运行时 `UiBindingSession` 优先走 `IUiGeneratedViewModel` 分支，**完全绕开 `PropertyInfo.GetValue` / `MethodInfo.Invoke` 反射调用**，实现零反射、低 GC 分配的实时数据同步。

---

## 第 7 章：控制器耦合——`[UiController]` 与 `[UiBindWidget]`

当一个界面需要操作复杂控件 API（例如为 `ListView` 指定 `ItemFactory`、给 `TreeView` 灌入折叠行、逐帧推送波形采样、播放具名动画或控制子组件控制器）时，单纯靠声明式绑定并不足够。SharpEngine 提供了类似 Unreal UMG `BindWidget` 的 **`[UiController]` 强类型控制器机制**。

### 7.1 四种控制器成员特性

在 `ShowcaseDashboardController`（位于 `ShowcaseControllers.cs`）中可以看到控制器的全部核心特性：

```csharp
[UiController("showcase.dashboard-ctrl", "Showcase Dashboard Controller")]
public sealed partial class ShowcaseDashboardController : UiControllerBase
{
    // 1. 绑定当前 .sui 内的任意内置或自定义控件（强类型校验）
    [UiBindWidget("gauge-reactor")]
    public RadialGaugeWidget? ReactorGauge { get; set; }

    [UiBindWidget("inventory-list-view")]
    public ListViewWidget? InventoryList { get; set; }

    // 2. 绑定直接子 WidgetUse 的控制器（严格尊重组件边界，不能跨文件穿透子组件私有节点）
    [UiBindController("stat-card-power")]
    public StatCardController? PowerStatCard { get; set; }

    [UiBindController("stat-card-shield")]
    public StatCardController? ShieldStatCard { get; set; }

    // 3. 绑定当前 .sui 声明的具名动画句柄
    [UiBindAnimation("dashboard-entrance")]
    public UiAnimationHandle? EntranceAnimation { get; set; }

    [UiBindAnimation("status-pulse")]
    public UiAnimationHandle? StatusPulseAnimation { get; set; }
}
```

- 标注 `partial` 后，`UiControllerBehaviorGenerator` 会在编译期自动实现 `IUiGeneratedController`（零反射槽位赋值与快速工厂），并在字段类型与目标节点类型不兼容时直接报错（`SEUICTRL001` / `SEUICTRL002` / `SEUICTRL003`）。
- 若槽位允许在某些变体中省略，可写 `[UiBindWidget("optional-id", Optional = true)]`。

### 7.2 控制器生命周期：`OnMount` / `OnTick` / `OnUnmount`

| 生命周期钩子 | 触发时机 | 典型职责 |
| --- | --- | --- |
| `OnMount()` | 控件树构建完成、所有 `[UiBindWidget]` / `[UiBindController]` / `[UiBindAnimation]` 槽位注入完毕之后调用一次 | 订阅 ViewModel 事件与控件事件、设置 `ListView.ItemFactory`、初始化 `TreeView` 行、连线装备槽 `EquipmentSlotDropBehavior` |
| `OnTick(float DeltaSeconds)` | 每帧由 `UiScreenInstance.Tick` 驱动（在 Game 运行时与 UI 编辑器 `Preview` 模式下均活跃） | 推进实时遥测波形采样 `TelemetrySparkline.PushSample(...)`、局部计时器 |
| `OnUnmount()` | 屏幕被替换、Pop 或销毁时调用一次 | **对称解绑**所有事件订阅（ViewModel、控件事件、拖拽回调），避免内存泄漏 |

### 7.3 `[UiViewModel]` vs `[UiController]` 职责划分原则

| 维度 | `[UiViewModel]` | `[UiController]` |
| --- | --- | --- |
| 关注点 | 纯业务状态、筛选计算、命令入口 | 界面交互编排、控件 API 驱动、动效触发、子组件协调 |
| 依赖方向 | **不引用任何 `UiWidget` 或 `UiHost`** | 可持有 `[UiBindWidget]`、`[UiBindController]` 与 `GetViewModel<T>()` |
| 可测试性 | 可脱离 UI 树直接单元测试业务逻辑 | 随 `.sui` 实例化后在 `UiHost` 中验证完整交互闭环 |
| 典型例子 | `ShowcaseDashboardViewModel` 计算 `CombatRating` 与 500 条装备筛选 | `ShowcaseDashboardController` 响应 `ThemeToggleRequested` 执行主题热切换并触发 `StatusPulseAnimation.Play()` |

---

## 第 8 章：可扩展行为组件——`[UiBehavior]` 与 `UiDragDrop` 拖拽系统

如果某个交互效果需要复用到**不同界面的不同控件上**（比如给任何按钮加悬停弹跳+呼吸边框，或给任何面板赋予可拖拽/可放置能力），不要把它硬编码进每个控制器，而应该封装为 Unity 组件风格的 **`[UiBehavior]`**！

### 8.1 微交互组件实战：`InteractiveAccentBehavior`

`InteractiveAccentBehavior`（位于 `InteractiveAccentBehavior.cs`）只作用于自己的 `Owner` 控件，通过 `OnHoverChanged`、`OnPointerDown`、`OnPointerUp` 和 `OnTick` 实现丝滑的缩放弹性与呼吸发光边框：

```csharp
[UiBehavior("showcase.interactive-accent", "Interactive Accent", "Interaction")]
public sealed partial class InteractiveAccentBehavior : UiBehaviorBase
{
    [UiProperty(Name = "hoverScale")]  public float HoverScale { get; set; } = 1.025f;
    [UiProperty(Name = "pressScale")]  public float PressScale { get; set; } = 0.975f;
    [UiProperty(Name = "pulseSpeed")]  public float PulseSpeed { get; set; } = 3.2f;
    [UiProperty(Name = "accentHex")]   public string AccentHex { get; set; } = "#22D3EEFF";
    [UiProperty(Name = "enablePulse")] public bool EnablePulse { get; set; } = true;

    protected override void OnHoverChanged(bool IsHovered)
    {
        IsHoverActiveValue = IsHovered;
        if (!IsHovered && Owner is not null)
        {
            Owner.AnimatedBorderColor = null;
        }
        Owner?.InvalidatePaint();
    }

    protected override void OnDetach()
    {
        if (Owner is not null)
        {
            Owner.RenderScale = 1.0f;
            Owner.AnimatedBorderColor = null;
        }
    }

    protected override void OnTick(float DeltaSeconds, ref bool KeepAnimating)
    {
        var TargetOwner = Owner;
        if (TargetOwner is null)
        {
            return;
        }
        var TargetScale = IsPressActiveValue ? PressScale : IsHoverActiveValue ? HoverScale : 1.0f;
        var Blend = Math.Clamp(DeltaSeconds * 16.0f, 0.0f, 1.0f);
        if (MathF.Abs(CurrentScale - TargetScale) > 0.0005f)
        {
            CurrentScale += (TargetScale - CurrentScale) * Blend;
            TargetOwner.RenderScale = CurrentScale;
            TargetOwner.InvalidatePaint();
            KeepAnimating = true; // 告知 UiHost 下一帧继续驱动动画
        }
        if (IsHoverActiveValue && EnablePulse)
        {
            PulsePhase += DeltaSeconds * MathF.Max(0.5f, PulseSpeed);
            var Pulse = 0.55f + 0.45f * MathF.Sin(PulsePhase);
            var BaseAccent = UiColor.Parse(AccentHex, new UiColor(34, 211, 238, 255));
            TargetOwner.AnimatedBorderColor = UiColorUtilities.Lerp(BaseAccent.MultiplyAlpha(0.55f), UiColor.White, Pulse * 0.35f);
            TargetOwner.InvalidatePaint();
            KeepAnimating = true;
        }
    }
}
```

在 `.sui` 中挂载行为只需在任意节点的 `"behaviors"` 数组中添加一项：

```json
"behaviors": [
  {
    "type": "showcase.interactive-accent",
    "props": {
      "hoverScale": "1.04",
      "pressScale": "0.96",
      "accentHex": "#10B981FF"
    }
  }
]
```

> **`KeepAnimating` 节能机制**：只有当动效仍在插值或脉冲激活时才把 `KeepAnimating = true`；静止状态下 `UiHost` 不会做无意义重绘。另外，记得在 `OnDetach()` 中恢复 `Owner` 的 `RenderScale` 与 `AnimatedBorderColor`。

### 8.2 `UiDragDrop` 真实拖拽系统实战

SharpEngine 的 `UiBehaviorBase` 原生内置了拖拽源与放置目标钩子，由 `UiHost` 统一管理拖拽阈值判定、幽灵提示标签绘制、悬停目标命中与释放派发：

```mermaid
sequenceDiagram
    participant User as 玩家指针
    participant Source as InventoryItemDragBehavior (拖拽源)
    participant Host as UiHost 拖拽调度器
    participant Target as EquipmentSlotDropBehavior (放置目标)

    User->>Source: 按下并拖动超过阈值
    Source->>Host: TryBeginDrag 返回 UiDragPayload(Kind, Data, Label, AccentColor)
    User->>Host: 指针移入装备槽
    Host->>Target: CanAcceptDrop(Payload) 校验 SlotKind
    alt 类型匹配（Weapon 放入 Weapon 槽）
        Host->>Target: OnDragHoverChanged(Payload, true) 绿色边框高亮
        User->>Host: 松开左键
        Host->>Target: OnDrop(Payload, X, Y) 触发 ItemEquipped 事件
        Host->>Source: OnDragCompleted(Payload, accepted=true)
    else 类型不匹配（Weapon 放入 Armor 槽）
        Host->>Target: 拒绝放置，不触发 OnDrop
        Host->>Source: OnDragCompleted(Payload, accepted=false)
    end
```

在 `DragDropBehaviors.cs` 中，拖拽源与放置目标解耦为两个极简行为：

```csharp
// 拖拽源：可声明在 Quick-Drag 芯片的 .sui 中，也可动态 AddBehavior 到 500 项 ListView 行上
[UiBehavior("showcase.inventory-drag", "Inventory Item Drag", "DragDrop")]
public sealed partial class InventoryItemDragBehavior : UiBehaviorBase
{
    public const string PayloadKind = "showcase.inventory-item";

    [UiProperty(Name = "slotKind")] public string SlotKind { get; set; } = "Weapon";
    [UiIgnore] public InventoryItemEntry? BoundItem { get; set; }

    protected override UiDragPayload? TryBeginDrag(float X, float Y)
    {
        var Entry = BoundItem ?? new InventoryItemEntry(ItemId, ItemName, SlotKind, "Epic", Power, SlotKind, RarityHex, $"{ItemName} (+{Power} PWR)");
        var Accent = UiColor.Parse(Entry.RarityColorHex, new UiColor(34, 211, 238, 255));
        return new UiDragPayload(PayloadKind, Entry, $"{Entry.Name} [{Entry.SlotKind}]", Owner, Accent);
    }
}

// 放置目标：挂在 WEAPON / ARMOR / CORE 三个装备槽面板上
[UiBehavior("showcase.equipment-drop", "Equipment Slot Drop", "DragDrop")]
public sealed partial class EquipmentSlotDropBehavior : UiBehaviorBase
{
    [UiProperty(Name = "slotKind")] public string SlotKind { get; set; } = "Weapon";
    public event Action<string, InventoryItemEntry>? ItemEquipped;

    protected override bool CanAcceptDrop(UiDragPayload Payload)
    {
        if (!string.Equals(Payload.Kind, InventoryItemDragBehavior.PayloadKind, StringComparison.Ordinal))
        {
            return false;
        }
        var Entry = Payload.Data as InventoryItemEntry;
        return Entry is not null &&
            (string.Equals(Entry.SlotKind, SlotKind, StringComparison.OrdinalIgnoreCase) ||
             string.Equals(SlotKind, "Any", StringComparison.OrdinalIgnoreCase));
    }

    protected override bool OnDrop(UiDragPayload Payload, float X, float Y)
    {
        if (!CanAcceptDrop(Payload) || Payload.Data is not InventoryItemEntry Entry)
        {
            return false;
        }
        DropAcceptedCount++;
        ItemEquipped?.Invoke(SlotKind, Entry);
        return true;
    }
}
```

> **提示**：使用 `[UiIgnore]` 标记仅由代码赋值的运行时对象属性（如 `BoundItem`），可防止它被暴露到 UI 编辑器 Inspector 面板。

---

## 第 9 章：自定义矢量自绘控件——`[UiWidget]` 与 `UiCanvasDrawList`

当内置控件无法满足特殊视觉呈现（如仪表盘、雷达图、波形示波器、技能冷却扇区、节点连线图）时，**无需修改一行引擎源码**，直接在项目 Runtime Module 中继承 `UiWidget` 并标注 `[UiWidget]` 即可。

### 9.1 `UiCanvasDrawList` 常用 2D 图元速查表

在 `Paint(UiCanvasDrawList DrawList)` 中可以直接提交以下合批图元（所有几何均以逻辑坐标系提交，由 `UiHost` 自动应用 DPI 缩放、Transform 与 Opacity 栈）：

| 方法签名 | 用途 |
| --- | --- |
| `AddRectFilled(UiRect, UiColor)` | 实心矩形 |
| `AddRoundedRectFilled(UiRect, UiColor, UiCornerRadius)` | 圆角实心矩形（也可画圆点：`Radius = Width / 2`） |
| `AddLinearGradientFilled(UiRect, UiColor Start, UiColor End, float AngleDeg, UiCornerRadius)` | 任意角度线性渐变圆角矩形 |
| `AddRoundedRectBorder(UiRect, UiBorderSpec, UiCornerRadius)` | 实线或虚线圆角边框 |
| `AddShadow(UiRect, UiCornerRadius, UiShadowSpec)` | 多层柔和外投影 |
| `AddLine(Vector2 Start, Vector2 End, UiColor, float Thickness)` | 抗锯齿宽度线段 |
| `AddPolyline(ReadOnlySpan<Vector2> Points, UiColor, float Thickness, bool Closed)` | 连续折线（支持 `stackalloc` 零堆分配） |
| `AddBezierCubic(Vector2 P0, Vector2 P1, Vector2 P2, Vector2 P3, UiColor, float Thickness, int Segments)` | 三次贝塞尔曲线 |
| `AddCircleFilled(Vector2 Center, float Radius, UiColor, int Segments = 0)` | **原生实心圆**（`Segments <= 0` 时按半径与 DPI 自动细分，与文本统一合批） |
| `AddArcStroke(Vector2 Center, float Radius, float StartDeg, float SweepDeg, float Thickness, UiColor, int Segments = 0, bool RoundCaps = false)` | **原生环形弧线**（连续圆环带三角条，支持 `RoundCaps` 圆形端点与正/负角度扫描） |
| `AddSectorFilled(Vector2 Center, float Radius, float StartDeg, float SweepDeg, UiColor, int Segments = 0)` | **原生实心扇形 / 饼图 / 技能冷却遮罩**（支持负角度与满圆退化处理） |
| `AddConvexPolyFilled(ReadOnlySpan<Vector2> Points, UiColor)` | **原生实心凸多边形**（自动跳过零面积退化三角形，适合雷达图与自定义箭头） |
| `AddImage(UiRect, int TextureId, UiColor Tint, UiRect? UvRect)` | 纹理图片绘制 |
| `AddNineSlice(UiRect, int TextureId, int W, int H, UiThickness Margins, UiColor Tint)` | 九宫格拉伸纹理 |
| `AddText(UiRect, string, UiFontRole, float FontSize, UiColor, UiTextAlignment, UiVerticalAlignment, UiTextOverflow)` | FreeType 字形排版与渲染（与所有无纹理纯色矢量图元共享同一字体图集批次！） |
| `PushClip` / `PopClip`、`PushTransform` / `PopTransform`、`PushOpacity` / `PopOpacity` | 裁剪区、变换与透明度栈 |

### 9.2 实战 1：`RadialGaugeWidget`（原生弧线环形仪表盘）

`RadialGaugeWidget.cs` 展示了直接调用 **`AddArcStroke`** 与 **`AddCircleFilled`** 的极简高性能矢量自绘写法（无需手写 `stackalloc` 折线采样循环）：

1. **类声明与默认测量**：标注 `[UiWidget("showcase.radial-gauge", "Radial Gauge", "Telemetry")]`，引擎会自动按分类 `Telemetry` 将它收入 UI 编辑器的 Palette 面板。
2. **声明 `[UiProperty]`**：公开 `value`、`maxValue`、`label`、`unit`、`accentColor`、`ringThickness`，每次 setter 变更时调用 `InvalidatePaint()`。
3. **重写 `MeasureCore` 与 `Paint`**：用 `AddArcStroke(..., RoundCaps: true)` 一行绘制 270 度圆角底轨，叠加 24 条径向刻度线，再叠画半透明光晕弧 + 实心高亮弧 + `AddCircleFilled` 白色端点光珠 + 居中 FreeType 数值文本——全部与周围纯色面板、文本自动合并在同一 Draw Command 批次中：

```csharp
[UiWidget("showcase.radial-gauge", "Radial Gauge", "Telemetry")]
public sealed class RadialGaugeWidget : UiWidget
{
    public RadialGaugeWidget() : base("CustomWidget", "meter")
    {
        Interactive = true;
    }

    protected override UiSize MeasureCore(UiSize Available)
    {
        return new UiSize(136.0f, 122.0f);
    }

    protected override void Paint(UiCanvasDrawList DrawList)
    {
        // 自动跟随当前激活主题（深色/浅色无缝切换）
        var Theme = Host?.Theme ?? UiThemeTokens.DefaultDark;
        var PanelBg = Theme.ResolveColor("bg.input", new UiColor(15, 23, 36, 255));
        var BorderColor = IsHovered
            ? AccentColorStorage.MultiplyAlpha(0.9f)
            : Theme.ResolveColor("border.subtle", new UiColor(45, 62, 84, 255));

        DrawList.AddRoundedRectFilled(ArrangedBounds, PanelBg, UiCornerRadius.All(10.0f));
        DrawList.AddRoundedRectBorder(ArrangedBounds, new UiBorderSpec(1.0f, BorderColor), UiCornerRadius.All(10.0f));

        // 直接使用原生矢量图元：环形弧线 + 圆形端点光珠（与文本同一图集合批）
        DrawList.AddArcStroke(Center, MidRadius, 135.0f, 270.0f, Thickness, TrackColor, Segments: 36, RoundCaps: true);
        if (Ratio > 0.005f)
        {
            var ActiveSweep = 270.0f * Ratio;
            DrawList.AddArcStroke(Center, MidRadius, 135.0f, ActiveSweep, Thickness + 6.0f, AccentColorStorage.MultiplyAlpha(0.24f), RoundCaps: true);
            DrawList.AddArcStroke(Center, MidRadius, 135.0f, ActiveSweep, Thickness * 0.86f, AccentColorStorage, RoundCaps: true);
            DrawList.AddCircleFilled(TipCenter, Thickness * 0.55f, UiColor.White);
        }
    }
}
```

### 9.3 实战 2：`SparklineChartWidget`（实时波形图 + 柱状图）

`SparklineChartWidget.cs` 内部维护一个容量为 48 的环形数组 `float[48]`，每次外部控制器调用 `PushSample(float)` 只写一个槽位并 `InvalidatePaint()`，完全零堆内存分配；绘制时根据 `ShowGrid` 开关绘制 3x4 辅助网格、底部半透明频谱柱、双层发光波形折线以及右上角实时频率读数。

### 9.4 在 `.sui` 中声明自定义控件并绑定数据

所有 `[UiWidget]` 自定义控件在 `.sui` 中统一使用 `"type": "CustomWidget"`，通过 `props.customWidgetType` 指向注册 ID，用 `parameterOverrides` 配置初始值，并像内置控件一样直接参与 MVVM `bindings`：

```json
{
  "id": "gauge-reactor",
  "type": "CustomWidget",
  "name": "ReactorRadialGauge",
  "slot": { "widthMode": "Fill", "width": 1, "heightMode": "Fill", "height": 1 },
  "props": {
    "customWidgetType": "showcase.radial-gauge",
    "parameterOverrides": {
      "value": "74",
      "maxValue": "100",
      "label": "REACTOR",
      "unit": "%",
      "accentColor": "#22D3EEFF",
      "ringThickness": "9"
    }
  },
  "bindings": {
    "value": { "path": "reactorOutput", "mode": "OneWay" },
    "maxValue": { "path": "overclockCap", "mode": "OneWay" }
  }
}
```

> **最佳实践**：自定义控件在 `Paint` 中始终通过 `Host?.Theme.ResolveColor("bg.input", fallback)` 读取背景与文字颜色，这样无需额外代码即可完美适配深/浅双主题热切换！

---

## 第 10 章：声明式动画（`UiAnimations`）与多屏栈/模态弹窗（`UiScreenStackPresenter`）

### 10.1 声明式关键帧动画（`UiAnimations`）

`.sui` 顶层的 `"animations"` 数组支持零代码声明多轨道关键帧动画，引擎自动支持：
- **可动画属性（7 种）**：`Opacity`、`OffsetX`、`OffsetY`、`Scale`、`BackgroundColor`、`TextColor`、`BorderColor`
- **缓动函数（6 种）**：`Linear`、`EaseIn`、`EaseOut`、`EaseInOut`、`BackOut`、`SmoothStep`（默认）

例如 `ConfirmModal.sui` 中配置了一个 `autoPlay: true` 的弹窗弹入动画 `modal-enter`（透明度淡入 + 向上回弹 + 缩放弹入）：

```json
"animations": [
  {
    "name": "modal-enter",
    "duration": 0.28,
    "loop": false,
    "autoPlay": true,
    "tracks": [
      {
        "targetId": "modal-card",
        "property": "Opacity",
        "keyframes": [
          { "time": 0.0, "value": 0.0, "easing": "Linear" },
          { "time": 0.28, "value": 1.0, "easing": "EaseOut" }
        ]
      },
      {
        "targetId": "modal-card",
        "property": "OffsetY",
        "keyframes": [
          { "time": 0.0, "value": 24.0, "easing": "Linear" },
          { "time": 0.28, "value": 0.0, "easing": "BackOut" }
        ]
      },
      {
        "targetId": "modal-card",
        "property": "Scale",
        "keyframes": [
          { "time": 0.0, "value": 0.94, "easing": "Linear" },
          { "time": 0.28, "value": 1.0, "easing": "BackOut" }
        ]
      }
    ]
  }
]
```

而在 `ShowcaseDashboard.sui` 中，除了开场自动播放的 `dashboard-entrance`，还声明了一个 `autoPlay: false` 的交互反馈动画 `status-pulse`。在控制器中通过 `[UiBindAnimation("status-pulse")]` 绑定为 `UiAnimationHandle` 后，每次换装、切换主题或部署确认时只需一行代码即可触发：

```csharp
StatusPulseAnimation?.Play(Restart: true);
```

### 10.2 多屏栈与模态弹窗（`UiScreenStackPresenter`）

游戏界面经常需要在保留底层 HUD 状态（如滚动位置、筛选结果、波形缓存）的前提下弹出确认框、菜单或系统提示。`IUiRuntime` 基于 `UiScreenStackPresenter` 提供了四层有序屏栈（`UiScreenLayer`）：

| 层级枚举 | 排序值 | 典型用途 |
| --- | --- | --- |
| `UiScreenLayer.Hud` | `0` | 常驻主 HUD / 控制台 |
| `UiScreenLayer.Menu` | `100` | 背包、地图、暂停菜单 |
| `UiScreenLayer.Modal` | `200` | 确认弹窗、错误提示（默认自动拦截下层输入并叠加半透明遮罩） |
| `UiScreenLayer.Overlay` | `300` | 全局 Toast、加载遮罩、调试浮层 |

点击主控制台右上角 **Deploy Loadout** 时，`ShowcaseDashboardController.OnOpenDeployModalRequested` 将 `ConfirmModal.sui` 压入 `Modal` 层：

```csharp
var ModalVm = new ConfirmModalViewModel
{
    LoadoutDetail = $"Power: {Vm.CombatPowerMetric} • Reactor: {Vm.ReactorOutput:0}% • {Vm.EquippedWeaponText}",
};
ModalVm.Confirmed += () =>
{
    Vm.RecordDeploymentConfirmed();
    RuntimeUi.PopScreen("showcase-confirm-modal");
    StatusPulseAnimation?.Play(Restart: true);
};
ModalVm.Cancelled += () =>
{
    Vm.StatusBannerText = "Deployment modal cancelled — active loadout unchanged.";
    RuntimeUi.PopScreen("showcase-confirm-modal");
};
RuntimeUi.PushScreen(
    ShowcaseAssetUris.ConfirmModal,
    ViewModel: ModalVm,
    Layer: UiScreenLayer.Modal,
    ScreenKey: "showcase-confirm-modal",
    ModalBlockInput: true,
    ModalBackdropColor: "#060A12C8");
```

`UiScreenStackPresenter` 会自动完成以下工作：
1. **复用底层实例**：按 `ScreenKey` 比对下层屏幕，不销毁、不重置底层 HUD 的控件树和滚动状态。
2. **插入全屏模态遮罩**：在 `Modal` 层下方自动插入 `ModalBackdropWidget`（色值 `#060A12C8`），吞掉所有发往底层界面的鼠标点击、移动与滚轮事件。
3. **自动驱动弹窗动画**：`ConfirmModal.sui` 的 `modal-enter` 自动播放；调用 `PopScreen("showcase-confirm-modal")` 后模态层卸载，底层界面无损恢复交互。
4. **自动保持并级联动态主题**：当用户在运行时通过 `Host.SetTheme(LightTokens)` 切到浅色模式后再弹出 `ConfirmModal.sui`，`UiScreenStackPresenter` 会自动保留当前浅色主题并通过 `AttachHostRecursive` 级联到新弹窗，弹栈后也不会闪回文档默认主题。

下图是在浅色主题下压入 `ConfirmModal.sui` 后的实机效果（底层列表与装备槽清晰可见但被暗色半透明遮罩拦截）：

![模态确认弹窗压入屏栈后的半透明遮罩与居中卡片效果](Images/UiTutorial/04-modal-dialog-scrim.png)

---

## 第 11 章：UI 编辑器可视化制作、`designSamples` 预览与 `ProjectCook` 发布

### 11.1 在 UI 资产编辑器中所见即所得制作

双击 Content Manager 中的 `ShowcaseDashboard.sui`（或通过编辑器命令打开 `project://ui/showcase-dashboard`），即可在独立的 **UI Asset Editor** 窗口中可视化编辑并实时预览。编辑器直接使用与 Game 完全一致的 `NativeUiCanvas` + FreeType 管线渲染画布，确保编辑态与真机画面像素级一致：

![UI 资产编辑器实时打开 ShowcaseDashboard.sui（Design 视图、Palette、Widget Tree、Inspector 与 Animations 面板）](Images/UiTutorial/07-ui-asset-editor.png)

编辑器六大核心区域分工如下：

| 面板 | 核心功能 |
| --- | --- |
| **Palette（左上）** | 仿 UE UMG 风格分类控件库，自动归类 `Panel`、`Common`、`Input`、项目自定义 `[UiWidget]` 分类（如 `Telemetry`）以及 `User Created` 下的可复用 `.sui` 子组件（点击一键插入 `WidgetUse`） |
| **Widget Tree（左下）** | 层级控件树，支持搜索、折叠、排序、复制、删除与唯一 `id` 校验，并显示 `[C# Bound]` 与 `[N Behavior]` 徽标 |
| **Design / Preview 画布（中上）** | 一键切换 `Design`（选中框与拖拽编辑）和 `Preview`（实时实例化 ViewModel、`OnTick` 与交互动画）；支持瞬态切换 `720p` / `1080p` / `1440p` / `Wide` / `Portrait` 分辨率预览 DPI 缩放，且**不改写源资产、不触发 dirty** |
| **Diagnostics & Source（中下）** | 实时展示资产引用、样式缺失、重复 ID 与绑定契约诊断（`error` 级别阻止保存）；`Source` 标签页可查看实时 JSON |
| **Inspector（右侧）** | 选中文档根时展示 `Reference Size`、`Theme`、`ViewModel Contract`、`UI Controller`、`Bound Widget Slots (18 / 18 bound)`、`Style Sheets` 与 `Animations` 轨道预览；选中单个控件时编辑 `slot`、`styleId`、`localStyle`、`behaviors`、`bindings` 与 `command` |

> **提效技巧**：在 Inspector 中选好 `UI Controller` 后，点击 **Create Missing Bound Widgets** 可一键按控制器中声明的 `[UiBindWidget]` 自动补齐缺失节点。

### 11.2 样式资产编辑器（`.suistyle`）动态状态标签与 Sub-Parts 可视化编辑

双击 `ShowcaseStyles.suistyle` 会打开独立的 **UI Style Asset Editor**，同样直接以保留态画布实时渲染：
- **按 `targetKind` 动态过滤状态标签**：基于 `UiControlStyleCapabilities`（覆盖全部 17 类控件，含 `ScrollView`），选中 `Panel` 预设时仅显示 `Normal`，选中 `CheckBox` 时自动出现 `Checked`，选中 `ListView`/`TreeView` 时自动出现 `Selected`，彻底避免无效状态干扰。
- **专属 Sub-Parts 编辑区**：当当前控件包含子部件（如 `Slider` 的 `Track | Active Fill | Thumb`、`CheckBox` 的 `Check Box | Checkmark`、`ListView` 的 `Row | Selected Row | Scrollbar Track | Scrollbar Thumb`）时，自动显示子部件切换胶囊、清空按钮以及背景/渐变/边框/圆角/尺寸/文本色表单。
- **全 17 类控件真机级样例预览**：`CheckBox` 并排展示未勾选与已勾选、`Slider` 与 `ProgressBar` 展示真实百分比、`ScrollView`/`ListView`/`TreeView` 展示完整滚动条与选中行效果。

### 11.3 使用 `designSamples` 在设计期模拟多种数据状态

没有启动游戏逻辑时，如何预览界面在“常规状态”和“高负载超频状态”下的排版是否会溢出文字？在 `.sui` 顶层添加 `"designSamples"` 即可在编辑器顶部的下拉框中一键切换样本数据（如 `Default` / `Overclocked`）：

```json
"designSamples": {
  "Default": {
    "activeThemeLabel": "THEME: CYBER DARK",
    "reactorOutput": 74.0,
    "combatRating": 1420.0,
    "filteredCountText": "500 / 500 items"
  },
  "Overclocked": {
    "activeThemeLabel": "THEME: DAYLIGHT PAPER",
    "reactorOutput": 96.0,
    "combatRating": 1910.0,
    "filteredCountText": "125 / 500 items"
  }
}
```

### 11.4 `ProjectCook` 发布校验与自动剥离

运行发布烘焙命令：

```powershell
powershell -File Tools/SharpEngineProject.ps1 -Command Cook -ProjectFile Examples/UiShowcase/UiShowcase.sharpproject -Target Game
```

`ProjectCook` 在打包 Game 目标时会自动执行四项 UI 发布保障：
1. **可达性收集**：从入口世界与模块代码中引用的 `project://...` 资产出发，递归收集全部 `.sui`、`.suitheme`、`.suistyle`（包括 `normal`/`hovered`/`pressed`/`disabled`/`focused`/`checked`/`selected` 与全部 `parts` 中引用的 `imageAsset`）、`WidgetUse` 子组件及纹理/字体依赖，写入 `cook-manifest.json`。
2. **静态契约校验**：校验所有 `[UiController]` 与 `[UiBehavior]` 类型 ID、必需绑定槽位、样式引用与循环 `WidgetUse` 引用（不合法时直接给出 `SECOOK_UI_CONTROLLER_INVALID` / `SECOOK_UI_BEHAVIOR_INVALID` 错误并阻断发布）。
3. **自动剥离编辑器预览数据**：自动移除输出 `.sui` 文件中的 `"designSamples"` 字段，既减小包体又不泄露测试假数据。
4. **零反射产物自洽**：验证发布产物中的 `UiShowcase.Runtime.dll` 与 `modules.runtime.json` 完整就绪。

---

## 第 12 章：测试、真机运行与性能/避坑指南

### 12.1 构建与双后端真机运行命令

在仓库根目录执行以下命令构建并启动独立游戏窗口（OpenGL 与 Vulkan 一键切换）：

```powershell
# 1. 构建 Game 与 Editor 目标模块
powershell -File Tools/SharpEngineProject.ps1 -Command Build -ProjectFile Examples/UiShowcase/UiShowcase.sharpproject -Target Game
powershell -File Tools/SharpEngineProject.ps1 -Command Build -ProjectFile Examples/UiShowcase/UiShowcase.sharpproject -Target Editor

# 2. 独立运行 Game（OpenGL 后端）
powershell -File Tools/SharpEngineProject.ps1 -Command RunGame -ProjectFile Examples/UiShowcase/UiShowcase.sharpproject -RenderBackend opengl

# 3. 独立运行 Game（Vulkan 后端）
powershell -File Tools/SharpEngineProject.ps1 -Command RunGame -ProjectFile Examples/UiShowcase/UiShowcase.sharpproject -RenderBackend vulkan

# 4. 在编辑器中打开项目
powershell -File Tools/SharpEngineProject.ps1 -Command OpenEditor -ProjectFile Examples/UiShowcase/UiShowcase.sharpproject
```

下图是同一套 UI 资产与代码在 **Vulkan 后端**下的真机实拍，与第 0 章的 OpenGL 截图逐像素一致：

![Aether Command 保留态 UI 在 Vulkan 后端下的真机运行效果（1280x720）](Images/UiTutorial/02-dark-dashboard-vulkan.png)

### 12.2 自动化校验矩阵（无头单测 + MCP 真机校验）

SharpEngine 提供了从无头逻辑回归到真机 MCP 像素断言的完整验证链路：

```powershell
# 1. 运行 UiShowcase 全套 103 项无头断言 + 120 帧性能基准 + ProjectCook 剥离与子部件依赖验证
dotnet run --project Tools/UiShowcaseValidation/SharpEngine.UiShowcaseValidation.csproj

# 2. 运行 Game 运行时 UI MCP 自动化校验（驱动真实窗口指针/键盘并采样 PNG）
dotnet run --no-build --project Tools/McpUiValidation/SharpEngine.McpUiValidation.csproj -- Debug --game-ui-only

# 3. 运行 UI 资产编辑器 MCP 自动化校验
dotnet run --no-build --project Tools/McpUiValidation/SharpEngine.McpUiValidation.csproj -- Debug --ui-editor-only
```

`Tools/UiShowcaseValidation/Program.cs` 完全基于 **`SharpEngine.UI` 公开零反射无头测试 API**（`UiHost.SimulatePointer`、`UiHost.SimulateKey`、`UiHost.ForceLayoutAndPaint`、`UiHost.ActivePopup`、`UiHost.LastDrawCommandCount` / `LastVertexCount` / `LastIndexCount` 与公开 `UiScreenStackPresenter`）在无窗口环境下自动验证了全部 5 个阶段：
- **Phase 1**：构建 `Game` & `Editor` 模块。
- **Phase 2**：校验 `.suitheme` / `.suistyle`（含 `checked`/`selected`/`parts` 往返一致）/ `.sui` Schema、验证 Roslyn 生成了 `IUiGeneratedViewModel` / `IUiGeneratedController` / `IUiGeneratedBehavior`。
- **Phase 3**：无头驱动入场动画、自定义 `[UiWidget]` 原生矢量图元（`AddCircleFilled`/`AddArcStroke`/`AddSectorFilled`/`AddConvexPolyFilled`）与统一图集合批、悬停行为缩放、`WidgetUse` 参数覆写与 `Slot` 注入、`Host.SetTheme` 自动级联（覆盖 Preset、`parts`、`localStyle` Token 与 `ListView` 行）、拖拽合法性拒绝与装备成功、500 项 `ListView` 虚拟化滚动/搜索/分类过滤、`Slider`/`CheckBox`/`NumberInput`/`ColorPicker`/`TreeView`/`UiPopupMenu`、`UiScreenStackPresenter` 模态拦截与浅色主题保活级联，以及 `1280x720` / `1920x1080` / `800x600` 三档 DPI 缩放。
- **Phase 4**：执行 120 帧性能基准测试并校验统一图集合批后的 `DrawCommandCount <= 30`。
- **Phase 5**：执行 `ProjectCook` 并断言所有 10 个核心资产可达、`designSamples` 已被剥离，且 `checked`/`selected`/`parts` 中的 `imageAsset` 依赖均被 Cook 自动发现。

### 12.3 统一图集合批优化与 120 帧性能实测数据

为了让包含大量卡片、文本、进度条与自定义矢量图的复杂控制台拥有极低 Draw Call 开销，SharpEngine 在原生字体图集（`UiFontAtlas`）的 `(0..2, 0..2)` 区域预留了 **3×3 纯白像素块**（采样中心 `WhitePixelUv = 1.5 / 2048`，GL/Vulkan/Offscreen 双线性采样四点全白无渗色），由 `UiCanvasDrawList` 将所有无纹理纯色矩形、圆角边框、渐变与圆/弧/扇形/多边形矢量图元与 FreeType 字形统一合批，并结合轮廓暂存缓冲复用与 `NativeUiCanvas.cpp` 的 O(N) `RemapStamp` 顶点重映射，将单帧 `DrawCommandCount` 从优化前的 **106** 大幅压降至 **9**（降幅 **91.5%**），且在 OpenGL / Vulkan / 离屏三端像素级一致！

在开启 **500 项虚拟化列表 + 实时波形采样 + 状态脉冲动画 + 按钮悬停缩放** 的全负载场景下，`UiShowcaseValidation`（`1280x720`、120 帧实测）前后对比数据如下：

| 性能指标 | 优化前基线 | 优化后实测 | 帧预算参考（60 FPS = 16.67 ms） |
| --- | --- | --- | --- |
| 单帧绘制指令 `DrawCommandCount` | **106** | **9**（**-91.5%**，统一图集合批） | 极少状态切换与提交开销 |
| 完整布局耗时 `LayoutMs`（Mean / P95） | 0.534 ms / 0.754 ms | **0.438 ms / 0.678 ms** | < 5% 帧预算 |
| 完整绘制合批耗时 `PaintMs`（Mean / P95） | 2.276 ms / 2.888 ms | **2.078 ms / 2.399 ms** | < 15% 帧预算 |
| 强制全量重排+重绘 `FullUpdateMs`（Mean / P95） | 2.811 ms / 3.585 ms | **2.516 ms / 3.034 ms** | 稳定远低于 16.6 ms |
| 稳态动画更新 `SteadyAnimMs`（Mean / P95） | 2.559 ms / 3.531 ms | **2.070 ms / 2.461 ms** | 流畅高帧率无抖动 |
| 虚拟化状态 | 500 项 -> 12 行（总控件 159） | 500 项 -> **12 行**（总控件 **159**） | 杜绝列表 O(N) 爆炸 |
| GPU 画布几何规模 | `13,799` 顶点 / `30,612` 索引 | **`15,264` 顶点 / `35,790` 索引**（含更细腻的原生弧线与子部件皮肤） | 单帧 9 条指令合批提交 |

### 12.4 六条实战避坑与架构边界提示

1. **忘记给 `[UiViewModel]` / `[UiController]` / `[UiBehavior]` 加 `partial` 修饰符**
   Roslyn 增量生成器无法生成零反射访问器代码；务必声明为 `public sealed partial class`（且 `[UiViewModel]` 必须是顶层非泛型类）。
2. **在业务代码里直接赋值 `Widget.Style = ...` 后困惑为何切主题不跟着变**
   引擎只对由 `.sui` 声明绑定的样式预设和 Token 化 `localStyle` 执行 `Host.SetTheme(Tokens)` 自动级联；如果代码手动覆写了 `Widget.Style` 或 `Widget.LocalStyle`，引擎会将其视作显式代码覆盖并保留。需要跟随主题变化时，请在 `.suistyle`（含 `parts`）或 `.sui` `localStyle` 中引用语义 Token，或在自定义控件的 `Paint` / `OnThemeChanged` 中读取 `Host.Theme`。
3. **动态加载的 UI 资产 URI 未被静态引用导致 `ProjectCook` 漏打包**
   像运行时才切换的 `ShowcaseLight.suitheme` 或点击按钮才弹出的 `ConfirmModal.sui`，如果从未在静态可达路径里出现，可能被 Cook 裁剪。请像 `UiShowcaseRuntimeModule.Startup` 中那样在模块代码里显式引用 `ShowcaseAssetUris.*` 常量，或通过 `--additional-root` 声明。
4. **混淆 `UiControllerBase` 与 `UiBehaviorBase` 的生命周期方法名**
   - 控制器（`UiControllerBase`）是 **`OnMount()` / `OnTick(float)` / `OnUnmount()`**。
   - 行为组件（`UiBehaviorBase`）是 **`OnAttach()` / `OnTick(float, ref bool KeepAnimating)` / `OnDetach()`**。
   切记在 `OnUnmount()` / `OnDetach()` 中成对取消事件订阅并还原 `RenderScale` 与 `AnimatedBorderColor`。
5. **在 `UiController` 中试图跨 `.sui` 文件穿透绑定子组件私有控件**
   `[UiBindWidget]` 只允许绑定当前 `.sui` 内的直接控件；对子 `WidgetUse` 节点请使用 `[UiBindController("widget-use-id")]` 通过子组件的公开属性/方法通信，严守组件封装边界。
6. **手写反射去驱动无头 `UiHost` 测试，或手写主题递归刷新补丁**
   不要用 `BindingFlags.NonPublic` 反射 `UiHost` 内部字段或自己递归重算样式树：无头自动化测试请直接使用公开的 `UiHost.SimulatePointer` / `SimulateKey` / `ForceLayoutAndPaint` / `ActivePopup` / `LastDrawCommandCount` 与 `UiScreenStackPresenter`，运行期切主题请直接调用一次 `Host.SetTheme(Tokens)`。

---

> **延伸阅读**
> - [RuntimeUiScreens.md](RuntimeUiScreens.md) — 运行时屏幕宿主边界与架构说明
> - [RuntimeUiComposition.md](RuntimeUiComposition.md) — 代码组合保留态 UI 与编辑器扩展界面
> - [UiEditor.md](UiEditor.md) — 结构化 `.sui` / `.suitheme` / `.suistyle` 资产编辑器规格
> - [Examples/UiShowcase/README.md](../Examples/UiShowcase/README.md) — 本手册实战案例工程说明
