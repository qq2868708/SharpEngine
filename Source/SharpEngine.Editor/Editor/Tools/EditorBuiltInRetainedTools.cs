using System.Globalization;
using System.IO;
using System.Reflection;
using System.Text.Json.Nodes;
using SharpEngine.Assets;
using SharpEngine.Editor.Layout;
using SharpEngine.Interop;
using SharpEngine.Logging;
using SharpEngine.UI;
using SharpEngine.World;

namespace SharpEngine.Editor;

internal sealed class EditorBuiltInRetainedTools : IDisposable
{
    internal const string ConsoleSlotId = "builtin.pane.console";
    internal const string LogsSlotId = "builtin.pane.logs";
    internal const string HierarchySlotId = "builtin.pane.hierarchy";
    internal const string HierarchyElementId = "builtinPaneCanvas-hierarchy";
    internal const string InspectorSlotId = "builtin.pane.inspector";
    internal const string InspectorElementId = "builtinPaneCanvas-inspector";
    internal const string ConsoleElementId = "builtinPaneCanvas-console";
    internal const string LogsElementId = "builtinPaneCanvas-logs";

    internal static string ContentSlotId(string PaneId) { return "builtin.pane." + PaneId; }
    internal static string ContentElementId(string PaneId) { return "builtinPaneCanvas-" + PaneId; }

    private sealed class ContentPaneSlotState
    {
        public ContentPaneSlotState(
            string PaneId,
            string SlotId,
            string ElementId,
            UiHost Host,
            UiScreenInstance Screen,
            EditorContentManagerController? Controller)
        {
            this.PaneId = PaneId;
            this.SlotId = SlotId;
            this.ElementId = ElementId;
            this.Host = Host;
            this.Screen = Screen;
            this.Controller = Controller;
        }

        public string PaneId
        {
            get;
        }

        public string SlotId
        {
            get;
        }

        public string ElementId
        {
            get;
        }

        public UiHost Host
        {
            get;
        }

        public UiScreenInstance Screen
        {
            get;
        }

        public EditorContentManagerController? Controller
        {
            get;
        }

        public bool WasVisible;
        public string LastHostId = string.Empty;
    }

    private readonly EditorRuntime Runtime;
    private readonly List<LogRecordEntry> LogEntries = new();
    private readonly Dictionary<string, ContentPaneSlotState> ContentSlots = new(StringComparer.Ordinal);
    private readonly EditorStatsProfilerPane StatsPane;
    private UiHost? ConsoleHost;
    private UiScreenInstance? ConsoleScreen;
    private EditorCommandConsoleController? ConsoleController;
    private bool ConsoleWasVisible;
    private string ConsoleLastHostId = string.Empty;
    private UiHost? LogsHost;
    private UiScreenInstance? LogsScreen;
    private EditorOutputLogController? LogsController;
    private bool LogsWasVisible;
    private string LogsLastHostId = string.Empty;
    private UiHost? HierarchyHost;
    private UiScreenInstance? HierarchyScreen;
    private EditorSceneHierarchyController? HierarchyController;
    private bool HierarchyWasVisible;
    private string HierarchyLastHostId = string.Empty;
    private UiHost? InspectorHost;
    private UiScreenInstance? InspectorScreen;
    private EditorInspectorController? InspectorController;
    private bool InspectorWasVisible;
    private string InspectorLastHostId = string.Empty;
    private long NextLogSequence = 1;
    private int LogVersion;
    private bool Initialized;
    private bool Disposed;

    internal sealed record LogRecordEntry(long Sequence, SharpLogEvent Event);

    public EditorBuiltInRetainedTools(EditorRuntime Runtime)
    {
        this.Runtime = Runtime;
        StatsPane = new EditorStatsProfilerPane(Runtime);
    }

    internal EditorCommandConsoleController? CommandConsole
    {
        get
        {
            return ConsoleController;
        }
    }

    internal EditorOutputLogController? OutputLog
    {
        get
        {
            return LogsController;
        }
    }

    internal EditorStatsProfilerController? StatsProfiler
    {
        get
        {
            return StatsPane.Controller;
        }
    }

    internal EditorSceneHierarchyController? SceneHierarchy
    {
        get
        {
            return HierarchyController;
        }
    }

