# 用代码组合保留态 UI 与编辑器扩展界面

`SharpEngine.UI` 为游戏运行时与编辑器扩展提供统一的纯 C# 保留态控件树（`UiWidget` 树 + `UiHost`），不再依赖运行时 RML 字符串或 `UiLayoutTemplate` XML 解析。通过代码创建、增删或更新控件只作用于当前 `UiHost` 实例，不改写 `.sui` 源资产，也不产生 dirty 状态或 Undo 记录。

## 在资产编辑器中托管保留态 UI

顶层资产编辑器可通过 `EditorAssetOpenContext.CreateCanvasHost(slotId)` 创建独立 `UiHost` 并与 `<viewport data-native-ui-canvas="..."/>` 绑定，原生窗口自动完成裁剪、字体绘制、指针命中、光标聚焦与 MCP `ui.describe` 暴露：

```csharp
var Document = UiDocumentAsset.Load(SourcePath);
var ScreenInstance = new UiScreenInstantiator(Context.Assets!).Instantiate(Document);
var SlotId = "my-editor:" + Context.EditorRootId;
var CanvasHost = Context.CreateCanvasHost(SlotId);
CanvasHost.Theme = ScreenInstance.Theme;
CanvasHost.Root = ScreenInstance.Root;

var HostPanel = CanvasHost.FindById("panel");
var DynamicPanel = new VerticalStackWidget
{
    Id = Context.EditorRootId + "-runtime-panel",
    Gap = 6.0f,
};
var Button = new ButtonWidget
{
    Id = Context.EditorRootId + "-runtime-button",
    Text = "动态操作",
};
Button.Clicked += () => OnButtonClicked();
DynamicPanel.AddChild(Button);
HostPanel?.AddChild(DynamicPanel);
```

- 视图标记使用 `.viewport3d` 容器包裹 `<viewport id="myCanvas" data-native-ui-canvas="..." tabindex="0" />`，并在 `Update(DeltaSeconds)` 中调用 `Context.UpdateCanvasHost(CanvasHost, "myCanvas", DeltaSeconds, 800.0f, 600.0f)`。
- 不要在实例构造函数窗口尚未创建时过早调用 `CanvasHost.Update`，让首帧测量随宿主创建自然提交。
- 在 `Dispose()` 中调用 `Context.DestroyCanvasHost(SlotId)` 并释放 `ScreenInstance`。

## 编辑器扩展面板与视口覆盖层

插件与项目扩展模块无需（也无法）访问内部 `EditorRuntime`，应通过 `EditorContext` 公开的解耦域服务在主编辑器内挂载保留态 UI：

- **可停靠扩展面板**：通过 `Context.Dock.RegisterPane(IEditorPaneExtension)` 注册面板定义；返回原生 Dock Tab 并暴露 `<viewport data-native-ui-canvas="ext.pane.<PaneId>" />`。插件卸载时由返回的 `IDisposable` 句柄自动注销，临时面板不会写入持久化 `EditorLayout.json`。
- **视口覆盖层**：通过 `Context.ViewportOverlays.RegisterOverlay(IViewportOverlayExtension)` 在主 3D Viewport 四角固定尺寸槽位显示保留态 HUD；未命中覆盖层矩形的指针事件直接穿透至 3D 视口。
- **领域操作服务**：在面板和覆盖层回调中通过 `Context.WorldAuthoring`、`Context.SelectionService`、`Context.Play` 与 `Context.Inspector` 修改场景、选择、播放状态或自定义 Inspector 呈现。

## 身份、焦点与移除契约

- `UiHost` 为每个可见与交互节点生成稳定 `elementId` 与 `semanticId`；`.sui` 中的 `UiWidgetNode.Name` 非空时会优先作为 `semanticId`，自动化节点应在 `.sui` 中保持 `name` 与稳定 `id` 一致。
- `TextInputWidget` 在点击聚焦后保留焦点与中间文本光标；父容器文本更新或局部重排不会丢失输入草稿。
- 调用 `Parent.RemoveChild(Child)` 后子树立即脱离命中测试与绘制列表，旧动作引用无法触发已移除控件的回调。

