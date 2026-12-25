using System.Buffers.Binary;
using System.IO;
using System.Text;
using System.Text.Json.Nodes;
using SharpEngine.Assets;
using SharpEngine.Editor;
using SharpEngine.Editor.Layout;
using SharpEngine.Logging;
using SharpEngine.UI;

namespace SharpEngine.EditorValidation;

internal static class UiEditorToolsConsolidationValidation
{
    public static void Run(
        string EngineRoot,
        string TempProjectRoot,
        EditorRuntime LiveRuntime,
        Action<bool, string> Check)
    {
        UiControllerRegistry.RegisterAssembly(typeof(EditorRuntime).Assembly);
        UiBehaviorRegistry.RegisterAssembly(typeof(EditorRuntime).Assembly);

        ValidateHostClearingPopupAndEsc();
        ValidateSplitPanelSuiAndDrag();
        ValidateListViewAndScrollClipAndTextInput();
        ValidateBuiltInToolDocumentsAndRuntime(EngineRoot, TempProjectRoot, LiveRuntime, Check);
        return;

        void ValidateHostClearingPopupAndEsc()
        {
            var Host = new UiHost("main", "val.slot.popup");
            var ContextFired = false;
            var InvokedAction = false;

            var Button = new ButtonWidget
            {
                Id = "popup-target-btn",
                Text = "Target",
                Slot = new UiLayoutSlot
                {
                    Width = UiAxisSize.Fixed(140.0f),
                    Height = UiAxisSize.Fixed(36.0f),
                    OffsetX = 20.0f,
                    OffsetY = 20.0f,
                },
            };
            Button.ContextMenuRequested += (X, Y) =>
            {
                ContextFired = true;
                return
                [
                    new UiPopupMenuItem("Invoke Action", () => InvokedAction = true),
                ];
            };

            var Root = new CanvasWidget
            {
                Slot = new UiLayoutSlot
                {
                    Width = UiAxisSize.Fill(),
                    Height = UiAxisSize.Fill(),
                },
            };
            Root.AddChild(Button);
            Host.Root = Root;
            Host.Update(0.016f, 400.0f, 300.0f);

            bool Handled;
            string Fragment;
            Host.DispatchPointer(1, 50, 35, 2, 2, 0, 0.0f, 0.0f, string.Empty, out Handled, out Fragment);
            Host.DispatchPointer(2, 50, 35, 2, 0, 0, 0.0f, 0.0f, string.Empty, out Handled, out Fragment);
            Check(ContextFired && Host.ActivePopup is UiPopupMenuWidget,
                "Consolidation: Right-click opens UiPopupMenu context menu at requested position");

            Host.Focus(null);
            Host.DispatchKey(0, 0x1B, 0, string.Empty, out Handled, out Fragment);
            Check(Handled && Host.ActivePopup is null,
                "Consolidation: Global Escape dismisses active popup even when Focused widget is null");

            Host.DispatchPointer(1, 50, 35, 2, 2, 0, 0.0f, 0.0f, string.Empty, out Handled, out Fragment);
            Host.DispatchPointer(2, 50, 35, 2, 0, 0, 0.0f, 0.0f, string.Empty, out Handled, out Fragment);
            var ActivePopup = Host.ActivePopup as UiPopupMenuWidget;
            var ItemClickX = ActivePopup is null ? 60.0f : ActivePopup.ArrangedBounds.X + 24.0f;
            var ItemClickY = ActivePopup is null ? 50.0f : ActivePopup.ArrangedBounds.Y + 14.0f;
            Host.DispatchPointer(1, (int)ItemClickX, (int)ItemClickY, 1, 1, 0, 0.0f, 0.0f, string.Empty, out Handled, out Fragment);
            Host.DispatchPointer(2, (int)ItemClickX, (int)ItemClickY, 1, 0, 0, 0.0f, 0.0f, string.Empty, out Handled, out Fragment);
            Check(InvokedAction && Host.ActivePopup is null,
                "Consolidation: Clicking UiPopupMenu item executes handler and closes popup");

            Host.HostId = "floating-1";
            Check(string.Equals(Host.HostId, "floating-1", StringComparison.Ordinal),
                "Consolidation: UiHost HostId reassignment clears previous host and updates HostId cleanly");
            Host.ClearNativeSubmission();
        }

        void ValidateSplitPanelSuiAndDrag()
        {
            var Doc = UiDocumentAsset.Parse(
                """
                {
                  "$schema": "https://sharpengine.dev/schemas/ui-document-v2.json",
                  "schemaVersion": 2,
                  "name": "SplitProbe",
                  "referenceSize": { "width": 500, "height": 300 },
                  "root": {
                    "id": "split-root",
                    "type": "SplitPanel",
                    "slot": { "widthMode": "Fill", "width": 1, "heightMode": "Fill", "height": 1 },
                    "props": {
                      "orientation": "horizontal",
                      "splitRatio": 0.4,
                      "minFirstSize": 100,
                      "minSecondSize": 120
                    },
                    "children": [
                      { "id": "pane-a", "type": "Panel", "slot": { "widthMode": "Fill", "width": 1, "heightMode": "Fill", "height": 1 } },
                      { "id": "pane-b", "type": "Panel", "slot": { "widthMode": "Fill", "width": 1, "heightMode": "Fill", "height": 1 } }
                    ]
                  }
                }
                """,
                "SplitProbe.sui");
            var RoundTripped = UiDocumentAsset.Parse(Doc.Serialize(), "SplitProbe.roundtrip.sui");
            Check(string.Equals(RoundTripped.Root.Type, "SplitPanel", StringComparison.Ordinal) &&
                  string.Equals(RoundTripped.Root.Props.Orientation, "horizontal", StringComparison.Ordinal) &&
                  MathF.Abs((RoundTripped.Root.Props.SplitRatio ?? 0.0f) - 0.4f) < 0.01f,
                "Consolidation: SplitPanel serializes and parses cleanly across .sui schema v2");

            var Assets = AssetRegistry.Load(EngineRoot, null);
            var Instantiator = new UiScreenInstantiator(Assets);
            using var Instance = Instantiator.Instantiate(RoundTripped);
            var Host = new UiHost("main", "val.slot.split");
            Host.Root = Instance.Root;
            Host.Update(0.016f, 506.0f, 300.0f);

            var Split = Host.FindById("split-root") as SplitPanelWidget;
            var PaneA = Host.FindById("pane-a");
            var PaneB = Host.FindById("pane-b");
            Check(Split is not null && PaneA is not null && PaneB is not null &&
                  MathF.Abs(PaneA.ArrangedBounds.Width - 200.0f) < 1.5f &&
                  MathF.Abs(PaneB.ArrangedBounds.Width - 300.0f) < 1.5f,
                "Consolidation: SplitPanel arranges child panes accurately according to splitRatio");

            var InitialRatio = Split?.SplitRatio ?? 0.0f;
            var SplitterX = PaneA is null ? 203.0f : PaneA.ArrangedBounds.Right + 3.0f;
            bool Handled;
            string Fragment;
            Host.DispatchPointer(1, (int)SplitterX, 150, 1, 1, 0, 0.0f, 0.0f, string.Empty, out Handled, out Fragment);
            Host.DispatchPointer(0, (int)SplitterX + 60, 150, 0, 1, 0, 0.0f, 0.0f, string.Empty, out Handled, out Fragment);
            Host.DispatchPointer(2, (int)SplitterX + 60, 150, 1, 0, 0, 0.0f, 0.0f, string.Empty, out Handled, out Fragment);
            Check(Split is not null && Split.SplitRatio > InitialRatio + 0.08f,
                "Consolidation: Pointer drag on SplitPanel splitter updates SplitRatio interactively");

            if (Split is not null)
            {
                Split.Vertical = true;
                Host.Update(0.016f, 506.0f, 300.0f);
                Check(PaneA is not null && PaneB is not null &&
                      PaneB.ArrangedBounds.Y > PaneA.ArrangedBounds.Bottom &&
                      PaneB.ArrangedBounds.Height >= 119.5f,
                    "Consolidation: Vertical SplitPanel arranges top/bottom panes respecting MinSecondSize");
            }
        }

        void ValidateListViewAndScrollClipAndTextInput()
        {
            var Doc = UiDocumentAsset.Parse(
                """
                {
                  "$schema": "https://sharpengine.dev/schemas/ui-document-v2.json",
                  "schemaVersion": 2,
                  "name": "ControlsProbe",
                  "referenceSize": { "width": 500, "height": 400 },
                  "root": {
                    "id": "ctrl-root",
                    "type": "VerticalStack",
                    "slot": { "widthMode": "Fill", "width": 1, "heightMode": "Fill", "height": 1 },
                    "props": { "gap": 8 },
                    "children": [
                      {
                        "id": "probe-input",
                        "type": "TextInput",
                        "slot": { "widthMode": "Fill", "width": 1, "heightMode": "Fixed", "height": 30 },
                        "props": { "placeholder": "Prompt" }
                      },
                      {
                        "id": "probe-scroll",
                        "type": "ScrollView",
                        "slot": { "widthMode": "Fill", "width": 1, "heightMode": "Fixed", "height": 90, "clipContent": false },
                        "children": [
                          { "id": "probe-scroll-tall", "type": "Panel", "slot": { "widthMode": "Fill", "width": 1, "heightMode": "Fixed", "height": 220 } }
                        ]
                      },
                      {
                        "id": "probe-list",
                        "type": "ListView",
                        "slot": { "widthMode": "Fill", "width": 1, "heightMode": "Fill", "height": 1, "clipContent": false },
                        "props": { "itemHeight": 24, "gap": 2 }
                      }
                    ]
                  }
                }
                """,
                "ControlsProbe.sui");
            var Assets = AssetRegistry.Load(EngineRoot, null);
            var Instantiator = new UiScreenInstantiator(Assets);
            using var Instance = Instantiator.Instantiate(Doc);
            var Host = new UiHost("main", "val.slot.controls");
            Host.Root = Instance.Root;

            var Scroll = Host.FindById("probe-scroll") as ScrollViewWidget;
            var List = Host.FindById("probe-list") as ListViewWidget;
            var Input = Host.FindById("probe-input") as TextInputWidget;
            Check(Scroll is not null && Scroll.Slot.ClipContent &&
                  List is not null && List.Slot.ClipContent,
                "Consolidation: ScrollView and ListView enforce ClipContent=true when instantiated from .sui");

            if (List is not null)
            {
                var Items = new List<object?>();
                for (var I = 0; I < 60; I++)
                {
                    Items.Add($"Entry {I:D2}");
                }
                List.Items = Items;
                var DoubleClickedIndex = -1;
                List.ItemDoubleClicked += (Index, _) => DoubleClickedIndex = Index;
                List.ScrollToEnd();
                Host.Update(0.016f, 500.0f, 360.0f);
                Check(List.ScrollOffset > 500.0f,
                    "Consolidation: ListView.ScrollToEnd scrolls to the bottom of populated items");

                List.SelectedIndex = 0;
                List.ScrollIntoView(0);
                Host.Update(0.016f, 500.0f, 360.0f);
                Host.Focus(List);
                bool Handled;
                string Fragment;
                Host.DispatchKey(0, 0x28, 0, string.Empty, out Handled, out Fragment);
                Check(Handled && List.SelectedIndex == 1,
                    "Consolidation: ListView Down key moves selection down");

                var ClickX = List.ArrangedBounds.X + 30.0f;
                var ClickY = List.ArrangedBounds.Y + List.Padding.Top + 10.0f;
                Host.DispatchPointer(1, (int)ClickX, (int)ClickY, 1, 1, 0, 0.0f, 0.0f, string.Empty, out Handled, out Fragment);
                Host.DispatchPointer(2, (int)ClickX, (int)ClickY, 1, 0, 0, 0.0f, 0.0f, string.Empty, out Handled, out Fragment);
                Host.DispatchPointer(1, (int)ClickX, (int)ClickY, 1, 1, 0, 0.0f, 0.0f, string.Empty, out Handled, out Fragment);
                Host.DispatchPointer(2, (int)ClickX, (int)ClickY, 1, 0, 0, 0.0f, 0.0f, string.Empty, out Handled, out Fragment);
                Check(DoubleClickedIndex >= 0,
                    "Consolidation: Rapid double-click on ListView row fires ItemDoubleClicked");
            }

            if (Input is not null)
            {
                var InterceptedTab = false;
                var SubmittedValue = string.Empty;
                Input.KeepFocusOnSubmit = true;
                Input.KeyDownInterceptor = (KeyCode, _) =>
                {
                    if (KeyCode == 0x09)
                    {
                        InterceptedTab = true;
                        Input.SetText("help");
                        return true;
                    }
                    return false;
                };
                Input.Submitted += Value =>
                {
                    SubmittedValue = Value;
                    Input.SetText(string.Empty);
                };

                Host.Focus(Input);
                bool Handled;
                string Fragment;
                Host.DispatchKey(0, 0x09, 0, string.Empty, out Handled, out Fragment);
                Check(InterceptedTab && string.Equals(Input.DraftText, "help", StringComparison.Ordinal),
                    "Consolidation: TextInput KeyDownInterceptor handles Tab autocomplete without shifting focus");

                Host.DispatchKey(0, 0x0D, 0, string.Empty, out Handled, out Fragment);
                Check(string.Equals(SubmittedValue, "help", StringComparison.Ordinal) &&
                      string.Equals(Input.Value, string.Empty, StringComparison.Ordinal) &&
                      ReferenceEquals(Host.Focused, Input),
                    "Consolidation: TextInput Submitted clears prompt via SetText while KeepFocusOnSubmit preserves focus");
            }
        }

        void ValidateBuiltInToolDocumentsAndRuntime(
            string EngineRootPath,
            string ProjectRootPath,
            EditorRuntime Runtime,
            Action<bool, string> AssertCheck)
        {
            AssertCheck(!Runtime.Commands.Commands.Any(Cmd => string.Equals(Cmd.Id, "editor.input-demo", StringComparison.OrdinalIgnoreCase)),
                "Consolidation: Legacy Input Routing Demo command has been removed from EditorRuntime");
            AssertCheck(Runtime.Commands.Commands.Any(Cmd => string.Equals(Cmd.Id, "view.pane.stats-profiler", StringComparison.Ordinal)),
                "Consolidation: View > Panes > Statistics & Profiler command is registered");

            var Assets = Runtime.GetAssetRegistryOrFallback();
            var Instantiator = new UiScreenInstantiator(Assets);
            foreach (var DocFile in new[] { "CommandConsole.sui", "OutputLog.sui", "StatsProfiler.sui", "SceneHierarchy.sui", "ContentManager.sui", "Inspector.sui" })
            {
                var DiskPath = Path.Combine(EngineRootPath, "Content", "UI", "Editor", DocFile);
                AssertCheck(File.Exists(DiskPath), $"Consolidation: Built-in tool UI document exists on disk ({DocFile})");
                var Doc = UiDocumentAsset.Parse(File.ReadAllText(DiskPath), DiskPath);
                using var Instance = Instantiator.Instantiate(Doc);
                AssertCheck(Instance.Diagnostics.Count == 0 && Instance.RootController is not null,
                    $"Consolidation: {DocFile} instantiates with bound [UiController] and zero diagnostics");
            }

            var ConsoleController = Runtime.BuiltInRetainedTools.CommandConsole;
            var LogController = Runtime.BuiltInRetainedTools.OutputLog;
            AssertCheck(ConsoleController is not null && LogController is not null,
                "Consolidation: EditorRuntime mounts retained CommandConsole and OutputLog controllers");

            if (ConsoleController is not null)
            {
                var BeforeCount = ConsoleController.TranscriptEntries.Count;
                ConsoleController.ExecuteCommandText("help");
                Check(ConsoleController.TranscriptEntries.Count > BeforeCount,
                    "Consolidation: Executing 'help' in CommandConsole appends transcript output");

                ConsoleController.ExecuteCommandText("stat");
                Runtime.Update(0.016f);
                Check(Runtime.IsPaneVisibleInternal("stats-profiler"),
                    "Consolidation: Executing 'stat' in CommandConsole opens Statistics & Profiler pane");

                var StatsController = Runtime.BuiltInRetainedTools.StatsProfiler;
                AssertCheck(StatsController is not null && StatsController.BreakdownRows.Count > 0,
                    "Consolidation: Statistics & Profiler populates KPI and Overview breakdown rows when opened");
                if (StatsController is not null)
                {
                    StatsController.SwitchTab("GPU & Cache");
                    Runtime.Update(0.016f);
                    Check(string.Equals(StatsController.CurrentTab, "GPU & Cache", StringComparison.Ordinal) &&
                          StatsController.BreakdownRows.Any(R => R.Key.Contains("GPU Scene", StringComparison.Ordinal)),
                        "Consolidation: Switching Statistics & Profiler tab updates GPU & Cache telemetry metrics");

                    StatsController.SwitchTab("World & UI");
                    Runtime.Update(0.016f);
                    Check(string.Equals(StatsController.CurrentTab, "World & UI", StringComparison.Ordinal) &&
                          StatsController.BreakdownRows.Any(R => R.Key.Contains("World", StringComparison.Ordinal)),
                        "Consolidation: Switching Statistics & Profiler tab updates World & UI telemetry metrics");
                }

                ConsoleController.ExecuteCommandText("clear");
                Check(ConsoleController.TranscriptEntries.Count == 0,
                    "Consolidation: Executing 'clear' empties CommandConsole transcript");
            }

            if (LogController is not null)
            {
                SharpLog.Info("ConsolidationTestCat", "consolidation info probe");
                SharpLog.Warning("ConsolidationTestCat", "consolidation warning probe");
                SharpLog.Error("ConsolidationOtherCat", "consolidation error probe");
                Runtime.Update(0.016f);

                var AllCount = LogController.FilteredEntryCount;
                Check(AllCount >= 3,
                    "Consolidation: OutputLog receives newly drained runtime log events");

                LogController.SetCategoryFilter("ConsolidationTestCat");
                Check(LogController.FilteredEntryCount == 2,
                    "Consolidation: OutputLog category filter narrows visible records cleanly");

                LogController.SetSeverityFilter(false, true, true, false);
                Check(LogController.FilteredEntryCount == 1,
                    "Consolidation: OutputLog severity filter toggles Warning/Info visibility");

                LogController.SetSearchQuery("warning probe");
                Check(LogController.FilteredEntryCount == 1,
                    "Consolidation: OutputLog text search filter matches filtered records");

                LogController.ResetFilters();
                Check(LogController.FilteredEntryCount >= AllCount,
                    "Consolidation: OutputLog ResetFilters restores all captured records");
            }

            ValidateSceneHierarchyAndContentManagerTools(Runtime, AssertCheck);
            ValidateInspectorTool(Runtime, AssertCheck);
            ValidateMilestoneFAssetEditorsRetainedUi(EngineRootPath, ProjectRootPath, Runtime, AssertCheck);
            ValidateMilestoneGUiDocumentEditorRetainedUi(ProjectRootPath, Runtime, AssertCheck);
        }

        void ValidateMilestoneFAssetEditorsRetainedUi(
            string EngineRootDir,
            string TempRootDir,
            EditorRuntime LiveEditorRuntime,
            Action<bool, string> AssertCheck)
        {
            var MilestoneFDir = Path.Combine(TempRootDir, "MilestoneFRetainedEditors");
            Directory.CreateDirectory(MilestoneFDir);
            var Registry = LiveEditorRuntime.Assets;
            AssertCheck(Registry is not null,
                "MilestoneF: EditorRuntime exposes AssetRegistry for asset editor verification");
            if (Registry is null)
            {
                return;
            }

            // 1. Material Asset Editor: narrow-240px Retained UI layout & read-only material-color-r/g/b/a contract + writable sync
            var EngineMaterial = Registry.Assets.FirstOrDefault(Asset =>
                Asset.Exists &&
                Asset.Source == AssetSource.Engine &&
                string.Equals(Asset.Type, "Material", StringComparison.OrdinalIgnoreCase));
            AssertCheck(EngineMaterial is not null,
                "MilestoneF: Engine AssetRegistry contains a read-only Engine Material asset");
            if (EngineMaterial is not null)
            {
                var EngineMaterialPath = Registry.ResolvePath(EngineMaterial);
                AssertCheck(!string.IsNullOrEmpty(EngineMaterialPath),
                    "MilestoneF: Engine Material asset resolves to a file path");
                if (string.IsNullOrEmpty(EngineMaterialPath))
                {
                    return;
                }
                var ReadOnlyContext = new EditorAssetOpenContext(
                    LiveEditorRuntime,
                    EngineMaterial,
                    EngineMaterialPath,
                    "material-editor",
                    "val-mf-material-ro");
                using var ReadOnlyMaterialEditor = new MaterialAssetEditorInstance(ReadOnlyContext);
                ReadOnlyMaterialEditor.Update(0.016f);

                var DetailsHost = ReadOnlyMaterialEditor.GetPaneUiHost("details");
                var SourceHost = ReadOnlyMaterialEditor.GetPaneUiHost("source");
                var DiagnosticsHost = ReadOnlyMaterialEditor.GetPaneUiHost("diagnostics");
                var DetailsMarkup = ReadOnlyMaterialEditor.BuildPaneMarkup("details");
                AssertCheck(DetailsHost is not null && DetailsHost.Root is not null &&
                      SourceHost is not null && SourceHost.Root is not null &&
                      DiagnosticsHost is not null && DiagnosticsHost.Root is not null &&
                      DetailsMarkup.Contains("data-native-ui-canvas=\"material-editor:val-mf-material-ro:details\"", StringComparison.Ordinal),
                    "MilestoneF: Read-only MaterialAssetEditorInstance registers details/source/diagnostics Retained UI panes");

                if (DetailsHost is not null)
                {
                    DetailsHost.Update(0.016f, 240.0f, 540.0f);
                    var ColorChannelIds = new[]
                    {
                        "material-color-r",
                        "material-color-g",
                        "material-color-b",
                        "material-color-a",
                    };
                    var AllReadOnlyChannelsValid = true;
                    var AllChannelsFit240 = true;
                    for (var Index = 0; Index < ColorChannelIds.Length; Index++)
                    {
                        var ChannelInput = DetailsHost.FindById(ColorChannelIds[Index]) as TextInputWidget;
                        if (ChannelInput is null ||
                            ChannelInput.Enabled ||
                            ChannelInput.Focusable ||
                            !string.IsNullOrEmpty(ChannelInput.ActionName) ||
                            ChannelInput.Value is null)
                        {
                            AllReadOnlyChannelsValid = false;
                        }
                        if (ChannelInput is null ||
                            ChannelInput.ArrangedBounds.Width <= 10.0f ||
                            ChannelInput.ArrangedBounds.Right > 240.5f)
                        {
                            AllChannelsFit240 = false;
                        }
                    }

                    var ShaderInput = DetailsHost.FindById("material-shader") as TextInputWidget;
                    var BlendSelect = DetailsHost.FindById("material-blend-mode") as SelectWidget;
                    AssertCheck(AllReadOnlyChannelsValid &&
                          ShaderInput is not null && !ShaderInput.Enabled && !ShaderInput.Focusable && string.IsNullOrEmpty(ShaderInput.ActionName) &&
                          BlendSelect is not null && !BlendSelect.Enabled && !BlendSelect.Focusable && string.IsNullOrEmpty(BlendSelect.ActionName),
                        "MilestoneF: Read-only Material enforces Enabled=false, Focusable=false, ActionName=\"\", non-null Value on material-color-r/g/b/a and fields");
                    AssertCheck(AllChannelsFit240 &&
                          ShaderInput is not null && ShaderInput.ArrangedBounds.Right <= 240.5f &&
                          BlendSelect is not null && BlendSelect.ArrangedBounds.Right <= 240.5f,
                        "MilestoneF: Material Retained UI fits narrow 240px pane without horizontal clipping");
                }

                var WritableMaterialPath = Path.Combine(MilestoneFDir, "WritableProbe.smaterial");
                File.Copy(EngineMaterialPath, WritableMaterialPath, true);
                var WritableMaterialDescriptor = new AssetDescriptor
                {
                    Id = "project://materials/mf-writable-probe",
                    Type = "Material",
                    Name = "WritableProbe",
                    RelativePath = "Materials/WritableProbe.smaterial",
                    Source = AssetSource.Project,
                };
                var WritableContext = new EditorAssetOpenContext(
                    LiveEditorRuntime,
                    WritableMaterialDescriptor,
                    WritableMaterialPath,
                    "material-editor",
                    "val-mf-material-rw");
                using var WritableMaterialEditor = new MaterialAssetEditorInstance(WritableContext);
                WritableMaterialEditor.Update(0.016f);
                var WritableDetails = WritableMaterialEditor.GetPaneUiHost("details");
                var ColorR = WritableDetails?.FindById("material-color-r") as TextInputWidget;
                WritableMaterialEditor.TryHandleAction("editor.material-field:metallic:0.75");
                WritableMaterialEditor.Update(0.016f);
                var MetallicAfter = WritableDetails?.FindById("material-metallic") as TextInputWidget;
                AssertCheck(ColorR is not null && ColorR.Enabled && ColorR.Focusable &&
                      string.Equals(ColorR.ActionName, "editor.material-field:color-r:", StringComparison.Ordinal) &&
                      WritableMaterialEditor.IsDirty &&
                      MetallicAfter is not null && string.Equals(MetallicAfter.Value, "0.75", StringComparison.Ordinal),
                    "MilestoneF: Writable MaterialAssetEditorInstance enables interactive inputs and syncs Retained UI on edit");
            }

            // 2. UI Theme Asset Editor: Retained UI pane registration, sync, and read-only guard
            var ThemePath = Path.Combine(MilestoneFDir, "ProbeTheme.suitheme");
            var ThemeAsset = UiThemeAsset.Create(
                "Milestone F Theme",
                new Dictionary<string, string>(StringComparer.Ordinal)
                {
                    ["bg.panel"] = "#22262EFF",
                    ["text.primary"] = "#E6EDF3FF",
                },
                new Dictionary<string, float>(StringComparer.Ordinal)
                {
                    ["body"] = 13.0f,
                },
                new Dictionary<string, float>(StringComparer.Ordinal)
                {
                    ["md"] = 6.0f,
                },
                new Dictionary<string, float>(StringComparer.Ordinal)
                {
                    ["md"] = 8.0f,
                });
            File.WriteAllText(ThemePath, ThemeAsset.Serialize());
            var ThemeDescriptor = new AssetDescriptor
            {
                Id = "project://ui/mf-probe-theme",
                Type = UiThemeAsset.AssetType,
                Name = "Milestone F Theme",
                RelativePath = "UI/ProbeTheme.suitheme",
                Source = AssetSource.Project,
            };
            using (var ThemeEditor = new UiThemeAssetEditorInstance(
                new EditorAssetOpenContext(LiveEditorRuntime, ThemeDescriptor, ThemePath, "ui-theme-editor", "val-mf-theme")))
            {
                ThemeEditor.Update(0.016f);
                var PreviewHost = ThemeEditor.GetPaneUiHost("preview");
                var TokensHost = ThemeEditor.GetPaneUiHost("tokens");
                var DiagHost = ThemeEditor.GetPaneUiHost("diagnostics");
                var SrcHost = ThemeEditor.GetPaneUiHost("source");
                var InitialColorCount = ThemeEditor.Describe()["colorCount"]!.GetValue<int>();
                ThemeEditor.ExecuteCommand("add-color");
                ThemeEditor.TryHandleAction("editor.uitheme-name:Updated Theme");
                ThemeEditor.Update(0.016f);
                var NameInput = TokensHost?.FindById("uiThemeNameInput") as TextInputWidget;
                var AddColorBtn = TokensHost?.FindById("uiThemeAddColor") as ButtonWidget;
                AssertCheck(PreviewHost is not null && PreviewHost.Root is not null &&
                      TokensHost is not null && TokensHost.Root is not null &&
                      DiagHost is not null && DiagHost.Root is not null &&
                      SrcHost is not null && SrcHost.Root is not null &&
                      AddColorBtn is not null &&
                      NameInput is not null && string.Equals(NameInput.Value, "Updated Theme", StringComparison.Ordinal) &&
                      ThemeEditor.Describe()["colorCount"]!.GetValue<int>() == InitialColorCount + 1,
                    "MilestoneF: UiThemeAssetEditorInstance registers preview/tokens/diagnostics/source Retained UI hosts and syncs edits");
            }

            // 3. UI Style Asset Editor: Retained UI pane registration & live sync
            var StylePath = Path.Combine(MilestoneFDir, "ProbeStyle.suistyle");
            var StyleAsset = UiStyleAsset.Create(
                "Milestone F Style",
                null,
                new Dictionary<string, UiStylePresetData>(StringComparer.Ordinal)
                {
                    ["button.primary"] = new UiStylePresetData
                    {
                        TargetKind = "Button",
                        Normal = new UiStyleStateData
                        {
                            Background = "#388BFDFF",
                            TextColor = "#FFFFFFFF",
                        },
                        CornerRadius = "4",
                        BorderThickness = 1.0f,
                    },
                });
            File.WriteAllText(StylePath, StyleAsset.Serialize());
            var StyleDescriptor = new AssetDescriptor
            {
                Id = "project://ui/mf-probe-style",
                Type = UiStyleAsset.AssetType,
                Name = "Milestone F Style",
                RelativePath = "UI/ProbeStyle.suistyle",
                Source = AssetSource.Project,
            };
            using (var StyleEditor = new UiStyleAssetEditorInstance(
                new EditorAssetOpenContext(LiveEditorRuntime, StyleDescriptor, StylePath, "ui-style-editor", "val-mf-style")))
            {
                StyleEditor.Update(0.016f);
                var PreviewHost = StyleEditor.GetPaneUiHost("preview");
                var PresetsHost = StyleEditor.GetPaneUiHost("presets");
                var InspectorHost = StyleEditor.GetPaneUiHost("inspector");
                var DiagHost = StyleEditor.GetPaneUiHost("diagnostics");
                var SrcHost = StyleEditor.GetPaneUiHost("source");
                StyleEditor.TryHandleAction("editor.uistyle-preview-mode:All");
                StyleEditor.TryHandleAction("editor.uistyle-name:Synced Style");
                StyleEditor.Update(0.016f);
                var StyleNameInput = PresetsHost?.FindById("uiStyleNameInput") as TextInputWidget;
                AssertCheck(PreviewHost is not null && PreviewHost.FindById("uiStylePreviewCanvas") is PanelWidget &&
                      PresetsHost is not null && PresetsHost.FindById("uiStylePresetSearch") is TextInputWidget &&
                      InspectorHost is not null && InspectorHost.FindById("uiStyleTab-Normal") is ButtonWidget &&
                      DiagHost is not null && DiagHost.Root is not null &&
                      SrcHost is not null && SrcHost.Root is not null &&
                      StyleNameInput is not null && string.Equals(StyleNameInput.Value, "Synced Style", StringComparison.Ordinal) &&
                      string.Equals(StyleEditor.Describe()["previewMode"]?.GetValue<string>(), "All", StringComparison.Ordinal),
                    "MilestoneF: UiStyleAssetEditorInstance registers all 5 Retained UI panes and syncs preview/presets/inspector");
            }

            // 4. Prefab Asset Editor: Retained UI TreeViewWidget hierarchy & details sync
            var SourcePrefab = Registry.Assets.FirstOrDefault(Asset =>
                Asset.Exists && string.Equals(Asset.Type, "Prefab", StringComparison.OrdinalIgnoreCase));
            AssertCheck(SourcePrefab is not null,
                "MilestoneF: AssetRegistry contains a Prefab asset for PrefabAssetEditorInstance verification");
            if (SourcePrefab is not null)
            {
                var SourcePrefabPath = Registry.ResolvePath(SourcePrefab);
                AssertCheck(!string.IsNullOrEmpty(SourcePrefabPath),
                    "MilestoneF: Prefab asset resolves to a file path");
                if (!string.IsNullOrEmpty(SourcePrefabPath))
                {
                    var WritablePrefabPath = Path.Combine(MilestoneFDir, "ProbePrefab.sprefab");
                    File.Copy(SourcePrefabPath, WritablePrefabPath, true);
                    var PrefabDescriptor = new AssetDescriptor
                    {
                        Id = "project://prefabs/mf-probe-prefab",
                        Type = "Prefab",
                        Name = "ProbePrefab",
                        RelativePath = "Prefabs/ProbePrefab.sprefab",
                        Source = AssetSource.Project,
                    };
                    using var PrefabEditor = new PrefabAssetEditorInstance(
                        new EditorAssetOpenContext(LiveEditorRuntime, PrefabDescriptor, WritablePrefabPath, "prefab-editor", "val-mf-prefab"));
                    PrefabEditor.Update(0.016f);
                    var HierarchyHost = PrefabEditor.GetPaneUiHost("hierarchy");
                    var DetailsHost = PrefabEditor.GetPaneUiHost("details");
                    var HierarchyTree = HierarchyHost?.FindById("prefabHierarchyTree") as TreeViewWidget;
                    var InitialRows = HierarchyTree?.Rows.Count ?? 0;
                    PrefabEditor.ExecuteCommand("add-entity");
                    PrefabEditor.Update(0.016f);
                    var EntityIdField = DetailsHost?.FindById("prefabEntityId") as TextInputWidget;
                    AssertCheck(HierarchyHost is not null && DetailsHost is not null &&
                          HierarchyTree is not null && InitialRows >= 1 &&
                          HierarchyTree.Rows.Count == InitialRows + 1 &&
                          EntityIdField is not null && !EntityIdField.Enabled && !string.IsNullOrEmpty(EntityIdField.Value),
                        "MilestoneF: PrefabAssetEditorInstance registers TreeViewWidget hierarchy and details Retained UI panes and syncs add-entity");
                }
            }

            // 5. Input Asset Editor: Retained UI panes & live sync
            var EngineInputContext = Registry.Assets.FirstOrDefault(Asset =>
                Asset.Exists && string.Equals(Asset.Type, "InputMappingContext", StringComparison.OrdinalIgnoreCase));
            AssertCheck(EngineInputContext is not null,
                "MilestoneF: AssetRegistry contains an InputMappingContext asset for InputAssetEditorInstance verification");
            if (EngineInputContext is not null)
            {
                var SourceInputPath = Registry.ResolvePath(EngineInputContext);
                AssertCheck(!string.IsNullOrEmpty(SourceInputPath),
                    "MilestoneF: InputMappingContext asset resolves to a file path");
                if (!string.IsNullOrEmpty(SourceInputPath))
                {
                    var WritableInputPath = Path.Combine(MilestoneFDir, "ProbeContext.sinputcontext");
                    var InputRootJson = JsonNode.Parse(File.ReadAllText(SourceInputPath))!.AsObject();
                    InputRootJson["contextId"] = "project://input/contexts/mf-probe-context";
                    File.WriteAllText(WritableInputPath, InputRootJson.ToJsonString());
                    var InputDescriptor = new AssetDescriptor
                    {
                        Id = "project://input/contexts/mf-probe-context",
                        Type = "InputMappingContext",
                        Name = "ProbeContext",
                        RelativePath = "Input/ProbeContext.sinputcontext",
                        Source = AssetSource.Project,
                    };
                    using var InputEditor = new InputAssetEditorInstance(
                        new EditorAssetOpenContext(LiveEditorRuntime, InputDescriptor, WritableInputPath, "input-context-editor", "val-mf-input"));
                    InputEditor.Update(0.016f);
                    var DetailsHost = InputEditor.GetPaneUiHost("details");
                    var BindingsHost = InputEditor.GetPaneUiHost("bindings");
                    var SummaryHost = InputEditor.GetPaneUiHost("summary");
                    var SourceHost = InputEditor.GetPaneUiHost("source");
                    var DiagHost = InputEditor.GetPaneUiHost("diagnostics");
                    InputEditor.TryHandleAction("editor.input-field:priority:42");
                    InputEditor.Update(0.016f);
                    var PriorityInput = DetailsHost?.FindById("inputPriority") as TextInputWidget;
                    var RouteSelect = DetailsHost?.FindById("inputRoute") as SelectWidget;
                    var ActiveCheck = DetailsHost?.FindById("inputToggle-editor.input-toggle-active") as CheckBoxWidget;
                    AssertCheck(DetailsHost is not null && BindingsHost is not null &&
                          SummaryHost is not null && SourceHost is not null && DiagHost is not null &&
                          RouteSelect is not null && ActiveCheck is not null &&
                          PriorityInput is not null && string.Equals(PriorityInput.Value, "42", StringComparison.Ordinal),
                        "MilestoneF: InputAssetEditorInstance registers all 5 Retained UI panes and syncs priority edits");
                }
            }

            // 6. Media Asset Editor (Texture & Audio): Retained UI panes, ImageWidget backdrop/reload & Waveform bars
            var BrandingPng = Path.Combine(EngineRootDir, "Resources", "Branding", "SharpEngine.png");
            AssertCheck(File.Exists(BrandingPng),
                "MilestoneF: Engine branding PNG exists for MediaAssetEditorInstance Texture verification");
            if (File.Exists(BrandingPng))
            {
                var TextureDescriptor = new AssetDescriptor
                {
                    Id = "project://textures/mf-probe-texture",
                    Type = "Texture",
                    Name = "SharpEngine.png",
                    RelativePath = "Textures/SharpEngine.png",
                    Source = AssetSource.Project,
                };
                using var TextureEditor = new MediaAssetEditorInstance(
                    new EditorAssetOpenContext(LiveEditorRuntime, TextureDescriptor, BrandingPng, "texture-editor", "val-mf-texture"));
                TextureEditor.Update(0.016f);
                var PreviewHost = TextureEditor.GetPaneUiHost("preview");
                var DetailsHost = TextureEditor.GetPaneUiHost("details");
                var TextureImage = PreviewHost?.FindById("texturePreviewImage") as ImageWidget;
                var InitialBackground = TextureEditor.Describe()["background"]?.GetValue<string>();
                TextureEditor.ExecuteCommand("background");
                TextureEditor.ExecuteCommand("reload");
                TextureEditor.Update(0.016f);
                var TextureImageAfterReload = PreviewHost?.FindById("texturePreviewImage") as ImageWidget;
                AssertCheck(PreviewHost is not null && DetailsHost is not null && DetailsHost.Root is not null &&
                      PreviewHost.FindById("texturePreview") is PanelWidget &&
                      TextureImage is not null && TextureImage.PreserveAspect && !string.IsNullOrEmpty(TextureImage.ImageAsset) &&
                      !string.Equals(InitialBackground, TextureEditor.Describe()["background"]?.GetValue<string>(), StringComparison.Ordinal) &&
                      TextureImageAfterReload is not null && !string.IsNullOrEmpty(TextureImageAfterReload.ImageAsset),
                    "MilestoneF: MediaAssetEditorInstance (Texture) renders Retained ImageWidget, toggles backdrop, and survives reload");
            }

            var ProbeWavPath = Path.Combine(MilestoneFDir, "ProbeTone.wav");
            WriteProbeWavFile(ProbeWavPath);
            var AudioDescriptor = new AssetDescriptor
            {
                Id = "project://audio/mf-probe-tone",
                Type = "Audio",
                Name = "ProbeTone.wav",
                RelativePath = "Audio/ProbeTone.wav",
                Source = AssetSource.Project,
            };
            using (var AudioEditor = new MediaAssetEditorInstance(
                new EditorAssetOpenContext(LiveEditorRuntime, AudioDescriptor, ProbeWavPath, "audio-editor", "val-mf-audio")))
            {
                AudioEditor.Update(0.016f);
                var PreviewHost = AudioEditor.GetPaneUiHost("preview");
                var DetailsHost = AudioEditor.GetPaneUiHost("details");
                var Waveform = PreviewHost?.FindById("audioWaveform") as HorizontalStackWidget;
                AssertCheck(PreviewHost is not null && DetailsHost is not null && DetailsHost.Root is not null &&
                      Waveform is not null && Waveform.Children.Count > 0,
                    "MilestoneF: MediaAssetEditorInstance (Audio) registers Retained UI preview/details panes and renders audioWaveform bars");
            }
        }

        void ValidateMilestoneGUiDocumentEditorRetainedUi(
            string TempRootDir,
            EditorRuntime LiveEditorRuntime,
            Action<bool, string> AssertCheck)
        {
            var MilestoneGDir = Path.Combine(TempRootDir, "MilestoneGRetainedUiDocEditor");
            Directory.CreateDirectory(MilestoneGDir);
            var Registry = LiveEditorRuntime.Assets;
            AssertCheck(Registry is not null,
                "MilestoneG: EditorRuntime exposes AssetRegistry for UI Document editor verification");
            if (Registry is null)
            {
                return;
            }

            // 1. Read-only Engine .sui document: all 6 Retained UI hosts, narrow layout safety, and read-only guards
            var EngineUiDoc = Registry.Assets.FirstOrDefault(Asset =>
                Asset.Exists &&
                Asset.Source == AssetSource.Engine &&
                string.Equals(Asset.Type, UiDocumentAsset.AssetType, StringComparison.OrdinalIgnoreCase));
            AssertCheck(EngineUiDoc is not null,
                "MilestoneG: Engine AssetRegistry contains a read-only Engine UiDocument asset");
            if (EngineUiDoc is not null)
            {
                var EngineUiDocPath = Registry.ResolvePath(EngineUiDoc);
                AssertCheck(!string.IsNullOrEmpty(EngineUiDocPath),
                    "MilestoneG: Engine UiDocument asset resolves to a file path");
                if (!string.IsNullOrEmpty(EngineUiDocPath))
                {
                    var ReadOnlyContext = new EditorAssetOpenContext(
                        LiveEditorRuntime,
                        EngineUiDoc,
                        EngineUiDocPath,
                        "ui-editor",
                        "val-mg-ui-ro");
                    using var ReadOnlyUiEditor = new UiAssetEditorInstance(ReadOnlyContext);
                    ReadOnlyUiEditor.Update(0.016f);

                    var DesignHost = ReadOnlyUiEditor.GetPaneUiHost("design");
                    var ElementsHost = ReadOnlyUiEditor.GetPaneUiHost("elements");
                    var ControlsHost = ReadOnlyUiEditor.GetPaneUiHost("controls");
                    var InspectorHost = ReadOnlyUiEditor.GetPaneUiHost("inspector");
                    var DiagnosticsHost = ReadOnlyUiEditor.GetPaneUiHost("diagnostics");
                    var SourceHost = ReadOnlyUiEditor.GetPaneUiHost("source");

                    var DesignMarkup = ReadOnlyUiEditor.BuildPaneMarkup("design");
                    var InspectorMarkup = ReadOnlyUiEditor.BuildPaneMarkup("inspector");
                    AssertCheck(
                        DesignHost is not null && DesignHost.Root is not null &&
                        ElementsHost is not null && ElementsHost.Root is not null &&
                        ControlsHost is not null && ControlsHost.Root is not null &&
                        InspectorHost is not null && InspectorHost.Root is not null &&
                        DiagnosticsHost is not null && DiagnosticsHost.Root is not null &&
                        SourceHost is not null && SourceHost.Root is not null &&
                        DesignMarkup.Contains("data-native-ui-canvas=\"ui-editor:val-mg-ui-ro\"", StringComparison.Ordinal) &&
                        InspectorMarkup.Contains("data-native-ui-canvas=\"ui-editor:val-mg-ui-ro:inspector\"", StringComparison.Ordinal),
                        "MilestoneG: UiAssetEditorInstance exposes all 6 Retained UI hosts (design/elements/controls/inspector/diagnostics/source) and viewport slots");

                    if (DesignHost is not null && ElementsHost is not null && ControlsHost is not null && InspectorHost is not null)
                    {
                        DesignHost.Update(0.016f, 520.0f, 420.0f);
                        ElementsHost.Update(0.016f, 240.0f, 480.0f);
                        ControlsHost.Update(0.016f, 240.0f, 480.0f);
                        InspectorHost.Update(0.016f, 260.0f, 540.0f);

                        var DocNameInput = InspectorHost.FindById("uiDocName") as TextInputWidget;
                        var NodeNameInput = InspectorHost.FindById("uiNodeName") as TextInputWidget;
                        var AnimStopAllBtn = InspectorHost.FindById("uiAnimStopAll") as ButtonWidget;
                        var AnimFadeInBtn = InspectorHost.FindById("uiAnimPresetFadeIn") as ButtonWidget;
                        var TreeDeleteBtn = ElementsHost.FindById("uiTreeDelete") as ButtonWidget;
                        var PaletteButtonBtn = ControlsHost.FindById("uiPalette-Button") as ButtonWidget;
                        var TreeSearchInput = ElementsHost.FindById("uiTreeSearch") as TextInputWidget;
                        var PaletteSearchInput = ControlsHost.FindById("uiPaletteSearch") as TextInputWidget;

                        AssertCheck(
                            DocNameInput is not null && !DocNameInput.Enabled && !DocNameInput.Focusable && string.IsNullOrEmpty(DocNameInput.ActionName) &&
                            NodeNameInput is not null && !NodeNameInput.Enabled && !NodeNameInput.Focusable && string.IsNullOrEmpty(NodeNameInput.ActionName) &&
                            AnimFadeInBtn is not null && !AnimFadeInBtn.Enabled && !AnimFadeInBtn.Focusable && string.IsNullOrEmpty(AnimFadeInBtn.ActionName) &&
                            TreeDeleteBtn is not null && !TreeDeleteBtn.Enabled && !TreeDeleteBtn.Focusable && string.IsNullOrEmpty(TreeDeleteBtn.ActionName) &&
                            PaletteButtonBtn is not null && !PaletteButtonBtn.Enabled && !PaletteButtonBtn.Focusable && string.IsNullOrEmpty(PaletteButtonBtn.ActionName) &&
                            AnimStopAllBtn is not null && AnimStopAllBtn.Enabled && string.Equals(AnimStopAllBtn.ActionName, "editor.ui-anim:stopAll", StringComparison.Ordinal),
                            "MilestoneG: Read-only Engine .sui enforces Enabled=false, Focusable=false, ActionName=\"\" on mutating controls while keeping uiAnimStopAll enabled");

                        AssertCheck(
                            DocNameInput is not null && DocNameInput.ArrangedBounds.Width > 10.0f && DocNameInput.ArrangedBounds.Right <= 260.5f &&
                            TreeSearchInput is not null && TreeSearchInput.ArrangedBounds.Width > 10.0f && TreeSearchInput.ArrangedBounds.Right <= 240.5f &&
                            PaletteSearchInput is not null && PaletteSearchInput.ArrangedBounds.Width > 10.0f && PaletteSearchInput.ArrangedBounds.Right <= 240.5f,
                            "MilestoneG: Narrow Retained UI panes (240px elements/controls, 260px inspector) arrange cleanly without horizontal clipping");
                    }
                }
            }

            // 2. Writable Project .sui document: TreeViewWidget, palette/inspector scrolls, design chrome & cross-pane sync
            var WritableUiPath = Path.Combine(MilestoneGDir, "ProbeScreen.sui");
            File.WriteAllText(
                WritableUiPath,
                """
                {
                  "$schema": "https://sharpengine.dev/schemas/ui-document-v2.json",
                  "schemaVersion": 2,
                  "name": "MilestoneGProbe",
                  "referenceSize": { "width": 1280, "height": 720 },
                  "root": {
                    "id": "mg-root",
                    "type": "VerticalStack",
                    "slot": { "widthMode": "Fill", "width": 1, "heightMode": "Fill", "height": 1 },
                    "props": { "gap": 8 },
                    "children": [
                      {
                        "id": "mg-title",
                        "type": "Text",
                        "slot": { "widthMode": "Fill", "width": 1, "heightMode": "Auto", "height": 0 },
                        "props": { "text": "Hello Milestone G" }
                      },
                      {
                        "id": "mg-action",
                        "type": "Button",
                        "slot": { "widthMode": "Fixed", "width": 160, "heightMode": "Fixed", "height": 32 },
                        "props": { "text": "Click Me" }
                      }
                    ]
                  }
                }
                """);
            var WritableUiDescriptor = new AssetDescriptor
            {
                Id = "project://ui/mg-probe-screen",
                Type = UiDocumentAsset.AssetType,
                Name = "MilestoneGProbe",
                RelativePath = "UI/ProbeScreen.sui",
                Source = AssetSource.Project,
            };
            using (var WritableUiEditor = new UiAssetEditorInstance(
                new EditorAssetOpenContext(LiveEditorRuntime, WritableUiDescriptor, WritableUiPath, "ui-editor", "val-mg-ui-rw")))
            {
                WritableUiEditor.Update(0.016f);

                var DesignHost = WritableUiEditor.GetPaneUiHost("design");
                var ElementsHost = WritableUiEditor.GetPaneUiHost("elements");
                var ControlsHost = WritableUiEditor.GetPaneUiHost("controls");
                var InspectorHost = WritableUiEditor.GetPaneUiHost("inspector");

                var WidgetTree = ElementsHost?.FindById("uiWidgetTree") as TreeViewWidget;
                var PaletteScroll = ControlsHost?.FindById("uiEditorPalette") as ScrollViewWidget;
                var InspectorScroll = InspectorHost?.FindById("uiEditorInspector") as ScrollViewWidget;
                var DesignCanvas = DesignHost?.FindById("uiEditorDesignCanvas");
                var ModeDesignBtn = DesignHost?.FindById("uiEditorModeDesign") as ButtonWidget;
                var ModePreviewBtn = DesignHost?.FindById("uiEditorModePreview") as ButtonWidget;
                var FooterText = DesignHost?.FindById("uiDesignFooterText") as TextWidget;
                var PaletteAddBtn = ControlsHost?.FindById("uiPalette-Button") as ButtonWidget;

                var InitialRows = WidgetTree?.Rows.Count ?? 0;
                AssertCheck(
                    WidgetTree is not null && InitialRows == 3 &&
                    PaletteScroll is not null && PaletteScroll.Slot.ClipContent &&
                    InspectorScroll is not null && InspectorScroll.Slot.ClipContent &&
                    DesignCanvas is not null && ModeDesignBtn is not null && ModePreviewBtn is not null && FooterText is not null &&
                    PaletteAddBtn is not null && PaletteAddBtn.Enabled && PaletteAddBtn.Focusable,
                    "MilestoneG: Writable UiAssetEditorInstance mounts uiWidgetTree, uiEditorPalette scroll, uiEditorInspector scroll, and Design chrome + uiEditorDesignCanvas");

                WritableUiEditor.TryHandleAction("editor.ui-add:Text");
                WritableUiEditor.TryHandleAction("editor.ui-doc:name:Synced Milestone G");
                WritableUiEditor.TryHandleAction("editor.ui-mode:Preview");
                WritableUiEditor.Update(0.016f);

                var WidgetTreeAfter = ElementsHost?.FindById("uiWidgetTree") as TreeViewWidget;
                var DocNameAfter = InspectorHost?.FindById("uiDocName") as TextInputWidget;
                var FooterTextAfter = DesignHost?.FindById("uiDesignFooterText") as TextWidget;
                AssertCheck(
                    WritableUiEditor.IsDirty &&
                    WidgetTreeAfter is not null && WidgetTreeAfter.Rows.Count == InitialRows + 1 &&
                    DocNameAfter is not null && string.Equals(DocNameAfter.Value, "Synced Milestone G", StringComparison.Ordinal) &&
                    string.Equals(WritableUiEditor.Describe()["mode"]?.GetValue<string>(), "Preview", StringComparison.Ordinal) &&
                    FooterTextAfter is not null && FooterTextAfter.Text.Contains("Preview", StringComparison.Ordinal),
                    "MilestoneG: Adding widget, editing document name, and toggling Preview mode sync across elements/inspector/design Retained UI hosts");
            }
        }

        static void WriteProbeWavFile(string OutputPath)
        {
            const int SampleRate = 8000;
            const int SampleCount = 800;
            const int DataBytes = SampleCount * 2;
            var Buffer = new byte[44 + DataBytes];
            Encoding.ASCII.GetBytes("RIFF", Buffer.AsSpan(0, 4));
            BinaryPrimitives.WriteInt32LittleEndian(Buffer.AsSpan(4, 4), 36 + DataBytes);
            Encoding.ASCII.GetBytes("WAVE", Buffer.AsSpan(8, 4));
            Encoding.ASCII.GetBytes("fmt ", Buffer.AsSpan(12, 4));
            BinaryPrimitives.WriteInt32LittleEndian(Buffer.AsSpan(16, 4), 16);
            BinaryPrimitives.WriteInt16LittleEndian(Buffer.AsSpan(20, 2), 1);
            BinaryPrimitives.WriteInt16LittleEndian(Buffer.AsSpan(22, 2), 1);
            BinaryPrimitives.WriteInt32LittleEndian(Buffer.AsSpan(24, 4), SampleRate);
            BinaryPrimitives.WriteInt32LittleEndian(Buffer.AsSpan(28, 4), SampleRate * 2);
            BinaryPrimitives.WriteInt16LittleEndian(Buffer.AsSpan(32, 2), 2);
            BinaryPrimitives.WriteInt16LittleEndian(Buffer.AsSpan(34, 2), 16);
            Encoding.ASCII.GetBytes("data", Buffer.AsSpan(36, 4));
            BinaryPrimitives.WriteInt32LittleEndian(Buffer.AsSpan(40, 4), DataBytes);
            for (var Index = 0; Index < SampleCount; Index++)
            {
                var Sample = (short)(MathF.Sin(Index * 0.25f) * 16000.0f);
                BinaryPrimitives.WriteInt16LittleEndian(Buffer.AsSpan(44 + Index * 2, 2), Sample);
            }
            File.WriteAllBytes(OutputPath, Buffer);
        }

        void ValidateInspectorTool(
            EditorRuntime Runtime,
            Action<bool, string> AssertCheck)
        {
            var InspectorController = Runtime.BuiltInRetainedTools.Inspector;
            var InspectorHost = Runtime.BuiltInRetainedTools.InspectorUiHost;
            AssertCheck(InspectorController is not null && InspectorHost is not null,
                "Consolidation: EditorRuntime mounts retained Inspector controller and UiHost");
            if (InspectorController is null || InspectorHost is null)
            {
                return;
            }

            Runtime.InvokeUiAction("editor.select-entity:ground");
            InspectorController.SyncIfNeeded(true);
            InspectorHost.Update(0.016f, 360.0f, 520.0f);

            var SelectedObject = InspectorHost.FindById("selectedObject") as TextWidget;
            var SelectedKind = InspectorHost.FindById("selectedKind") as TextWidget;
            var EntityActive = InspectorHost.FindById("entity-active") as CheckBoxWidget;
            var PosXInput = InspectorHost.FindById("component-field-ground-transform-Position%2F0") as TextInputWidget;
            var ColorOpenBtn = InspectorHost.FindById("color-picker-ground-mesh-renderer-Color-open") as ButtonWidget;
            AssertCheck(InspectorController.ComponentCardCount >= 2 &&
                  SelectedObject is not null && SelectedObject.Text.Contains("Ground", StringComparison.Ordinal) &&
                  SelectedKind is not null &&
                  EntityActive is not null &&
                  PosXInput is not null &&
                  ColorOpenBtn is not null,
                "Consolidation: Inspector sync populates entity header, Transform field inputs, and ColorPicker trigger");

            if (PosXInput is not null)
            {
                string? CommitError;
                var Committed = Runtime.TryCommitInspectorField("ground-transform", "Position/0", "json", "2.5", out CommitError);
                InspectorController.SyncIfNeeded(true);
                InspectorHost.Update(0.016f, 360.0f, 520.0f);
                var PosXAfterEdit = InspectorHost.FindById("component-field-ground-transform-Position%2F0") as TextInputWidget;
                AssertCheck(Committed && string.IsNullOrEmpty(CommitError) &&
                      ReferenceEquals(PosXInput, PosXAfterEdit) &&
                      string.Equals(PosXInput.Value, "2.5", StringComparison.Ordinal),
                    "Consolidation: Inspector value changes update existing TextInputWidget instances in-place");

                Runtime.InvokeUiAction("editor.undo");
                InspectorController.SyncIfNeeded(true);
                InspectorHost.Update(0.016f, 360.0f, 520.0f);
                AssertCheck(string.Equals(PosXInput.Value, "0", StringComparison.Ordinal),
                    "Consolidation: Undo updates Inspector TextInputWidget back to original value in-place");
            }

            if (ColorOpenBtn is not null)
            {
                var DirtyBeforePicker = Runtime.IsDirty;
                ColorOpenBtn.PerformClick();
                InspectorController.SyncIfNeeded(true);
                InspectorHost.Update(0.016f, 360.0f, 520.0f);

                var HueWidget = InspectorHost.FindById("color-picker-ground-mesh-renderer-Color-hue");
                var SvWidget = InspectorHost.FindById("color-picker-ground-mesh-renderer-Color-sv");
                var AlphaWidget = InspectorHost.FindById("color-picker-ground-mesh-renderer-Color-alpha") as SliderWidget;
                var PreviewWidget = InspectorHost.FindById("color-picker-ground-mesh-renderer-Color-preview");
                var CancelBtn = InspectorHost.FindById("color-picker-ground-mesh-renderer-Color-cancel") as ButtonWidget;
                var ApplyBtn = InspectorHost.FindById("color-picker-ground-mesh-renderer-Color-apply") as ButtonWidget;
                AssertCheck(InspectorController.OpenColorPickerCount == 1 &&
                      HueWidget is not null && SvWidget is not null &&
                      AlphaWidget is not null && PreviewWidget is not null &&
                      CancelBtn is not null && ApplyBtn is not null,
                    "Consolidation: Clicking ColorPicker trigger opens inline collapsible picker with hue/sv/alpha/preview/cancel/apply controls");

                // Simulate dock splitter resize + canvas focus loss; inline picker must survive
                bool Handled;
                string Fragment;
                InspectorHost.DispatchPointer(5, 0, 0, 0, 0, 0, 0.0f, 0.0f, string.Empty, out Handled, out Fragment);
                InspectorHost.Update(0.016f, 300.0f, 480.0f);
                AssertCheck(InspectorController.OpenColorPickerCount == 1 &&
                      InspectorHost.FindById("color-picker-ground-mesh-renderer-Color-sv") is not null,
                    "Consolidation: Inline ColorPicker survives dock resize and canvas focus loss");

                if (CancelBtn is not null)
                {
                    CancelBtn.PerformClick();
                    InspectorController.SyncIfNeeded(true);
                    InspectorHost.Update(0.016f, 360.0f, 520.0f);
                    AssertCheck(InspectorController.OpenColorPickerCount == 0 && Runtime.IsDirty == DirtyBeforePicker,
                        "Consolidation: Inline ColorPicker Cancel closes picker without dirtying World");
                }
            }

            Runtime.InvokeUiAction("editor.select-entity:player-view");
            InspectorController.SyncIfNeeded(true);
            InspectorHost.Update(0.016f, 360.0f, 520.0f);

            var FovInput = InspectorHost.FindById("component-field-player-view-camera-FieldOfView") as TextInputWidget;
            AssertCheck(FovInput is not null,
                "Consolidation: Selecting player-view exposes Camera FieldOfView TextInputWidget");
            if (FovInput is not null)
            {
                var OriginalFov = FovInput.Value;
                InspectorHost.Focus(FovInput);
                bool Handled;
                string Fragment;
                InspectorHost.DispatchKey(0, 0x41, 1, string.Empty, out Handled, out Fragment);
                InspectorHost.DispatchKey(1, 0x41, 1, string.Empty, out Handled, out Fragment);
                InspectorHost.DispatchKey(2, 0, 0, "999", out Handled, out Fragment);
                InspectorHost.DispatchKey(0, 0x0D, 0, string.Empty, out Handled, out Fragment);
                InspectorHost.DispatchKey(1, 0x0D, 0, string.Empty, out Handled, out Fragment);
                InspectorController.SyncIfNeeded(true);
                InspectorHost.Update(0.016f, 360.0f, 520.0f);

                AssertCheck(string.Equals(FovInput.DraftText, "999", StringComparison.Ordinal) &&
                      string.Equals(FovInput.Value, OriginalFov, StringComparison.Ordinal) &&
                      !string.IsNullOrEmpty(Runtime.LastInspectorError),
                    "Consolidation: Invalid Inspector commit rejects value, records error, and preserves uncommitted draft");

                InspectorHost.DispatchKey(0, 0x1B, 0, string.Empty, out Handled, out Fragment);
                InspectorHost.DispatchKey(1, 0x1B, 0, string.Empty, out Handled, out Fragment);
                InspectorController.SyncIfNeeded(true);
                InspectorHost.Update(0.016f, 360.0f, 520.0f);

                AssertCheck(string.Equals(FovInput.DraftText, OriginalFov, StringComparison.Ordinal) &&
                      string.Equals(FovInput.Value, OriginalFov, StringComparison.Ordinal),
                    "Consolidation: Escape after invalid Inspector commit reverts draft back to committed value");
            }
        }

        void ValidateSceneHierarchyAndContentManagerTools(
            EditorRuntime Runtime,
            Action<bool, string> AssertCheck)
        {
            var HierarchyController = Runtime.BuiltInRetainedTools.SceneHierarchy;
            var HierarchyHost = Runtime.BuiltInRetainedTools.HierarchyUiHost;
            AssertCheck(HierarchyController is not null && HierarchyHost is not null,
                "Consolidation: EditorRuntime mounts retained SceneHierarchy controller and UiHost");

            var ContentControllers = new Dictionary<string, EditorContentManagerController>(StringComparer.Ordinal);
            foreach (var PaneId in EditorPaneIds.ContentManagers)
            {
                var Controller = Runtime.BuiltInRetainedTools.GetContentManager(PaneId);
                var Host = Runtime.BuiltInRetainedTools.GetContentManagerUiHost(PaneId);
                AssertCheck(Controller is not null && Host is not null,
                    $"Consolidation: EditorRuntime mounts retained ContentManager controller and UiHost for '{PaneId}'");
                if (Controller is not null)
                {
                    ContentControllers[PaneId] = Controller;
                }
            }

            if (HierarchyHost is not null && HierarchyController is not null)
            {
                HierarchyController.SyncIfNeeded(true);
                HierarchyHost.Update(0.016f, 280.0f, 420.0f);

                var Search = HierarchyHost.FindById("hierarchySearch") as TextInputWidget;
                var AddBtn = HierarchyHost.FindById("hierarchyAddEntity") as ButtonWidget;
                var HierarchyTree = HierarchyHost.FindById("hierarchyItems") as TreeViewWidget;
                var InitialSnapshot = JsonNode.Parse(HierarchyHost.DescribeCanvasSnapshotJson())?.AsObject();
                var PlayerNode = FindSnapshotElement(InitialSnapshot, "entity-player");
                var CrateNode = FindSnapshotElement(InitialSnapshot, "entity-crate");
                AssertCheck(Search is not null && string.Equals(Search.Role, "input", StringComparison.Ordinal) &&
                      AddBtn is not null && string.Equals(AddBtn.ActionName, "editor.component-create-entity", StringComparison.Ordinal) &&
                      HierarchyTree is not null &&
                      HasSnapshotAction(PlayerNode, "editor.select-entity:player") &&
                      HasSnapshotAction(CrateNode, "editor.select-entity:crate"),
                    "Consolidation: SceneHierarchy uses TreeViewWidget and exposes mandatory MCP IDs and ActionNames");

                var InitialRowCount = HierarchyController.VisibleRowCount;
                Runtime.SetHierarchySearchFromRetained("player");
                HierarchyHost.Update(0.016f, 280.0f, 420.0f);
                AssertCheck(HierarchyController.VisibleRowCount > 0 && HierarchyController.VisibleRowCount < InitialRowCount,
                    "Consolidation: SceneHierarchy search filters visible entity rows");
                Runtime.SetHierarchySearchFromRetained(string.Empty);
                HierarchyHost.Update(0.016f, 280.0f, 420.0f);
                AssertCheck(HierarchyController.VisibleRowCount == InitialRowCount,
                    "Consolidation: Clearing SceneHierarchy search restores all entity rows");

                var PlayerBounds = default(UiRect);
                var CrateBounds = default(UiRect);
                var HasRowBounds = HierarchyTree is not null &&
                    HierarchyTree.TryGetRowBounds("player", out PlayerBounds) &&
                    HierarchyTree.TryGetRowBounds("crate", out CrateBounds);
                if (HasRowBounds && HierarchyTree is not null)
                {
                    var PlayerX = (int)(PlayerBounds.X + PlayerBounds.Width * 0.5f);
                    var PlayerY = (int)(PlayerBounds.Y + PlayerBounds.Height * 0.5f);
                    var CrateX = (int)(CrateBounds.X + CrateBounds.Width * 0.5f);
                    var CrateY = (int)(CrateBounds.Y + CrateBounds.Height * 0.5f);

                    bool Handled;
                    string Fragment;
                    var DownOk = HierarchyHost.DispatchPointer(
                        1,
                        PlayerX,
                        PlayerY,
                        1,
                        1,
                        0,
                        0.0f,
                        0.0f,
                        $"host/{HierarchyHost.HostId}/id/entity-player",
                        out Handled,
                        out Fragment);
                    AssertCheck(DownOk && Handled && Fragment.Contains($"host/{HierarchyHost.HostId}/id/entity-player", StringComparison.Ordinal),
                        "Consolidation: SceneHierarchy TreeView resolves semantic row target for expectedElementId");

                    HierarchyHost.DispatchPointer(0, PlayerX + 10, PlayerY, 0, 1, 0, 0.0f, 0.0f, string.Empty, out Handled, out Fragment);
                    HierarchyHost.DispatchPointer(0, CrateX, CrateY, 0, 1, 0, 0.0f, 0.0f, string.Empty, out Handled, out Fragment);
                    HierarchyHost.DispatchPointer(2, CrateX, CrateY, 1, 0, 0, 0.0f, 0.0f, string.Empty, out Handled, out Fragment);
                    HierarchyController.SyncIfNeeded(true);
                    HierarchyHost.Update(0.016f, 280.0f, 420.0f);

                    var PlayerEntity = Runtime.World!.Entities.First(E => E.Id == "player");
                    var AfterReparentSnapshot = JsonNode.Parse(HierarchyHost.DescribeCanvasSnapshotJson())?.AsObject();
                    var ToggleNode = FindSnapshotElement(AfterReparentSnapshot, "entityToggle-crate");
                    AssertCheck(string.Equals(PlayerEntity.ParentId, "crate", StringComparison.Ordinal) &&
                          HasSnapshotAction(ToggleNode, "editor.hierarchy-toggle:crate"),
                        "Consolidation: SceneHierarchy drag-reparent updates entity parent and exposes entityToggle-{Id}");

                    UiRect ToggleBounds;
                    if (HierarchyTree.TryGetToggleBounds("crate", out ToggleBounds))
                    {
                        var ToggleX = (int)(ToggleBounds.X + ToggleBounds.Width * 0.5f);
                        var ToggleY = (int)(ToggleBounds.Y + ToggleBounds.Height * 0.5f);
                        var RowsBeforeCollapse = HierarchyController.VisibleRowCount;
                        var ToggleDownOk = HierarchyHost.DispatchPointer(
                            1,
                            ToggleX,
                            ToggleY,
                            1,
                            1,
                            0,
                            0.0f,
                            0.0f,
                            $"host/{HierarchyHost.HostId}/id/entityToggle-crate",
                            out Handled,
                            out Fragment);
                        HierarchyHost.DispatchPointer(2, ToggleX, ToggleY, 1, 0, 0, 0.0f, 0.0f, string.Empty, out Handled, out Fragment);
                        HierarchyController.SyncIfNeeded(true);
                        HierarchyHost.Update(0.016f, 280.0f, 420.0f);
                        AssertCheck(ToggleDownOk && HierarchyController.VisibleRowCount < RowsBeforeCollapse,
                            "Consolidation: Clicking TreeView semantic entityToggle-{Id} collapses child branch");
                    }

                    Runtime.InvokeUiAction("editor.undo");
                    HierarchyController.SyncIfNeeded(true);
                    HierarchyHost.Update(0.016f, 280.0f, 420.0f);
                    AssertCheck(string.IsNullOrEmpty(PlayerEntity.ParentId),
                        "Consolidation: Undo restores entity hierarchy after retained drag-reparent");
                }
            }

            var ContentHost = Runtime.BuiltInRetainedTools.GetContentManagerUiHost(EditorPaneIds.Content);
            var ContentController = Runtime.BuiltInRetainedTools.GetContentManager(EditorPaneIds.Content);
            if (ContentHost is not null && ContentController is not null)
            {
                Runtime.InvokeUiAction("editor.content.source:content:engine");
                ContentController.SyncIfNeeded(true);
                ContentHost.Update(0.016f, 270.0f, 260.0f);

                var MandatoryIds = new[]
                {
                    "content-add",
                    "content-search",
                    "content-view-tile",
                    "content-view-list",
                    "content-up",
                    "content-breadcrumb",
                    "content-source-all",
                    "content-source-project",
                    "content-source-engine",
                    "content-type-all",
                    "content-type-mesh",
                    "content-type-material",
                    "content-type-world",
                    "content-summary",
                    "content-results",
                    "content-path",
                };
                var AllPresent = MandatoryIds.All(Id => ContentHost.FindById(Id) is not null);
                var TileBtn = ContentHost.FindById("content-view-tile") as ButtonWidget;
                var ListBtn = ContentHost.FindById("content-view-list") as ButtonWidget;
                var SearchBox = ContentHost.FindById("content-search") as TextInputWidget;
                AssertCheck(AllPresent &&
                      SearchBox is not null && string.Equals(SearchBox.Role, "input", StringComparison.Ordinal) &&
                      TileBtn is not null && TileBtn.ArrangedBounds.Right <= 270.5f && TileBtn.ArrangedBounds.Width > 10.0f &&
                      ListBtn is not null && ListBtn.ArrangedBounds.Right <= 270.5f && ListBtn.ArrangedBounds.Width > 10.0f &&
                      ContentController.VisibleItemCount >= 2,
                    "Consolidation: ContentManager exposes all mandatory IDs and fits narrow 270px dock layout cleanly");

                Runtime.InvokeUiAction("editor.content.view:content:list");
                ContentController.SyncIfNeeded(true);
                ContentHost.Update(0.016f, 270.0f, 220.0f);
                var ResultsScroll = ContentHost.FindById("content-results") as ScrollViewWidget;
                var SearchYBefore = SearchBox?.ArrangedBounds.Y ?? 0.0f;
                var FirstItem = ContentHost.FindById("content-item-0");
                var FirstItemYBefore = FirstItem?.ArrangedBounds.Y ?? 0.0f;
                if (ResultsScroll is not null && FirstItem is not null)
                {
                    bool Handled;
                    string Fragment;
                    ContentHost.DispatchPointer(
                        4,
                        (int)(ResultsScroll.ArrangedBounds.X + 20.0f),
                        (int)(ResultsScroll.ArrangedBounds.Y + 20.0f),
                        0,
                        0,
                        0,
                        0.0f,
                        3.0f,
                        string.Empty,
                        out Handled,
                        out Fragment);
                    ContentHost.Update(0.016f, 270.0f, 220.0f);
                    AssertCheck(Handled &&
                          SearchBox is not null && MathF.Abs(SearchBox.ArrangedBounds.Y - SearchYBefore) < 0.1f &&
                          FirstItem.ArrangedBounds.Y < FirstItemYBefore,
                        "Consolidation: ContentManager wheel scrolling moves entries while leaving search fixed");
                }

                Runtime.InvokeUiAction("editor.content.view:content:tile");
                Runtime.InvokeUiAction("editor.content.source:content:engine");
                ContentController.SyncIfNeeded(true);
                ContentHost.Update(0.016f, 640.0f, 260.0f);
                var AssetsFolderBtn = FindByAction(ContentHost.Root, "editor.content.select-folder:content:engine|Assets") as ButtonWidget;
                if (AssetsFolderBtn is not null)
                {
                    var Fx = (int)(AssetsFolderBtn.ArrangedBounds.X + AssetsFolderBtn.ArrangedBounds.Width * 0.5f);
                    var Fy = (int)(AssetsFolderBtn.ArrangedBounds.Y + AssetsFolderBtn.ArrangedBounds.Height * 0.5f);
                    bool Handled;
                    string Fragment;
                    ContentHost.DispatchPointer(1, Fx, Fy, 1, 1, 0, 0.0f, 0.0f, string.Empty, out Handled, out Fragment);
                    ContentHost.DispatchPointer(2, Fx, Fy, 1, 0, 0, 0.0f, 0.0f, string.Empty, out Handled, out Fragment);
                    ContentHost.DispatchPointer(1, Fx, Fy, 1, 1, 0, 0.0f, 0.0f, string.Empty, out Handled, out Fragment);
                    ContentHost.DispatchPointer(2, Fx, Fy, 1, 0, 0, 0.0f, 0.0f, string.Empty, out Handled, out Fragment);
                    ContentController.SyncIfNeeded(true);
                    ContentHost.Update(0.016f, 640.0f, 260.0f);
                    AssertCheck(string.Equals(Runtime.ContentManagers?.Get(EditorPaneIds.Content).CurrentFolder, "Assets", StringComparison.Ordinal),
                        "Consolidation: Double-clicking a ContentManager folder navigates into it");
                }

                // Cross-canvas Prefab drag-and-drop from ContentManager canvas onto SceneHierarchy canvas
                if (HierarchyHost is not null && HierarchyController is not null)
                {
                    Runtime.InvokeUiAction("editor.select-entity:crate");
                    Runtime.InvokeUiAction("editor.prefab-export");
                    Runtime.InvokeUiAction("editor.prefab-world");
                    Runtime.InvokeUiAction("editor.content.source:content:project");
                    Runtime.InvokeUiAction("editor.content.open:content:project|Prefabs");
                    ContentController.SyncIfNeeded(true);
                    ContentHost.Update(0.016f, 640.0f, 260.0f);
                    HierarchyController.SyncIfNeeded(true);
                    HierarchyHost.Update(0.016f, 280.0f, 420.0f);

                    var PrefabAsset = Runtime.Assets?.Assets.LastOrDefault(A => string.Equals(A.Type, "Prefab", StringComparison.OrdinalIgnoreCase));
                    var PrefabBtn = PrefabAsset is null
                        ? null
                        : FindByAction(ContentHost.Root, "editor.content.select:content:" + PrefabAsset.Id) as ButtonWidget;
                    var HierarchyTreeForDrop = HierarchyHost.FindById("hierarchyItems") as TreeViewWidget;
                    var PlayerTargetBounds = default(UiRect);
                    var HasPlayerTarget = HierarchyTreeForDrop is not null &&
                        HierarchyTreeForDrop.TryGetRowBounds("player", out PlayerTargetBounds);

                    if (PrefabBtn is not null && HasPlayerTarget)
                    {
                        var PreviousResolver = Runtime.NativeCanvases.SlotBoundsResolver;
                        var ContentSlotRect = new UiRect(0.0f, 440.0f, 640.0f, 260.0f);
                        var HierarchySlotRect = new UiRect(0.0f, 0.0f, 280.0f, 420.0f);
                        Runtime.NativeCanvases.SlotBoundsResolver = (HostId, SlotId) =>
                        {
                            if (string.Equals(SlotId, EditorBuiltInRetainedTools.ContentSlotId(EditorPaneIds.Content), StringComparison.Ordinal))
                            {
                                return (true, ContentSlotRect);
                            }
                            if (string.Equals(SlotId, EditorBuiltInRetainedTools.HierarchySlotId, StringComparison.Ordinal))
                            {
                                return (true, HierarchySlotRect);
                            }
                            return (false, default);
                        };
                        try
                        {
                            var BeforeEntityCount = Runtime.World!.Entities.Count;
                            var StartLocalX = (int)(PrefabBtn.ArrangedBounds.X + PrefabBtn.ArrangedBounds.Width * 0.5f);
                            var StartLocalY = (int)(PrefabBtn.ArrangedBounds.Y + PrefabBtn.ArrangedBounds.Height * 0.5f);
                            var TargetHostX = HierarchySlotRect.X + PlayerTargetBounds.X + PlayerTargetBounds.Width * 0.5f;
                            var TargetHostY = HierarchySlotRect.Y + PlayerTargetBounds.Y + PlayerTargetBounds.Height * 0.5f;
                            var DropLocalToSourceX = (int)(TargetHostX - ContentSlotRect.X);
                            var DropLocalToSourceY = (int)(TargetHostY - ContentSlotRect.Y);
                            var ContentSlotId = EditorBuiltInRetainedTools.ContentSlotId(EditorPaneIds.Content);

                            bool Handled;
                            string Fragment;
                            Runtime.NativeCanvases.HandlePointer("main", ContentSlotId, 1, StartLocalX, StartLocalY, 1, 1, 0, 0.0f, 0.0f, string.Empty, out Handled, out Fragment);
                            Runtime.NativeCanvases.HandlePointer("main", ContentSlotId, 0, StartLocalX + 16, StartLocalY - 12, 0, 1, 0, 0.0f, 0.0f, string.Empty, out Handled, out Fragment);
                            Runtime.NativeCanvases.HandlePointer("main", ContentSlotId, 0, DropLocalToSourceX, DropLocalToSourceY, 0, 1, 0, 0.0f, 0.0f, string.Empty, out Handled, out Fragment);
                            Runtime.NativeCanvases.HandlePointer("main", ContentSlotId, 2, DropLocalToSourceX, DropLocalToSourceY, 1, 0, 0, 0.0f, 0.0f, string.Empty, out Handled, out Fragment);

                            AssertCheck(Runtime.World.Entities.Count == BeforeEntityCount + 1,
                                "Consolidation: Cross-canvas Prefab drag from ContentManager onto SceneHierarchy instantiates Prefab subtree");
                            Runtime.InvokeUiAction("editor.undo");
                            AssertCheck(Runtime.World.Entities.Count == BeforeEntityCount,
                                "Consolidation: Undo removes Prefab subtree instantiated via cross-canvas drag");
                        }
                        finally
                        {
                            Runtime.NativeCanvases.SlotBoundsResolver = PreviousResolver;
                        }
                    }
                    else
                    {
                        AssertCheck(false, "Consolidation: Prefab tile and Hierarchy player row must be present for cross-canvas drag validation");
                    }
                }
            }
        }

        static UiWidget? FindByAction(UiWidget? Root, string Action)
        {
            if (Root is null)
            {
                return null;
            }
            if (string.Equals(Root.ActionName, Action, StringComparison.Ordinal))
            {
                return Root;
            }
            for (var Index = 0; Index < Root.Children.Count; Index++)
            {
                var Found = FindByAction(Root.Children[Index], Action);
                if (Found is not null)
                {
                    return Found;
                }
            }
            return null;
        }

        static JsonObject? FindSnapshotElement(JsonObject? Snapshot, string SemanticId)
        {
            var Elements = Snapshot?["elements"]?.AsArray();
            if (Elements is null)
            {
                return null;
            }
            for (var Index = 0; Index < Elements.Count; Index++)
            {
                var Node = Elements[Index]?.AsObject();
                if (Node is not null &&
                    string.Equals(Node["semanticId"]?.GetValue<string>(), SemanticId, StringComparison.Ordinal))
                {
                    return Node;
                }
            }
            return null;
        }

        static bool HasSnapshotAction(JsonObject? Element, string ExpectedAction)
        {
            var Actions = Element?["actions"]?.AsArray();
            if (Actions is null)
            {
                return false;
            }
            for (var Index = 0; Index < Actions.Count; Index++)
            {
                if (string.Equals(Actions[Index]?.GetValue<string>(), ExpectedAction, StringComparison.Ordinal))
                {
                    return true;
                }
            }
            return false;
        }
    }
}