    internal UiHost? ConsoleUiHost
    {
        get
        {
            return ConsoleHost;
        }
    }

    internal UiHost? LogsUiHost
    {
        get
        {
            return LogsHost;
        }
    }

    internal UiHost? HierarchyUiHost
    {
        get
        {
            return HierarchyHost;
        }
    }

    internal EditorInspectorController? Inspector
    {
        get
        {
            return InspectorController;
        }
    }

    internal UiHost? InspectorUiHost
    {
        get
        {
            return InspectorHost;
        }
    }

    internal EditorContentManagerController? GetContentManager(string PaneId)
    {
        ContentPaneSlotState? State;
        if (ContentSlots.TryGetValue(PaneId, out State) && State is not null)
        {
            return State.Controller;
        }
        return null;
    }

    internal UiHost? GetContentManagerUiHost(string PaneId)
    {
        ContentPaneSlotState? State;
        if (ContentSlots.TryGetValue(PaneId, out State) && State is not null)
        {
            return State.Host;
        }
        return null;
    }

    public void Initialize()
    {
        if (Initialized || Disposed)
        {
            return;
        }
        Initialized = true;

        var Assets = Runtime.GetAssetRegistryOrFallback();
        var Instantiator = new UiScreenInstantiator(Assets);

        var ConsoleDoc = LoadBuiltInDocument(Runtime.EngineRootPath, "CommandConsole.sui");
        ConsoleHost = new UiHost("main", ConsoleSlotId);
        ConsoleHost.EmbeddedOnly = NativeUiBridge.HasWindowShellApi;
        ConsoleHost.TexturePathResolver = UriOrPath => UiEditorHostBridge.ResolveTexturePath(Assets, UriOrPath);
        ConsoleScreen = Instantiator.Instantiate(ConsoleDoc);
        ConsoleController = ConsoleScreen.GetController<EditorCommandConsoleController>();
        ConsoleController?.AttachRuntime(Runtime);
        ConsoleHost.Root = ConsoleScreen.Root;
        Runtime.NativeCanvases.Register(
            ConsoleSlotId,
            ConsoleHost,
            AfterInputFlush: Runtime.FlushRetainedInputUi);

        var LogsDoc = LoadBuiltInDocument(Runtime.EngineRootPath, "OutputLog.sui");
        LogsHost = new UiHost("main", LogsSlotId);
        LogsHost.EmbeddedOnly = NativeUiBridge.HasWindowShellApi;
        LogsHost.TexturePathResolver = UriOrPath => UiEditorHostBridge.ResolveTexturePath(Assets, UriOrPath);
        LogsScreen = Instantiator.Instantiate(LogsDoc);
        LogsController = LogsScreen.GetController<EditorOutputLogController>();
        LogsController?.Attach(Runtime, this);
        LogsHost.Root = LogsScreen.Root;
        Runtime.NativeCanvases.Register(
            LogsSlotId,
            LogsHost,
            AfterInputFlush: Runtime.FlushRetainedInputUi);

        var HierarchyDoc = LoadBuiltInDocument(Runtime.EngineRootPath, "SceneHierarchy.sui");
        HierarchyHost = new UiHost("main", HierarchySlotId);
        HierarchyHost.EmbeddedOnly = NativeUiBridge.HasWindowShellApi;
        HierarchyHost.TexturePathResolver = UriOrPath => UiEditorHostBridge.ResolveTexturePath(Assets, UriOrPath);
        HierarchyScreen = Instantiator.Instantiate(HierarchyDoc);
        HierarchyController = HierarchyScreen.GetController<EditorSceneHierarchyController>();
        HierarchyController?.AttachRuntime(Runtime);
        HierarchyHost.Root = HierarchyScreen.Root;
        Runtime.NativeCanvases.Register(
            HierarchySlotId,
            HierarchyHost,
            AfterInputFlush: Runtime.FlushRetainedInputUi);

        var InspectorDoc = LoadBuiltInDocument(Runtime.EngineRootPath, "Inspector.sui");
        InspectorHost = new UiHost("main", InspectorSlotId);
        InspectorHost.EmbeddedOnly = NativeUiBridge.HasWindowShellApi;
        InspectorHost.TexturePathResolver = UriOrPath => UiEditorHostBridge.ResolveTexturePath(Assets, UriOrPath);
        InspectorScreen = Instantiator.Instantiate(InspectorDoc);
        InspectorController = InspectorScreen.GetController<EditorInspectorController>();
        InspectorController?.AttachRuntime(Runtime);
        InspectorHost.Root = InspectorScreen.Root;
        Runtime.NativeCanvases.Register(
            InspectorSlotId,
            InspectorHost,
            AfterInputFlush: Runtime.FlushRetainedInputUi);

        var ContentDoc = LoadBuiltInDocument(Runtime.EngineRootPath, "ContentManager.sui");
        foreach (var PaneId in EditorPaneIds.ContentManagers)
        {
            var SlotId = ContentSlotId(PaneId);
            var ElementId = ContentElementId(PaneId);
            var Host = new UiHost("main", SlotId);
            Host.EmbeddedOnly = NativeUiBridge.HasWindowShellApi;
            Host.TexturePathResolver = UriOrPath => UiEditorHostBridge.ResolveTexturePath(Assets, UriOrPath);
            var Screen = Instantiator.Instantiate(ContentDoc);
            var Controller = Screen.GetController<EditorContentManagerController>();
            Controller?.Attach(Runtime, PaneId);
            Host.Root = Screen.Root;
            Runtime.NativeCanvases.Register(
                SlotId,
                Host,
                AfterInputFlush: Runtime.FlushRetainedInputUi);
            ContentSlots[PaneId] = new ContentPaneSlotState(
                PaneId,
                SlotId,
                ElementId,
                Host,
                Screen,
                Controller);
        }

        SeedInitialHistory();
        Runtime.Services.RegisterPane(StatsPane);
    }

