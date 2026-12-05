# 运行时 UI：代码选择界面

游戏运行时显示的界面由**项目代码**决定，界面本身是完全托管的纯 C# 保留态 UI（`SharpEngine.UI`），核心资产为 `.sui`（schema v2）、`.suitheme` 与 `.suistyle`。Game 运行时不依赖 RmlUi，所有绘制指令由 `UiHost` 生成并通过原生 API v23 经 `NativeUiCanvas` 与 FreeType `UiFontAtlas` 在 OpenGL、Vulkan 与 Offscreen 后端统一光栅化呈现。

## 为什么要由代码选择

Runtime Module 在自己的 `Startup` 里声明要呈现哪个 UI 文档资产及绑定的 ViewModel：

```csharp
using SharpEngine.Modules;
using SharpEngine.UI;

public sealed class GameUiModule : ISharpEngineModule
{
    private IUiRuntime? Ui;

    public void Startup(ModuleContext Context)
    {
        Ui = Context.Ui;
        if (Ui is null)
        {
            return;
        }

        var Result = Ui.ShowScreen("project://ui/main");
        if (!Result.Success)
        {
            Context.Logger.Warning($"[{Result.Code}] {Result.Message}");
        }
    }

    public void Shutdown()
    {
        Ui?.ClearScreen();
        Ui = null;
    }
}
```

也可以传入项目 ViewModel 或自定义 Slot 控件：

```csharp
Ui.ShowScreen(new UiScreenRequest(
    "project://ui/hud",
    ViewModel: new HudViewModel(),
    WidgetSlots: new Dictionary<string, UiWidget>
    {
        ["StatusSlot"] = CustomStatusPanel,
    }));
```

## 数据驱动、封闭容器与无选择器样式

- **封闭 5 类布局容器**：`.sui` v2 节点图仅支持 `Canvas`、`HorizontalStack`、`VerticalStack`、`Overlay` 与 `ScrollView`，子项通过 `UiLayoutSlot`（`widthMode`/`heightMode`：`Auto`、`Fixed`、`Fill`、`Percent` 与对齐/边距）明确布局语义。
- **分辨率无关 DPI 等比缩放（`ReferenceSize`）**：`.sui` 文档的 `referenceSize`（默认 `1280x720`）经 `NativeUiScreenHost` 传入 `UiHost.ReferenceSize`。当游戏运行窗口分辨率变化时，`UiHost.EffectiveScale` 按 `min(viewportWidth / refW, viewportHeight / refH)` 计算等比缩放系数，控件保留逻辑参考坐标系尺寸排版，同时物理绘制顶点、FreeType 字形光栅化分辨率、指针坐标反向映射与 `DescribeHostJson` 输出的 `contentScale` / `bounds` / `clip` 同步等比缩放，避免因窗口切换导致 HUD 元素变小或文字糊化。
- **语义控件**：内置 `Panel`、`Text`、`Image`、`Button`、`TextInput`、`NumberInput`、`CheckBox`、`Select`、`Slider`、`ProgressBar`、`ColorPicker`、`TreeView`、`WidgetUse`、`Slot`、`If`、`Repeat` 与 `[UiWidget]` 自定义组件（`CustomWidget`）。
- **无 CSS 选择器 cascade**：样式完全结构化。`.suitheme`（`UiThemeAsset`）定义颜色、圆角、字体与字号 Token；`.suistyle`（`UiStyleAsset`）按 `styleId` 定义控件的 `Normal`/`Hovered`/`Pressed`/`Disabled`/`Focused` 外观并引用 Theme Token；节点仅通过 `styleId` 和受限的 `localStyle` 取值，杜绝复杂后代/属性选择器。
- **编译期 MVVM 绑定**：使用 `[UiViewModel("...")]`、`[UiProperty]` 与 `[UiCommand]` 标注 ViewModel 类，`SharpEngine.ComponentGenerator`（`UiViewModelGenerator`）在编译期生成无反射访问器与 `UiViewModelRegistry` 注册，并通过 `UiScreenInstantiator` / `UiBindingSession` 实时同步 UI 状态与命令调用。
- **Cook 剥离编辑器预览样本**：`.sui` 中的 `designSamples` 仅供 UI 编辑器预览使用；执行 `ProjectCook` 时会自动校验可到达的 `.sui`/`.suitheme`/`.suistyle`/字体与图片资源，并剥离 `designSamples`。

## 宿主呈现边界

`IUiScreenHost`（`NativeUiScreenHost`）实现运行时单画布呈现：

| 成员 | 说明 |
| --- | --- |
| `ShowScreen(string AssetId)` | 加载项目 `.sui` 资产、构建保留态控件树并替换当前屏幕 |
| `ShowScreen(UiScreenRequest)` | 带运行时 `ViewModel` / `Values` / `WidgetSlots` 呈现屏幕 |
| `HandleScreenAction(string Action)` | 将控件或兼容动作路由到当前会话处理 |
| `ClearScreen()` | 卸载当前屏幕并清空提交的 `NativeUiCanvas` 绘制列表 |
| `ActiveScreenId` | 当前呈现的资产 URI；瞬态状态，不写入项目资产 |

Editor Shell 不作为 Game Runtime 屏幕使用（Editor 仅内部宿主桌面壳仍使用自身内部 UI），因此在无 Game 屏幕宿主的上下文中 `ShowScreen` 会返回 `UI_SCREEN_UNAVAILABLE`。

## 验证

```powershell
dotnet run --no-build --project Tools/McpUiValidation/SharpEngine.McpUiValidation.csproj -- Debug --game-ui-only
dotnet run --project Tools/CookValidation/SharpEngine.CookValidation.csproj
```

- `--game-ui-only` 启动真实 Game 进程（OpenGL、Vulkan 与 `--render-offscreen` 均可用）并通过 `ui.describe` / `ui.pointer` / `ui.key` 与同帧 PNG 验证保留态 `.sui` 屏幕、`WidgetUse` 组件复用、MVVM 绑定、数值提交与色盘交互。
- `CookValidation` 验证 `designSamples` 在发布包中被正确剥离及所有 UI 引用完整性检查。
