using System.Text.Json.Nodes;
using SharpEngine.Editor.Layout;
using SharpEngine.UI;

internal static class RetainedDockAndViewportValidation
{
    internal static void Run(string EngineRoot, Action<bool, string> Require)
    {
        ValidateRetainedDockHost(EngineRoot, Require);
        ValidateRetainedViewport3D(Require);
    }

    private static void ValidateRetainedDockHost(string EngineRoot, Action<bool, string> Require)
    {
        var Store = new EditorLayoutStore();
        var Defaults = Store.LoadDefault(EngineRoot);
        var Session = new EditorLayoutSession(Defaults);

        var Host = new UiHost("main", "root");
        var ViewportWidget = new RetainedViewport3DWidget();
        var FactoryCalls = new Dictionary<string, int>(StringComparer.Ordinal);

        var DockHost = new RetainedDockHostWidget
        {
            PaneContentFactory = PaneId =>
            {
                FactoryCalls[PaneId] = FactoryCalls.TryGetValue(PaneId, out var Count) ? Count + 1 : 1;
                if (string.Equals(PaneId, EditorPaneIds.Viewport, StringComparison.Ordinal))
                {
                    return ViewportWidget;
                }
                var Placeholder = new PanelWidget
                {
                    Id = "pane-body-" + PaneId,
                    Slot = new UiLayoutSlot
                    {
                        Width = UiAxisSize.Fill(),
                        Height = UiAxisSize.Fill(),
                    },
                };
                return Placeholder;
            },
        };

        var CommittedResizes = new List<(string HostId, IReadOnlyList<EditorSplitRatio> Ratios)>();
        var ActivatedTabs = new List<(string HostId, string GroupId, string PaneId)>();
        var ClosedPanes = new List<string>();
        var DropEvents = new List<RetainedDockDropEventArgs>();
        var TearOffEvents = new List<RetainedDockFloatingTearOffEventArgs>();

        DockHost.SplitResizeCommitted += (HostId, Ratios) =>
        {
            CommittedResizes.Add((HostId, Ratios));
            var Result = Session.Apply(new EditorLayoutCommand(
                EditorLayoutCommandKind.ResizeSplit,
                TargetHostId: HostId,
                SplitRatios: Ratios));
            Require(Result.Success, "Splitter commit ratios must apply cleanly to EditorLayoutSession.");
        };
        DockHost.TabActivated += (HostId, GroupId, PaneId) =>
        {
            ActivatedTabs.Add((HostId, GroupId, PaneId));
        };
        DockHost.PaneCloseRequested += PaneId =>
        {
            ClosedPanes.Add(PaneId);
        };
        DockHost.DockDropRequested += Args =>
        {
            DropEvents.Add(Args);
        };
        DockHost.FloatingTearOffRequested += Args =>
        {
            TearOffEvents.Add(Args);
        };

        DockHost.Bind(Session.Document.MainHost);
        Host.Root = DockHost;
        Host.Update(0.016f, 1280.0f, 720.0f);

        var InitialHostJson = ParseObject(Host.DescribeHostJson("editor"));
        var InitialCanvasJson = ParseObject(Host.DescribeCanvasSnapshotJson());
        var InitialElements = IndexElements(InitialHostJson);

        Require(InitialHostJson["interaction"] is null && InitialCanvasJson["interaction"] is null,
            "Idle dock host must report null interaction in both host and canvas snapshots.");
        Require(!Host.LastFrameHasVertexColor(RetainedDockHostWidget.ActiveSplitterColor),
            "Active splitter preview color must not be emitted before a splitter drag begins.");

        Require(InitialElements.ContainsKey("host/main/split/main.root") &&
            InitialElements["host/main/split/main.root"]["role"]?.GetValue<string>() == "split" &&
            InitialElements["host/main/split/main.root"]["semanticId"]?.GetValue<string>() == "main.root",
            "Split container must expose exact role and custom snapshot ID.");

        Require(InitialElements.ContainsKey("host/main/split/main.root/handle") &&
            InitialElements["host/main/split/main.root/handle"]["role"]?.GetValue<string>() == "splitter" &&
            InitialElements["host/main/split/main.root/handle"]["hitTarget"]?.GetValue<bool>() == true &&
            InitialElements["host/main/split/main.root/handle"]["actions"]?[0]?.GetValue<string>() == "resize",
            "Splitter handle must expose splitter role, resize action, and custom snapshot ID.");

        Require(InitialElements.ContainsKey("host/main/group/main.console.tabs") &&
            InitialElements["host/main/group/main.console.tabs"]["role"]?.GetValue<string>() == "tab-group",
            "Tab group must expose tab-group role and custom snapshot ID.");

        Require(InitialElements.ContainsKey("host/main/pane/console/tab") &&
            InitialElements["host/main/pane/console/tab"]["role"]?.GetValue<string>() == "tab" &&
            InitialElements["host/main/pane/console/tab"]["selected"]?.GetValue<bool>() == true &&
            InitialElements["host/main/pane/console/tab"]["actions"]?[0]?.GetValue<string>() == "editor.dock-activate:main:main.console.tabs:console",
            "Active tab button must expose tab role, selected=true, and activate action.");

        Require(InitialElements.ContainsKey("host/main/pane/logs/tab") &&
            InitialElements["host/main/pane/logs/tab"]["selected"]?.GetValue<bool>() == false,
            "Inactive tab button must expose selected=false.");

        Require(!InitialElements.ContainsKey("host/main/pane/viewport/close") &&
            InitialElements.ContainsKey("host/main/pane/inspector/close") &&
            InitialElements["host/main/pane/inspector/close"]["actions"]?[0]?.GetValue<string>() == "editor.dock-close:inspector",
            "Viewport tab must omit close button while closable tabs expose editor.dock-close action.");

        Require(InitialElements.ContainsKey("host/main/pane/viewport") &&
            InitialElements["host/main/pane/viewport"]["role"]?.GetValue<string>() == "pane" &&
            InitialElements.ContainsKey("host/main/id/viewportCanvas"),
            "Viewport pane must expose pane role and mount RetainedViewport3DWidget.");

        Require(Host.LastViewportSlots.Contains("scene") &&
            Host.TryGetLastViewportSlotBounds("scene", out var InitialSlotBounds) &&
            InitialSlotBounds.Width > 100.0f &&
            InitialSlotBounds.Height > 100.0f,
            "Mounted RetainedViewport3DWidget must emit a valid 'scene' ViewportSlot draw command.");

        // 1. Transient splitter drag preview + sibling same-axis splitter preservation + Esc revert
        var RootHandleBefore = ReadBounds(InitialElements["host/main/split/main.root/handle"]);
        var TopHandleBefore = ReadBounds(InitialElements["host/main/split/main.top/handle"]);
        var InitialRootRatio = Session.Document.MainHost.Root.Ratio!.Value;
        var HandleStartX = (int)MathF.Floor(RootHandleBefore.X + RootHandleBefore.Width * 0.5f);
        var HandleStartY = (int)MathF.Floor(RootHandleBefore.Y + RootHandleBefore.Height * 0.5f);

        Require(Host.SimulatePointer(UiPointerEventKind.Down, HandleStartX, HandleStartY, Button: 1, Buttons: 1),
            "Splitter handle must accept pointer down.");
        Require(Host.SimulatePointer(UiPointerEventKind.Move, HandleStartX + 40, HandleStartY, Button: 0, Buttons: 1),
            "Splitter handle must track pointer move during drag.");

        var PreviewHostJson = ParseObject(Host.DescribeHostJson("editor"));
        var PreviewCanvasJson = ParseObject(Host.DescribeCanvasSnapshotJson());
        var PreviewInteraction = PreviewHostJson["interaction"]?.AsObject();
        var CanvasInteraction = PreviewCanvasJson["interaction"]?.AsObject();
        var PreviewElements = IndexElements(PreviewHostJson);
        var RootHandlePreview = ReadBounds(PreviewElements["host/main/split/main.root/handle"]);
        var TopHandlePreview = ReadBounds(PreviewElements["host/main/split/main.top/handle"]);

        Require(PreviewInteraction is not null &&
            PreviewInteraction["kind"]?.GetValue<string>() == "splitter-resize" &&
            PreviewInteraction["phase"]?.GetValue<string>() == "preview" &&
            PreviewInteraction["targetNodeId"]?.GetValue<string>() == "main.root" &&
            PreviewInteraction["orientation"]?.GetValue<string>() == "horizontal" &&
            PreviewInteraction["sourceElementId"]?.GetValue<string>() == "host/main/split/main.root/handle",
            "Host snapshot must emit splitter-resize preview interaction JSON during drag.");

        Require(CanvasInteraction is not null &&
            CanvasInteraction["kind"]?.GetValue<string>() == "splitter-resize",
            "Canvas snapshot must also emit splitter-resize preview interaction JSON during drag.");

        var PreviewRatios = PreviewInteraction!["previewRatios"]?.AsArray();
        Require(PreviewRatios is not null &&
            PreviewRatios.Any(Item => Item?["nodeId"]?.GetValue<string>() == "main.root") &&
            PreviewRatios.Any(Item => Item?["nodeId"]?.GetValue<string>() == "main.top"),
            "Splitter preview interaction must list adjusted previewRatios for descendant same-axis splits.");

        Require(Host.LastFrameHasVertexColor(RetainedDockHostWidget.ActiveSplitterColor),
            "Active dragging splitter must emit exact RGB(112, 169, 223) vertex color.");

        Require(MathF.Abs((RootHandlePreview.X - RootHandleBefore.X) - 40.0f) < 1.5f,
            "Active splitter handle must move with pointer during transient preview.");

        Require(MathF.Abs(TopHandlePreview.X - TopHandleBefore.X) < 0.01f,
            "Sibling same-axis splitter (main.top) must preserve its absolute X boundary within 0.01px during preview.");

        Require(CommittedResizes.Count == 0 &&
            Session.Revision == 0 &&
            MathF.Abs(Session.Document.MainHost.Root.Ratio!.Value - InitialRootRatio) < 0.0001f,
            "Transient splitter drag preview must not mutate committed DockNodeState.");

        // Esc cancels drag with zero commit and restores exact initial boundary
        Require(Host.SimulateKey(UiKeyEventKind.Down, 0x1B),
            "Pressing Esc during active splitter drag must be handled.");
        var AfterEscJson = ParseObject(Host.DescribeHostJson("editor"));
        var AfterEscElements = IndexElements(AfterEscJson);
        var RootHandleAfterEsc = ReadBounds(AfterEscElements["host/main/split/main.root/handle"]);
        Require(AfterEscJson["interaction"] is null &&
            CommittedResizes.Count == 0 &&
            Session.Revision == 0 &&
            MathF.Abs(RootHandleAfterEsc.X - RootHandleBefore.X) < 0.01f &&
            !Host.LastFrameHasVertexColor(RetainedDockHostWidget.ActiveSplitterColor),
            "Esc must cancel splitter drag cleanly with zero commit and restore initial boundary.");

        // PointerCancel cancels drag with zero commit and restores initial boundary
        Require(Host.SimulatePointer(UiPointerEventKind.Down, HandleStartX, HandleStartY, Button: 1, Buttons: 1) &&
            Host.SimulatePointer(UiPointerEventKind.Move, HandleStartX - 35, HandleStartY, Button: 0, Buttons: 1),
            "Splitter drag must start again after Esc.");
        Require(Host.SimulatePointer(UiPointerEventKind.Cancel, HandleStartX - 35, HandleStartY),
            "Pointer cancel must be handled during splitter drag.");
        var AfterCancelJson = ParseObject(Host.DescribeHostJson("editor"));
        var AfterCancelElements = IndexElements(AfterCancelJson);
        var RootHandleAfterCancel = ReadBounds(AfterCancelElements["host/main/split/main.root/handle"]);
        Require(AfterCancelJson["interaction"] is null &&
            CommittedResizes.Count == 0 &&
            Session.Revision == 0 &&
            MathF.Abs(RootHandleAfterCancel.X - RootHandleBefore.X) < 0.01f,
            "PointerCancel must revert splitter drag with zero commit.");

        // Pointer-Up commits once with all adjusted same-axis ratios
        Require(Host.SimulatePointer(UiPointerEventKind.Down, HandleStartX, HandleStartY, Button: 1, Buttons: 1) &&
            Host.SimulatePointer(UiPointerEventKind.Move, HandleStartX + 30, HandleStartY, Button: 0, Buttons: 1) &&
            Host.SimulatePointer(UiPointerEventKind.Up, HandleStartX + 30, HandleStartY, Button: 1, Buttons: 0),
            "Splitter pointer-up must complete drag.");
        var AfterCommitJson = ParseObject(Host.DescribeHostJson("editor"));
        Require(AfterCommitJson["interaction"] is null &&
            CommittedResizes.Count == 1 &&
            Session.Revision == 1 &&
            CommittedResizes[0].Ratios.Any(Pair => Pair.NodeId == "main.root") &&
            CommittedResizes[0].Ratios.Any(Pair => Pair.NodeId == "main.top"),
            "Pointer-up must commit exactly once with adjusted ratios for main.root and main.top.");

        // Rebind committed state and verify cached pane reuse + preserved top splitter boundary
        DockHost.Bind(Session.Document.MainHost);
        Host.Update(0.016f, 1280.0f, 720.0f);
        Require(FactoryCalls[EditorPaneIds.Viewport] == 1 &&
            ReferenceEquals(DockHost.GetCachedPaneWidget(EditorPaneIds.Viewport), ViewportWidget),
            "Re-binding DockHost must reuse cached pane widget instances without recreating them.");
        var ReboundElements = IndexElements(ParseObject(Host.DescribeHostJson("editor")));
        var RootHandleCommitted = ReadBounds(ReboundElements["host/main/split/main.root/handle"]);
        var TopHandleCommitted = ReadBounds(ReboundElements["host/main/split/main.top/handle"]);
        Require(MathF.Abs((RootHandleCommitted.X - RootHandleBefore.X) - 30.0f) < 1.5f &&
            MathF.Abs(TopHandleCommitted.X - TopHandleBefore.X) < 0.01f,
            "Committed split ratios must preserve sibling same-axis splitter absolute X after rebind.");

        // 2. Tab click (< 4px move) activates tab without dock drop
        var LogsTabBounds = ReadBounds(ReboundElements["host/main/pane/logs/tab"]);
        var LogsTabX = (int)MathF.Floor(LogsTabBounds.X + 20.0f);
        var LogsTabY = (int)MathF.Floor(LogsTabBounds.Y + LogsTabBounds.Height * 0.5f);
        Require(Host.SimulatePointer(UiPointerEventKind.Down, LogsTabX, LogsTabY, Button: 1, Buttons: 1) &&
            Host.SimulatePointer(UiPointerEventKind.Move, LogsTabX + 2, LogsTabY + 1, Button: 0, Buttons: 1) &&
            Host.SimulatePointer(UiPointerEventKind.Up, LogsTabX + 2, LogsTabY + 1, Button: 1, Buttons: 0),
            "Clicking a tab below the 4px drag threshold must succeed.");
        Require(ActivatedTabs.Count == 1 &&
            ActivatedTabs[0].GroupId == "main.console.tabs" &&
            ActivatedTabs[0].PaneId == EditorPaneIds.Logs &&
            DropEvents.Count == 0,
            "Tab click below drag threshold must activate the tab without triggering a drop.");

        // Tab close button triggers PaneCloseRequested without drag
        var InspectorCloseBounds = ReadBounds(ReboundElements["host/main/pane/inspector/close"]);
        var CloseX = (int)MathF.Floor(InspectorCloseBounds.X + InspectorCloseBounds.Width * 0.5f);
        var CloseY = (int)MathF.Floor(InspectorCloseBounds.Y + InspectorCloseBounds.Height * 0.5f);
        Require(Host.SimulatePointer(UiPointerEventKind.Down, CloseX, CloseY, Button: 1, Buttons: 1) &&
            Host.SimulatePointer(UiPointerEventKind.Up, CloseX, CloseY, Button: 1, Buttons: 0),
            "Clicking a tab close button must succeed.");
        Require(ClosedPanes.Count == 1 &&
            ClosedPanes[0] == EditorPaneIds.Inspector &&
            DropEvents.Count == 0,
            "Tab close button must request closing the pane without initiating a tab drag.");

        // 3. Tab reorder inside tab bar (Center drop zone + insertion index)
        var ConsoleTabBounds = ReadBounds(ReboundElements["host/main/pane/console/tab"]);
        var ReorderTargetX = (int)MathF.Floor(ConsoleTabBounds.X + 6.0f);
        var ReorderTargetY = (int)MathF.Floor(ConsoleTabBounds.Y + ConsoleTabBounds.Height * 0.5f);
        Require(Host.SimulatePointer(UiPointerEventKind.Down, LogsTabX, LogsTabY, Button: 1, Buttons: 1) &&
            Host.SimulatePointer(UiPointerEventKind.Move, ReorderTargetX, ReorderTargetY, Button: 0, Buttons: 1),
            "Dragging logs tab across the tab bar must enter dock-drag preview.");
        var ReorderInteraction = ParseObject(Host.DescribeHostJson("editor"))["interaction"]?.AsObject();
        Require(ReorderInteraction is not null &&
            ReorderInteraction["kind"]?.GetValue<string>() == "dock-drag" &&
            ReorderInteraction["phase"]?.GetValue<string>() == "preview" &&
            ReorderInteraction["paneId"]?.GetValue<string>() == EditorPaneIds.Logs &&
            ReorderInteraction["zone"]?.GetValue<string>() == "center" &&
            ReorderInteraction["targetNodeId"]?.GetValue<string>() == "main.console.tabs",
            "Dragging a tab over a tab bar must report dock-drag center preview.");
        Require(Host.SimulatePointer(UiPointerEventKind.Up, ReorderTargetX, ReorderTargetY, Button: 1, Buttons: 0),
            "Releasing tab over tab bar must commit reorder drop.");
        Require(DropEvents.Count == 1 &&
            DropEvents[0].PaneId == EditorPaneIds.Logs &&
            DropEvents[0].TargetId == "main.console.tabs" &&
            DropEvents[0].Zone == RetainedDockDropZone.Center &&
            DropEvents[0].InsertionIndex == 0,
            "Dropping logs tab before console tab must emit Center drop with insertion index 0.");

        // 4. Edge drop zones: Left / Right / Top / Bottom on viewport pane body (outer 22%)
        var InspectorTabBounds = ReadBounds(ReboundElements["host/main/pane/inspector/tab"]);
        var InspectorTabX = (int)MathF.Floor(InspectorTabBounds.X + 20.0f);
        var InspectorTabY = (int)MathF.Floor(InspectorTabBounds.Y + InspectorTabBounds.Height * 0.5f);
        var ViewportBodyBounds = ReadBounds(ReboundElements["host/main/pane/viewport"]);

        (string Name, RetainedDockDropZone Zone, int TargetX, int TargetY)[] EdgeCases =
        [
            ("left", RetainedDockDropZone.Left,
                (int)MathF.Floor(ViewportBodyBounds.X + ViewportBodyBounds.Width * 0.08f),
                (int)MathF.Floor(ViewportBodyBounds.Y + ViewportBodyBounds.Height * 0.50f)),
            ("right", RetainedDockDropZone.Right,
                (int)MathF.Floor(ViewportBodyBounds.Right - ViewportBodyBounds.Width * 0.08f),
                (int)MathF.Floor(ViewportBodyBounds.Y + ViewportBodyBounds.Height * 0.50f)),
            ("top", RetainedDockDropZone.Top,
                (int)MathF.Floor(ViewportBodyBounds.X + ViewportBodyBounds.Width * 0.50f),
                (int)MathF.Floor(ViewportBodyBounds.Y + ViewportBodyBounds.Height * 0.08f)),
            ("bottom", RetainedDockDropZone.Bottom,
                (int)MathF.Floor(ViewportBodyBounds.X + ViewportBodyBounds.Width * 0.50f),
                (int)MathF.Floor(ViewportBodyBounds.Bottom - ViewportBodyBounds.Height * 0.08f)),
        ];

        for (var I = 0; I < EdgeCases.Length; I++)
        {
            var EdgeCase = EdgeCases[I];
            DropEvents.Clear();
            Require(Host.SimulatePointer(UiPointerEventKind.Down, InspectorTabX, InspectorTabY, Button: 1, Buttons: 1) &&
                Host.SimulatePointer(UiPointerEventKind.Move, EdgeCase.TargetX, EdgeCase.TargetY, Button: 0, Buttons: 1),
                "Dragging tab into " + EdgeCase.Name + " edge zone must enter dock-drag preview.");
            var EdgeInteraction = ParseObject(Host.DescribeHostJson("editor"))["interaction"]?.AsObject();
            Require(EdgeInteraction is not null &&
                EdgeInteraction["kind"]?.GetValue<string>() == "dock-drag" &&
                EdgeInteraction["zone"]?.GetValue<string>() == EdgeCase.Name &&
                EdgeInteraction["targetNodeId"]?.GetValue<string>() == "main.viewport",
                "Dock drag interaction must report zone '" + EdgeCase.Name + "' targeting main.viewport.");
            Require(Host.SimulatePointer(UiPointerEventKind.Up, EdgeCase.TargetX, EdgeCase.TargetY, Button: 1, Buttons: 0),
                "Releasing tab in " + EdgeCase.Name + " edge zone must complete drop.");
            Require(DropEvents.Count == 1 &&
                DropEvents[0].PaneId == EditorPaneIds.Inspector &&
                DropEvents[0].TargetId == "main.viewport" &&
                DropEvents[0].Zone == EdgeCase.Zone,
                "Drop callback must report " + EdgeCase.Name + " split on main.viewport.");
        }

        // 5. Dock drag Esc cancel clears preview cleanly with zero drop callbacks
        DropEvents.Clear();
        TearOffEvents.Clear();
        Require(Host.SimulatePointer(UiPointerEventKind.Down, InspectorTabX, InspectorTabY, Button: 1, Buttons: 1) &&
            Host.SimulatePointer(UiPointerEventKind.Move, EdgeCases[1].TargetX, EdgeCases[1].TargetY, Button: 0, Buttons: 1) &&
            Host.SimulateKey(UiKeyEventKind.Down, 0x1B),
            "Esc during active dock drag must cancel cleanly.");
        Require(ParseObject(Host.DescribeHostJson("editor"))["interaction"] is null &&
            DropEvents.Count == 0 &&
            TearOffEvents.Count == 0,
            "Esc cancellation during dock drag must clear interaction and emit zero drop/tear-off callbacks.");

        // 6. Floating tear-off (inner body detach AND outside bounds detach), plus non-floatable viewport rejection
        var BodyCenterX = (int)MathF.Floor(ViewportBodyBounds.X + ViewportBodyBounds.Width * 0.50f);
        var BodyCenterY = (int)MathF.Floor(ViewportBodyBounds.Y + ViewportBodyBounds.Height * 0.50f);
        Require(Host.SimulatePointer(UiPointerEventKind.Down, InspectorTabX, InspectorTabY, Button: 1, Buttons: 1) &&
            Host.SimulatePointer(UiPointerEventKind.Move, BodyCenterX, BodyCenterY, Button: 0, Buttons: 1),
            "Dragging floatable tab into inner body must preview detach.");
        var DetachInteraction = ParseObject(Host.DescribeHostJson("editor"))["interaction"]?.AsObject();
        Require(DetachInteraction is not null &&
            DetachInteraction["zone"]?.GetValue<string>() == "detach" &&
            DetachInteraction["targetHostId"] is null,
            "Inner body dock drag must report detach zone with null targetHostId.");
        Require(Host.SimulatePointer(UiPointerEventKind.Up, BodyCenterX, BodyCenterY, Button: 1, Buttons: 0),
            "Releasing floatable tab in detach zone must trigger floating tear-off.");
        Require(TearOffEvents.Count == 1 &&
            TearOffEvents[0].PaneId == EditorPaneIds.Inspector &&
            DropEvents.Count == 1 &&
            DropEvents[0].Zone == RetainedDockDropZone.Detach,
            "Floating tear-off must raise FloatingTearOffRequested and Detach DockDropRequested.");

        TearOffEvents.Clear();
        DropEvents.Clear();
        Require(Host.SimulatePointer(UiPointerEventKind.Down, InspectorTabX, InspectorTabY, Button: 1, Buttons: 1) &&
            Host.SimulatePointer(UiPointerEventKind.Move, -24, -24, Button: 0, Buttons: 1) &&
            Host.SimulatePointer(UiPointerEventKind.Up, -24, -24, Button: 1, Buttons: 0),
            "Dragging floatable tab outside dock host bounds must trigger tear-off.");
        Require(TearOffEvents.Count == 1 && TearOffEvents[0].PaneId == EditorPaneIds.Inspector,
            "Outside-bounds drag must invoke FloatingTearOffRequested.");

        TearOffEvents.Clear();
        DropEvents.Clear();
        var ViewportTabBounds = ReadBounds(ReboundElements["host/main/pane/viewport/tab"]);
        var ViewportTabX = (int)MathF.Floor(ViewportTabBounds.X + 20.0f);
        var ViewportTabY = (int)MathF.Floor(ViewportTabBounds.Y + ViewportTabBounds.Height * 0.5f);
        Require(Host.SimulatePointer(UiPointerEventKind.Down, ViewportTabX, ViewportTabY, Button: 1, Buttons: 1) &&
            Host.SimulatePointer(UiPointerEventKind.Move, -24, -24, Button: 0, Buttons: 1) &&
            Host.SimulatePointer(UiPointerEventKind.Up, -24, -24, Button: 1, Buttons: 0),
            "Non-floatable viewport tab drag outside bounds must end cleanly.");
        Require(TearOffEvents.Count == 0 && DropEvents.Count == 0,
            "Non-floatable viewport pane must never emit detach or floating tear-off callbacks.");
    }