    public void NotifyLogAppended(in SharpLogEvent Entry, bool IsConsole)
    {
        LogEntries.Add(new LogRecordEntry(NextLogSequence++, Entry));
        while (LogEntries.Count > 2000)
        {
            LogEntries.RemoveAt(0);
        }
        LogVersion++;
        if (IsConsole)
        {
            ConsoleController?.AppendSystemEvent(in Entry);
        }
    }

    public void SyncDockSurfaces()
    {
        if (!Initialized || Disposed)
        {
            return;
        }
        Action<bool>? ConsoleSync = ConsoleController is null ? null : ConsoleController.SyncIfNeeded;
        Action<bool>? LogsSync = LogsController is null ? null : LogsController.SyncIfNeeded;
        SyncBuiltInPane(
            "console",
            ConsoleElementId,
            ConsoleHost,
            ConsoleSync,
            ref ConsoleWasVisible,
            ref ConsoleLastHostId,
            0.0f);
        SyncBuiltInPane(
            "logs",
            LogsElementId,
            LogsHost,
            LogsSync,
            ref LogsWasVisible,
            ref LogsLastHostId,
            0.0f);
        Action<bool>? HierarchySync = HierarchyController is null ? null : HierarchyController.SyncIfNeeded;
        SyncBuiltInPane(
            EditorPaneIds.Hierarchy,
            HierarchyElementId,
            HierarchyHost,
            HierarchySync,
            ref HierarchyWasVisible,
            ref HierarchyLastHostId,
            0.0f);
        Action<bool>? InspectorSync = InspectorController is null ? null : InspectorController.SyncIfNeeded;
        SyncBuiltInPane(
            EditorPaneIds.Inspector,
            InspectorElementId,
            InspectorHost,
            InspectorSync,
            ref InspectorWasVisible,
            ref InspectorLastHostId,
            0.0f);
        foreach (var State in ContentSlots.Values)
        {
            Action<bool>? ContentSync = State.Controller is null ? null : State.Controller.SyncIfNeeded;
            SyncBuiltInPane(
                State.PaneId,
                State.ElementId,
                State.Host,
                ContentSync,
                ref State.WasVisible,
                ref State.LastHostId,
                0.0f);
        }
    }

    public void SyncHierarchyIfVisible()
    {
        if (!Initialized || Disposed || HierarchyHost is null)
        {
            return;
        }
        HierarchyController?.MarkDirty();
        if (!Runtime.IsPaneVisibleInternal(EditorPaneIds.Hierarchy))
        {
            return;
        }
        Action<bool>? HierarchySync = HierarchyController is null ? null : HierarchyController.SyncIfNeeded;
        SyncBuiltInPane(
            EditorPaneIds.Hierarchy,
            HierarchyElementId,
            HierarchyHost,
            HierarchySync,
            ref HierarchyWasVisible,
            ref HierarchyLastHostId,
            0.0f);
    }