## 自定义控件指南：布局与数据绑定（`.sui` 子组件 vs C# `[UiWidget]`）

SharpEngine 提供两种互补方式封装可复用控件：

### 方式 A：声明式 `.sui` 子 UI 组件（日常复用推荐）

创建一个独立的 `.sui` 文档作为可复用子控件，在资产编辑器 Palette 的 `User Created` 分类中可一键作为 `WidgetUse` 插入到任何父界面中：

- **布局（Layout）**：子 `.sui` 的根节点使用封闭 5 类容器之一，通过自身的 `slot`（`Auto` / `Fixed` / `Fill` / `Percent`、对齐、边距）声明期望尺寸规则；当父界面通过 `WidgetUse` 引用它时，父容器依据 `WidgetUse.slot` 与子根 `slot` 完成 `MeasureCore` / `ArrangeCore` 测量与排列，并通过 `Slot` / `WidgetSlots` 接受外部嵌入内容。
- **数据绑定（Data Binding）**：子 `.sui` 通过顶层 `parameters` 声明可配置输入（例如 `label`、`value`），内部控件使用 `"bindings": { "text": "label" }` 消费。父界面选中 `WidgetUse` 节点后既可在 Inspector 填写静态 `Param: ...`（`ParameterOverrides`），也可直接给每个声明参数绑定 ViewModel 动态属性（如将 `value` 以 `OneWay` 绑定到实时属性）或挂载 `[UiCommand]`。

### 方式 B：C# `[UiWidget]` 自定义控件（自绘渲染与复杂交互）

当需要自定义几何绘制、极坐标旋钮、波形曲线或复杂输入状态机时，在项目 Runtime Module 中继承 `UiWidget` 并添加 `[UiWidget]`：

```csharp
using SharpEngine.UI;

[UiWidget("game.radial-gauge", "Radial Gauge", "Game")]
public sealed class RadialGaugeWidget : UiWidget, INotifyUiChanged, IUiCommandWidget
{
    private double ValueStorage;

    public RadialGaugeWidget() : base("CustomWidget", "slider")
    {
        Interactive = true;
    }

    public event Action<string>? PropertyChanged;
    public event Action<object?>? CommandTriggered;

    [UiProperty(Name = "value")]
    public double Value
    {
        get
        {
            return ValueStorage;
        }
        set
        {
            if (Math.Abs(ValueStorage - value) > 0.0001)
            {
                ValueStorage = Math.Clamp(value, 0.0, 1.0);
                InvalidatePaint();
                PropertyChanged?.Invoke(nameof(Value));
            }
        }
    }

    protected override UiSize MeasureCore(UiSize Available)
    {
        return new UiSize(120.0f, 120.0f);
    }

    protected override void Paint(UiCanvasDrawList DrawList)
    {
        var FillW = ArrangedBounds.Width * (float)ValueStorage;
        var Radius = new UiCornerRadius(8.0f);
        DrawList.AddRoundedRectFilled(
            ArrangedBounds,
            UiColor.Parse("#1d2633ff", UiColor.Transparent),
            Radius);
        DrawList.AddRoundedRectFilled(
            new UiRect(ArrangedBounds.X, ArrangedBounds.Y, FillW, ArrangedBounds.Height),
            UiColor.Parse("#6cc7afff", UiColor.White),
            Radius);
    }

    protected override bool OnPointerDown(float X, float Y, uint Button, uint Modifiers)
    {
        CapturePointer();
        return true;
    }

    protected override bool OnPointerUp(float X, float Y, uint Button, uint Modifiers)
    {
        ReleasePointerCapture();
        CommandTriggered?.Invoke("step");
        return true;
    }
}
```