    private static void ValidateRetainedViewport3D(Action<bool, string> Require)
    {
        var Host = new UiHost("main", "viewport");
        var Camera = new OrbitCameraController();
        var Viewport = new RetainedViewport3DWidget
        {
            CameraController = Camera,
            SlotKind = "scene",
        };

        var CustomBarClicks = 0;
        var CustomBarButton = new ButtonWidget
        {
            Id = "viewportCustomBar",
            Text = "Lit",
            Slot = new UiLayoutSlot
            {
                Width = UiAxisSize.Fixed(80.0f),
                Height = UiAxisSize.Fixed(28.0f),
                OffsetX = 12.0f,
                OffsetY = 12.0f,
            },
        };
        CustomBarButton.Clicked += () =>
        {
            CustomBarClicks++;
        };

        var StatsLabel = new TextWidget
        {
            Id = "viewportStats",
            Text = "60 FPS",
            Slot = new UiLayoutSlot
            {
                Width = UiAxisSize.Fixed(100.0f),
                Height = UiAxisSize.Fixed(24.0f),
                HorizontalAlignment = UiAlignment.End,
                VerticalAlignment = UiAlignment.Start,
                Margin = new UiThickness(0.0f, 12.0f, 12.0f, 0.0f),
            },
        };

        var PieButtonClicks = 0;
        var PlayUiOverlay = new CanvasWidget
        {
            Id = "viewportPlayUi",
            Slot = new UiLayoutSlot
            {
                Width = UiAxisSize.Fill(),
                Height = UiAxisSize.Fill(),
            },
        };
        var PieActionButton = new ButtonWidget
        {
            Id = "pieActionBtn",
            Text = "Resume",
            Slot = new UiLayoutSlot
            {
                Width = UiAxisSize.Fixed(100.0f),
                Height = UiAxisSize.Fixed(32.0f),
                OffsetX = 20.0f,
                OffsetY = 520.0f,
            },
        };
        PieActionButton.Clicked += () =>
        {
            PieButtonClicks++;
        };
        PlayUiOverlay.AddChild(PieActionButton);

        Viewport.AddChild(CustomBarButton);
        Viewport.AddChild(StatsLabel);
        Viewport.AddChild(PlayUiOverlay);

        var Actions = new List<string>();
        var Orbits = new List<(float Dx, float Dy)>();
        var Pans = new List<(float Dx, float Dy)>();
        var Zooms = new List<float>();
        var PointerPhases = new List<(string Phase, float X, float Y)>();
        var Keys = new List<(bool Down, uint Key, uint Mods)>();

        Viewport.SemanticActionEmitted += Action =>
        {
            Actions.Add(Action);
        };
        Viewport.OrbitInput += (Dx, Dy) =>
        {
            Orbits.Add((Dx, Dy));
        };
        Viewport.PanInput += (Dx, Dy) =>
        {
            Pans.Add((Dx, Dy));
        };
        Viewport.ZoomInput += Delta =>
        {
            Zooms.Add(Delta);
        };
        Viewport.LeftPointerInput += (Phase, X, Y) =>
        {
            PointerPhases.Add((Phase, X, Y));
        };
        Viewport.KeyInput += (Down, Key, Mods) =>
        {
            Keys.Add((Down, Key, Mods));
        };

        Host.Root = Viewport;
        Host.Update(0.016f, 800.0f, 600.0f);

        // 1. ViewportSlot draw command emission
        Require(Host.LastViewportSlots.Count == 1 &&
            Host.LastViewportSlots[0] == "scene" &&
            Host.TryGetLastViewportSlotBounds("scene", out var SlotBounds) &&
            MathF.Abs(SlotBounds.Width - 800.0f) < 0.5f &&
            MathF.Abs(SlotBounds.Height - 600.0f) < 0.5f,
            "RetainedViewport3DWidget must emit a 'scene' ViewportSlot matching its arranged bounds.");

        var Snapshot = ParseObject(Host.DescribeHostJson("editor"));
        var Elements = IndexElements(Snapshot);
        Require(Elements.ContainsKey("host/main/id/viewportCanvas") &&
            Elements["host/main/id/viewportCanvas"]["role"]?.GetValue<string>() == "viewport" &&
            Elements["host/main/id/viewportCanvas"]["focusable"]?.GetValue<bool>() == true,
            "RetainedViewport3DWidget must expose viewport role and host/main/id/viewportCanvas snapshot ID.");

        // 2. Interactive overlay buttons win hit-test over viewportCanvas
        Require(Host.SimulatePointer(UiPointerEventKind.Down, 40, 24, Button: 1, Buttons: 1) &&
            Host.SimulatePointer(UiPointerEventKind.Up, 40, 24, Button: 1, Buttons: 0) &&
            CustomBarClicks == 1 &&
            !ReferenceEquals(Host.Focused, Viewport),
            "Interactive overlay control (viewportCustomBar) must intercept hits ahead of viewportCanvas.");

        Require(Host.SimulatePointer(UiPointerEventKind.Down, 50, 536, Button: 1, Buttons: 1) &&
            Host.SimulatePointer(UiPointerEventKind.Up, 50, 536, Button: 1, Buttons: 0) &&
            PieButtonClicks == 1,
            "Interactive PIE overlay button inside full-screen viewportPlayUi must receive clicks.");

        // 3. Non-interactive overlay area falls through to viewportCanvas and focuses it
        Require(Host.SimulatePointer(UiPointerEventKind.Down, 400, 300, Button: 1, Buttons: 1) &&
            Host.SimulatePointer(UiPointerEventKind.Up, 400, 300, Button: 1, Buttons: 0) &&
            ReferenceEquals(Host.Focused, Viewport),
            "Clicking empty space over non-interactive viewportPlayUi must fall through and focus viewportCanvas.");

        var StatsCenterX = (int)MathF.Floor(StatsLabel.ArrangedBounds.X + StatsLabel.ArrangedBounds.Width * 0.5f);
        var StatsCenterY = (int)MathF.Floor(StatsLabel.ArrangedBounds.Y + StatsLabel.ArrangedBounds.Height * 0.5f);
        Require(ReferenceEquals(Viewport.HitTest(StatsCenterX, StatsCenterY), Viewport),
            "Non-interactive overlay label (viewportStats) must fall through hit-testing to viewportCanvas.");

        // 4. Key input while focused (F5 / WASD)
        Require(Host.SimulateKey(UiKeyEventKind.Down, 0x74) &&
            Host.SimulateKey(UiKeyEventKind.Up, 0x74) &&
            Host.SimulateKey(UiKeyEventKind.Down, 'W'),
            "Focused viewportCanvas must deliver key down/up events.");
        Require(Keys.Count == 3 &&
            Keys[0] == (true, 0x74u, 0u) &&
            Keys[1] == (false, 0x74u, 0u) &&
            Keys[2] == (true, (uint)'W', 0u),
            "KeyInput event must record exact key down/up sequence for F5 and W.");

        // 5. RMB Orbit
        var YawBefore = Camera.Yaw;
        var PitchBefore = Camera.Pitch;
        Require(Host.SimulatePointer(UiPointerEventKind.Down, 400, 300, Button: 2, Buttons: 2) &&
            Viewport.IsCapturingPointer &&
            Viewport.ActiveCaptureKind == "orbit" &&
            Host.SimulatePointer(UiPointerEventKind.Move, 420, 290, Button: 0, Buttons: 2) &&
            Host.SimulatePointer(UiPointerEventKind.Up, 420, 290, Button: 2, Buttons: 0) &&
            !Viewport.IsCapturingPointer,
            "RMB drag must capture, orbit, and release cleanly.");
        Require(Camera.Yaw != YawBefore &&
            Camera.Pitch != PitchBefore &&
            Orbits.Count == 1 &&
            MathF.Abs(Orbits[0].Dx - 20.0f) < 0.01f &&
            MathF.Abs(Orbits[0].Dy - (-10.0f)) < 0.01f &&
            Actions.Contains("ui.viewport3d:viewportCanvas:orbit:20:-10"),
            "RMB orbit must update OrbitCameraController and emit orbit semantic action.");

        // 6. MMB Pan
        var PivotBefore = Camera.Pivot;
        Require(Host.SimulatePointer(UiPointerEventKind.Down, 400, 300, Button: 3, Buttons: 4) &&
            Viewport.IsCapturingPointer &&
            Viewport.ActiveCaptureKind == "pan" &&
            Host.SimulatePointer(UiPointerEventKind.Move, 416, 308, Button: 0, Buttons: 4) &&
            Host.SimulatePointer(UiPointerEventKind.Up, 416, 308, Button: 3, Buttons: 0) &&
            !Viewport.IsCapturingPointer,
            "MMB drag must capture, pan, and release cleanly.");
        Require(Camera.Pivot != PivotBefore &&
            Pans.Count == 1 &&
            MathF.Abs(Pans[0].Dx - 16.0f) < 0.01f &&
            MathF.Abs(Pans[0].Dy - 8.0f) < 0.01f &&
            Actions.Contains("ui.viewport3d:viewportCanvas:pan:16:8"),
            "MMB pan must update OrbitCameraController and emit pan semantic action.");

        // 7. Wheel Zoom (-WheelY)
        var DistanceBefore = Camera.Distance;
        Require(Host.SimulatePointer(UiPointerEventKind.Wheel, 400, 300, WheelY: -2.0f),
            "Mouse wheel over viewportCanvas must be handled.");
        Require(Camera.Distance < DistanceBefore &&
            Zooms.Count == 1 &&
            MathF.Abs(Zooms[0] - 2.0f) < 0.01f &&
            Actions.Contains("ui.viewport3d:viewportCanvas:zoom:0:2"),
            "Wheel zoom must negate wheelY, update OrbitCameraController, and emit zoom semantic action.");

        // 8. Opt-in LMB pointer input (down/move/up) and Esc cancel (pointer-cancel)
        Viewport.EnableLeftPointerInput = true;
        Require(Host.SimulatePointer(UiPointerEventKind.Down, 300, 200, Button: 1, Buttons: 1) &&
            Viewport.IsCapturingPointer &&
            Viewport.ActiveCaptureKind == "pointer" &&
            Host.SimulatePointer(UiPointerEventKind.Move, 315, 225, Button: 0, Buttons: 1) &&
            Host.SimulatePointer(UiPointerEventKind.Up, 315, 225, Button: 1, Buttons: 0) &&
            !Viewport.IsCapturingPointer,
            "Opt-in LMB pointer capture must emit down/move/up and release.");
        Require(PointerPhases.Count == 3 &&
            PointerPhases[0].Phase == "down" &&
            PointerPhases[1].Phase == "move" &&
            PointerPhases[2].Phase == "up" &&
            Actions.Contains("ui.viewport3d:viewportCanvas:pointer-down:300:200") &&
            Actions.Contains("ui.viewport3d:viewportCanvas:pointer-move:315:225") &&
            Actions.Contains("ui.viewport3d:viewportCanvas:pointer-up:315:225"),
            "Opt-in LMB pointer capture must emit semantic down/move/up actions.");

        Require(Host.SimulatePointer(UiPointerEventKind.Down, 320, 210, Button: 1, Buttons: 1) &&
            Viewport.IsCapturingPointer &&
            Host.SimulateKey(UiKeyEventKind.Down, 0x1B) &&
            !Viewport.IsCapturingPointer,
            "Esc during LMB pointer capture must cancel capture cleanly.");
        Require(PointerPhases.Count == 5 &&
            PointerPhases[4].Phase == "cancel" &&
            Actions.Contains("ui.viewport3d:viewportCanvas:pointer-cancel"),
            "Esc during LMB pointer capture must emit pointer-cancel.");

        var CancelActionsBeforeOrbitEsc = Actions.Count(Action => Action.EndsWith(":pointer-cancel", StringComparison.Ordinal));
        Require(Host.SimulatePointer(UiPointerEventKind.Down, 350, 250, Button: 2, Buttons: 2) &&
            Viewport.IsCapturingPointer &&
            Host.SimulateKey(UiKeyEventKind.Down, 0x1B) &&
            !Viewport.IsCapturingPointer,
            "Esc during RMB orbit capture must cancel capture cleanly.");
        var CancelActionsAfterOrbitEsc = Actions.Count(Action => Action.EndsWith(":pointer-cancel", StringComparison.Ordinal));
        Require(CancelActionsAfterOrbitEsc == CancelActionsBeforeOrbitEsc,
            "Esc during RMB orbit capture must not emit LMB pointer-cancel.");
    }