    public void SyncInspectorIfVisible()
    {
        if (!Initialized || Disposed || InspectorHost is null)
        {
            return;
        }
        InspectorController?.MarkDirty();
        if (!Runtime.IsPaneVisibleInternal(EditorPaneIds.Inspector))
        {
            return;
        }
        Action<bool>? InspectorSync = InspectorController is null ? null : InspectorController.SyncIfNeeded;
        SyncBuiltInPane(
            EditorPaneIds.Inspector,
            InspectorElementId,
            InspectorHost,
            InspectorSync,
            ref InspectorWasVisible,
            ref InspectorLastHostId,
            0.0f);
    }

    public void SyncContentIfVisible(string? PaneId = null)
    {
        if (!Initialized || Disposed)
        {
            return;
        }
        if (!string.IsNullOrEmpty(PaneId))
        {
            ContentPaneSlotState? SingleState;
            if (!ContentSlots.TryGetValue(PaneId, out SingleState) || SingleState is null)
            {
                return;
            }
            SingleState.Controller?.MarkDirty();
            if (!Runtime.IsPaneVisibleInternal(PaneId))
            {
                return;
            }
            Action<bool>? SingleSync = SingleState.Controller is null ? null : SingleState.Controller.SyncIfNeeded;
            SyncBuiltInPane(
                SingleState.PaneId,
                SingleState.ElementId,
                SingleState.Host,
                SingleSync,
                ref SingleState.WasVisible,
                ref SingleState.LastHostId,
                0.0f);
            return;
        }
        foreach (var State in ContentSlots.Values)
        {
            State.Controller?.MarkDirty();
            if (!Runtime.IsPaneVisibleInternal(State.PaneId))
            {
                continue;
            }
            Action<bool>? ContentSync = State.Controller is null ? null : State.Controller.SyncIfNeeded;
            SyncBuiltInPane(
                State.PaneId,
                State.ElementId,
                State.Host,
                ContentSync,
                ref State.WasVisible,
                ref State.LastHostId,
                0.0f);
        }
    }

    public void SyncLogsIfVisible()
    {
        if (!Initialized || Disposed || LogsHost is null || !Runtime.IsPaneVisibleInternal("logs"))
        {
            return;
        }
        Action<bool>? LogsSync = LogsController is null ? null : LogsController.SyncIfNeeded;
        SyncBuiltInPane(
            "logs",
            LogsElementId,
            LogsHost,
            LogsSync,
            ref LogsWasVisible,
            ref LogsLastHostId,
            0.0f);
    }

    public void Tick(float DeltaSeconds)
    {
        if (!Initialized || Disposed)
        {
            return;
        }
        if (ConsoleHost is not null)
        {
            var Visible = Runtime.IsPaneVisibleInternal("console");
            if (Visible)
            {
                ConsoleScreen?.Tick(DeltaSeconds);
            }
            Action<bool>? ConsoleSync = ConsoleController is null ? null : ConsoleController.SyncIfNeeded;
            SyncBuiltInPane(
                "console",
                ConsoleElementId,
                ConsoleHost,
                ConsoleSync,
                ref ConsoleWasVisible,
                ref ConsoleLastHostId,
                DeltaSeconds);
        }
        if (LogsHost is not null)
        {
            var Visible = Runtime.IsPaneVisibleInternal("logs");
            if (Visible)
            {
                LogsScreen?.Tick(DeltaSeconds);
            }
            Action<bool>? LogsSync = LogsController is null ? null : LogsController.SyncIfNeeded;
            SyncBuiltInPane(
                "logs",
                LogsElementId,
                LogsHost,
                LogsSync,
                ref LogsWasVisible,
                ref LogsLastHostId,
                DeltaSeconds);
        }
        if (HierarchyHost is not null)
        {
            var Visible = Runtime.IsPaneVisibleInternal(EditorPaneIds.Hierarchy);
            if (Visible)
            {
                HierarchyScreen?.Tick(DeltaSeconds);
            }
            Action<bool>? HierarchySync = HierarchyController is null ? null : HierarchyController.SyncIfNeeded;
            SyncBuiltInPane(
                EditorPaneIds.Hierarchy,
                HierarchyElementId,
                HierarchyHost,
                HierarchySync,
                ref HierarchyWasVisible,
                ref HierarchyLastHostId,
                DeltaSeconds);
        }
        if (InspectorHost is not null)
        {
            var Visible = Runtime.IsPaneVisibleInternal(EditorPaneIds.Inspector);
            if (Visible)
            {
                InspectorScreen?.Tick(DeltaSeconds);
            }
            Action<bool>? InspectorSync = InspectorController is null ? null : InspectorController.SyncIfNeeded;
            SyncBuiltInPane(
                EditorPaneIds.Inspector,
                InspectorElementId,
                InspectorHost,
                InspectorSync,
                ref InspectorWasVisible,
                ref InspectorLastHostId,
                DeltaSeconds);
        }
        foreach (var State in ContentSlots.Values)
        {
            var Visible = Runtime.IsPaneVisibleInternal(State.PaneId);
            if (Visible)
            {
                State.Screen.Tick(DeltaSeconds);
            }
            Action<bool>? ContentSync = State.Controller is null ? null : State.Controller.SyncIfNeeded;
            SyncBuiltInPane(
                State.PaneId,
                State.ElementId,
                State.Host,
                ContentSync,
                ref State.WasVisible,
                ref State.LastHostId,
                DeltaSeconds);
        }
    }

