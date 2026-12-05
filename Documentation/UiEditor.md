# 结构化 UI / Theme / Style 资产编辑器

SharpEngine 的项目运行时 UI 采用纯 C# 保留态控件体系（`SharpEngine.UI`），权威源资产全部使用版本化 JSON 契约，并在独立顶层资产编辑器内通过原生 `NativeUiCanvas`（`<viewport data-native-ui-canvas="..."/>` + FreeType 字体图集）进行所见即所得呈现：

- **UI 文档（`.sui`，`UiDocument` schema v2）**：由 `UiAssetEditorInstance` 打开编辑，存储封闭 5 类布局容器树、控件属性、样式 preset 引用、`viewModelContract` / `bindings` / `command`、可选 `controller`（`UiControllerBase`）与节点 `behaviors`（`UiBehaviorBase` 列表），以及仅用于设计期预览的 `designSamples`。
- **UI 主题（`.suitheme`，`UiTheme` schema v1）**：由 `UiThemeAssetEditorInstance` 打开编辑，定义语义颜色 Token、字体、字号与圆角规模。
- **UI 样式集（`.suistyle`，`UiStyle` schema v1）**：由 `UiStyleAssetEditorInstance` 打开编辑，声明无选择器 cascade 的命名 `styleId` Preset 及其 `Normal` / `Hovered` / `Pressed` / `Disabled` / `Focused` 五态视觉属性。

Editor 内部桌面壳本身仍使用内部 `.rml`/`.rcss` 承载外壳与面板框架；项目 Runtime UI 与资产编辑器不再使用 `.rml` / `.rcss` / `.sglobalcss` 级联选择器模型。

## UI 编辑器面板与能力

| 面板 | 内容 |
| --- | --- |
| Design | 实时 `NativeUiCanvas` 画布，支持独立瞬态 Preview 分辨率（`720p`/`1080p`/`1440p`/`Wide`/`Portrait` 及自定义 `PreviewWidth`/`PreviewHeight`，基于 `.sui` `referenceSize` 呈现 DPI 等比效果而不改写源资产、不触发 dirty 且不影响 Runtime）、视口自适应 `Fit` / `1:1` 缩放、平移、`Preview` / `Design` 模式切换（`Preview` 模式自动实例化已注册 `ViewModelContract` 并由当前 `DesignSample` 预设初值、隐藏选中框以实时交互，并逐帧驱动 `UiController.OnTick` 与 `UiBehavior.OnTick`）与无重建流畅拖动/缩放（单次拖动合并为一条 Undo） |
| Palette | 仿 UE UMG 风格的搜索框 + 可折叠分类分组（`Panel`、`Common`、`Input`、`Primitives`、自定义 `[UiWidget]` 分类与自动扫描的 `User Created` 子 `.sui` 组件/C# 控件），统一展示图标、名称与分类徽标（点击 `User Created` 下的 `.sui` 一键创建 `WidgetUse`，自动检测循环引用） |
| Elements / Tree | 采用共享全宽 `UiTreeView` / `UiTreeProjection` 呈现层级缩进树（折叠、搜索、上移/下移、复制、删除与 Ref 跳转），显示 `· [C# Bound]`（控制器绑定槽位）与 `· [N Behavior]` 徽标；唯一 `id` 校验，重复 ID 为 error 并阻止保存 |
| Inspector | 编辑 `name`、`styleId`、`visible`、`enabled`、`controller` 下拉选择与一键 `Create Missing Bound Widgets`、`slot` 布局模式（`Auto`/`Fixed`/`Fill`/`Percent`、对齐、边距）、容器间距/对齐、控件文本/数值、`Behaviors` 组件列表的增删与 `[UiProperty]` 编辑、子 `.sui` (`WidgetUse`) 声明参数及子控制器 `[UiProperty]` 覆写与动态绑定、`[UiWidget]` `[UiProperty]`、有限 `localStyle` 与单向/双向 `bindings` / `command` |
| Samples & ViewModel | 切换 `designSamples` 预览样本数据并检查 `[UiViewModel]`、`[UiController]` 与 `[UiBehavior]` 契约；`ProjectCook` 发布时会静态校验并在打包产物中剥离 `designSamples` |
| Diagnostics | 显示解析、引用、样式缺失与绑定契约诊断；`error` 级别会阻止 Save |
| Source | 当前序列化 JSON 文本（含未保存修改），原子写入前重新校验完整 schema 与源文件哈希 |

## `.sui` Schema v2 与无选择器样式约束

- **封闭容器**：只允许 `Canvas`、`HorizontalStack`、`VerticalStack`、`Overlay` 与 `ScrollView`。
- **无 CSS 选择器**：控件只能引用 `.suistyle` 中的显式 `styleId`（叠加少量受控 `localStyle` 覆盖），不再依赖后代选择器、通配符或伪类覆盖外部面板。
- **Theme / Style 预览**：`UiThemeAssetEditorInstance` 与 `UiStyleAssetEditorInstance` 均在左侧 `Preview` 面板通过 `UiHost` 实时渲染样例控件及其五态/Token 效果（`.suistyle` 左侧 Preset 列表复用 `UiTreeView` 统一行样式），启用面板派生标记缓存，支持 Undo/Redo 与原子 Save。
- **扩展入口**：通过 `EditorAssetOpenContext.CreateCanvasHost(slotId)` 与 `UpdateCanvasHost` 可在自定义资产编辑器内挂载同等保留态 UI 画布，无需接触内部 `EditorRuntime`。

## 验证

```powershell
dotnet run --no-build --project Tools/McpUiValidation/SharpEngine.McpUiValidation.csproj -- Debug --ui-editor-only
dotnet run --no-build --project Tools/McpUiValidation/SharpEngine.McpUiValidation.csproj -- Debug --asset-editors-only
```

- `--ui-editor-only` 通过真实 MCP `ui.pointer` / `ui.key` 创建与选择控件、编辑布局/样式属性、验证画布与属性联动并核对原子 Save 后的源文件。
- `--asset-editors-only` 覆盖 `.suitheme` 与 `.suistyle` 资产编辑器的 Token/Preset 修改、Undo/Redo 与原子保存。
