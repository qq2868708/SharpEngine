using System.Globalization;
using System.IO;
using System.Reflection;
using System.Text.Json.Nodes;
using SharpEngine.Assets;
using SharpEngine.Logging;
using SharpEngine.UI;
using SharpEngine.World;

namespace SharpEngine.Editor;

internal sealed class EditorBuiltInRetainedTools : IDisposable
{
    internal const string ConsoleSlotId = "builtin.pane.console";
    internal const string LogsSlotId = "builtin.pane.logs";
    private const string ConsoleElementId = "builtinPaneCanvas-console";
    private const string LogsElementId = "builtinPaneCanvas-logs";

    private readonly EditorRuntime Runtime;
    private readonly List<LogRecordEntry> LogEntries = new();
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
        ConsoleHost.TexturePathResolver = UriOrPath => UiEditorHostBridge.ResolveTexturePath(Assets, UriOrPath);
        ConsoleScreen = Instantiator.Instantiate(ConsoleDoc);
        ConsoleController = ConsoleScreen.GetController<EditorCommandConsoleController>();
        ConsoleController?.AttachRuntime(Runtime);
        ConsoleHost.Root = ConsoleScreen.Root;
        Runtime.NativeCanvases.Register(ConsoleSlotId, ConsoleHost);

        var LogsDoc = LoadBuiltInDocument(Runtime.EngineRootPath, "OutputLog.sui");
        LogsHost = new UiHost("main", LogsSlotId);
        LogsHost.TexturePathResolver = UriOrPath => UiEditorHostBridge.ResolveTexturePath(Assets, UriOrPath);
        LogsScreen = Instantiator.Instantiate(LogsDoc);
        LogsController = LogsScreen.GetController<EditorOutputLogController>();
        LogsController?.Attach(Runtime, this);
        LogsHost.Root = LogsScreen.Root;
        Runtime.NativeCanvases.Register(LogsSlotId, LogsHost);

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
        Runtime.NativeCanvases.Unregister(ConsoleSlotId);
        Runtime.NativeCanvases.Unregister(LogsSlotId);
        ConsoleScreen?.Dispose();
        LogsScreen?.Dispose();
        ConsoleHost = null;
        LogsHost = null;
        ConsoleScreen = null;
        LogsScreen = null;
        ConsoleController = null;
        LogsController = null;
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
                Width = new UiAxisSize
                {
                    Mode = WidthMode,
                    Value = WidthValue,
                },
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
}