    public int CurrentLogVersion
    {
        get
        {
            return LogVersion;
        }
    }

    public IReadOnlyList<LogRecordEntry> SnapshotLogEntries()
    {
        return LogEntries.ToArray();
    }

    public void Dispose()
    {
        if (Disposed)
        {
            return;
        }
        Disposed = true;
        ConsoleHost?.ClearNativeSubmission();
        LogsHost?.ClearNativeSubmission();
        HierarchyHost?.ClearNativeSubmission();
        InspectorHost?.ClearNativeSubmission();
        Runtime.NativeCanvases.Unregister(ConsoleSlotId);
        Runtime.NativeCanvases.Unregister(LogsSlotId);
        Runtime.NativeCanvases.Unregister(HierarchySlotId);
        Runtime.NativeCanvases.Unregister(InspectorSlotId);
        foreach (var State in ContentSlots.Values)
        {
            State.Host.ClearNativeSubmission();
            Runtime.NativeCanvases.Unregister(State.SlotId);
            State.Screen.Dispose();
        }
        ContentSlots.Clear();
        ConsoleScreen?.Dispose();
        LogsScreen?.Dispose();
        HierarchyScreen?.Dispose();
        InspectorScreen?.Dispose();
        ConsoleHost = null;
        LogsHost = null;
        HierarchyHost = null;
        InspectorHost = null;
        ConsoleScreen = null;
        LogsScreen = null;
        HierarchyScreen = null;
        InspectorScreen = null;
        ConsoleController = null;
        LogsController = null;
        HierarchyController = null;
        InspectorController = null;
    }

    internal static UiDocumentAsset LoadBuiltInDocument(string EngineRoot, string FileName)
    {
        if (!string.IsNullOrWhiteSpace(EngineRoot))
        {
            var DiskPath = Path.Combine(EngineRoot, "Content", "UI", "Editor", FileName);
            if (File.Exists(DiskPath))
            {
                return UiDocumentAsset.Parse(File.ReadAllText(DiskPath), DiskPath);
            }
        }
        var ResourceName = "SharpEngine.Editor.UI." + FileName;
        var Stream = typeof(EditorBuiltInRetainedTools).Assembly.GetManifestResourceStream(ResourceName);
        if (Stream is null)
        {
            throw new InvalidOperationException($"Missing embedded built-in editor UI document '{ResourceName}'.");
        }
        using (Stream)
        using (var Reader = new StreamReader(Stream))
        {
            return UiDocumentAsset.Parse(Reader.ReadToEnd(), ResourceName);
        }
    }

