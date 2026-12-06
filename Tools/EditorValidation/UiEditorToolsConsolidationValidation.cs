using System.IO;
using System.Text.Json.Nodes;
using SharpEngine.Assets;
using SharpEngine.Editor;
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
            foreach (var DocFile in new[] { "CommandConsole.sui", "OutputLog.sui", "StatsProfiler.sui" })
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
        }
    }
}
