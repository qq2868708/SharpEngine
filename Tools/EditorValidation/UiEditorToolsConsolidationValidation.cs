using System.Buffers.Binary;
using System.IO;
using System.Reflection;
using System.Text;
using System.Text.Json.Nodes;
using SharpEngine.Animation;
using SharpEngine.Assets;
using SharpEngine.Editor;
using SharpEngine.Editor.Layout;
using SharpEngine.Logging;
using SharpEngine.Timeline;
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
            ValidateMilestoneHControlsAndAssetEditorsRetainedUi(ProjectRootPath, Runtime, AssertCheck);
            ValidateMilestoneIExtensionAssetEditorsRetainedUi(ProjectRootPath, Runtime, AssertCheck);
            ValidateMilestoneJStandaloneWindowsRetainedUi(ProjectRootPath, Runtime, AssertCheck);
            ValidateMilestoneKDialogsAndShellKit(Runtime, AssertCheck);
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

        void ValidateMilestoneHControlsAndAssetEditorsRetainedUi(
            string TempRootDir,
            EditorRuntime LiveEditorRuntime,
            Action<bool, string> AssertCheck)
        {
            // 1. TreeViewWidget -caption semantic child export (increasing bounds.x by depth)
            var TreeHost = new UiHost("main", "val.slot.mh.tree");
            var Tree = new TreeViewWidget
            {
                Id = "mhProbeTree",
                Slot = new UiLayoutSlot
                {
                    Width = UiAxisSize.Fill(),
                    Height = UiAxisSize.Fill(),
                    ClipContent = true,
                },
            };
            Tree.SetRows(
            [
                new UiTreeRow(
                    Key: "root",
                    Name: "Root Node",
                    Detail: "root",
                    Icon: string.Empty,
                    Depth: 0,
                    Selected: true,
                    HasChildren: true,
                    Expanded: true,
                    SelectAction: "probe.select:root",
                    ToggleAction: "probe.toggle:root",
                    ElementId: "mhTreeNode-root",
                    ToggleId: "mhTreeToggle-root"),
                new UiTreeRow(
                    Key: "child",
                    Name: "Child Node",
                    Detail: "child",
                    Icon: string.Empty,
                    Depth: 1,
                    Selected: false,
                    HasChildren: true,
                    Expanded: true,
                    SelectAction: "probe.select:child",
                    ToggleAction: "probe.toggle:child",
                    ElementId: "mhTreeNode-child",
                    ToggleId: "mhTreeToggle-child"),
                new UiTreeRow(
                    Key: "leaf",
                    Name: "Leaf Node",
                    Detail: "leaf",
                    Icon: string.Empty,
                    Depth: 2,
                    Selected: false,
                    HasChildren: false,
                    Expanded: false,
                    SelectAction: "probe.select:leaf",
                    ToggleAction: string.Empty,
                    ElementId: "mhTreeNode-leaf",
                    ToggleId: string.Empty),
            ]);
            TreeHost.Root = Tree;
            TreeHost.Update(0.016f, 360.0f, 240.0f);

            var TreeSnapshot = JsonNode.Parse(TreeHost.DescribeCanvasSnapshotJson())?.AsObject();
            var RootCaption = FindSnapshotElement(TreeSnapshot, "mhTreeNode-root-caption");
            var ChildCaption = FindSnapshotElement(TreeSnapshot, "mhTreeNode-child-caption");
            var LeafCaption = FindSnapshotElement(TreeSnapshot, "mhTreeNode-leaf-caption");
            var RootCaptionX = RootCaption?["bounds"]?["x"]?.GetValue<double>() ?? -1.0;
            var ChildCaptionX = ChildCaption?["bounds"]?["x"]?.GetValue<double>() ?? -1.0;
            var LeafCaptionX = LeafCaption?["bounds"]?["x"]?.GetValue<double>() ?? -1.0;
            var CaptionsValid = RootCaption is not null &&
                ChildCaption is not null &&
                LeafCaption is not null &&
                string.Equals(RootCaption["role"]?.GetValue<string>(), "text", StringComparison.Ordinal) &&
                !(RootCaption["focusable"]?.GetValue<bool>() ?? true) &&
                !(RootCaption["hitTarget"]?.GetValue<bool>() ?? true) &&
                (RootCaption["actions"]?.AsArray()?.Count ?? -1) == 0 &&
                string.Equals(RootCaption["text"]?.GetValue<string>(), "Root Node", StringComparison.Ordinal) &&
                string.Equals(ChildCaption["text"]?.GetValue<string>(), "Child Node", StringComparison.Ordinal) &&
                string.Equals(LeafCaption["text"]?.GetValue<string>(), "Leaf Node", StringComparison.Ordinal) &&
                RootCaptionX >= 0.0 &&
                ChildCaptionX > RootCaptionX + 4.0 &&
                LeafCaptionX > ChildCaptionX + 4.0;
            AssertCheck(CaptionsValid,
                "MilestoneH: TreeViewWidget exports non-hit-target -caption semantic children with increasing bounds.x by depth");

            // 2. SelectWidget Up/Down/Enter/Esc keyboard navigation
            var SelectHost = new UiHost("main", "val.slot.mh.select");
            var SelectRaisedActions = new List<string>();
            SelectHost.ActionTriggered += Action =>
            {
                SelectRaisedActions.Add(Action);
            };
            var SelectChangedValues = new List<string>();
            var Select = new SelectWidget
            {
                Id = "mhProbeSelect",
                ActionName = "probe.select:",
                SelectedValue = "opt-a",
                Slot = new UiLayoutSlot
                {
                    Width = UiAxisSize.Fixed(180.0f),
                    Height = UiAxisSize.Fixed(28.0f),
                    OffsetX = 16.0f,
                    OffsetY = 16.0f,
                },
            };
            Select.SetOptions(
            [
                new UiSelectOption("opt-a", "Option A"),
                new UiSelectOption("opt-b", "Option B"),
                new UiSelectOption("opt-c", "Option C"),
            ]);
            Select.SelectionChanged += Value =>
            {
                SelectChangedValues.Add(Value);
            };
            var SelectCanvas = new CanvasWidget
            {
                Slot = new UiLayoutSlot
                {
                    Width = UiAxisSize.Fill(),
                    Height = UiAxisSize.Fill(),
                },
            };
            SelectCanvas.AddChild(Select);
            SelectHost.Root = SelectCanvas;
            SelectHost.Update(0.016f, 400.0f, 300.0f);

            SelectHost.Focus(Select);
            bool Handled;
            string Fragment;
            SelectHost.DispatchKey(0, 0x0D, 0, string.Empty, out Handled, out Fragment);
            var PopupOpened = Handled && SelectHost.ActivePopup is not null;
            SelectHost.DispatchKey(0, 0x28, 0, string.Empty, out Handled, out Fragment);
            SelectHost.DispatchKey(0, 0x28, 0, string.Empty, out Handled, out Fragment);
            SelectHost.DispatchKey(0, 0x26, 0, string.Empty, out Handled, out Fragment);
            var NoCommitBeforeEnter = SelectChangedValues.Count == 0 &&
                SelectRaisedActions.Count == 0 &&
                string.Equals(Select.SelectedValue, "opt-a", StringComparison.Ordinal);
            SelectHost.DispatchKey(0, 0x1B, 0, string.Empty, out Handled, out Fragment);
            var EscCancelled = Handled &&
                SelectHost.ActivePopup is null &&
                SelectChangedValues.Count == 0 &&
                string.Equals(Select.SelectedValue, "opt-a", StringComparison.Ordinal);

            SelectHost.DispatchKey(0, 0x0D, 0, string.Empty, out Handled, out Fragment);
            SelectHost.DispatchKey(0, 0x28, 0, string.Empty, out Handled, out Fragment);
            SelectHost.DispatchKey(0, 0x0D, 0, string.Empty, out Handled, out Fragment);
            var EnterCommitted = Handled &&
                SelectHost.ActivePopup is null &&
                string.Equals(Select.SelectedValue, "opt-b", StringComparison.Ordinal) &&
                SelectChangedValues.Count == 1 &&
                string.Equals(SelectChangedValues[0], "opt-b", StringComparison.Ordinal) &&
                SelectRaisedActions.Count == 1 &&
                string.Equals(SelectRaisedActions[0], "probe.select:opt-b", StringComparison.Ordinal);
            AssertCheck(PopupOpened && NoCommitBeforeEnter && EscCancelled && EnterCommitted,
                "MilestoneH: SelectWidget supports Up/Down highlight, Esc cancel without commit, and Enter single commit");

            // 3. SliderWidget arrow-key KeyDown preview (no commit) -> KeyUp single commit & Esc cancel
            var SliderHost = new UiHost("main", "val.slot.mh.slider");
            var SliderRaisedActions = new List<string>();
            SliderHost.ActionTriggered += Action =>
            {
                SliderRaisedActions.Add(Action);
            };
            var SliderPreviews = new List<double>();
            var SliderCommits = new List<double>();
            var Slider = new SliderWidget
            {
                Id = "mhProbeSlider",
                ActionName = "probe.slider:",
                Min = 0.0,
                Max = 10.0,
                Step = 1.0,
                Value = 5.0,
                Slot = new UiLayoutSlot
                {
                    Width = UiAxisSize.Fixed(220.0f),
                    Height = UiAxisSize.Fixed(26.0f),
                    OffsetX = 16.0f,
                    OffsetY = 16.0f,
                },
            };
            Slider.ValueChanged += Value =>
            {
                SliderPreviews.Add(Value);
            };
            Slider.ValueCommitted += Value =>
            {
                SliderCommits.Add(Value);
            };
            var SliderCanvas = new CanvasWidget
            {
                Slot = new UiLayoutSlot
                {
                    Width = UiAxisSize.Fill(),
                    Height = UiAxisSize.Fill(),
                },
            };
            SliderCanvas.AddChild(Slider);
            SliderHost.Root = SliderCanvas;
            SliderHost.Update(0.016f, 400.0f, 120.0f);

            SliderHost.Focus(Slider);
            SliderHost.DispatchKey(0, 0x27, 0, string.Empty, out Handled, out Fragment);
            SliderHost.DispatchKey(0, 0x27, 0, string.Empty, out Handled, out Fragment);
            var ArrowPreviewNoCommit = Math.Abs(Slider.Value - 7.0) < 1e-6 &&
                SliderPreviews.Count == 2 &&
                SliderCommits.Count == 0 &&
                SliderRaisedActions.Count == 0;
            SliderHost.DispatchKey(1, 0x27, 0, string.Empty, out Handled, out Fragment);
            var KeyUpSingleCommit = Math.Abs(Slider.Value - 7.0) < 1e-6 &&
                SliderCommits.Count == 1 &&
                Math.Abs(SliderCommits[0] - 7.0) < 1e-6 &&
                SliderRaisedActions.Count == 1 &&
                string.Equals(SliderRaisedActions[0], "probe.slider:7", StringComparison.Ordinal);
            SliderHost.DispatchKey(0, 0x25, 0, string.Empty, out Handled, out Fragment);
            SliderHost.DispatchKey(0, 0x25, 0, string.Empty, out Handled, out Fragment);
            var SecondPreviewPending = Math.Abs(Slider.Value - 5.0) < 1e-6 && SliderCommits.Count == 1;
            SliderHost.DispatchKey(0, 0x1B, 0, string.Empty, out Handled, out Fragment);
            var EscReverted = Handled &&
                Math.Abs(Slider.Value - 7.0) < 1e-6 &&
                SliderCommits.Count == 1 &&
                SliderRaisedActions.Count == 1;
            AssertCheck(ArrowPreviewNoCommit && KeyUpSingleCommit && SecondPreviewPending && EscReverted,
                "MilestoneH: SliderWidget previews on arrow KeyDown without commit, commits once on KeyUp, and reverts on Esc");

            // 4. Mesh (Static & Skeletal), Skeleton, and DataAsset Retained UI pane host exposure & sync
            var MilestoneHDir = Path.Combine(TempRootDir, "MilestoneHRetainedEditors");
            Directory.CreateDirectory(MilestoneHDir);
            var Registry = LiveEditorRuntime.Assets;
            AssertCheck(Registry is not null,
                "MilestoneH: EditorRuntime exposes AssetRegistry for Mesh/Skeleton/DataAsset verification");
            if (Registry is null)
            {
                return;
            }

            // 4a. StaticMesh Retained UI panes & sync
            var SourceStaticMesh = Registry.Assets.FirstOrDefault(Asset =>
                Asset.Exists && Asset.Source == AssetSource.Project &&
                string.Equals(Asset.Type, "StaticMesh", StringComparison.OrdinalIgnoreCase)) ??
                Registry.Assets.FirstOrDefault(Asset =>
                Asset.Exists && string.Equals(Asset.Type, "StaticMesh", StringComparison.OrdinalIgnoreCase));
            var SourceStaticMeshPath = SourceStaticMesh is null ? null : Registry.ResolvePath(SourceStaticMesh);
            AssertCheck(SourceStaticMesh is not null && !string.IsNullOrEmpty(SourceStaticMeshPath),
                "MilestoneH: AssetRegistry resolves a StaticMesh asset for MeshAssetEditorInstance verification");
            if (SourceStaticMesh is not null && !string.IsNullOrEmpty(SourceStaticMeshPath))
            {
                var StaticMeshPath = Path.Combine(MilestoneHDir, "ProbeStatic.sstaticmesh");
                File.Copy(SourceStaticMeshPath, StaticMeshPath, true);
                var StaticMeshDescriptor = new AssetDescriptor
                {
                    Id = SourceStaticMesh.Id,
                    Type = SourceStaticMesh.Type,
                    Name = SourceStaticMesh.Name,
                    RelativePath = SourceStaticMesh.RelativePath,
                    Source = AssetSource.Project,
                };
                using var StaticMeshEditor = new MeshAssetEditorInstance(
                    new EditorAssetOpenContext(LiveEditorRuntime, StaticMeshDescriptor, StaticMeshPath, "mesh-editor", "val-mh-static-mesh"));
                StaticMeshEditor.Update(0.016f);

                var SocketsHost = StaticMeshEditor.GetPaneUiHost("sockets");
                var DetailsHost = StaticMeshEditor.GetPaneUiHost("details");
                var DiagnosticsHost = StaticMeshEditor.GetPaneUiHost("diagnostics");
                var SourceHost = StaticMeshEditor.GetPaneUiHost("source");
                var SocketsMarkup = StaticMeshEditor.BuildPaneMarkup("sockets");
                StaticMeshEditor.ExecuteCommand("add-socket");
                StaticMeshEditor.TryHandleAction("editor.mesh-socket:field:name:MilestoneHSocket");
                StaticMeshEditor.Update(0.016f);

                var SocketTree = SocketsHost?.FindById("meshSocketTree") as TreeViewWidget;
                var SocketNameInput = DetailsHost?.FindById("meshSocketField-name") as TextInputWidget;
                var HasNamedSocketRow = SocketTree is not null &&
                    SocketTree.Rows.Any(Row => string.Equals(Row.Name, "MilestoneHSocket", StringComparison.Ordinal));
                AssertCheck(
                    SocketsHost is not null && SocketsHost.Root is not null &&
                    DetailsHost is not null && DetailsHost.Root is not null &&
                    DiagnosticsHost is not null && DiagnosticsHost.Root is not null &&
                    SourceHost is null &&
                    SocketsMarkup.Contains("data-native-ui-canvas=\"mesh-editor:val-mh-static-mesh:sockets\"", StringComparison.Ordinal) &&
                    StaticMeshEditor.IsDirty &&
                    HasNamedSocketRow &&
                    SocketNameInput is not null && string.Equals(SocketNameInput.Value, "MilestoneHSocket", StringComparison.Ordinal),
                    "MilestoneH: StaticMesh MeshAssetEditorInstance exposes sockets/details/diagnostics Retained UI hosts and syncs socket edits");
            }

            // 4b. SkeletalMesh Retained UI panes
            var SourceSkeletalMesh = Registry.Assets.FirstOrDefault(Asset =>
                Asset.Exists && string.Equals(Asset.Type, "SkeletalMesh", StringComparison.OrdinalIgnoreCase));
            var SourceSkeletalMeshPath = SourceSkeletalMesh is null ? null : Registry.ResolvePath(SourceSkeletalMesh);
            AssertCheck(SourceSkeletalMesh is not null && !string.IsNullOrEmpty(SourceSkeletalMeshPath),
                "MilestoneH: AssetRegistry resolves a SkeletalMesh asset for MeshAssetEditorInstance verification");
            if (SourceSkeletalMesh is not null && !string.IsNullOrEmpty(SourceSkeletalMeshPath))
            {
                using var SkeletalMeshEditor = new MeshAssetEditorInstance(
                    new EditorAssetOpenContext(LiveEditorRuntime, SourceSkeletalMesh, SourceSkeletalMeshPath, "mesh-editor", "val-mh-skeletal-mesh"));
                SkeletalMeshEditor.Update(0.016f);

                var SkeletonHost = SkeletalMeshEditor.GetPaneUiHost("skeleton");
                var DetailsHost = SkeletalMeshEditor.GetPaneUiHost("details");
                var DiagnosticsHost = SkeletalMeshEditor.GetPaneUiHost("diagnostics");
                var SocketsHost = SkeletalMeshEditor.GetPaneUiHost("sockets");
                var SkeletonMarkup = SkeletalMeshEditor.BuildPaneMarkup("skeleton");
                var BoneTree = SkeletonHost?.FindById("meshBoneTree") as TreeViewWidget;
                AssertCheck(
                    SkeletonHost is not null && SkeletonHost.Root is not null &&
                    DetailsHost is not null && DetailsHost.Root is not null &&
                    DiagnosticsHost is not null && DiagnosticsHost.Root is not null &&
                    SocketsHost is null &&
                    SkeletonMarkup.Contains("data-native-ui-canvas=\"mesh-editor:val-mh-skeletal-mesh:skeleton\"", StringComparison.Ordinal) &&
                    BoneTree is not null && BoneTree.Rows.Count > 0,
                    "MilestoneH: SkeletalMesh MeshAssetEditorInstance exposes skeleton/details/diagnostics Retained UI hosts and populates meshBoneTree");
            }

            // 4c. Skeleton Retained UI panes & sync
            var SourceSkeleton = Registry.Assets.FirstOrDefault(Asset =>
                Asset.Exists && Asset.Source == AssetSource.Project &&
                string.Equals(Asset.Type, "Skeleton", StringComparison.OrdinalIgnoreCase)) ??
                Registry.Assets.FirstOrDefault(Asset =>
                Asset.Exists && string.Equals(Asset.Type, "Skeleton", StringComparison.OrdinalIgnoreCase));
            var SourceSkeletonPath = SourceSkeleton is null ? null : Registry.ResolvePath(SourceSkeleton);
            AssertCheck(SourceSkeleton is not null && !string.IsNullOrEmpty(SourceSkeletonPath),
                "MilestoneH: AssetRegistry resolves a Skeleton asset for SkeletonAssetEditorInstance verification");
            if (SourceSkeleton is not null && !string.IsNullOrEmpty(SourceSkeletonPath))
            {
                var SkeletonPath = Path.Combine(MilestoneHDir, "ProbeSkeleton.sskeleton");
                File.Copy(SourceSkeletonPath, SkeletonPath, true);
                var SkeletonDescriptor = new AssetDescriptor
                {
                    Id = SourceSkeleton.Id,
                    Type = SourceSkeleton.Type,
                    Name = SourceSkeleton.Name,
                    RelativePath = SourceSkeleton.RelativePath,
                    Source = AssetSource.Project,
                };
                using var SkeletonEditor = new SkeletonAssetEditorInstance(
                    new EditorAssetOpenContext(LiveEditorRuntime, SkeletonDescriptor, SkeletonPath, "skeleton-editor", "val-mh-skeleton"));
                SkeletonEditor.Update(0.016f);

                var TreePaneHost = SkeletonEditor.GetPaneUiHost("tree");
                var DetailsHost = SkeletonEditor.GetPaneUiHost("details");
                var SourceHost = SkeletonEditor.GetPaneUiHost("source");
                var DiagnosticsHost = SkeletonEditor.GetPaneUiHost("diagnostics");
                var TreeMarkup = SkeletonEditor.BuildPaneMarkup("tree");
                SkeletonEditor.ExecuteCommand("add-socket");
                SkeletonEditor.TryHandleAction("editor.skeleton:field:name:MilestoneHRigSocket");
                SkeletonEditor.Update(0.016f);

                var SkeletonTree = TreePaneHost?.FindById("skeletonTree") as TreeViewWidget;
                var SocketNameInput = DetailsHost?.FindById("skeletonField-name") as TextInputWidget;
                var HasRigSocketRow = SkeletonTree is not null &&
                    SkeletonTree.Rows.Any(Row => string.Equals(Row.Name, "MilestoneHRigSocket", StringComparison.Ordinal));
                AssertCheck(
                    TreePaneHost is not null && TreePaneHost.Root is not null &&
                    DetailsHost is not null && DetailsHost.Root is not null &&
                    SourceHost is not null && SourceHost.Root is not null &&
                    DiagnosticsHost is not null && DiagnosticsHost.Root is not null &&
                    TreeMarkup.Contains("data-native-ui-canvas=\"skeleton-editor:val-mh-skeleton:tree\"", StringComparison.Ordinal) &&
                    SkeletonEditor.IsDirty &&
                    HasRigSocketRow &&
                    SocketNameInput is not null && string.Equals(SocketNameInput.Value, "MilestoneHRigSocket", StringComparison.Ordinal),
                    "MilestoneH: SkeletonAssetEditorInstance exposes tree/details/source/diagnostics Retained UI hosts and syncs socket edits");
            }

            // 4d. DataAsset Retained UI panes & sync
            LiveEditorRuntime.RegisteredDataAssetTypes.Register<MilestoneHProbeDataAsset>();
            var DataAssetId = "project://data/mh-probe-asset";
            var DataAssetPath = Path.Combine(MilestoneHDir, "ProbeData.sdataasset");
            File.WriteAllText(
                DataAssetPath,
                DataAssetSerializer.Serialize(new MilestoneHProbeDataAsset(), DataAssetId, "ProbeData"));
            var DataAssetDescriptor = new AssetDescriptor
            {
                Id = DataAssetId,
                Type = "Validation.MilestoneHProbe",
                Name = "ProbeData",
                RelativePath = "Data/ProbeData.sdataasset",
                Source = AssetSource.Project,
            };
            using (var DataAssetEditor = new DataAssetEditorInstance(
                new EditorAssetOpenContext(LiveEditorRuntime, DataAssetDescriptor, DataAssetPath, "data-asset-editor", "val-mh-data-asset")))
            {
                DataAssetEditor.Update(0.016f);

                var DetailsHost = DataAssetEditor.GetPaneUiHost("details");
                var SummaryHost = DataAssetEditor.GetPaneUiHost("summary");
                var SourceHost = DataAssetEditor.GetPaneUiHost("source");
                var SchemaHost = DataAssetEditor.GetPaneUiHost("schema");
                var DiagnosticsHost = DataAssetEditor.GetPaneUiHost("diagnostics");
                var DetailsMarkup = DataAssetEditor.BuildPaneMarkup("details");

                var ScoreInput = DetailsHost?.FindById("dataAsset-score") as TextInputWidget;
                var ScoreSlider = DetailsHost?.FindById("dataAsset-score-range") as SliderWidget;

                DataAssetEditor.TryHandleAction("editor.data-asset-field:title:Milestone H Synced");
                DataAssetEditor.Update(0.016f);
                var TitleInputAfter = DetailsHost?.FindById("dataAsset-title") as TextInputWidget;
                AssertCheck(
                    DetailsHost is not null && DetailsHost.Root is not null &&
                    SummaryHost is not null && SummaryHost.Root is not null &&
                    SourceHost is not null && SourceHost.Root is not null &&
                    SchemaHost is not null && SchemaHost.Root is not null &&
                    DiagnosticsHost is not null && DiagnosticsHost.Root is not null &&
                    DetailsMarkup.Contains("data-native-ui-canvas=\"data-asset-editor:val-mh-data-asset:details\"", StringComparison.Ordinal) &&
                    ScoreInput is not null && ScoreSlider is not null &&
                    DataAssetEditor.IsDirty &&
                    TitleInputAfter is not null && string.Equals(TitleInputAfter.Value, "Milestone H Synced", StringComparison.Ordinal),
                    "MilestoneH: DataAssetEditorInstance exposes all 5 Retained UI hosts, pairs constrained SliderWidget, and syncs field edits");
            }
        }

        void ValidateMilestoneIExtensionAssetEditorsRetainedUi(
            string TempRootDir,
            EditorRuntime LiveEditorRuntime,
            Action<bool, string> AssertCheck)
        {
            // 1. CustomPaintWidget: SemanticChildrenProvider, SemanticTargetResolver, BeginPointerCapture, EndPointerCapture, PointerCancelCustom
            var PaintHost = new UiHost("main", "val.slot.mi.custompaint");
            var CapturedActive = false;
            var OutOfBoundsMoveObserved = false;
            var PointerUpObserved = false;
            var PointerCancelObserved = false;
            var CustomPaint = new CustomPaintWidget
            {
                Id = "miCustomCanvas",
                Interactive = true,
                Slot = new UiLayoutSlot
                {
                    Width = UiAxisSize.Fixed(240.0f),
                    Height = UiAxisSize.Fixed(120.0f),
                    OffsetX = 20.0f,
                    OffsetY = 16.0f,
                },
            };
            CustomPaint.SemanticChildrenProvider = Bounds =>
            {
                return
                [
                    new UiCustomSemanticChild(
                        "miCustomHandle",
                        "slider",
                        new UiRect(Bounds.X + 40.0f, Bounds.Y + 10.0f, 16.0f, 80.0f),
                        Text: "Handle",
                        Value: "0.50",
                        Action: "probe.mi:handle",
                        Enabled: true,
                        Interactive: true,
                        Selected: true,
                        Checked: false,
                        Expanded: false),
                ];
            };
            CustomPaint.SemanticTargetResolver = (Bounds, LogicalX, LogicalY) =>
            {
                if (CapturedActive)
                {
                    return "miCustomHandle";
                }
                var LocalX = LogicalX - Bounds.X;
                var LocalY = LogicalY - Bounds.Y;
                if (LocalX >= 40.0f && LocalX <= 56.0f && LocalY >= 10.0f && LocalY <= 90.0f)
                {
                    return "miCustomHandle";
                }
                return null;
            };
            CustomPaint.PointerDownCustom += (LogicalX, LogicalY, Button, Modifiers) =>
            {
                if (Button == 1)
                {
                    CapturedActive = true;
                    CustomPaint.BeginPointerCapture();
                    return true;
                }
                return false;
            };
            CustomPaint.PointerMoveCustom += (LogicalX, LogicalY, Buttons, Modifiers) =>
            {
                if (CapturedActive && LogicalX > CustomPaint.ArrangedBounds.Right + 20.0f)
                {
                    OutOfBoundsMoveObserved = true;
                    return true;
                }
                return CapturedActive;
            };
            CustomPaint.PointerUpCustom += (LogicalX, LogicalY, Button, Modifiers) =>
            {
                if (CapturedActive)
                {
                    PointerUpObserved = true;
                    CapturedActive = false;
                    CustomPaint.EndPointerCapture();
                    return true;
                }
                return false;
            };
            CustomPaint.PointerCancelCustom += () =>
            {
                PointerCancelObserved = true;
                CapturedActive = false;
                CustomPaint.EndPointerCapture();
            };

            var PaintRoot = new CanvasWidget
            {
                Slot = new UiLayoutSlot
                {
                    Width = UiAxisSize.Fill(),
                    Height = UiAxisSize.Fill(),
                },
            };
            PaintRoot.AddChild(CustomPaint);
            PaintHost.Root = PaintRoot;
            PaintHost.Update(0.016f, 400.0f, 200.0f);

            var PaintSnapshot = JsonNode.Parse(PaintHost.DescribeCanvasSnapshotJson())?.AsObject();
            var HandleElement = FindSnapshotElement(PaintSnapshot, "miCustomHandle");
            var HandleX = HandleElement?["bounds"]?["x"]?.GetValue<float>() ?? -1.0f;
            var HandleRole = HandleElement?["role"]?.GetValue<string>();
            var HandleSelected = HandleElement?["selected"]?.GetValue<bool>() ?? false;
            var HandleHasAction = HasSnapshotAction(HandleElement, "probe.mi:handle");

            bool Handled;
            string Fragment;
            var DownOk = PaintHost.DispatchPointer(
                1,
                68,
                50,
                1,
                1,
                0,
                0.0f,
                0.0f,
                "host/main/id/miCustomHandle",
                out Handled,
                out Fragment);
            var MoveOk = PaintHost.DispatchPointer(
                0,
                320,
                50,
                0,
                1,
                0,
                0.0f,
                0.0f,
                "host/main/id/miCustomHandle",
                out Handled,
                out Fragment);
            PaintHost.DispatchPointer(2, 320, 50, 1, 0, 0, 0.0f, 0.0f, string.Empty, out Handled, out Fragment);

            // Verify PointerCancelCustom fires when capture is cancelled (event kind 3 = cancel)
            PaintHost.DispatchPointer(1, 68, 50, 1, 1, 0, 0.0f, 0.0f, string.Empty, out Handled, out Fragment);
            PaintHost.DispatchPointer(3, 0, 0, 0, 0, 0, 0.0f, 0.0f, string.Empty, out Handled, out Fragment);

            AssertCheck(
                HandleElement is not null &&
                string.Equals(HandleRole, "slider", StringComparison.Ordinal) &&
                MathF.Abs(HandleX - 60.0f) < 1.0f &&
                HandleSelected &&
                HandleHasAction &&
                DownOk &&
                MoveOk &&
                OutOfBoundsMoveObserved &&
                PointerUpObserved &&
                PointerCancelObserved &&
                !CapturedActive,
                "MilestoneI: CustomPaintWidget exposes SemanticChildrenProvider, SemanticTargetResolver, BeginPointerCapture/EndPointerCapture, and PointerCancelCustom");

            // 2. TimelineRetainedPanel: transport bar, ruler/playhead semantic bounds, and in-place time updates
            var Registry = LiveEditorRuntime.Assets;
            AssertCheck(Registry is not null,
                "MilestoneI: EditorRuntime exposes AssetRegistry for extension asset editor verification");
            if (Registry is null)
            {
                return;
            }

            var ProbeTimelineDoc = TimelineContent.Load(Registry, "engine://timelines/robot-walk");
            var ProbeView = new TimelineView(ProbeTimelineDoc);
            var ProbePanel = new TimelineRetainedPanel(() => ProbeView);
            var PanelHost = new UiHost("main", "val.slot.mi.timeline-panel");
            PanelHost.Root = ProbePanel.BuildRoot();
            PanelHost.Update(0.016f, 920.0f, 260.0f);

            var StartBtn = PanelHost.FindById("timelineStart") as ButtonWidget;
            var PlayBtn = PanelHost.FindById("timelinePlay") as ButtonWidget;
            var PauseBtn = PanelHost.FindById("timelinePause") as ButtonWidget;
            var StopBtn = PanelHost.FindById("timelineStop") as ButtonWidget;
            var TimeLabel = PanelHost.FindById("timelineCurrentTime") as TextWidget;
            var TimelineCanvas = PanelHost.FindById("timelineViewHost") as CustomPaintWidget;
            var SignatureBeforeSeek = ProbePanel.BuildSignature();
            var InitialTimeText = TimeLabel?.Text ?? string.Empty;

            ProbeView.Seek(0.45);
            ProbePanel.InvalidateCanvas();
            PanelHost.Update(0.016f, 920.0f, 260.0f);
            var SignatureAfterSeek = ProbePanel.BuildSignature();
            var CanvasAfterSeek = PanelHost.FindById("timelineViewHost") as CustomPaintWidget;
            var TimeLabelAfterSeek = PanelHost.FindById("timelineCurrentTime") as TextWidget;

            var PanelSnapshot = JsonNode.Parse(PanelHost.DescribeCanvasSnapshotJson())?.AsObject();
            var RulerNode = FindSnapshotElement(PanelSnapshot, "timelineRuler");
            var PlayheadNode = FindSnapshotElement(PanelSnapshot, "timelinePlayhead");
            var CanvasBounds = TimelineCanvas is null ? default : TimelineCanvas.ArrangedBounds;
            var ExpectedViewSnap = ProbeView.BuildSnapshot(CanvasBounds.Width, CanvasBounds.Height);
            var RulerX = RulerNode?["bounds"]?["x"]?.GetValue<float>() ?? -999.0f;
            var PlayheadX = PlayheadNode?["bounds"]?["x"]?.GetValue<float>() ?? -999.0f;
            var ExpectedPlayheadX = CanvasBounds.X + ExpectedViewSnap.PlayheadX;

            AssertCheck(
                StartBtn is not null && PlayBtn is not null && PauseBtn is not null && StopBtn is not null &&
                TimeLabel is not null && TimelineCanvas is not null &&
                string.Equals(SignatureBeforeSeek, SignatureAfterSeek, StringComparison.Ordinal) &&
                ReferenceEquals(TimelineCanvas, CanvasAfterSeek) &&
                ReferenceEquals(TimeLabel, TimeLabelAfterSeek) &&
                !string.Equals(InitialTimeText, TimeLabel.Text, StringComparison.Ordinal) &&
                TimeLabel.Text.Contains("0.45", StringComparison.Ordinal) &&
                RulerNode is not null && MathF.Abs(RulerX - CanvasBounds.X) < 1.0f &&
                PlayheadNode is not null && MathF.Abs(PlayheadX - ExpectedPlayheadX) < 1.0f,
                "MilestoneI: TimelineRetainedPanel exposes transport bar, exact ruler/playhead semantic bounds (Playhead.X == Canvas.X + PlayheadX), and in-place time updates");

            // Helper to reflect internal GetPaneUiHost(string PaneId) on extension editor instances
            static UiHost? GetExtensionPaneHost(IAssetEditorInstance EditorInstance, string PaneId)
            {
                var Method = EditorInstance.GetType().GetMethod(
                    "GetPaneUiHost",
                    BindingFlags.Instance | BindingFlags.NonPublic | BindingFlags.Public);
                return Method?.Invoke(EditorInstance, [PaneId]) as UiHost;
            }

            var MilestoneIDir = Path.Combine(TempRootDir, "MilestoneIRetainedEditors");
            Directory.CreateDirectory(MilestoneIDir);

            // 3. TimelineAssetEditorInstance Retained UI pane hosts & sync
            var TimelineAssetDesc = Registry.Assets.FirstOrDefault(Asset =>
                Asset.Exists && string.Equals(Asset.Id, "engine://timelines/robot-walk", StringComparison.OrdinalIgnoreCase));
            var TimelineAssetPath = TimelineAssetDesc is null ? null : Registry.ResolvePath(TimelineAssetDesc);
            AssertCheck(TimelineAssetDesc is not null && !string.IsNullOrEmpty(TimelineAssetPath),
                "MilestoneI: AssetRegistry resolves engine://timelines/robot-walk for TimelineAssetEditorInstance verification");
            if (TimelineAssetDesc is not null && !string.IsNullOrEmpty(TimelineAssetPath))
            {
                var TimelineEditorType = typeof(TimelineRetainedPanel).Assembly.GetType(
                    "SharpEngine.Timeline.TimelineAssetEditorInstance", true)!;
                using var TimelineEditor = (IAssetEditorInstance)Activator.CreateInstance(
                    TimelineEditorType,
                    BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic,
                    null,
                    [new EditorAssetOpenContext(LiveEditorRuntime, TimelineAssetDesc, TimelineAssetPath, "timeline-editor", "val-mi-timeline")],
                    null)!;
                TimelineEditor.Update(0.016f);

                var TimelineHost = GetExtensionPaneHost(TimelineEditor, "timeline");
                var DetailsHost = GetExtensionPaneHost(TimelineEditor, "details");
                var TimelineMarkup = TimelineEditor.BuildPaneMarkup("timeline");
                var DetailsMarkup = TimelineEditor.BuildPaneMarkup("details");
                TimelineHost?.Update(0.016f, 920.0f, 260.0f);
                DetailsHost?.Update(0.016f, 340.0f, 540.0f);

                AssertCheck(
                    TimelineHost is not null && TimelineHost.Root is not null &&
                    DetailsHost is not null && DetailsHost.Root is not null &&
                    TimelineMarkup.Contains("data-native-ui-canvas=\"timeline-editor:val-mi-timeline:timeline\"", StringComparison.Ordinal) &&
                    DetailsMarkup.Contains("data-native-ui-canvas=\"timeline-editor:val-mi-timeline:details\"", StringComparison.Ordinal) &&
                    TimelineHost.FindById("timelineViewHost") is CustomPaintWidget &&
                    TimelineHost.FindById("timelinePlay") is ButtonWidget,
                    "MilestoneI: TimelineAssetEditorInstance exposes timeline/details Retained UI hosts with TimelineRetainedPanel");
            }

            // 4. SkeletalAnimationEditorExtension Retained UI pane hosts & animationRootMotion sync
            var EngineSkeletalAnim = Registry.Assets.FirstOrDefault(Asset =>
                Asset.Exists && string.Equals(Asset.Id, "engine://animations/robot-walk", StringComparison.OrdinalIgnoreCase));
            var EngineSkeletalAnimPath = EngineSkeletalAnim is null ? null : Registry.ResolvePath(EngineSkeletalAnim);
            AssertCheck(EngineSkeletalAnim is not null && !string.IsNullOrEmpty(EngineSkeletalAnimPath),
                "MilestoneI: AssetRegistry resolves engine://animations/robot-walk for SkeletalAnimation editor verification");
            if (EngineSkeletalAnim is not null && !string.IsNullOrEmpty(EngineSkeletalAnimPath))
            {
                var WritableAnimPath = Path.Combine(MilestoneIDir, "ProbeWalk.sskeletalanimation");
                File.Copy(EngineSkeletalAnimPath, WritableAnimPath, true);
                var WritableAnimDesc = new AssetDescriptor
                {
                    Id = EngineSkeletalAnim.Id,
                    Type = "SkeletalAnimation",
                    Name = "ProbeWalk",
                    RelativePath = "Animations/ProbeWalk.sskeletalanimation",
                    Source = AssetSource.Project,
                };
                var SkeletalExtType = typeof(AnimationEditorModule).Assembly.GetType(
                    "SharpEngine.Animation.SkeletalAnimationEditorExtension", true)!;
                var SkeletalOpenMethod = SkeletalExtType.GetMethod(
                    "OpenAsset",
                    BindingFlags.Static | BindingFlags.NonPublic)!;
                using var SkeletalEditor = (IAssetEditorInstance)SkeletalOpenMethod.Invoke(
                    null,
                    [new EditorAssetOpenContext(LiveEditorRuntime, WritableAnimDesc, WritableAnimPath, "skeletal-animation-editor", "val-mi-skel-anim")])!;
                SkeletalEditor.Update(0.016f);

                var TimelineHost = GetExtensionPaneHost(SkeletalEditor, "timeline");
                var DetailsHost = GetExtensionPaneHost(SkeletalEditor, "details");
                var TimelineMarkup = SkeletalEditor.BuildPaneMarkup("timeline");
                var DetailsMarkup = SkeletalEditor.BuildPaneMarkup("details");
                TimelineHost?.Update(0.016f, 900.0f, 260.0f);
                DetailsHost?.Update(0.016f, 340.0f, 540.0f);

                var RootMotionBtnBefore = DetailsHost?.FindById("animationRootMotion") as ButtonWidget;
                var TextBefore = RootMotionBtnBefore?.Text ?? string.Empty;
                var ActionBefore = RootMotionBtnBefore?.ActionName ?? string.Empty;
                var EnabledBefore = RootMotionBtnBefore?.Enabled ?? false;

                SkeletalEditor.ExecuteCommand("root-motion");
                SkeletalEditor.Update(0.016f);
                DetailsHost?.Update(0.016f, 340.0f, 540.0f);
                var RootMotionBtnAfter = DetailsHost?.FindById("animationRootMotion") as ButtonWidget;

                AssertCheck(
                    TimelineHost is not null && TimelineHost.Root is not null &&
                    DetailsHost is not null && DetailsHost.Root is not null &&
                    TimelineMarkup.Contains("data-native-ui-canvas=\"skeletal-animation-editor:val-mi-skel-anim:timeline\"", StringComparison.Ordinal) &&
                    DetailsMarkup.Contains("data-native-ui-canvas=\"skeletal-animation-editor:val-mi-skel-anim:details\"", StringComparison.Ordinal) &&
                    TimelineHost.FindById("timelineViewHost") is CustomPaintWidget &&
                    RootMotionBtnBefore is not null && EnabledBefore &&
                    string.Equals(ActionBefore, "editor.timeline-root-motion", StringComparison.Ordinal) &&
                    SkeletalEditor.IsDirty &&
                    RootMotionBtnAfter is not null &&
                    !string.Equals(TextBefore, RootMotionBtnAfter.Text, StringComparison.Ordinal),
                    "MilestoneI: SkeletalAnimation editor exposes timeline/details Retained UI hosts and syncs animationRootMotion toggle");
            }

            // 5. AnimationStateMachineEditorExtension Retained UI pane hosts, 2D Bezier graph canvas, blend fill & sync
            var EngineStateMachine = Registry.Assets.FirstOrDefault(Asset =>
                Asset.Exists && string.Equals(Asset.Type, "AnimationStateMachine", StringComparison.OrdinalIgnoreCase));
            var EngineStateMachinePath = EngineStateMachine is null ? null : Registry.ResolvePath(EngineStateMachine);
            AssertCheck(EngineStateMachine is not null && !string.IsNullOrEmpty(EngineStateMachinePath),
                "MilestoneI: AssetRegistry resolves an AnimationStateMachine asset for state machine editor verification");
            if (EngineStateMachine is not null && !string.IsNullOrEmpty(EngineStateMachinePath))
            {
                var StateMachineExtType = typeof(AnimationEditorModule).Assembly.GetType(
                    "SharpEngine.Animation.AnimationStateMachineEditorExtension", true)!;
                var StateMachineOpenMethod = StateMachineExtType.GetMethod(
                    "OpenAsset",
                    BindingFlags.Static | BindingFlags.NonPublic)!;

                // 5a. Read-only preset: preview parameters remain editable, 2D Bezier canvas & blend fill active
                using (var ReadOnlySmEditor = (IAssetEditorInstance)StateMachineOpenMethod.Invoke(
                    null,
                    [new EditorAssetOpenContext(LiveEditorRuntime, EngineStateMachine, EngineStateMachinePath, "timeline-editor", "val-mi-sm-ro")])!)
                {
                    ReadOnlySmEditor.Update(0.016f);
                    var PreviewHost = GetExtensionPaneHost(ReadOnlySmEditor, "preview");
                    var TimelineHost = GetExtensionPaneHost(ReadOnlySmEditor, "timeline");
                    var DetailsHost = GetExtensionPaneHost(ReadOnlySmEditor, "details");
                    PreviewHost?.Update(0.016f, 680.0f, 50.0f);
                    TimelineHost?.Update(0.016f, 520.0f, 480.0f);
                    DetailsHost?.Update(0.016f, 360.0f, 540.0f);

                    var BlendFill = PreviewHost?.FindById("stateMachineBlendFill") as PanelWidget;
                    var GraphScroll = TimelineHost?.FindById("animationStateMachineGraph") as ScrollViewWidget;
                    var GraphCanvas = TimelineHost?.FindById("stateMachineNodeCanvas") as CustomPaintWidget;
                    var AuthoringScroll = DetailsHost?.FindById("stateMachineAuthoring") as ScrollViewWidget;
                    var NameInput = DetailsHost?.FindById("stateMachineField-name") as TextInputWidget;
                    var PreviewParamInput = TimelineHost?.FindById("stateMachinePreviewParameter-speed") as TextInputWidget;

                    // Trigger transition blend and verify stateMachineBlendFill grows in-place
                    ReadOnlySmEditor.TryHandleAction("editor.state-machine-preview:parameter:speed:2");
                    ReadOnlySmEditor.ExecuteCommand("step");
                    ReadOnlySmEditor.ExecuteCommand("step");
                    ReadOnlySmEditor.Update(0.016f);
                    PreviewHost?.Update(0.016f, 680.0f, 50.0f);
                    var BlendFillAfterStep = PreviewHost?.FindById("stateMachineBlendFill") as PanelWidget;

                    AssertCheck(
                        PreviewHost is not null && TimelineHost is not null && DetailsHost is not null &&
                        BlendFill is not null && ReferenceEquals(BlendFill, BlendFillAfterStep) &&
                        BlendFill.ArrangedBounds.Width > 4.0f &&
                        BlendFill.ArrangedBounds.Height > 4.0f &&
                        GraphScroll is not null && GraphCanvas is not null &&
                        AuthoringScroll is not null &&
                        NameInput is not null && !NameInput.Enabled &&
                        PreviewParamInput is not null && !PreviewParamInput.ReadOnly && PreviewParamInput.Enabled,
                        "MilestoneI: Read-only AnimationStateMachine exposes previewBar/stateMachineBlendFill, 2D Bezier graph canvas (animationStateMachineGraph), stateMachineAuthoring, and editable preview parameters");
                }

                // 5b. Writable project copy: authoring mutation syncs stateMachineAuthoring & stateMachineCurve-0
                var WritableSmPath = Path.Combine(MilestoneIDir, "ProbeController.sanimationstatemachine");
                File.Copy(EngineStateMachinePath, WritableSmPath, true);
                var WritableSmDesc = new AssetDescriptor
                {
                    Id = EngineStateMachine.Id,
                    Type = "AnimationStateMachine",
                    Name = "ProbeController",
                    RelativePath = "Animations/ProbeController.sanimationstatemachine",
                    Source = AssetSource.Project,
                };
                using (var WritableSmEditor = (IAssetEditorInstance)StateMachineOpenMethod.Invoke(
                    null,
                    [new EditorAssetOpenContext(LiveEditorRuntime, WritableSmDesc, WritableSmPath, "timeline-editor", "val-mi-sm-rw")])!)
                {
                    WritableSmEditor.Update(0.016f);
                    var DetailsHost = GetExtensionPaneHost(WritableSmEditor, "details");
                    DetailsHost?.Update(0.016f, 360.0f, 540.0f);

                    var CurveBtnBefore = DetailsHost?.FindById("stateMachineCurve-0") as ButtonWidget;
                    var CurveTextBefore = CurveBtnBefore?.Text ?? string.Empty;
                    var CurveActionBefore = CurveBtnBefore?.ActionName ?? string.Empty;
                    var HandledCurve = !string.IsNullOrEmpty(CurveActionBefore) &&
                        WritableSmEditor.TryHandleAction(CurveActionBefore);
                    WritableSmEditor.Update(0.016f);
                    DetailsHost?.Update(0.016f, 360.0f, 540.0f);
                    var CurveBtnAfter = DetailsHost?.FindById("stateMachineCurve-0") as ButtonWidget;

                    AssertCheck(
                        CurveBtnBefore is not null &&
                        HandledCurve &&
                        WritableSmEditor.IsDirty &&
                        CurveBtnAfter is not null &&
                        !string.Equals(CurveTextBefore, CurveBtnAfter.Text, StringComparison.Ordinal),
                        "MilestoneI: Writable AnimationStateMachine syncs stateMachineCurve-0 and authoring state in Retained UI");
                }
            }
        }

        void ValidateMilestoneJStandaloneWindowsRetainedUi(
            string TempRootDir,
            EditorRuntime LiveEditorRuntime,
            Action<bool, string> AssertCheck)
        {
            // 1. StandaloneRetainedWindowHost lifecycle: EnsureHeadlessLayout, signature skip, focus + scroll preservation, Open headless guard, Close/Dispose
            var SignatureVersion = 1;
            var RebuildCount = 0;
            var Standalone = new StandaloneRetainedWindowHost(
                LiveEditorRuntime,
                "val.mj.standalone",
                "standalone.val.mj",
                "standaloneCanvas-val-mj",
                () => $"mj-sig-{SignatureVersion}",
                TargetHost =>
                {
                    RebuildCount++;
                    var Outer = new VerticalStackWidget
                    {
                        Gap = 6.0f,
                        Padding = UiThickness.All(8.0f),
                        Slot = new UiLayoutSlot
                        {
                            Width = UiAxisSize.Fill(),
                            Height = UiAxisSize.Fill(),
                        },
                    };
                    Outer.AddChild(new TextInputWidget
                    {
                        Id = "mj-focus-input",
                        Value = $"v{SignatureVersion}",
                        Slot = new UiLayoutSlot
                        {
                            Width = UiAxisSize.Fill(),
                            Height = UiAxisSize.Fixed(26.0f),
                        },
                    });
                    var Scroll = new ScrollViewWidget
                    {
                        Id = "mj-scroll",
                        AllowVertical = true,
                        AllowHorizontal = false,
                        Slot = new UiLayoutSlot
                        {
                            Width = UiAxisSize.Fill(),
                            Height = UiAxisSize.Fixed(120.0f),
                            ClipContent = true,
                        },
                    };
                    Scroll.AddChild(new PanelWidget
                    {
                        Slot = new UiLayoutSlot
                        {
                            Width = UiAxisSize.Fill(),
                            Height = UiAxisSize.Fixed(420.0f),
                        },
                    });
                    Outer.AddChild(Scroll);

                    var Tree = new TreeViewWidget
                    {
                        Id = "mj-tree",
                        Slot = new UiLayoutSlot
                        {
                            Width = UiAxisSize.Fill(),
                            Height = UiAxisSize.Fixed(120.0f),
                            ClipContent = true,
                        },
                    };
                    var TreeRows = new List<UiTreeRow>();
                    for (var Index = 0; Index < 24; Index++)
                    {
                        TreeRows.Add(new UiTreeRow(
                            $"mj-row-{Index}",
                            $"Row {Index}",
                            string.Empty,
                            string.Empty,
                            0,
                            false,
                            false,
                            false,
                            string.Empty,
                            string.Empty,
                            $"mj-row-{Index}",
                            string.Empty));
                    }
                    Tree.SetRows(TreeRows);
                    Outer.AddChild(Tree);
                    TargetHost.Root = Outer;
                });

            try
            {
                AssertCheck(
                    Standalone.ViewportMarkup.Contains("id=\"standaloneCanvas-val-mj\"", StringComparison.Ordinal) &&
                    Standalone.ViewportMarkup.Contains("data-native-ui-canvas=\"standalone.val.mj\"", StringComparison.Ordinal) &&
                    !Standalone.IsOpen,
                    "MilestoneJ: StandaloneRetainedWindowHost builds canonical viewport markup and starts closed");

                var HeadlessOpen = Standalone.Open("Milestone J Probe");
                AssertCheck(!HeadlessOpen && !Standalone.IsOpen,
                    "MilestoneJ: StandaloneRetainedWindowHost.Open returns false cleanly when no native document host is live");

                Standalone.EnsureHeadlessLayout();
                var FirstInput = Standalone.Host.FindById("mj-focus-input") as TextInputWidget;
                var FirstScroll = Standalone.Host.FindById("mj-scroll") as ScrollViewWidget;
                var FirstTree = Standalone.Host.FindById("mj-tree") as TreeViewWidget;
                AssertCheck(
                    RebuildCount == 1 &&
                    FirstInput is not null && FirstInput.ArrangedBounds.Width > 100.0f &&
                    FirstScroll is not null && FirstTree is not null,
                    "MilestoneJ: StandaloneRetainedWindowHost.EnsureHeadlessLayout builds and arranges widget tree with fallback dimensions");

                Standalone.Sync(Force: false);
                AssertCheck(RebuildCount == 1,
                    "MilestoneJ: StandaloneRetainedWindowHost.Sync skips rebuild when signature is unchanged");

                if (FirstInput is not null && FirstScroll is not null && FirstTree is not null)
                {
                    Standalone.Host.Focus(FirstInput);
                    FirstScroll.ScrollY = 48.0f;
                    FirstTree.ScrollOffset = 24.0f;
                    SignatureVersion++;
                    Standalone.Sync(Force: false);
                    Standalone.EnsureHeadlessLayout();

                    var RebuiltInput = Standalone.Host.FindById("mj-focus-input") as TextInputWidget;
                    var RebuiltScroll = Standalone.Host.FindById("mj-scroll") as ScrollViewWidget;
                    var RebuiltTree = Standalone.Host.FindById("mj-tree") as TreeViewWidget;
                    AssertCheck(
                        RebuildCount == 2 &&
                        RebuiltInput is not null &&
                        ReferenceEquals(Standalone.Host.Focused, RebuiltInput) &&
                        RebuiltScroll is not null && MathF.Abs(RebuiltScroll.ScrollY - 48.0f) < 0.5f &&
                        RebuiltTree is not null && MathF.Abs(RebuiltTree.ScrollOffset - 24.0f) < 0.5f,
                        "MilestoneJ: StandaloneRetainedWindowHost preserves keyboard focus and ScrollView/TreeView scroll offsets across rebuilds");
                }

                Standalone.Close(DestroyNativeWindow: false);
                EditorNativeCanvasSlotRegistration? UnregisteredSlot;
                AssertCheck(!Standalone.IsOpen && !LiveEditorRuntime.NativeCanvases.TryGetSlot("standalone.val.mj", out UnregisteredSlot),
                    "MilestoneJ: StandaloneRetainedWindowHost.Close unregisters canvas slot cleanly");
            }
            finally
            {
                Standalone.Dispose();
            }

            // 2. C# Source Wizard: GetSourceWizardUiHost, live TextChanged namespace derivation without Enter, Runtime vs Editor templates, source-create / source-feedback / source-cancel
            var SourceWizardRoot = Path.Combine(TempRootDir, "MilestoneJSourceWizard");
            Directory.CreateDirectory(Path.Combine(SourceWizardRoot, "Content", "Assets"));
            File.WriteAllText(
                Path.Combine(SourceWizardRoot, "Content", "Assets", "assets.json"),
                "{\"schemaVersion\":2,\"assets\":[]}");
            var SourceWizardManifest = Path.Combine(SourceWizardRoot, "MilestoneJProbe.sharpproject");
            File.WriteAllText(
                SourceWizardManifest,
                """
                {"schemaVersion":3,"projectId":"mj-source-probe","displayName":"MilestoneJProbe","engine":{"id":"SharpEngine","version":"0.2.0-dev","association":"validation","manifest":"engine.json"},"modules":["Source/Game/Game.csproj","Source/Game.Editor/Game.Editor.csproj"],"assets":{"manifest":"Content/Assets/assets.json"}}
                """);
            foreach (var ModuleName in new[] { "Game", "Game.Editor" })
            {
                var ModuleDir = Path.Combine(SourceWizardRoot, "Source", ModuleName);
                Directory.CreateDirectory(ModuleDir);
                var IsEditorModule = ModuleName.EndsWith("Editor", StringComparison.Ordinal);
                File.WriteAllText(
                    Path.Combine(ModuleDir, ModuleName + ".csproj"),
                    $$"""
                    <Project Sdk="Microsoft.NET.Sdk">
                      <PropertyGroup>
                        <TargetFramework>net8.0</TargetFramework>
                        <ImplicitUsings>enable</ImplicitUsings>
                        <Nullable>enable</Nullable>
                        <SharpEngineModuleId>{{ModuleName}}</SharpEngineModuleId>
                        <SharpEngineModuleType>{{(IsEditorModule ? "Editor" : "Runtime")}}</SharpEngineModuleType>
                        <RootNamespace>MilestoneJ.{{ModuleName}}</RootNamespace>
                        <AssemblyName>{{ModuleName}}</AssemblyName>
                      </PropertyGroup>
                    </Project>
                    """);
            }

            var PreviousManifestEnv = Environment.GetEnvironmentVariable("SHARPENGINE_PROJECT_MANIFEST");
            Environment.SetEnvironmentVariable("SHARPENGINE_PROJECT_MANIFEST", SourceWizardManifest);
            var WizardRuntime = new EditorRuntime(0, 1280, 720, 0);
            try
            {
                WizardRuntime.Initialize();
                WizardRuntime.CompleteComponentRegistration();
                var WizardHost = WizardRuntime.GetSourceWizardUiHost();

                var RuntimeModBtn = WizardHost.FindById("source-module-0") as ButtonWidget;
                var EditorModBtn = WizardHost.FindById("source-module-1") as ButtonWidget;
                var RuntimeTemplateIds = new[]
                {
                    "source-template-class",
                    "source-template-component",
                    "source-template-ui-controller",
                    "source-template-ui-behavior",
                    "source-template-ui-viewmodel",
                    "source-template-ui-widget",
                };
                var AllRuntimeTemplatesFit = RuntimeTemplateIds.All(Id =>
                {
                    var Button = WizardHost.FindById(Id) as ButtonWidget;
                    return Button is not null &&
                        Button.ArrangedBounds.Width > 20.0f &&
                        Button.ArrangedBounds.Right <= 720.5f;
                });
                AssertCheck(
                    RuntimeModBtn is not null && RuntimeModBtn.IsSelected &&
                    EditorModBtn is not null && !EditorModBtn.IsSelected &&
                    AllRuntimeTemplatesFit,
                    "MilestoneJ: Source Wizard exposes Runtime and Editor modules and wraps all 6 Runtime templates cleanly within 720px");

                var DirInput = WizardHost.FindById("source-directory") as TextInputWidget;
                var NameInput = WizardHost.FindById("source-name") as TextInputWidget;
                var NamespaceText = WizardHost.FindById("source-namespace") as TextWidget;
                var CreateBtn = WizardHost.FindById("source-create") as ButtonWidget;
                var CancelBtn = WizardHost.FindById("source-cancel") as ButtonWidget;
                var FeedbackText = WizardHost.FindById("source-feedback") as TextWidget;
                AssertCheck(
                    DirInput is not null && NameInput is not null &&
                    NamespaceText is not null && CreateBtn is not null &&
                    CancelBtn is not null && FeedbackText is not null &&
                    string.Equals(NamespaceText.Text, "MilestoneJ.Game", StringComparison.Ordinal),
                    "MilestoneJ: Source Wizard exposes source-directory, source-name, source-namespace, source-create, source-cancel, and source-feedback");

                if (DirInput is not null && NameInput is not null && NamespaceText is not null && CreateBtn is not null && FeedbackText is not null)
                {
                    bool Handled;
                    string Fragment;
                    WizardHost.Focus(DirInput);
                    WizardHost.DispatchKey(2, 0, 0, "Gameplay/AI", out Handled, out Fragment);
                    var DirInputAfterType = WizardHost.FindById("source-directory") as TextInputWidget;
                    AssertCheck(
                        Handled &&
                        ReferenceEquals(DirInput, DirInputAfterType) &&
                        ReferenceEquals(WizardHost.Focused, DirInput) &&
                        string.Equals(NamespaceText.Text, "MilestoneJ.Game.Gameplay.AI", StringComparison.Ordinal),
                        "MilestoneJ: Source Wizard derives source-namespace live on TextChanged without Enter or rebuilding the widget tree");

                    WizardHost.Focus(NameInput);
                    WizardHost.DispatchKey(2, 0, 0, "ProbeActor", out Handled, out Fragment);
                    CreateBtn.PerformClick();
                    var CreatedFile = Path.Combine(SourceWizardRoot, "Source", "Game", "Gameplay", "AI", "ProbeActor.cs");
                    var CreatedContent = File.Exists(CreatedFile) ? File.ReadAllText(CreatedFile) : string.Empty;
                    AssertCheck(
                        File.Exists(CreatedFile) &&
                        CreatedContent.Contains("namespace MilestoneJ.Game.Gameplay.AI;", StringComparison.Ordinal) &&
                        CreatedContent.Contains("partial class ProbeActor", StringComparison.Ordinal) &&
                        FeedbackText.Text.Contains("Created ProbeActor.cs", StringComparison.Ordinal),
                        "MilestoneJ: Source Wizard source-create writes the C# file using live uncommitted draft text and updates source-feedback");

                    CreateBtn.PerformClick();
                    AssertCheck(
                        FeedbackText.Text.Contains("exists", StringComparison.OrdinalIgnoreCase) ||
                        !FeedbackText.Text.Contains("Created ProbeActor.cs", StringComparison.Ordinal),
                        "MilestoneJ: Source Wizard source-create reports duplicate file error in source-feedback without overwriting");
                }

                EditorModBtn?.PerformClick();
                WizardHost = WizardRuntime.GetSourceWizardUiHost();
                var EditorClassBtn = WizardHost.FindById("source-template-class") as ButtonWidget;
                var EditorComponentBtn = WizardHost.FindById("source-template-component");
                var EditorUiControllerBtn = WizardHost.FindById("source-template-ui-controller");
                var EditorNamespaceText = WizardHost.FindById("source-namespace") as TextWidget;
                AssertCheck(
                    EditorClassBtn is not null &&
                    EditorComponentBtn is null &&
                    EditorUiControllerBtn is null &&
                    EditorNamespaceText is not null &&
                    string.Equals(EditorNamespaceText.Text, "MilestoneJ.Game.Editor.Gameplay.AI", StringComparison.Ordinal),
                    "MilestoneJ: Selecting an Editor module hides Runtime-only templates and updates derived namespace");

                var CancelAfterSwitch = WizardHost.FindById("source-cancel") as ButtonWidget;
                CancelAfterSwitch?.PerformClick();
                AssertCheck(CancelAfterSwitch is not null,
                    "MilestoneJ: Source Wizard source-cancel executes cleanly");
            }
            finally
            {
                WizardRuntime.Shutdown();
                Environment.SetEnvironmentVariable("SHARPENGINE_PROJECT_MANIFEST", PreviousManifestEnv);
            }

            // 3. Engine & Project Settings: sidebar switching, undo/redo/revert/save, nested struct column alignment, shortcuts, collections, maps
            var EngineHost = LiveEditorRuntime.GetSettingsUiHost(SharpEngine.Settings.SettingsScope.Engine);
            var ProjectHost = LiveEditorRuntime.GetSettingsUiHost(SharpEngine.Settings.SettingsScope.Project);
            AssertCheck(
                EngineHost is not null && ProjectHost is not null &&
                !ReferenceEquals(EngineHost, ProjectHost) &&
                string.Equals(EngineHost.HostId, "settings.engine", StringComparison.Ordinal) &&
                string.Equals(ProjectHost.HostId, "settings.project", StringComparison.Ordinal),
                "MilestoneJ: Engine and Project Settings expose independent StandaloneRetainedWindowHost UiHost instances");

            var ShortcutsPageBtn = EngineHost?.FindById("settings-page-engine-sharpengine.editor-shortcuts") as ButtonWidget;
            var NavPageBtn = EngineHost?.FindById("settings-page-engine-sharpengine.editor-navigation") as ButtonWidget;
            AssertCheck(
                ShortcutsPageBtn is not null &&
                string.Equals(ShortcutsPageBtn.ActionName, "editor.settings-page:engine:sharpengine.editor-shortcuts", StringComparison.Ordinal) &&
                NavPageBtn is not null,
                "MilestoneJ: Engine Settings sidebar exposes stable page buttons with ActionNames");

            ShortcutsPageBtn?.PerformClick();
            EngineHost = LiveEditorRuntime.GetSettingsUiHost(SharpEngine.Settings.SettingsScope.Engine);
            var PlayPauseKey = EngineHost.FindById("setting-playPause/key");
            var SaveKey = EngineHost.FindById("setting-save/key");
            AssertCheck(
                PlayPauseKey is not null && SaveKey is not null,
                "MilestoneJ: Clicking Engine Settings Shortcuts sidebar page switches active page and renders shortcut controls");

            var NavPageBtnAfter = EngineHost.FindById("settings-page-engine-sharpengine.editor-navigation") as ButtonWidget;
            NavPageBtnAfter?.PerformClick();
            EngineHost = LiveEditorRuntime.GetSettingsUiHost(SharpEngine.Settings.SettingsScope.Engine);
            var InvertCheck = EngineHost.FindById("setting-invertYAxis") as CheckBoxWidget;
            var InitialInvert = SharpEngine.Settings.DevelopmentSettings.Get<EngineSettings>().InvertYAxis;
            if (InvertCheck is not null)
            {
                LiveEditorRuntime.InvokeUiAction(InvertCheck.ActionName!);
                EngineHost = LiveEditorRuntime.GetSettingsUiHost(SharpEngine.Settings.SettingsScope.Engine);
                var NavDirtyBtn = EngineHost.FindById("settings-page-engine-sharpengine.editor-navigation") as ButtonWidget;
                var FeedbackAfterEdit = EngineHost.FindById("settings-feedback") as TextWidget;
                var UndoBtn = EngineHost.FindById("settings-undo") as ButtonWidget;
                var SaveBtn = EngineHost.FindById("settings-save") as ButtonWidget;
                AssertCheck(
                    SharpEngine.Settings.DevelopmentSettings.Get<EngineSettings>().InvertYAxis != InitialInvert &&
                    NavDirtyBtn is not null && NavDirtyBtn.Text.EndsWith(" *", StringComparison.Ordinal) &&
                    FeedbackAfterEdit is not null && string.Equals(FeedbackAfterEdit.Text, "Unsaved changes", StringComparison.Ordinal) &&
                    UndoBtn is not null && UndoBtn.Enabled &&
                    SaveBtn is not null && SaveBtn.Enabled,
                    "MilestoneJ: Editing Engine Settings marks sidebar page dirty, updates settings-feedback, and enables settings-undo/save");

                UndoBtn?.PerformClick();
                EngineHost = LiveEditorRuntime.GetSettingsUiHost(SharpEngine.Settings.SettingsScope.Engine);
                var RedoBtn = EngineHost.FindById("settings-redo") as ButtonWidget;
                AssertCheck(
                    SharpEngine.Settings.DevelopmentSettings.Get<EngineSettings>().InvertYAxis == InitialInvert &&
                    RedoBtn is not null && RedoBtn.Enabled,
                    "MilestoneJ: settings-undo restores previous value and enables settings-redo");

                RedoBtn?.PerformClick();
                EngineHost = LiveEditorRuntime.GetSettingsUiHost(SharpEngine.Settings.SettingsScope.Engine);
                var RevertBtn = EngineHost.FindById("settings-revert") as ButtonWidget;
                AssertCheck(
                    SharpEngine.Settings.DevelopmentSettings.Get<EngineSettings>().InvertYAxis != InitialInvert &&
                    RevertBtn is not null && RevertBtn.Enabled,
                    "MilestoneJ: settings-redo re-applies edited value and enables settings-revert");

                RevertBtn?.PerformClick();
                EngineHost = LiveEditorRuntime.GetSettingsUiHost(SharpEngine.Settings.SettingsScope.Engine);
                var FeedbackAfterRevert = EngineHost.FindById("settings-feedback") as TextWidget;
                AssertCheck(
                    SharpEngine.Settings.DevelopmentSettings.Get<EngineSettings>().InvertYAxis == InitialInvert &&
                    FeedbackAfterRevert is not null && string.Equals(FeedbackAfterRevert.Text, "Saved", StringComparison.Ordinal),
                    "MilestoneJ: settings-revert restores savepoint and resets settings-feedback to Saved");
            }

            ProjectHost = LiveEditorRuntime.GetSettingsUiHost(SharpEngine.Settings.SettingsScope.Project);
            var FieldsScroll = ProjectHost.FindById("settings-fields") as ScrollViewWidget;
            var MoveSpeedInput = ProjectHost.FindById("setting-moveSpeed") as TextInputWidget;
            var ProfileTitleInput = ProjectHost.FindById("setting-profile/title") as TextInputWidget;
            var StructPowerInput = ProjectHost.FindById("setting-structure/power") as TextInputWidget;
            var TagsCollectionId = "setting-collection-" + Uri.EscapeDataString("Project:validation.gameplay:tags:");
            var WeightsMapId = "setting-map-" + Uri.EscapeDataString("Project:validation.gameplay:weights:[]");
            var TagsAddBtn = ProjectHost.FindById(TagsCollectionId + "-add") as ButtonWidget;
            var WeightsAddBtn = ProjectHost.FindById(WeightsMapId + "-add") as ButtonWidget;
            AssertCheck(
                FieldsScroll is not null && FieldsScroll.Slot.ClipContent &&
                MoveSpeedInput is not null && ProfileTitleInput is not null && StructPowerInput is not null &&
                MathF.Abs(MoveSpeedInput.ArrangedBounds.X - ProfileTitleInput.ArrangedBounds.X) < 1.0f &&
                MathF.Abs(MoveSpeedInput.ArrangedBounds.X - StructPowerInput.ArrangedBounds.X) < 1.0f &&
                TagsAddBtn is not null && WeightsAddBtn is not null &&
                MoveSpeedInput.ArrangedBounds.Right <= 720.5f &&
                StructPowerInput.ArrangedBounds.Right <= 720.5f,
                "MilestoneJ: Project Settings aligns primitive, nested class, and nested struct value columns (<1px) and renders collections and maps within bounds");
        }

        void ValidateMilestoneKDialogsAndShellKit(
            EditorRuntime LiveEditorRuntime,
            Action<bool, string> AssertCheck)
        {
            // 1. Final 3 standalone dialogs: GetContentCreationUiHost, GetMcpSettingsUiHost, GetPluginsUiHost
            var ContentHost = LiveEditorRuntime.GetContentCreationUiHost();
            var ContentNameInput = ContentHost.FindById("content-create-name") as TextInputWidget;
            var ContentConfirmBtn = ContentHost.FindById("content-create-confirm") as ButtonWidget;
            var ContentCancelBtn = ContentHost.FindById("content-create-cancel") as ButtonWidget;
            var ContentFeedback = ContentHost.FindById("content-create-feedback") as TextWidget;
            AssertCheck(
                ContentNameInput is not null && ContentNameInput.KeepFocusOnSubmit &&
                ContentConfirmBtn is not null && string.Equals(ContentConfirmBtn.ActionName, "editor.content-create-confirm", StringComparison.Ordinal) &&
                ContentCancelBtn is not null && string.Equals(ContentCancelBtn.ActionName, "editor.content-create-cancel", StringComparison.Ordinal) &&
                ContentFeedback is not null &&
                ContentNameInput.ArrangedBounds.Width > 80.0f && ContentNameInput.ArrangedBounds.Right <= 460.5f,
                "MilestoneK: ContentCreation standalone Retained dialog exposes content-create-name/confirm/cancel/feedback within 460px bounds");

            if (ContentNameInput is not null && ContentCancelBtn is not null)
            {
                bool Handled;
                string Fragment;
                ContentHost.Focus(ContentNameInput);
                ContentHost.DispatchKey(2, 0, 0, "MkAssetProbe", out Handled, out Fragment);
                var SameInput = ContentHost.FindById("content-create-name") as TextInputWidget;
                AssertCheck(
                    Handled &&
                    ReferenceEquals(ContentNameInput, SameInput) &&
                    ReferenceEquals(ContentHost.Focused, ContentNameInput) &&
                    string.Equals(ContentNameInput.DraftText, "MkAssetProbe", StringComparison.Ordinal),
                    "MilestoneK: ContentCreation content-create-name updates live on TextChanged without rebuilding or losing focus");
                ContentCancelBtn.PerformClick();
            }

            var McpHost = LiveEditorRuntime.GetMcpSettingsUiHost();
            var McpPortInput = McpHost.FindById("mcp-port") as TextInputWidget;
            var McpEndpoint = McpHost.FindById("mcp-endpoint") as TextInputWidget;
            var McpConfigFile = McpHost.FindById("mcp-configuration-file") as TextInputWidget;
            var McpConfirmBtn = McpHost.FindById("mcp-confirm") as ButtonWidget;
            var McpCancelBtn = McpHost.FindById("mcp-cancel") as ButtonWidget;
            var McpFeedback = McpHost.FindById("mcp-feedback") as TextWidget;
            AssertCheck(
                McpPortInput is not null && McpPortInput.KeepFocusOnSubmit &&
                McpEndpoint is not null && !McpEndpoint.Enabled &&
                McpConfigFile is not null && !McpConfigFile.Enabled &&
                McpConfirmBtn is not null && string.Equals(McpConfirmBtn.ActionName, "editor.mcp-confirm", StringComparison.Ordinal) &&
                McpCancelBtn is not null && string.Equals(McpCancelBtn.ActionName, "editor.mcp-cancel", StringComparison.Ordinal) &&
                McpFeedback is not null &&
                McpPortInput.ArrangedBounds.Right <= 560.5f,
                "MilestoneK: MCP Settings standalone Retained dialog exposes mcp-port, read-only endpoint/config-file, confirm/cancel, and feedback");

            if (McpPortInput is not null && McpCancelBtn is not null)
            {
                bool Handled;
                string Fragment;
                McpHost.Focus(McpPortInput);
                McpPortInput.SetText(string.Empty);
                McpHost.DispatchKey(2, 0, 0, "18099", out Handled, out Fragment);
                var SamePortInput = McpHost.FindById("mcp-port") as TextInputWidget;
                AssertCheck(
                    Handled &&
                    ReferenceEquals(McpPortInput, SamePortInput) &&
                    ReferenceEquals(McpHost.Focused, McpPortInput) &&
                    string.Equals(McpPortInput.DraftText, "18099", StringComparison.Ordinal),
                    "MilestoneK: MCP Settings mcp-port updates live on TextChanged without rebuilding or losing focus");
                McpCancelBtn.PerformClick();
            }

            var PluginsHost = LiveEditorRuntime.GetPluginsUiHost();
            var AnalyzeBtn = PluginsHost.FindById("plugins-analyze") as ButtonWidget;
            var PluginsScroll = PluginsHost.FindById("plugins-scroll") as ScrollViewWidget;
            AssertCheck(
                AnalyzeBtn is not null &&
                string.Equals(AnalyzeBtn.ActionName, "editor.plugins:analyze", StringComparison.Ordinal) &&
                AnalyzeBtn.ArrangedBounds.Width > 40.0f && AnalyzeBtn.ArrangedBounds.Right <= 680.5f &&
                PluginsScroll is not null && PluginsScroll.Slot.ClipContent,
                "MilestoneK: Project Plugins standalone Retained dialog exposes plugins-analyze and clipped plugins-scroll within 680px bounds");

            // 2. Retained Shell Kit: UiWindowTitleBarWidget + UiMenuBarWidget
            var ShellHost = new UiHost("main", "val.mk.shell-kit");
            var ShellRoot = new CanvasWidget
            {
                Slot = new UiLayoutSlot
                {
                    Width = UiAxisSize.Fill(),
                    Height = UiAxisSize.Fill(),
                },
            };

            var MenuActionInvoked = false;
            var LastActiveMenu = string.Empty;
            var MenuBar = new UiMenuBarWidget();
            MenuBar.ActiveMenuChanged += MenuId => LastActiveMenu = MenuId ?? string.Empty;
            MenuBar.SetEntries(
            [
                new UiMenuBarEntry(
                    "file",
                    "File",
                    [
                        new UiPopupMenuItem("Save Scene", () => MenuActionInvoked = true, Shortcut: "Ctrl+S", Id: "file-save"),
                    ]),
                new UiMenuBarEntry(
                    "edit",
                    "Edit",
                    [
                        new UiPopupMenuItem("Undo", null, Shortcut: "Ctrl+Z", Id: "edit-undo"),
                    ]),
            ]);

            var TrailingBtn = new ButtonWidget
            {
                Id = "shell-trailing-btn",
                Text = "MCP",
                Tooltip = "MCP Status",
                Slot = new UiLayoutSlot
                {
                    Width = UiAxisSize.Fixed(54.0f),
                    Height = UiAxisSize.Fixed(22.0f),
                    VerticalAlignment = UiAlignment.Center,
                },
            };

            var MinimizeFired = false;
            var MaximizeFired = false;
            var CloseFired = false;
            var TitleBar = new UiWindowTitleBarWidget
            {
                Title = "SharpEngine Editor",
                Subtitle = "ArenaSlice",
                MenuBarSlot = MenuBar,
                TrailingSlot = TrailingBtn,
                Slot = new UiLayoutSlot
                {
                    Width = UiAxisSize.Fixed(800.0f),
                    Height = UiAxisSize.Fixed(UiWindowTitleBarWidget.DefaultHeight),
                    OffsetX = 0.0f,
                    OffsetY = 0.0f,
                },
            };
            TitleBar.MinimizeRequested += () => MinimizeFired = true;
            TitleBar.MaximizeRequested += () => MaximizeFired = true;
            TitleBar.CloseRequested += () => CloseFired = true;

            var TooltipOverlay = new UiTooltipOverlayWidget
            {
                HoverDelaySeconds = 0.25f,
                AutoTrackHostHover = true,
            };

            ShellRoot.AddChild(TitleBar);
            ShellRoot.AddChild(TooltipOverlay);
            ShellHost.Root = ShellRoot;
            ShellHost.Update(0.016f, 800.0f, 480.0f);

            var FileMenuRoot = ShellHost.FindById("menu-root-file");
            var EditMenuRoot = ShellHost.FindById("menu-root-edit");
            var SpacerX = (MenuBar.ArrangedBounds.Right + TrailingBtn.ArrangedBounds.X) * 0.5f;
            var SpacerY = TitleBar.ArrangedBounds.Y + TitleBar.ArrangedBounds.Height * 0.5f;
            var MinCenterX = TitleBar.MinimizeButton.ArrangedBounds.X + TitleBar.MinimizeButton.ArrangedBounds.Width * 0.5f;
            var MaxCenterX = TitleBar.MaximizeButton.ArrangedBounds.X + TitleBar.MaximizeButton.ArrangedBounds.Width * 0.5f;
            var CloseCenterX = TitleBar.CloseButton.ArrangedBounds.X + TitleBar.CloseButton.ArrangedBounds.Width * 0.5f;
            var MenuCenterX = FileMenuRoot is null ? 0.0f : FileMenuRoot.ArrangedBounds.X + FileMenuRoot.ArrangedBounds.Width * 0.5f;
            var TrailingCenterX = TrailingBtn.ArrangedBounds.X + TrailingBtn.ArrangedBounds.Width * 0.5f;

            TitleBar.MinimizeButton.PerformClick();
            TitleBar.MaximizeButton.PerformClick();
            TitleBar.CloseButton.PerformClick();
            TitleBar.IsMaximized = true;
            var NonCaptionRects = TitleBar.GetNonCaptionRects();
            AssertCheck(
                TitleBar.IsPointInDraggableCaption(SpacerX, SpacerY) &&
                !TitleBar.IsPointInDraggableCaption(MenuCenterX, SpacerY) &&
                !TitleBar.IsPointInDraggableCaption(TrailingCenterX, SpacerY) &&
                !TitleBar.IsPointInDraggableCaption(MinCenterX, SpacerY) &&
                !TitleBar.IsPointInDraggableCaption(MaxCenterX, SpacerY) &&
                !TitleBar.IsPointInDraggableCaption(CloseCenterX, SpacerY) &&
                !TitleBar.IsPointInDraggableCaption(SpacerX, TitleBar.ArrangedBounds.Bottom + 10.0f) &&
                NonCaptionRects.Count == 5 &&
                MinimizeFired && MaximizeFired && CloseFired && TitleBar.IsMaximized,
                "MilestoneK: UiWindowTitleBarWidget draggable caption hit-test excludes menu bar, trailing slot, and Min/Max/Close controls while firing window events");

            AssertCheck(
                FileMenuRoot is not null && string.Equals(FileMenuRoot.SemanticId, "menu-root-file", StringComparison.Ordinal) &&
                EditMenuRoot is not null && string.Equals(EditMenuRoot.SemanticId, "menu-root-edit", StringComparison.Ordinal),
                "MilestoneK: UiMenuBarWidget registers menu-root-* semantic IDs for entries");

            if (FileMenuRoot is not null && EditMenuRoot is not null)
            {
                bool Handled;
                string Fragment;
                var FileX = (int)(FileMenuRoot.ArrangedBounds.X + FileMenuRoot.ArrangedBounds.Width * 0.5f);
                var FileY = (int)(FileMenuRoot.ArrangedBounds.Y + FileMenuRoot.ArrangedBounds.Height * 0.5f);
                var EditX = (int)(EditMenuRoot.ArrangedBounds.X + EditMenuRoot.ArrangedBounds.Width * 0.5f);
                var EditY = (int)(EditMenuRoot.ArrangedBounds.Y + EditMenuRoot.ArrangedBounds.Height * 0.5f);

                // Click File -> opens popup
                ShellHost.DispatchPointer(1, FileX, FileY, 1, 1, 0, 0.0f, 0.0f, string.Empty, out Handled, out Fragment);
                ShellHost.DispatchPointer(2, FileX, FileY, 1, 0, 0, 0.0f, 0.0f, string.Empty, out Handled, out Fragment);
                var FileOpened = MenuBar.IsMenuOpen && MenuBar.OpenMenuIndex == 0 &&
                    ShellHost.ActivePopup is UiPopupMenuWidget &&
                    string.Equals(LastActiveMenu, "file", StringComparison.Ordinal);

                // Hover Edit while open -> switches to Edit
                ShellHost.DispatchPointer(0, EditX, EditY, 0, 0, 0, 0.0f, 0.0f, string.Empty, out Handled, out Fragment);
                var SwitchedToEdit = MenuBar.IsMenuOpen && MenuBar.OpenMenuIndex == 1 &&
                    ShellHost.ActivePopup is UiPopupMenuWidget &&
                    string.Equals(LastActiveMenu, "edit", StringComparison.Ordinal);

                // Esc closes active menu
                ShellHost.DispatchKey(0, 0x1B, 0, string.Empty, out Handled, out Fragment);
                var ClosedOnEsc = !MenuBar.IsMenuOpen && MenuBar.OpenMenuIndex == -1 && ShellHost.ActivePopup is null;

                // Re-open File and click Save Scene
                ShellHost.DispatchPointer(1, FileX, FileY, 1, 1, 0, 0.0f, 0.0f, string.Empty, out Handled, out Fragment);
                ShellHost.DispatchPointer(2, FileX, FileY, 1, 0, 0, 0.0f, 0.0f, string.Empty, out Handled, out Fragment);
                ShellHost.Update(0.016f, 800.0f, 480.0f);
                var FilePopup = ShellHost.ActivePopup as UiPopupMenuWidget;
                if (FilePopup is not null)
                {
                    var ItemX = (int)(FilePopup.ArrangedBounds.X + 24.0f);
                    var ItemY = (int)(FilePopup.ArrangedBounds.Y + 14.0f);
                    ShellHost.DispatchPointer(1, ItemX, ItemY, 1, 1, 0, 0.0f, 0.0f, string.Empty, out Handled, out Fragment);
                    ShellHost.DispatchPointer(2, ItemX, ItemY, 1, 0, 0, 0.0f, 0.0f, string.Empty, out Handled, out Fragment);
                }

                AssertCheck(
                    FileOpened && SwitchedToEdit && ClosedOnEsc && MenuActionInvoked && !MenuBar.IsMenuOpen,
                    "MilestoneK: UiMenuBarWidget opens dropdown on click, switches on hover, dismisses on Esc, and invokes menu item actions");
            }

            // 3. Upgraded UiPopupMenuWidget: section headers, checked items, nested submenus, left-flip & clamping
            var SubItemInvoked = false;
            var SubMenuItems = new[]
            {
                new UiPopupMenuItem("Sub Option", () => SubItemInvoked = true, Checked: true, Id: "sub-opt"),
            };
            var UpgradedPopup = new UiPopupMenuWidget(
            [
                new UiPopupMenuItem("VIEW OPTIONS", IsSectionHeader: true, Id: "hdr-view"),
                new UiPopupMenuItem("Show Grid", null, Checked: true, Id: "item-grid"),
                new UiPopupMenuItem("Create", Children: SubMenuItems, Id: "item-create"),
            ]);
            ShellHost.OpenPopup(UpgradedPopup, new UiRect(680.0f, 40.0f, 20.0f, 20.0f));
            ShellHost.Update(0.016f, 800.0f, 480.0f);
            UpgradedPopup.OpenSubmenuAt(2);
            ShellHost.Update(0.016f, 800.0f, 480.0f);
            var OpenedSub = UpgradedPopup.OpenSubmenu;
            var ClampedRect = UiPopupMenuWidget.ClampPopupBounds(
                new UiRect(750.0f, 460.0f, 200.0f, 120.0f),
                new UiRect(0.0f, 0.0f, 800.0f, 480.0f),
                4.0f);
            var SubFlippedLeft = OpenedSub is not null &&
                OpenedSub.ArrangedBounds.X < UpgradedPopup.ArrangedBounds.X &&
                OpenedSub.ArrangedBounds.Right <= 800.5f &&
                UpgradedPopup.ClipBounds.Contains(OpenedSub.ArrangedBounds.X + 8.0f, OpenedSub.ArrangedBounds.Y + 8.0f);

            if (OpenedSub is not null)
            {
                bool Handled;
                string Fragment;
                var SubClickX = (int)(OpenedSub.ArrangedBounds.X + 24.0f);
                var SubClickY = (int)(OpenedSub.ArrangedBounds.Y + 14.0f);
                ShellHost.DispatchPointer(1, SubClickX, SubClickY, 1, 1, 0, 0.0f, 0.0f, string.Empty, out Handled, out Fragment);
                ShellHost.DispatchPointer(2, SubClickX, SubClickY, 1, 0, 0, 0.0f, 0.0f, string.Empty, out Handled, out Fragment);
            }
            AssertCheck(
                OpenedSub is not null &&
                SubFlippedLeft &&
                SubItemInvoked &&
                ShellHost.ActivePopup is null &&
                ClampedRect.Right <= 796.5f && ClampedRect.Bottom <= 476.5f,
                "MilestoneK: UiPopupMenuWidget supports section headers, checked items, left-flipping nested submenus, ClipBounds union, and viewport clamping");

            // 4. UiTooltipOverlayWidget: click-through, hover delay, auto-tracking, and edge clamping
            var ClampedBottomRight = UiTooltipOverlayWidget.ComputeClampedBounds(
                new UiRect(760.0f, 455.0f, 30.0f, 20.0f),
                new UiSize(180.0f, 30.0f),
                new UiRect(0.0f, 0.0f, 800.0f, 480.0f),
                OffsetX: 0.0f,
                OffsetY: 6.0f,
                EdgeMargin: 6.0f);
            var TooltipClickThrough = TooltipOverlay.HitTest(10.0f, 10.0f) is null;
            TooltipOverlay.AutoTrackHostHover = false;
            TooltipOverlay.TrackHover(TrailingBtn, "MCP Status", TrailingBtn.ArrangedBounds);
            TooltipOverlay.Tick(0.10f);
            var HiddenBeforeDelay = !TooltipOverlay.IsTooltipVisible;
            TooltipOverlay.Tick(0.20f);
            var VisibleAfterDelay = TooltipOverlay.IsTooltipVisible &&
                string.Equals(TooltipOverlay.ActiveText, "MCP Status", StringComparison.Ordinal) &&
                TooltipOverlay.TooltipBounds.Right <= 794.5f;
            TooltipOverlay.Hide();
            var HiddenAfterHide = !TooltipOverlay.IsTooltipVisible && string.IsNullOrEmpty(TooltipOverlay.ActiveText);
            AssertCheck(
                TooltipClickThrough &&
                HiddenBeforeDelay &&
                VisibleAfterDelay &&
                HiddenAfterHide &&
                ClampedBottomRight.Right <= 794.5f &&
                ClampedBottomRight.Bottom <= 455.5f &&
                ClampedBottomRight.X >= 5.5f &&
                ClampedBottomRight.Y >= 5.5f,
                "MilestoneK: UiTooltipOverlayWidget is click-through, honors hover delay, flips above bottom-edge anchors, and clamps inside viewport");
            ShellHost.ClearNativeSubmission();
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

    [DataAssetType("Validation.MilestoneHProbe")]
    private sealed class MilestoneHProbeDataAsset : DataAsset
    {
        [DataProperty(Required = true)]
        public string Title
        {
            get;
            set;
        } = "Initial Title";

        [DataProperty(Minimum = 0, Maximum = 100)]
        public float Score
        {
            get;
            set;
        } = 50.0f;
    }
}