    internal static TextWidget CreateMonoText(
        string TextValue,
        UiColor ColorValue,
        float FontSize = 12.0f,
        UiSizeMode WidthMode = UiSizeMode.Fill,
        float WidthValue = 1.0f,
        UiTextOverflow Overflow = UiTextOverflow.Ellipsis)
    {
        return new TextWidget
        {
            Text = TextValue,
            Slot = new UiLayoutSlot
            {
                Width = new UiAxisSize(WidthMode, WidthValue),
                Height = UiAxisSize.Fill(),
            },
            LocalStyle = new UiLocalStyleOverrides
            {
                FontRole = UiFontRole.Mono,
                FontSize = FontSize,
                TextColor = ColorValue,
                VerticalAlignment = UiVerticalAlignment.Center,
                TextAlignment = UiTextAlignment.Left,
                TextOverflow = Overflow,
            },
        };
    }

    internal static UiWidget CreateLabeledMetricRow(string KeyText, string ValueText, UiColor AccentColor)
    {
        var Row = new HorizontalStackWidget
        {
            Gap = 8.0f,
            Padding = UiThickness.Symmetric(6.0f, 1.0f),
            Slot = new UiLayoutSlot
            {
                Width = UiAxisSize.Fill(),
                Height = UiAxisSize.Fill(),
            },
        };
        Row.AddChild(CreateMonoText(KeyText, new UiColor(156, 173, 194, 255), 11.5f, UiSizeMode.Fixed, 175.0f));
        Row.AddChild(CreateMonoText(ValueText, AccentColor, 12.0f, UiSizeMode.Fill, 1.0f));
        return Row;
    }

    private void SeedInitialHistory()
    {
        foreach (var Entry in Runtime.SnapshotLogHistory())
        {
            LogEntries.Add(new LogRecordEntry(NextLogSequence++, Entry));
        }
        if (LogEntries.Count > 0)
        {
            LogVersion++;
        }
        foreach (var Entry in Runtime.SnapshotLogHistory())
        {
            if (EditorRuntime.IsConsoleCategory(Entry))
            {
                ConsoleController?.AppendSystemEvent(in Entry);
            }
        }
    }

    private void SyncBuiltInPane(
        string PaneId,
        string ElementId,
        UiHost? Host,
        Action<bool>? SyncController,
        ref bool WasVisible,
        ref string LastHostId,
        float DeltaSeconds)
    {
        if (Host is null)
        {
            return;
        }
        var Visible = Runtime.IsPaneVisibleInternal(PaneId);
        if (!Visible)
        {
            if (WasVisible)
            {
                Host.ClearNativeSubmission();
            }
            WasVisible = false;
            LastHostId = string.Empty;
            return;
        }

        WasVisible = true;
        var OwningHostId = Runtime.ResolvePaneHostId(PaneId);
        var HostChanged = !string.Equals(LastHostId, OwningHostId, StringComparison.Ordinal);
        Host.HostId = OwningHostId;
        LastHostId = OwningHostId;
        SyncController?.Invoke(false);

        UiRect Bounds;
        if (Runtime.TryGetNativeElementRect(OwningHostId, ElementId, out Bounds) &&
            Bounds.Width > 1.0f &&
            Bounds.Height > 1.0f)
        {
            Host.Update(DeltaSeconds, Bounds.Width, Bounds.Height);
            return;
        }

        var NeedsInitialFrame = Host.ViewportWidth <= 1.0f || Host.ViewportHeight <= 1.0f || HostChanged;
        if (!Runtime.HasNativeDocumentUi || NeedsInitialFrame)
        {
            var FallbackWidth = Host.ViewportWidth > 1.0f ? Host.ViewportWidth : 640.0f;
            var FallbackHeight = Host.ViewportHeight > 1.0f ? Host.ViewportHeight : 220.0f;
            Host.Update(DeltaSeconds, FallbackWidth, FallbackHeight);
        }
    }
}

public sealed partial class EditorRuntime
{
    internal string EngineRootPath
    {
        get
        {
            return _engineRoot;
        }
    }

    internal bool HasNativeDocumentUi
    {
        get
        {
            return _nativeApi.HasDocumentUi;
        }
    }

    internal AssetRegistry GetAssetRegistryOrFallback()
    {
        return _assets ?? AssetRegistry.Load(_engineRoot, _projectRoot);
    }

    internal bool IsPaneVisibleInternal(string PaneId)
    {
        return IsPaneVisible(PaneId);
    }

    internal string ResolvePaneHostId(string PaneId)
    {
        var Location = FindPaneGroup(PaneId);
        return Location.HostId ?? "main";
    }