    private static JsonObject ParseObject(string Json)
    {
        return JsonNode.Parse(Json)?.AsObject()
            ?? throw new InvalidDataException("Expected JSON object snapshot.");
    }

    private static Dictionary<string, JsonObject> IndexElements(JsonObject Snapshot)
    {
        var Result = new Dictionary<string, JsonObject>(StringComparer.Ordinal);
        var Elements = Snapshot["elements"]?.AsArray();
        if (Elements is null)
        {
            return Result;
        }
        for (var I = 0; I < Elements.Count; I++)
        {
            var Element = Elements[I]?.AsObject();
            var ElementId = Element?["elementId"]?.GetValue<string>();
            if (Element is not null && !string.IsNullOrEmpty(ElementId))
            {
                Result[ElementId] = Element;
            }
        }
        return Result;
    }

    private static UiRect ReadBounds(JsonObject Element)
    {
        var Bounds = Element["bounds"]?.AsObject()
            ?? throw new InvalidDataException("Element snapshot missing bounds.");
        return new UiRect(
            (float)Bounds["x"]!.GetValue<double>(),
            (float)Bounds["y"]!.GetValue<double>(),
            (float)Bounds["width"]!.GetValue<double>(),
            (float)Bounds["height"]!.GetValue<double>());
    }
}
