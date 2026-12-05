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

## 验证

```powershell
dotnet run --project Tools/EditorValidation/SharpEngine.EditorValidation.csproj
dotnet run --project Tools/McpUiValidation/SharpEngine.McpUiValidation.csproj -- Debug --dynamic-ui-only
```

`Tools/McpUiValidation/Fixtures/DynamicUiEditor.cs.txt` 演示基于 `.sui` v2、`CreateCanvasHost`、`IEditorPaneExtension` 与 `IWorldAuthoringService` 的完整扩展闭环；证据写入 `Saved/Validation/DynamicUi/<run-id>/ui-evidence`。