    internal bool TryGetNativeElementRect(string HostId, string ElementId, out UiRect Bounds)
    {
        if (MainShell is not null && MainShell.TryGetElementRect(HostId, ElementId, out Bounds))
        {
            return true;
        }
        if (TryGetShellHostElementRect(HostId, ElementId, out Bounds))
        {
            return true;
        }
        return _nativeApi.TryGetHostUiElementRect(HostId, ElementId, out Bounds);
    }

    internal IReadOnlyList<SharpLogEvent> SnapshotLogHistory()
    {
        return _logHistory.ToArray();
    }

    internal static bool IsConsoleCategory(in SharpLogEvent Entry)
    {
        return IsConsoleEntry(Entry);
    }

    internal IReadOnlyList<EditorCommand> SnapshotCommands()
    {
        return _commands.OrderedCommands();
    }

    internal bool TryCheckCommandExecutable(string CommandId, out bool CanRun)
    {
        EditorCommand? Command;
        if (!_commands.TryGet(CommandId, out Command!))
        {
            CanRun = false;
            return false;
        }
        try
        {
            CanRun = Command.CanExecute?.Invoke(_commandContext) ?? true;
        }
        catch
        {
            CanRun = false;
        }
        return true;
    }

    internal void PublishStatusMessage(string Message)
    {
        SetStatus(Message);
    }

    internal bool TrySelectEntityById(string EntityId)
    {
        if (_world is null || string.IsNullOrWhiteSpace(EntityId))
        {
            return false;
        }
        var Target = _world.Entities.FirstOrDefault(E => string.Equals(E.Id, EntityId.Trim(), StringComparison.OrdinalIgnoreCase));
        if (Target is null)
        {
            return false;
        }
        SelectEntity(Target.Id);
        return true;
    }

    internal JsonObject CollectRenderTelemetryNode()
    {
        return RenderTelemetryService.Describe(_assets);
    }

    internal (string WorldName, int EntityCount, int MeshCount, int LightCount, int EngineAssets, int ProjectAssets, int CanvasCount, string PlayStateName) CollectWorldAndUiSummary()
    {
        var WorldName = _world?.Name ?? "(None)";
        var Entities = _world?.Entities.Count ?? 0;
        var Meshes = _world?.MeshCount ?? 0;
        var Lights = _world?.Entities.Count(E => E.Kind == WorldEntityKind.Light) ?? 0;
        var EngineAssetCount = _assets?.EngineAssets.Count() ?? 0;
        var ProjectAssetCount = _assets?.ProjectAssets.Count() ?? 0;
        var CanvasCount = NativeCanvases.Count;
        return (WorldName, Entities, Meshes, Lights, EngineAssetCount, ProjectAssetCount, CanvasCount, PlayState.ToString());
    }

    internal string HierarchySearchText
    {
        get
        {
            return _hierarchySearch;
        }
    }

    internal string? SelectedHierarchyEntityId
    {
        get
        {
            return SelectedEntityId;
        }
    }

    internal int HierarchyRefreshVersion
    {
        get
        {
            return _hierarchyRefreshVersion;
        }
    }

    internal int ContentRefreshVersion
    {
        get
        {
            return _contentRefreshVersion;
        }
    }

    internal IReadOnlyList<EditorHierarchyRowSnapshot> BuildHierarchyRowsSnapshot()
    {
        if (_world is null)
        {
            return Array.Empty<EditorHierarchyRowSnapshot>();
        }
        var Entities = _world.Entities.ToDictionary(Entity => Entity.Id, StringComparer.Ordinal);
        var Nodes = _world.Entities.Select(Entity => new UiTreeNode(
            Entity.Id,
            Entity.ParentId.Length == 0 ? null : Entity.ParentId)).ToArray();
        HashSet<string>? Included = null;
        if (_hierarchySearch.Length > 0)
        {
            Included = new HashSet<string>(StringComparer.Ordinal);
            foreach (var Entity in _world.Entities.Where(Entity => (Entity.Name + " " + Entity.Id + " " + Entity.Kind)
                .Contains(_hierarchySearch, StringComparison.OrdinalIgnoreCase)))
            {
                for (var Current = Entity; Current is not null; Current = Current.ParentId.Length == 0 ? null : Entities.GetValueOrDefault(Current.ParentId))
                {
                    if (!Included.Add(Current.Id))
                    {
                        break;
                    }
                }
            }
        }
        var Projected = UiTreeProjection.Visible(Nodes, _collapsedHierarchy, Included);
        var Result = new List<EditorHierarchyRowSnapshot>(Projected.Count);
        for (var Index = 0; Index < Projected.Count; Index++)
        {
            var Node = Projected[Index];
            var Entity = Entities[Node.Key];
            Result.Add(new EditorHierarchyRowSnapshot(
                Entity.Id,
                Entity.Name,
                Entity.Kind.ToString(),
                EditorResourceUris.ItemIconSource(Entity.Kind.ToString()),
                Node.Depth,
                Node.HasChildren,
                Node.Expanded));
        }
        return Result;
    }