- **布局职责**：引擎外壳永远负责标准 `UiLayoutSlot`、`ClipContent`、`ZOrder` 与主题解析；自定义控件继承 `UiWidget` 后只需实现 `MeasureCore(UiSize Available)` 返回期望内容尺寸（需要管理子控件排列时可同时重写 `ArrangeCore(UiRect Bounds, UiRect ChildClip)`），并在 `Paint(UiCanvasDrawList DrawList)` 中按 `ArrangedBounds` 提交 2D 图元。需要指针交互或拖拽捕捉时设置 `Interactive = true` 并使用 `protected CapturePointer()` / `ReleasePointerCapture()`。
- **数据绑定职责**：使用 `[UiProperty]` 标记的可写属性会自动被 `UiCustomWidgetRegistry` 发现，不仅会在 UI 编辑器 Palette（按 `[UiWidget]` 指定的 `Category` 或 `User Created` 折叠分组）和 Inspector 中自动生成静态配置与 `Bind <Property>` 下拉列表，还在运行时由 `UiScreenInstantiator` 通过 `UiValueConverter` 自动驱动单向同步；实现 `INotifyUiChanged` 即可支持 `TwoWay` 回写 ViewModel，实现 `IUiCommandWidget` 即可在 Inspector 绑定 `[UiCommand]`。

### 方式 C：路线 A（`.sui` 设计器 + `UiController` 代码绑定 + `UiBehavior` 组件式行为）

为了兼顾类似 UMG `UUserWidget + BindWidget` 的树绑定与 Unity `MonoBehaviour` 式可复用微交互组件，`.sui` v2 支持在文档根和节点上叠加两类强类型扩展：

- **`[UiController]`（UMG 风格界面/子组件控制器）**：任何 `.sui`（顶层界面或可复用子 UI 组件）都可通过根字段 `"controller": "<typeId>"` 绑定一个继承 `UiControllerBase` 的 C# 类。控制器内使用 `[UiBindWidget("node-id")]` 绑定当前 `.sui` 内部的强类型控件字段/属性（`ButtonWidget`、`ProgressBarWidget` 等），使用 `[UiBindController("widget-use-id")]` 绑定直接子 `WidgetUse` 实例对应的控制器（严格尊重组件边界，不允许跨 `.sui` 文件穿透子组件私有控件），并用 `[UiProperty(Name = "...")]` 将参数暴露给父级 `WidgetUse` 的 Inspector 与 `OneWay`/`TwoWay` 绑定。每个实例拥有独立的 `OnMount()`、`OnUnmount()` 与 `OnTick(float DeltaSeconds)` 生命周期（在 Game 运行时与 UI 编辑器 `Preview` 模式下实时运行）。
- **`[UiBehavior]`（Unity 组件风格节点行为）**：任何 `UiWidgetNode` 都可在 `"behaviors"` 数组中挂载 `UiBehaviorBase` 子类，封装为只作用于所属 `Owner` 控件（及其悬停/指针冒泡回调）的微交互组件，提供 `OnAttach()`、`OnDetach()`、`OnTick(float DeltaSeconds, ref bool KeepAnimating)`、`OnHoverChanged(bool IsHovered)`、`OnPointerDown(...)`、`OnPointerUp(...)` 与 `[UiProperty]` Inspector 参数面板（如发光边框、长按连发点击，可通过 `ButtonWidget.PerformClick()` 复用完整命令与点击事件）。
- **职责分层**：`[UiViewModel]` 负责外部业务状态与 `[UiCommand]`，`[UiController]` 负责界面与子组件的局部逻辑、动画计时与事件编排，`[UiBehavior]` 负责单节点可复用视觉/交互行为，`[UiWidget]` 负责自定义几何自绘渲染。UI 编辑器支持 Inspector 下拉绑定控制器、`Create Missing Bound Widgets` 一键补齐缺失槽位、`[C# Bound]` 与行为徽标标注，以及 `ProjectCook` 静态校验（`SECOOK_UI_CONTROLLER_INVALID`、`SECOOK_UI_BEHAVIOR_INVALID`）。

## 验证

```powershell
dotnet run --project Tools/EditorValidation/SharpEngine.EditorValidation.csproj
dotnet run --project Tools/McpUiValidation/SharpEngine.McpUiValidation.csproj -- Debug --dynamic-ui-only
```

`Tools/McpUiValidation/Fixtures/DynamicUiEditor.cs.txt` 演示基于 `.sui` v2、`CreateCanvasHost`、`IEditorPaneExtension` 与 `IWorldAuthoringService` 的完整扩展闭环；证据写入 `Saved/Validation/DynamicUi/<run-id>/ui-evidence`。