    internal void SetHierarchySearchFromRetained(string Search)
    {
        var Normalized = Search?.Trim() ?? string.Empty;
        if (string.Equals(_hierarchySearch, Normalized, StringComparison.Ordinal))
        {
            return;
        }
        _hierarchySearch = Normalized;
        RefreshHierarchy();
        SetStatus(_hierarchySearch.Length == 0
            ? "Hierarchy filter cleared"
            : $"Hierarchy filtered by '{_hierarchySearch}' - drag disabled");
    }

    internal void ShowHierarchyContextMenuFromRetained(string HostId, int HostX, int HostY, string? EntityId)
    {
        if (_world is null)
        {
            return;
        }
        EditorContextMenuKind Kind;
        if (!string.IsNullOrWhiteSpace(EntityId))
        {
            Kind = EditorContextMenuKind.Object;
            SelectEntity(EntityId);
        }
        else
        {
            Kind = EditorContextMenuKind.Scene;
            InvokeUiAction("editor.select-scene");
        }
        ShowContextMenu(Kind, HostX, HostY, HostId);
    }

    internal void SetContentSearchFromRetained(string PaneId, string Search)
    {
        if (_contentManagers is null)
        {
            return;
        }
        var Manager = ActivateContentManager(PaneId);
        if (Manager is null)
        {
            return;
        }
        Manager.SetSearch(Search);
        CommitContentManagerState($"{ContentManagerLabel(PaneId)} · {Manager.VisibleEntries.Count} items");
    }

    internal void ActivateContentPaneFromRetained(string PaneId)
    {
        if (_contentManagers is null)
        {
            return;
        }
        ActivateContentManager(PaneId);
        CommitContentManagerState($"{ContentManagerLabel(PaneId)} active");
    }

    internal void FlushRetainedInputUi()
    {
        DrainLogs();
        if (_extensionUiDirty)
        {
            RefreshExtensionUi();
        }
        BuiltInRetainedTools.SyncDockSurfaces();
        MainShell?.FlushAfterInput();
    }

    internal (bool Found, UiRect Bounds) ResolveNativeCanvasSlotBounds(string HostId, string SlotId)
    {
        if (string.IsNullOrWhiteSpace(HostId) || string.IsNullOrWhiteSpace(SlotId))
        {
            return (false, default);
        }
        if (SlotId.StartsWith("shell.", StringComparison.Ordinal))
        {
            return (false, default);
        }
        UiRect EmbeddedBounds;
        if (MainShell is not null && MainShell.TryGetEmbeddedSlotBounds(HostId, SlotId, out EmbeddedBounds))
        {
            return (true, EmbeddedBounds);
        }
        string? ElementId = null;
        const string BuiltInPrefix = "builtin.pane.";
        const string ExtPrefix = "ext.pane.";
        if (SlotId.StartsWith(BuiltInPrefix, StringComparison.Ordinal))
        {
            ElementId = "builtinPaneCanvas-" + SlotId[BuiltInPrefix.Length..];
        }
        else if (SlotId.StartsWith(ExtPrefix, StringComparison.Ordinal))
        {
            ElementId = "extPaneCanvas-" + SlotId[ExtPrefix.Length..];
        }
        if (string.IsNullOrEmpty(ElementId))
        {
            return (false, default);
        }
        UiRect Bounds;
        if (TryGetNativeElementRect(HostId, ElementId, out Bounds) &&
            Bounds.Width > 1.0f &&
            Bounds.Height > 1.0f)
        {
            return (true, Bounds);
        }
        return (false, default);
    }
}
