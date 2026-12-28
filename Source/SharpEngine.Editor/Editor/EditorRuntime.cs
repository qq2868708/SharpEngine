using SharpEngine.Settings;
using SharpEngine.Input;
using SharpEngine.Interop;
using System.Collections.Concurrent;
using System.Globalization;
using System.Diagnostics;
using System.Net;
using System.Numerics;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using SharpEngine.Assets;
using SharpEngine.Audio;
using SharpEngine.Components;
using SharpEngine.Editor.Layout;
using SharpEngine.Logging;
using SharpEngine.UI;
using SharpEngine.World;

namespace SharpEngine.Editor;

public enum EditorPlayState { Stopped, Playing, Paused }

/// <summary>The public managed editor session used by the built-in host and
/// generated projects. RmlUi owns layout/input; this class owns scene and assets.</summary>
public sealed partial class EditorRuntime
{
    private readonly nint _windowHandle;
    private readonly uint _windowWidth;
    private readonly uint _windowHeight;
    private readonly NativeEngineApi _nativeApi;
    private readonly NativeGpuSceneBridge GpuSceneBridge;
    private readonly RenderTelemetry RenderTelemetryService;
    private readonly AudioRuntimeService AudioRuntimeService;
    private bool GpuFallbackReported;
    private readonly EditorCommandRegistry _commands;
    private readonly EditorMenuRegistry _menus;
    private readonly EditorToolbarRegistry _toolbar;
    private readonly EditorContextMenuRegistry _contextMenus;
    private readonly EditorCustomBarRegistry CustomBarRegistry;
    private readonly EditorCommandContext _commandContext;
    private readonly EditorContext _context;
    private readonly UiRuntimeService _uiRuntime = new();
    private readonly EditorAssetThumbnailService AssetThumbnailsService = new();
    private int LastObservedThumbnailVersion;
    private readonly Dictionary<IEditorExtension, IDisposable> _extensions =
        new(ReferenceEqualityComparer.Instance);
    private readonly Queue<string> _messages = new();
    private readonly Queue<string> _consoleMessages = new();
    private readonly Queue<SharpLogEvent> _logHistory = new();
    private readonly ConcurrentQueue<SharpLogEvent> _pendingLogs = new();
    private readonly ConcurrentDictionary<string, byte> _knownLogEntries = new(StringComparer.Ordinal);
    private const int LogHistoryLimit = 2000;
    private readonly IDisposable _logSubscription;
    private long _logFilePosition;
    private string _logFileRemainder = string.Empty;
    private AssetRegistry? _assets;
    private DataAssetTypeRegistry DataAssetTypes = new();
    private ContentManagerCoordinator? _contentManagers;
    private readonly EditorPopupMenu PopupMenus;
    private readonly UiContextMenuRouter ContextMenuRouting = new();
    private WorldDocument? _world;
    private string _engineRoot = string.Empty;
    private string? _projectRoot;
    private string? _projectManifest;
    private WorldAuthoringSession? _authoring;
    private bool _worldIsUntitled;
    private string? _worldAssetId;
    private EditorSelection _selection = EditorSelection.None;
    private string _hierarchySearch = string.Empty;
    private int _hierarchyRefreshVersion = 1;
    private int _contentRefreshVersion = 1;
    private string _inspectorStatusMessage = "Ready";
    private string _inspectorSourceSummary = "Engine";
    private readonly HashSet<string> _collapsedHierarchy = new(StringComparer.OrdinalIgnoreCase);
    private float _seconds;
    private float _statsElapsed;
    private int _statsFrames;
    private int _frameCount;
    private UiRect _lastViewport;
    private readonly Dictionary<string, string> _uiText = new(StringComparer.Ordinal);
    private bool _navigationInitialized;
    private bool _orbiting;
    private bool _panning;
    private float _lastPointerX;
    private float _lastPointerY;
    private Vector3 _orbitTarget;
    private float _orbitYaw;
    private float _orbitPitch;
    private float _orbitDistance;
    private readonly HashSet<uint> _pressedKeys = new();
    private bool _viewportKeyFocus;
    private string _viewportTool = "move";
    private bool _gizmoDragging;
    private TransformGizmoAxis _gizmoAxis;
    private Vector2 _gizmoStartPointer;
    private Vector2 _gizmoScreenDirection;
    private Vector3 _gizmoWorldDirection;
    private Vector3 _gizmoStartWorldPosition;
    private WorldVector3 _gizmoStartRotation;
    private WorldVector3 _gizmoStartScale;
    private float _gizmoUnitsPerPixel;
    private string? _gizmoTransactionGroupId;
    private bool _extensionUiDirty = true;
    private string _menuMarkup = string.Empty;
    private string _toolbarLeftMarkup = string.Empty;
    private string _toolbarCenterMarkup = string.Empty;
    private string _toolbarRightMarkup = string.Empty;
    private string ViewportCustomBarMarkup = string.Empty;
    private string TimelineCustomBarMarkup = string.Empty;
    private string ViewportPlayUiMarkup = string.Empty;
    private string ViewportExtensionOverlaysMarkup = string.Empty;
    private readonly EditorPieUiScreenHost PieUiScreenHost;
    private IReadOnlyList<UiResolvedScreenEntry>? PrePlayUiStack;
    private readonly Dictionary<string, DynamicPaneRegistration> DynamicPanes = new(StringComparer.Ordinal);
    private readonly List<ViewportOverlayRegistration> ViewportOverlays = new();
    private bool _rightPointerPending;
    private bool _rightPointerDragging;
    private int _rightPointerX;
    private int _rightPointerY;
    private bool _dirty;
    private readonly EditorLayoutStore _layoutStore = new();
    private EditorLayoutDocument? _defaultLayout;
    private EditorLayoutSession? _layout;
    private readonly Dictionary<string, string> _dockMarkup = new(StringComparer.Ordinal);
    private readonly Dictionary<string, string> _contentMarkup = new(StringComparer.Ordinal);
    private readonly HashSet<string> _liveDockHosts = new(StringComparer.Ordinal);
    private MainEditorRetainedShell? MainShell;
    private EditorMcpSessionHost? _mcpSession;
    private IInputRuntime? _inputRuntime;

    public EditorRuntime(nint windowHandle, uint width, uint height, nint nativeApi)
    {
        _windowHandle = windowHandle;
        _windowWidth = width;
        _windowHeight = height;
        _nativeApi = new NativeEngineApi(nativeApi);
        GpuSceneBridge = new NativeGpuSceneBridge(nativeApi);
        RenderTelemetryService = new RenderTelemetry(nativeApi);
        AudioRuntimeService = new AudioRuntimeService(null, new NativeAudioBridge(nativeApi));
        _commands = new EditorCommandRegistry(MarkExtensionUiDirty);
        _menus = new EditorMenuRegistry(_commands, MarkExtensionUiDirty);
        _toolbar = new EditorToolbarRegistry(_commands, MarkExtensionUiDirty);
        _contextMenus = new EditorContextMenuRegistry(_commands, MarkExtensionUiDirty);
        CustomBarRegistry = new EditorCustomBarRegistry(this, MarkExtensionUiDirty);
        AssetOpeners = new EditorAssetOpenerRegistry(this);
        NativeCanvases = new EditorNativeCanvasRegistry();
        NativeCanvases.SlotBoundsResolver = ResolveNativeCanvasSlotBounds;
        NativeCanvases.InstallHandlers();
        PieUiScreenHost = new EditorPieUiScreenHost(
            NativeCanvases,
            Action =>
            {
                _ = _uiRuntime.HandleScreenAction(Action);
            },
            MarkExtensionUiDirty,
            () =>
            {
                if (PlayState == EditorPlayState.Playing && !_uiRuntime.HasModalScreen)
                {
                    RequestPlayInputCapture();
                }
            });
        PropertyInspector = new StructuredPropertyInspector(NotifyPropertyInspectorChanged);
        Services = new EditorServiceHub(this);
        BuiltInRetainedTools = new EditorBuiltInRetainedTools(this);
        System.Runtime.CompilerServices.RuntimeHelpers.RunModuleConstructor(typeof(EditorRuntime).Assembly.ManifestModule.ModuleHandle);
        SharpEngine.UI.UiCustomWidgetRegistry.RegisterAssembly(typeof(EditorRuntime).Assembly);
        SharpEngine.UI.UiControllerRegistry.RegisterAssembly(typeof(EditorRuntime).Assembly);
        SharpEngine.UI.UiBehaviorRegistry.RegisterAssembly(typeof(EditorRuntime).Assembly);
        _commandContext = new EditorCommandContext(this);
        PopupMenus = new EditorPopupMenu(_nativeApi, _commands, ResolveRetainedPopupHost);
        _context = new EditorContext(this, _commands, _menus, _toolbar, _contextMenus,
            CustomBarRegistry);
        EditorSubsystems = SubsystemLifetime.CreateEditorScope(this);
        _logSubscription = SharpLog.Subscribe(entry =>
        {
            if (_knownLogEntries.TryAdd(LogIdentity(entry), 0))
                _pendingLogs.Enqueue(entry);
        });
    }

    public WorldDocument? World => _world;
    public AssetRegistry? Assets => _assets;
    internal EditorNativeCanvasRegistry NativeCanvases { get; }
    internal EditorBuiltInRetainedTools BuiltInRetainedTools { get; }
    internal EditorServiceHub Services { get; }
    internal uint InitialWindowWidth
    {
        get
        {
            return _windowWidth;
        }
    }
    internal uint InitialWindowHeight
    {
        get
        {
            return _windowHeight;
        }
    }
    internal EditorLayoutSession? LayoutSession
    {
        get
        {
            return _layout;
        }
    }
    internal EditorPieUiScreenHost PieUiHost
    {
        get
        {
            return PieUiScreenHost;
        }
    }
    internal string CurrentWorldTabTitle()
    {
        return WorldTabTitle();
    }
    internal IReadOnlyDictionary<string, string>? SnapshotDynamicPaneTitles()
    {
        return CollectDynamicPaneTitles();
    }
    internal void ApplyLayoutCommandFromShell(EditorLayoutCommand Command)
    {
        ApplyLayout(Command);
    }
    internal void ActivateContentManagerFromShell(string PaneId)
    {
        ActivateContentManager(PaneId);
    }
    internal (string? HostId, string? GroupId) FindPaneGroupInternal(string PaneId)
    {
        return FindPaneGroup(PaneId);
    }
    internal bool TryResolveRetainedShellHost(string HostId, out UiHost? Host)
    {
        Host = null;
        if (string.IsNullOrWhiteSpace(HostId))
        {
            return false;
        }
        if (MainShell is not null && MainShell.TryGetHost(HostId, out Host))
        {
            return true;
        }
        if (AssetOpeners.TryGetShellHost(HostId, out Host))
        {
            return true;
        }
        if (TryResolveStandaloneWindowHost(EngineSettingsWindowHost, HostId, out Host) ||
            TryResolveStandaloneWindowHost(ProjectSettingsWindowHost, HostId, out Host) ||
            TryResolveStandaloneWindowHost(SourceWizardWindow, HostId, out Host) ||
            TryResolveStandaloneWindowHost(ContentCreationWindow, HostId, out Host) ||
            TryResolveStandaloneWindowHost(ContentPacksWindow, HostId, out Host) ||
            TryResolveStandaloneWindowHost(McpSettingsWindow, HostId, out Host) ||
            TryResolveStandaloneWindowHost(ProjectPluginsWindow, HostId, out Host) ||
            TryResolveStandaloneWindowHost(PrefabEditorWindow, HostId, out Host))
        {
            return true;
        }
        return false;
    }
    private static bool TryResolveStandaloneWindowHost(
        StandaloneRetainedWindowHost? Window,
        string HostId,
        out UiHost? Host)
    {
        if (Window is not null &&
            Window.IsOpen &&
            string.Equals(Window.HostId, HostId, StringComparison.Ordinal))
        {
            Host = Window.Host;
            return true;
        }
        Host = null;
        return false;
    }
    private UiHost? ResolveRetainedPopupHost(string HostId)
    {
        UiHost? Host;
        if (TryResolveRetainedShellHost(HostId, out Host))
        {
            return Host;
        }
        return null;
    }
    internal bool TryGetShellHostElementRect(string HostId, string ElementId, out UiRect Bounds)
    {
        Bounds = default;
        if (string.IsNullOrWhiteSpace(HostId) || string.IsNullOrWhiteSpace(ElementId))
        {
            return false;
        }
        UiHost? Host;
        if (!TryResolveRetainedShellHost(HostId, out Host) || Host is null)
        {
            return false;
        }
        var Widget = Host.FindById(ElementId);
        if (Widget is null || !Widget.Visible)
        {
            return false;
        }
        var Scale = Host.EffectiveScale;
        if (!float.IsFinite(Scale) || Scale <= 0.0f)
        {
            Scale = 1.0f;
        }
        var Arranged = Widget.ArrangedBounds;
        var Physical = new UiRect(
            Arranged.X * Scale,
            Arranged.Y * Scale,
            Arranged.Width * Scale,
            Arranged.Height * Scale);
        if (Physical.Width <= 1.0f || Physical.Height <= 1.0f)
        {
            return false;
        }
        Bounds = Physical;
        return true;
    }
    private bool TryGetMainViewportRect(out UiRect Viewport)
    {
        if (MainShell is not null && MainShell.TryGetMainViewportRect(out Viewport))
        {
            return true;
        }
        return _nativeApi.TryGetViewportRect(out Viewport);
    }
    internal string? ProjectRoot
    {
        get
        {
            return _projectRoot;
        }
    }
    internal bool IsRuntimeWorldActive
    {
        get
        {
            return _runtimeWorld is not null;
        }
    }
    internal ulong ComponentMutationRevision
    {
        get
        {
            return ComponentRevision;
        }
    }
    internal bool CanPlayFromExtension
    {
        get
        {
            return ProjectCodeAvailable;
        }
    }
    internal StructuredPropertyInspector PropertyInspector
    {
        get;
    }
    public ContentManager? Content => _contentManagers?.Active;
    public ContentManagerCoordinator? ContentManagers => _contentManagers;
    public EditorCommandRegistry Commands => _commands;
    public EditorMenuRegistry Menus => _menus;
    public EditorToolbarRegistry Toolbar => _toolbar;
    public EditorContextMenuRegistry ContextMenus => _contextMenus;
    public UiContextMenuRouter ContextMenuRouter
    {
        get
        {
            return ContextMenuRouting;
        }
    }
    public EditorCustomBarRegistry CustomBars
    {
        get
        {
            return CustomBarRegistry;
        }
    }
    public EditorContext Context => _context;
    public EditorAssetOpenerRegistry AssetOpeners { get; }
    public IUiRuntime UiRuntime => _uiRuntime;
    public IInputRuntime? InputRuntime => _inputRuntime;
    public IAudioRuntime AudioRuntime
    {
        get
        {
            return AudioRuntimeService;
        }
    }
    public EditorSelection Selection => _selection;
    internal string EngineRoot => _engineRoot;
    internal string? ProjectManifest => _projectManifest;
    internal DataAssetTypeRegistry RegisteredDataAssetTypes => DataAssetTypes;
    internal bool HasLiveUi => _windowHandle != 0 && _nativeApi.HasUiObservability;
    internal McpEditorSessionDescriptor? McpSessionDescriptor => _mcpSession?.Descriptor;
    public string? SelectedEntityId => _selection.Kind == EditorSelectionKind.Entity ? _selection.Id : null;
    public WorldEntity? SelectedEntity => _world?.Entities.FirstOrDefault(entity =>
        string.Equals(entity.Id, SelectedEntityId, StringComparison.OrdinalIgnoreCase));
    public AssetDescriptor? SelectedAsset => _selection.Kind == EditorSelectionKind.Asset && _selection.Id is not null
        ? _assets?.Find(_selection.Id) : null;
    public string? SelectedFolderPath => _selection.Kind == EditorSelectionKind.Folder ? _selection.Path : null;
    public EngineSettings Settings => (EngineSettings)(_developmentSettings?.Get(typeof(EngineSettings)) ??
        throw new InvalidOperationException("Settings are not initialized"));
    public EditorPlayState PlayState { get; private set; }
    public bool TransformSnapEnabled { get; set; }
    public bool IsDirty => _worldIsUntitled || _dirty || (_authoring?.IsDirty ?? false);
    internal EditorCommandContext CommandContext
    {
        get
        {
            return _commandContext;
        }
    }
    public ulong DocumentRevision => _authoring?.DocumentRevision ?? 0;
    public WorldEditResult EditWorld(string Kind, ulong ExpectedRevision,
        Action<SceneData> Edit, string[] AffectedEntityIds)
    {
        if (_authoring is null)
        {
            return WorldEditResult.Failure("WORLD_UNAVAILABLE", "No Authoring World is available", 0, IsDirty);
        }
        if (PlayState != EditorPlayState.Stopped)
        {
            return WorldEditResult.Failure("AUTHORING_DISABLED_DURING_PLAY",
                "Authoring editing requires Stop", DocumentRevision, IsDirty);
        }
        var Result = _authoring.Edit(Kind, ExpectedRevision, Edit, AffectedEntityIds);
        if (Result.Success)
        {
            RefreshLists();
            RefreshInspector();
            RefreshWorldTitle();
            MarkExtensionUiDirty();
        }
        return Result;
    }
    public WorldEditResult ReparentEntity(WorldReparentRequest request)
    {
        ArgumentNullException.ThrowIfNull(request);
        if (_authoring is null)
            return WorldEditResult.Failure("WORLD_UNAVAILABLE",
                "No Authoring World is available", 0, IsDirty);
        if (PlayState != EditorPlayState.Stopped)
            return WorldEditResult.Failure("AUTHORING_DISABLED_DURING_PLAY",
                "Hierarchy editing is disabled while Playing or Paused",
                _authoring.DocumentRevision, IsDirty);
        var result = _authoring.Reparent(request);
        if (result.Success)
        {
            _selection = new EditorSelection(EditorSelectionKind.Entity,
                request.SourceEntityId);
            RefreshHierarchy();
            RefreshInspector();
            RefreshWorldTitle();
            MarkExtensionUiDirty();
        }
        return result;
    }
    public string DescribeSceneJson() => _world?.ToJson() ?? "{}";
    public string DescribeAssetsJson()
    {
        var Assets = JsonNode.Parse(_assets?.ToJson() ?? "{}") as JsonObject ?? new JsonObject();
        Assets["dataAssetTypes"] = new JsonArray(DataAssetTypes.Descriptors
            .OrderBy(Descriptor => Descriptor.TypeId, StringComparer.Ordinal)
            .Select(Descriptor => (JsonNode)new JsonObject
            {
                ["typeId"] = Descriptor.TypeId,
                ["schemaVersion"] = Descriptor.SchemaVersion,
                ["runtimeType"] = Descriptor.RuntimeType.FullName,
                ["schema"] = Descriptor.Schema(),
            }).ToArray());
        return Assets.ToJsonString(new JsonSerializerOptions(JsonSerializerOptions.Default)
        {
            WriteIndented = true,
        });
    }
    public string DescribeContentJson()
    {
        var Snapshot = JsonNode.Parse(_contentManagers?.ToJson() ?? "{}")!.AsObject();
        Snapshot["contextMenus"] = PopupMenus.Describe();
        Snapshot["contextRouting"] = ContextMenuRouting.Describe();
        Snapshot["creation"] = DescribeContentCreation();
        return Snapshot.ToJsonString();
    }
    public string DescribeInputJson() => _inputRuntime?.DescribeJson() ??
        "{\"schemaVersion\":1,\"available\":false}";

    internal void AttachInputRuntime(IInputRuntime? inputRuntime)
    {
        _inputRuntime = inputRuntime;
        RegisterSettingsShortcuts();
    }
    private static object DescribeTransformGizmo(string tool)
    {
        var definition = WorldViewportRenderer.GetTransformGizmoDefinition(tool);
        var mode = definition.Mode switch
        {
            TransformGizmoMode.Rotate => "rotate",
            TransformGizmoMode.Scale => "scale",
            _ => "move",
        };
        var handle = definition.HandleKind switch
        {
            TransformGizmoHandleKind.RotationRing => "rotation-ring",
            TransformGizmoHandleKind.ScaleBox => "scale-box",
            _ => "axis-arrow",
        };
        return new
        {
            tool = mode,
            mode,
            handle,
            pixelLength = definition.PixelLength,
            pickTolerance = definition.PickTolerance,
            ringRadius = definition.RingRadius,
        };
    }

    public string DescribeEditorJson() => JsonSerializer.Serialize(new
    {
        schemaVersion = 1,
        mcp = DescribeMcpLinks(),
        input = JsonNode.Parse(DescribeInputJson()),
        projectCode = JsonNode.Parse(DescribeProjectCodeJson()),
        logging = new
        {
            filePath = SharpLog.FilePath,
            minimumLevel = SharpLog.MinimumLevel.ToString(),
            recent = _messages.ToArray(),
            consoleRecent = _consoleMessages.ToArray(),
            recentEvents = _logHistory.TakeLast(200).Select(entry => new
            {
                timestamp = entry.Timestamp,
                level = entry.LevelName,
                source = entry.Source,
                category = entry.Category,
                message = entry.Message,
                exception = entry.Exception,
                properties = entry.Properties,
            }).ToArray(),
        },
        playInputCapture = new
        {
            requested = PlayInputRequested,
            active = PlayInputCaptured,
            releaseShortcut = _shortcutSettings.ReleasePointer.Describe(),
        },
        shortcuts = JsonNode.Parse(DescribeShortcutsJson()),
        scene = _world?.Describe(),
        isDirty = IsDirty,
        documentRevision = DocumentRevision,
        savepointRevision = _authoring?.SavepointRevision ?? 0,
        worldAsset = new
        {
            id = _worldAssetId,
            path = _world?.SourcePath,
            untitled = _worldIsUntitled,
        },
        settings = JsonNode.Parse(DescribeSettingsJson()),
        viewport = new
        {
            mode = "scene3d",
            selectedEntity = SelectedEntityId,
            transformTool = _viewportTool,
            transformGizmoVisible = SelectedEntityId is not null,
            transformGizmo = DescribeTransformGizmo(_viewportTool),
            gizmo = new { position = "top-right", type = "orientation-3d" },
            worldAxes = new { x = "right", y = "up", z = "depth" },
            navigation = new[] { "WASD move", "QE vertical move", "RMB orbit", "MMB pan", "wheel zoom" },
            sceneDirectionalLightCount = _world?.Entities.Count(entity =>
                entity.Kind == WorldEntityKind.Light) ?? 0,
            debugDraw = DescribeDebugDraw(),
        },
        customBars = CustomBarRegistry.Describe(),
        assetTools = AssetOpeners.Describe(),
        uiEditor = DescribeUiEditorState(),
        layout = _layout is null ? null : new
        {
            revision = _layout.Revision,
            main = EditorLayoutJson.ToJsonNode(_layout.Document.MainHost),
            hiddenPaneIds = _layout.Document.HiddenPaneIds,
            floatingHosts = _layout.FloatingHosts.Select(host => new
            {
                host.HostId,
                root = EditorLayoutJson.ToJsonNode(host.Root),
            }),
        },
        assets = _assets is null ? null : JsonNode.Parse(_assets.ToJson())?["assets"],
        plugins = _assets is null ? null : JsonNode.Parse(_assets.ToJson())?["plugins"],
        content = _contentManagers is null ? null :
            JsonNode.Parse(DescribeContentJson()),
        extensions = new
        {
            selection = new
            {
                kind = _selection.Kind.ToString(),
                id = _selection.Id,
                path = _selection.Path,
                source = _selection.Source?.ToString(),
            },
            commands = _commands.Commands.Select(command => new
            {
                id = command.Id,
                action = $"editor.command:{command.Id}",
                label = command.Label,
                tooltip = command.Tooltip,
                enabled = _commands.CanExecute(command, _commandContext),
                checkable = command.GetChecked is not null,
                @checked = _commands.IsChecked(command, _commandContext),
            }),
            menus = _menus.Menus,
            menuCategories = _menus.Categories,
            menuItems = _menus.Items,
            toolbarCategories = _toolbar.Categories.Select(category => new
            {
                id = category.Id,
                order = category.Order,
                alignment = category.Alignment.ToString(),
            }),
            toolbarTools = _toolbar.Tools.Select(tool => new
            {
                id = tool.Id,
                categoryId = tool.CategoryId,
                label = SafeToolLabel(tool),
                commandIds = tool.CommandIds,
                order = tool.Order,
                tooltip = tool.Tooltip,
                icon = SafeToolIcon(tool),
            }),
            contextCategories = _contextMenus.Categories.Select(category => new
            {
                context = category.Context.ToString(),
                id = category.Id,
                label = category.Label,
                order = category.Order,
            }),
            contextItems = _contextMenus.Items.Select(item => new
            {
                context = item.Context.ToString(),
                categoryId = item.CategoryId,
                commandId = item.CommandId,
                order = item.Order,
            }),
        },
    }, new JsonSerializerOptions { WriteIndented = true, PropertyNamingPolicy = JsonNamingPolicy.CamelCase });

    private object DescribeMcpLinks()
    {
        ulong stateRevision = 0, frameId = 0;
        if (HasLiveUi)
        {
            using var document = JsonDocument.Parse(DescribeUiJson());
            var root = document.RootElement;
            if (root.TryGetProperty("stateRevision", out var state))
                state.TryGetUInt64(out stateRevision);
            if (root.TryGetProperty("frameId", out var frame))
                frame.TryGetUInt64(out frameId);
        }
        return new
        {
            sessionId = McpSessionDescriptor?.SessionId,
            transport = DescribeMcpState(),
            capabilitiesResource = "sharpengine://capabilities",
            uiResource = HasLiveUi ? "sharpengine://ui" : null,
            inputResource = "sharpengine://input",
            stateRevision,
            frameId,
        };
    }

    internal string DescribeUiJson()
    {
        var json = _nativeApi.DescribeUi(
            checked((ulong)(_layout?.Revision ?? 0)), DocumentRevision);
        var root = JsonNode.Parse(json)?.AsObject() ?? new JsonObject();
        root["layoutDirty"] = _layout?.IsDirty ?? false;
        return root.ToJsonString(new JsonSerializerOptions(JsonSerializerDefaults.Web));
    }

    internal string SendUiPointer(string hostId, uint inputEvent, int x, int y,
        uint button, uint buttons, uint modifiers, uint pointerId,
        ulong expectedFrameId, float wheelX, float wheelY,
        string? expectedElementId) =>
        _nativeApi.UiPointer(hostId, inputEvent, x, y, button, buttons,
            modifiers, pointerId, expectedFrameId, wheelX, wheelY,
            expectedElementId);

    internal string SendUiKey(string hostId, uint inputEvent, uint key,
        uint modifiers, string text, ulong expectedFrameId) =>
        _nativeApi.UiKey(hostId, inputEvent, key, modifiers, text,
            expectedFrameId);

    internal byte[]? ReadUiFramePng(ulong frameId, string hostId)
    {
        var frame = _nativeApi.ReadUiFrame(frameId, hostId);
        return frame is null ? null : UiPngEncoder.Encode(frame);
    }

    internal nint CreateStandaloneDockWindow(string HostId, string Title)
    {
        return _nativeApi.CreateDockWindow(HostId, Title);
    }

    internal void DestroyStandaloneDockWindow(string HostId)
    {
        _nativeApi.DestroyDockWindow(HostId);
    }

    internal void SetStandaloneHostMarkup(string HostId, string ElementId, string Markup)
    {
        _nativeApi.SetHostMarkup(HostId, ElementId, Markup);
    }

    public EditorAssetThumbnailService AssetThumbnails
    {
        get
        {
            return AssetThumbnailsService;
        }
    }

    internal string? TryGetOrQueueAssetThumbnail(AssetDescriptor Asset)
    {
        AssetThumbnailsService.SetComponents(Components);
        return AssetThumbnailsService.TryGetOrQueueAssetThumbnail(Asset);
    }

    internal string? TryGetOrQueueBrowserEntryThumbnail(ContentBrowserEntry Entry)
    {
        if (Entry.IsDirectory || !Entry.Exists || _assets is null)
        {
            return null;
        }
        AssetThumbnailsService.SetComponents(Components);
        if (!string.IsNullOrWhiteSpace(Entry.AssetId))
        {
            var Descriptor = _assets.Find(Entry.AssetId);
            if (Descriptor is not null)
            {
                return AssetThumbnailsService.TryGetOrQueueAssetThumbnail(Descriptor);
            }
        }
        if (EditorAssetThumbnailService.SupportsRawImageFile(Entry.RelativePath))
        {
            var ContentRoot = Entry.Source == AssetSource.Project && !string.IsNullOrWhiteSpace(_projectRoot)
                ? Path.Combine(_projectRoot, "Content")
                : Path.Combine(_engineRoot, "Content");
            var AbsolutePath = Path.Combine(ContentRoot, Entry.RelativePath.Replace('/', Path.DirectorySeparatorChar));
            return AssetThumbnailsService.TryGetOrQueueRawFileThumbnail(AbsolutePath, Entry.Source, Entry.RelativePath);
        }
        return null;
    }

    internal void InvalidateAssetThumbnail(string? AssetId)
    {
        if (string.IsNullOrWhiteSpace(AssetId))
        {
            return;
        }
        AssetThumbnailsService.SetComponents(Components);
        AssetThumbnailsService.InvalidateAsset(AssetId);
        RefreshAssets();
        RefreshQuickOpenThumbnailsIfOpen();
    }

    private void UpdateAssetThumbnails()
    {
        AssetThumbnailsService.SetComponents(Components);
        if (AssetThumbnailsService.PendingCount > 0)
        {
            AssetThumbnailsService.ProcessPending(MaxItems: 2, MaxMilliseconds: 6.0);
        }
        if (AssetThumbnailsService.Version != LastObservedThumbnailVersion)
        {
            LastObservedThumbnailVersion = AssetThumbnailsService.Version;
            RefreshAssets();
            RefreshQuickOpenThumbnailsIfOpen();
        }
    }

    private void UpdateStandaloneRetainedWindows(float DeltaSeconds)
    {
        UpdateSettingsWindows(DeltaSeconds);
        UpdateSourceWizardWindow(DeltaSeconds);
        UpdateContentCreationWindow(DeltaSeconds);
        UpdateContentPacksWindow(DeltaSeconds);
        UpdateQuickOpenAssetWindow(DeltaSeconds);
        UpdateMcpSettingsWindow(DeltaSeconds);
        UpdatePluginsWindow(DeltaSeconds);
        UpdatePrefabEditorWindow(DeltaSeconds);
    }

    private bool HasUncommittedStandaloneTextEdit()
    {
        return (EngineSettingsWindowHost?.HasUncommittedTextEdit == true) ||
            (ProjectSettingsWindowHost?.HasUncommittedTextEdit == true) ||
            (SourceWizardWindow?.HasUncommittedTextEdit == true) ||
            (ContentCreationWindow?.HasUncommittedTextEdit == true) ||
            (ContentPacksWindow?.HasUncommittedTextEdit == true) ||
            (McpSettingsWindow?.HasUncommittedTextEdit == true) ||
            (ProjectPluginsWindow?.HasUncommittedTextEdit == true) ||
            (PrefabEditorWindow?.HasUncommittedTextEdit == true);
    }

    public void Initialize() { Initialize(null); }

    internal void Initialize(Action<int, string, string>? ReportProgress)
    {
        ReportProgress?.Invoke(36, "SharpEngine.Editor", "Initializing editor services and settings");
        _engineRoot = FindEngineRoot();
        _projectManifest = FindProjectManifest();
        _projectRoot = _projectManifest is null ? null :
            Path.GetDirectoryName(_projectManifest)!;
        SharpLog.Initialize("Editor", _projectRoot, _engineRoot);
        ResetLogFileTail();
        InitializeDevelopmentSettings();
        ApplyEngineShortcuts(Force: true);
        ReportProgress?.Invoke(43, "AssetRegistry", "Scanning engine and project assets");
        _assets = AssetRegistry.Load(_engineRoot, _projectRoot, _projectManifest);
        AssetThumbnailsService.Bind(_assets, Components, _projectRoot);
        AudioRuntimeService.BindAssets(_assets);
        PieUiScreenHost.UpdateAssets(_assets);
        _uiRuntime.AttachScreenHost(PieUiScreenHost, _assets);
        ReportProgress?.Invoke(51, "EditorLayout", "Restoring editor layout and content browsers");
        _defaultLayout = _layoutStore.LoadDefault(_engineRoot);
        try
        {
            _layout = new EditorLayoutSession(
                _layoutStore.LoadSavedOrDefault(_engineRoot, _projectRoot));
        }
        catch (EditorLayoutException exception)
        {
            SharpLog.Error("EditorLayout", exception.Message, exception);
            foreach (var diagnostic in exception.Diagnostics)
                SharpLog.Error("EditorLayout", $"{diagnostic.Code} {diagnostic.Path}: {diagnostic.Message}");
            _layout = new EditorLayoutSession(_defaultLayout);
        }
        var contentLayout = _layout.Document;
        SetContentManagers(new ContentManagerCoordinator(_assets,
            contentLayout.ContentManagers, contentLayout.ActiveContentManagerId));
        // The content browser normalizes unavailable sources/folders on load.
        // Adopt that initial state before exposing revisions so the first Dock
        // edit does not also commit an unrelated browser correction.
        contentLayout.ContentManagers = _contentManagers.Capture().ToList();
        contentLayout.ActiveContentManagerId = _contentManagers.ActivePaneId;
        _layout = new EditorLayoutSession(contentLayout);
        SyncDynamicPanesToLayout();
        HideLegacyAssetEditorPanes();
        ReportProgress?.Invoke(57, "World", "Loading the initial world");
        var loadedWorld = WorldAssetWorkflow.LoadInitial(_engineRoot, _projectRoot,
            _projectManifest, _assets);
        _world = loadedWorld.Document;
        _worldIsUntitled = loadedWorld.IsUntitled;
        _worldAssetId = loadedWorld.AssetId;
        _authoring = new WorldAuthoringSession(_world);
        _dirty = false;
        var initialEntity = _world.Entities.FirstOrDefault(e => e.Kind == WorldEntityKind.Mesh &&
            !e.Asset.EndsWith("/plane", StringComparison.OrdinalIgnoreCase))?.Id;
        _selection = initialEntity is null ? EditorSelection.Scene :
            new EditorSelection(EditorSelectionKind.Entity, initialEntity);
        EnsureActiveContentManagerVisible();
        if (_contentManagers.Active.SelectedPath is not null ||
            _contentManagers.Active.SelectedId is not null)
            ApplyActiveContentSelection();
        ReportProgress?.Invoke(63, "EditorUI", "Building editor panels and live session");
        RegisterBuiltInEditorUi();
        if (NativeUiBridge.HasWindowShellApi)
        {
            MainShell = new MainEditorRetainedShell(this);
        }
        RefreshDockUi(force: true);
        RefreshWorldTitle();
        SetText("projectTitle", _projectRoot is null ? "Engine workspace" : Path.GetFileName(_projectRoot));
        SetText("projectPath", _projectRoot ?? _engineRoot);
        RefreshLists();
        RefreshInspector();
        RefreshSettingsUi();
        RefreshViewportModeUi();
        RefreshUiEditor();
        RefreshExtensionUi();
        SetStatus($"Loaded {_world.Name} · {_world.Entities.Count} entities · {_assets.Assets.Count} assets");
        foreach (var diagnostic in _assets.Diagnostics) Log(diagnostic.Message);
        SharpLog.Info("World", $"Loaded source={_world.SourcePath}", new Dictionary<string, string>
        {
            ["entities"] = _world.Entities.Count.ToString(),
            ["meshes"] = _world.MeshCount.ToString(),
            ["camera"] = _world.ActiveCameraId ?? string.Empty,
        });
        SharpLog.Info("Assets", "Asset registry loaded", new Dictionary<string, string>
        {
            ["engine"] = _assets.EngineAssets.Count().ToString(),
            ["project"] = _assets.ProjectAssets.Count().ToString(),
            ["diagnostics"] = _assets.Diagnostics.Count.ToString(),
        });
        SharpLog.Info("ManagedUI", "Managed UI bridge initialized", new Dictionary<string, string>
        {
            ["documentUi"] = _nativeApi.HasDocumentUi.ToString(),
            ["assembly"] = typeof(EditorRuntime).Assembly.GetName().Name ?? string.Empty,
        });
        InitializeMcp();
        if (MainShell is not null)
        {
            RefreshExtensionUi();
            MainShell.Update(0.0f);
        }
    }

    private void HideLegacyAssetEditorPanes()
    {
        if (_layout is null)
        {
            return;
        }

        var Changed = false;
        foreach (var PaneId in new[] { EditorPaneIds.Timeline, EditorPaneIds.UiEditor })
        {
            if (!IsPaneVisible(PaneId))
            {
                continue;
            }

            var Result = _layout.Apply(new EditorLayoutCommand(
                EditorLayoutCommandKind.HidePane, PaneId));
            if (!Result.Success)
            {
                SharpLog.Warning("EditorLayout",
                    $"Could not hide legacy asset pane '{PaneId}': {Result.Message}");
            }
            else
            {
                Changed = true;
            }
        }
        if (Changed)
        {
            _layout.AdoptCurrentAsInitialState();
        }
    }

    public void Update(float DeltaSeconds)
    {
        SubsystemLifetime.Update(DeltaSeconds);
        AssetOpeners.Update(DeltaSeconds);
        PopupMenus.PruneClosedPopups();
        if (ValueRefreshPending && !ValueEditing && !ValuePointerCommit)
        {
            ValueRefreshPending = false;
            RefreshComponentInspector(force: true);
        }
        DrainLogs();
        FlushSettingsCollectionRefreshes();
        PollDevelopmentSettings();
        ApplyEngineShortcuts();
        PollMcpConfiguration();
        TickProjectPlugins();
        foreach (var Extension in _extensions.Keys.OfType<IEditorExtensionUpdate>().ToArray())
        {
            try
            {
                Extension.Update(DeltaSeconds);
            }
            catch (Exception Exception)
            {
                SharpLog.Error("EditorExtension", "Editor extension update failed", Exception);
            }
        }
        TickDynamicUiExtensions(DeltaSeconds);
        UpdateAssetThumbnails();
        BuiltInRetainedTools.Tick(DeltaSeconds);
        UpdateStandaloneRetainedWindows(DeltaSeconds);
        // Conditions can depend on project C# state. Compare the resulting markup
        // before publishing, so an unchanged state preserves UI focus/hover.
        RefreshExtensionUi();
        MainShell?.Update(DeltaSeconds);
        if (_world is null || _assets is null)
        {
            _mcpSession?.Pump();
            return;
        }
        _frameCount++;
        UpdateNavigationMovement(DeltaSeconds);
        if (PlayState != EditorPlayState.Stopped)
        {
            if (_uiRuntime.HasModalScreen && PlayInputCaptured)
            {
                ReleasePlayInputCapture();
            }
            var PlayUiDelta = PlayState == EditorPlayState.Playing && float.IsFinite(DeltaSeconds)
                ? Math.Clamp(DeltaSeconds, 0.0f, 0.1f)
                : 0.0f;
            UiRect PlayUiBounds;
            UiRect FallbackViewport;
            if (TryGetNativeElementRect("main", "playUiCanvas", out PlayUiBounds) &&
                PlayUiBounds.Width > 1.0f && PlayUiBounds.Height > 1.0f)
            {
                PieUiScreenHost.Tick(PlayUiDelta, PlayUiBounds.Width, PlayUiBounds.Height);
            }
            else if (TryGetMainViewportRect(out FallbackViewport) &&
                FallbackViewport.Width > 1.0f && FallbackViewport.Height > 1.0f)
            {
                PieUiScreenHost.Tick(PlayUiDelta, FallbackViewport.Width, FallbackViewport.Height);
            }
            else if (!HasLiveUi)
            {
                PieUiScreenHost.Tick(PlayUiDelta, 1280.0f, 720.0f);
            }
        }
        if (PlayState == EditorPlayState.Playing && float.IsFinite(DeltaSeconds))
        {
            var ClampedDelta = Math.Clamp(DeltaSeconds, 0, 0.1f);
            _seconds += ClampedDelta;
            UpdateComponentRuntime(ClampedDelta);
            AudioRuntimeService.PumpOutput(ClampedDelta);
        }
        UiRect viewport;
        if (TryGetMainViewportRect(out viewport))
        {
            var SceneStart = Stopwatch.GetTimestamp();
            _lastViewport = viewport;
            SceneRenderPreparation.Prepare(_world, _assets);
            WorldViewportFrame frame;
            var GpuSubmitted = false;
            GpuSceneFrame? GpuFrame = null;
            var TriangleCount = 0;
            if (GpuSceneBridge.Available)
            {
                GpuFrame = GpuSceneBuilder.BuildFrame(_world, viewport, _assets,
                    SelectedEntityId);
                var TargetWindowHeight = MainShell is not null && MainShell.MainClientHeight > 1.0f
                    ? (uint)MathF.Round(MainShell.MainClientHeight)
                    : _windowHeight;
                GpuSubmitted = GpuSceneBridge.Submit(GpuFrame, TargetWindowHeight);
                if (GpuSubmitted)
                {
                    TriangleCount = GpuFrame.Instances.Sum(Instance =>
                        Instance.Mesh.Vertices.Count / 3);
                }
                else if (!GpuFallbackReported)
                {
                    GpuFallbackReported = true;
                    SharpLog.Warning("Render",
                        "GPU scene submission failed; using visible CPU fallback");
                }
            }
            if (GpuSubmitted)
            {
                frame = WorldViewportRenderer.BuildOverlayFrame(_world, viewport,
                    SelectedEntityId, _viewportTool, DebugDrawOptions, _runtimeWorld?.Navigation, _assets) with
                {
                    Diagnostics = GpuFrame!.Diagnostics,
                };
            }
            else
            {
                frame = WorldViewportRenderer.BuildFrame(_world, viewport,
                    SelectedEntityId, _assets, _viewportTool, DebugDrawOptions, _runtimeWorld?.Navigation);
                TriangleCount = frame.TriangleCount;
            }
            _nativeApi.SubmitViewportFrame(frame);
            var SceneMilliseconds = Stopwatch.GetElapsedTime(SceneStart)
                .TotalMilliseconds;
            RenderTelemetryService.Record(DeltaSeconds, SceneMilliseconds,
                GpuSceneBridge.Available, GpuSubmitted);
            if (_frameCount == 1)
            {
                SharpLog.Info("Viewport", $"First frame bounds={viewport}", new Dictionary<string, string>
                {
                    ["triangles"] = TriangleCount.ToString(),
                    ["lines"] = frame.LineCount.ToString(),
                    ["camera"] = frame.CameraId ?? string.Empty,
                });
                foreach (var diagnostic in frame.Diagnostics) Log(diagnostic);
            }
            _statsFrames++;
            _statsElapsed += Math.Max(0, DeltaSeconds);
            if (_statsElapsed >= 0.25f || _frameCount == 1)
            {
                var AverageFps = _statsElapsed > 0.0001f
                    ? _statsFrames / _statsElapsed
                    : (DeltaSeconds > 0.0f ? 1.0f / DeltaSeconds : 0.0f);
                SetText("fps", AverageFps > 0.0f ? $"{AverageFps:0} FPS" : "— FPS");
                SetText("viewportStats",
                    $"{frame.EntityCount} entities · {TriangleCount} triangles · " +
                    $"{_world.Entities.Count(entity => entity.Kind == WorldEntityKind.Light)} scene lights · {PlayState}");
                var NextSourceSummary = $"{PlayState} · {_seconds:0.0}s";
                _inspectorSourceSummary = NextSourceSummary;
                SetText("assetSource", NextSourceSummary);
                if (PlayState == EditorPlayState.Playing)
                {
                    RefreshInspector();
                }
                else
                {
                    BuiltInRetainedTools.SyncInspectorIfVisible();
                }
                _statsElapsed = 0;
                _statsFrames = 0;
            }
        }
        MainShell?.Update(0.0f);
        _mcpSession?.Pump();
    }

    internal string DescribeRenderJson()
    {
        return RenderTelemetryService.Describe(_assets).ToJsonString();
    }

    internal bool TryGetUiElementRect(string Id, out UiRect Bounds)
    {
        if (MainShell is not null && MainShell.TryGetElementRect("main", Id, out Bounds))
        {
            return true;
        }
        return _nativeApi.TryGetUiElementRect(Id, out Bounds);
    }

    internal void SubmitTimelinePreviewFrame(WorldViewportFrame Frame)
    {
        _nativeApi.SubmitTimelinePreviewFrame(Frame);
    }

    public void PointerDown(nint windowHandle, int x, int y, uint button)
    {
        if (PlayState != EditorPlayState.Stopped || button != 1 || _world is null || _assets is null)
        {
            return;
        }
        if (_gizmoDragging) return;
        if (x < _lastViewport.X || y < _lastViewport.Y ||
            x > _lastViewport.Right || y > _lastViewport.Bottom) return;
        if (WorldViewportRenderer.TryPick(_world, _lastViewport, x, y, out var entity, _assets))
            SelectEntity(entity!.Id);
    }

    /// <summary>Scene viewport navigation: RMB orbit, MMB pan, wheel zoom.</summary>
    public void ViewportInput(nint windowHandle, int x, int y, uint inputEvent,
        uint buttons, int wheelDelta)
    {
        if (PlayState != EditorPlayState.Stopped || _world is null || _assets is null ||
            (_lastViewport.Width > 0 &&
             (x < _lastViewport.X || y < _lastViewport.Y ||
               x > _lastViewport.Right || y > _lastViewport.Bottom)))
        {
            return;
        }
        const uint RightButton = 0x0002;
        const uint MiddleButton = 0x0010;
        const uint LeftButton = 0x0001;
        if (inputEvent == 1)
        {
            _cameraTransactionGroup = Guid.NewGuid().ToString("N");
            EnsureNavigationState();
            _lastPointerX = x;
            _lastPointerY = y;
            if ((buttons & LeftButton) != 0 && TryBeginGizmoDrag(x, y)) return;
            if ((buttons & RightButton) != 0)
            {
                _rightPointerPending = true;
                _rightPointerDragging = false;
                _rightPointerX = x;
                _rightPointerY = y;
                _orbiting = false;
            }
            _panning = (buttons & MiddleButton) != 0;
            if (_panning) SetStatus("Camera pan — release MMB to finish");
            return;
        }
        if (inputEvent == 2)
        {
            _cameraTransactionGroup = null;
            if ((buttons & LeftButton) != 0 && _gizmoDragging)
            {
                EndGizmoDrag();
                return;
            }
            if ((buttons & RightButton) != 0)
            {
                if (_rightPointerPending && !_rightPointerDragging)
                {
                    if (WorldViewportRenderer.TryPick(_world, _lastViewport, x, y,
                            out var entity, _assets))
                    {
                        SelectEntity(entity!.Id);
                        ShowContextMenu(EditorContextMenuKind.Object, x, y);
                    }
                    else
                    {
                        InvokeUiAction("editor.select-scene");
                        ShowContextMenu(EditorContextMenuKind.Scene, x, y);
                    }
                }
                _rightPointerPending = false;
                _rightPointerDragging = false;
                _orbiting = false;
            }
            if ((buttons & MiddleButton) != 0) _panning = false;
            return;
        }
        if (_gizmoDragging)
        {
            if (inputEvent == 0) UpdateGizmoDrag(x, y, buttons);
            return;
        }
        if (inputEvent == 3 && wheelDelta != 0)
        {
            _cameraTransactionGroup = null;
            EnsureNavigationState();
            _orbitDistance = Math.Clamp(_orbitDistance *
                MathF.Exp(-wheelDelta / 120f * 0.16f), 0.75f, 250f);
            ApplyNavigationCamera();
            SetStatus($"Camera zoom · distance {_orbitDistance:0.0}");
            return;
        }
        if (inputEvent == 0 && _rightPointerPending && !_rightPointerDragging &&
            (buttons & RightButton) != 0)
        {
            var dragX = x - _rightPointerX;
            var dragY = y - _rightPointerY;
            if (dragX * dragX + dragY * dragY > 16)
            {
                _rightPointerDragging = true;
                _orbiting = true;
                _lastPointerX = x;
                _lastPointerY = y;
                SetStatus("Camera orbit — release RMB to finish");
            }
            return;
        }
        if (inputEvent != 0 || (!_orbiting && !_panning)) return;
        var dx = x - _lastPointerX;
        var dy = y - _lastPointerY;
        _lastPointerX = x;
        _lastPointerY = y;
        if (_orbiting)
        {
            // Dragging follows the camera movement direction. The previous
            // signs felt reversed for both the numeric yaw and the viewport.
            _orbitYaw += dx * 0.35f;
            var ySign = Settings.InvertYAxis ? -1f : 1f;
            _orbitPitch = Math.Clamp(_orbitPitch + dy * 0.35f * ySign, -89f, 89f);
            ApplyNavigationCamera();
        }
        else if (_panning)
        {
            var camera = _world.ActiveCamera;
            if (camera is null) return;
            var forward = EntityWorldDirection(camera, -Vector3.UnitZ);
            var right = Vector3.Normalize(Vector3.Cross(forward, Vector3.UnitY));
            if (!float.IsFinite(right.X) || right.LengthSquared() < 1e-6f) right = Vector3.UnitX;
            var up = Vector3.Normalize(Vector3.Cross(right, forward));
            var delta = (-right * dx + up * dy) * (_orbitDistance * 0.0025f);
            _orbitTarget += delta;
            CommitCameraNavigation(camera, LocalPositionForWorld(camera,
                EntityWorldPosition(camera) + delta), camera.Rotation);
            SetText("position", Format(camera.Position));
        }
    }

    /// <summary>Receives Win32 virtual-key state while the viewport owns focus.</summary>
    public void ViewportKey(uint key, bool pressed, bool viewportFocused)
    {
        if (PlayState != EditorPlayState.Stopped && key != 0)
        {
            return;
        }
        if (key == 0)
        {
            _cameraTransactionGroup = null;
            _pressedKeys.Clear();
            _viewportKeyFocus = false;
            return;
        }
        if (pressed)
        {
            if (_pressedKeys.Count == 0) _cameraTransactionGroup = Guid.NewGuid().ToString("N");
            _viewportKeyFocus = viewportFocused;
            if (viewportFocused) _pressedKeys.Add(key);
            else _pressedKeys.Clear();
        }
        else
        {
            _pressedKeys.Remove(key);
            if (_pressedKeys.Count == 0) _cameraTransactionGroup = null;
        }
    }

    public void InvokeUiAction(string action)
    {
        var actionHostId = "main";
        const string hostPrefix = "editor.host-action:";
        if (action.StartsWith(hostPrefix, StringComparison.Ordinal))
        {
            var separator = action.IndexOf(':', hostPrefix.Length);
            if (separator < 0) return;
            actionHostId = action[hostPrefix.Length..separator];
            action = action[(separator + 1)..];
        }
        if (PopupMenus.TryHandleAction(actionHostId, action))
        {
            MarkExtensionUiDirty();
            return;
        }
        if (ContextMenuRouting.TryHandleAction(actionHostId, action))
        {
            MarkExtensionUiDirty();
            return;
        }
        if (HandleSourceAction(actionHostId, action)) return;
        if (HandleContentCreationAction(actionHostId, action))
        {
            return;
        }
        if (action == "editor.add-content-pack")
        {
            OpenContentPacksDialog();
            return;
        }
        if (HandleContentPacksAction(actionHostId, action))
        {
            return;
        }
        if (HandleQuickOpenAssetAction(actionHostId, action))
        {
            return;
        }
        if (AssetOpeners.TryHandleHostAction(actionHostId, action)) return;
        if (HandleSettingsValueAction(actionHostId, action))
        {
            return;
        }
        if (action == "ui.value-invalid")
        {
            SetStatus("Enter a finite number with the required numeric type");
            return;
        }
        if (actionHostId != "main" && action.StartsWith("ui.value-", StringComparison.Ordinal))
        {
            // Asset hosts handled their own editor state above. Other dialogs and
            // late events from closed hosts must not lock the main Inspector.
            return;
        }
        if (action == "ui.value-focus")
        {
            ValueEditing = true;
            _inspectorEditing = true;
            return;
        }
        if (action == "ui.value-end")
        {
            ValueEditing = false;
            ValueRefreshPending = true;
            _inspectorEditing = false;
            return;
        }
        if (action == "ui.value-end-pointer")
        {
            ValueEditing = false;
            ValuePointerCommit = true;
            ValueRefreshPending = true;
            _inspectorEditing = true;
            return;
        }
        if (action == "ui.value-release")
        {
            ValuePointerCommit = false;
            _inspectorEditing = ValueEditing || _inspectorGesture is not null;
            return;
        }
        // Pane-owned commands dispatch by their published action before the global registry
        // is consulted, so a content browser never needs a global command entry.
        if (_contentManagers is not null && action.StartsWith("editor.content-command:",
                StringComparison.Ordinal))
        {
            if (_contentManagers.TryHandleCommand(action, Pane => new EditorCommandContext(this, Pane)))
            {
                return;
            }
        }
        if (HandleMcpAction(actionHostId, action))
        {
            return;
        }
        if (HandleDevelopmentSettingsAction(actionHostId, action)) return;
        if (HandleProjectPluginsAction(actionHostId, action))
        {
            return;
        }
        if (actionHostId == "prefab-editor" && (action == "window.closed" || action == "window.close-requested"))
        {
            ActivateMainWorld();
            ClosePrefabEditorWindow();
            return;
        }
        if (action == "window.close-requested")
        {
            if (actionHostId == "main")
            {
                HandleMainWindowClose();
            }
            else
            {
                ApplyLayout(new EditorLayoutCommand(EditorLayoutCommandKind.CloseFloatingHost,
                    TargetHostId: actionHostId));
            }
            return;
        }
        MarkExtensionUiDirty();
        if (HandleDebugDrawAction(action))
        {
            return;
        }
        if (_commands.TryExecute(action, _commandContext)) return;
        foreach (var Handler in _extensions.Keys.OfType<IEditorExtensionActionHandler>().ToArray())
        {
            try
            {
                if (Handler.TryHandleAction(action)) return;
            }
            catch (Exception Exception)
            {
                SharpLog.Error("EditorExtension", $"Editor extension action '{action}' failed", Exception);
            }
        }
        if (HandleUiEditorAction(action)) return;
        if (HandleComponentAction(action) || HandlePrefabAction(action)) return;
        if (TryHandleInspectorExtensionAction(action))
        {
            return;
        }
        if (_world is null || _assets is null) return;
        if (action.StartsWith("editor.context:", StringComparison.Ordinal))
        {
            HandleContextRequest(actionHostId, action);
            return;
        }
        if (action.StartsWith("editor.select-entity:", StringComparison.Ordinal))
        { SelectEntity(action["editor.select-entity:".Length..]); return; }
        if (action.StartsWith("editor.select-asset:", StringComparison.Ordinal))
        { SelectAsset(action["editor.select-asset:".Length..]); return; }
        if (action.StartsWith("editor.open-asset:", StringComparison.Ordinal))
        {
            OpenAsset(action["editor.open-asset:".Length..]);
            return;
        }
        if (action.StartsWith("editor.search-hierarchy:", StringComparison.Ordinal))
        {
            _hierarchySearch = action["editor.search-hierarchy:".Length..].Trim();
            RefreshHierarchy();
            SetStatus(_hierarchySearch.Length == 0
                ? "Hierarchy filter cleared"
                : $"Hierarchy filtered by '{_hierarchySearch}' - drag disabled");
            return;
        }
        if (action.StartsWith("editor.hierarchy-toggle:", StringComparison.Ordinal))
        {
            var id = action["editor.hierarchy-toggle:".Length..];
            if (!_collapsedHierarchy.Add(id)) _collapsedHierarchy.Remove(id);
            RefreshHierarchy();
            return;
        }
        if (action.StartsWith("editor.hierarchy-drop:", StringComparison.Ordinal))
        {
            HandleHierarchyDrop(action["editor.hierarchy-drop:".Length..]);
            return;
        }
        if (action.StartsWith("editor.dock-", StringComparison.Ordinal))
        {
            HandleDockAction(actionHostId, action);
            return;
        }
        if (action == "window.closed" && actionHostId != "main")
        {
            ApplyLayout(new EditorLayoutCommand(EditorLayoutCommandKind.CloseFloatingHost,
                TargetHostId: actionHostId));
            return;
        }
        if (action is "editor.undo" or "editor.redo")
        {
            if (PlayState != EditorPlayState.Stopped || _authoring is null)
            {
                SetStatus("Authoring Undo/Redo is disabled while Playing or Paused");
                return;
            }
            if (action == "editor.undo")
            {
                UndoWorldFromExtension();
            }
            else
            {
                RedoWorldFromExtension();
            }
            return;
        }
        if (TryContentAction(action, "activate", out var contentPaneId, out _))
        {
            ActivateContentManager(contentPaneId);
            CommitContentManagerState($"{ContentManagerLabel(contentPaneId)} active");
            return;
        }
        if (TryContentAction(action, "search", out contentPaneId, out var contentValue) ||
            action.StartsWith("editor.search-assets:", StringComparison.Ordinal) &&
            UseLegacyContentAction(action["editor.search-assets:".Length..],
                out contentPaneId, out contentValue))
        {
            var manager = ActivateContentManager(contentPaneId);
            manager?.SetSearch(contentValue);
            CommitContentManagerState(
                $"{ContentManagerLabel(contentPaneId)} · {manager?.VisibleEntries.Count ?? 0} items");
            return;
        }
        if (TryContentAction(action, "source", out contentPaneId, out contentValue) ||
            action.StartsWith("editor.content.source:", StringComparison.Ordinal) &&
            UseLegacyContentAction(action["editor.content.source:".Length..],
                out contentPaneId, out contentValue))
        {
            var manager = ActivateContentManager(contentPaneId);
            manager?.SetSource(contentValue.Equals("engine", StringComparison.OrdinalIgnoreCase)
                ? ContentSourceFilter.Engine
                : contentValue.Equals("project", StringComparison.OrdinalIgnoreCase)
                    ? ContentSourceFilter.Project : ContentSourceFilter.All);
            ApplyActiveContentSelection();
            CommitContentManagerState(
                $"{ContentManagerLabel(contentPaneId)} · source {manager?.SourceFilter}");
            return;
        }
        if (TryContentAction(action, "type", out contentPaneId, out contentValue) ||
            action.StartsWith("editor.content.type:", StringComparison.Ordinal) &&
            UseLegacyContentAction(action["editor.content.type:".Length..],
                out contentPaneId, out contentValue))
        {
            var manager = ActivateContentManager(contentPaneId);
            manager?.SetType(contentValue);
            CommitContentManagerState(
                $"{ContentManagerLabel(contentPaneId)} · type {manager?.TypeFilter ?? "All"}");
            return;
        }
        if (TryContentAction(action, "view", out contentPaneId, out contentValue))
        {
            var manager = ActivateContentManager(contentPaneId);
            manager?.SetViewMode(contentValue.Equals("list", StringComparison.OrdinalIgnoreCase)
                ? ContentViewMode.List : ContentViewMode.Tile);
            CommitContentManagerState(
                $"{ContentManagerLabel(contentPaneId)} · {manager?.ViewMode} view");
            return;
        }
        if (TryContentAction(action, "select", out contentPaneId, out contentValue))
        {
            ActivateContentManager(contentPaneId);
            SelectAsset(contentValue);
            return;
        }
        if (TryContentAction(action, "select-folder", out contentPaneId, out contentValue))
        {
            var Separator = contentValue.IndexOf('|');
            if (Separator <= 0) return;
            var Source = contentValue[..Separator].Equals("engine",
                StringComparison.OrdinalIgnoreCase) ? AssetSource.Engine : AssetSource.Project;
            _contentManagers?.SelectFolder(contentPaneId, Source, contentValue[(Separator + 1)..]);
            return;
        }
        if (TryContentAction(action, "open-asset", out contentPaneId, out contentValue))
        {
            ActivateContentManager(contentPaneId);
            SelectAsset(contentValue);
            OpenAsset(contentValue);
            return;
        }
        if (TryContentAction(action, "select-file", out contentPaneId, out contentValue))
        {
            OpenContentEntry(contentPaneId, contentValue, false);
            return;
        }
        if (TryContentAction(action, "open", out contentPaneId, out contentValue))
        {
            OpenContentEntry(contentPaneId, contentValue);
            return;
        }
        if (action.StartsWith("editor.content.open:", StringComparison.Ordinal))
        {
            OpenContentEntry(_contentManagers?.ActivePaneId ?? EditorPaneIds.Content,
                action["editor.content.open:".Length..]);
            return;
        }
        if (TryContentAction(action, "up", out contentPaneId, out _) ||
            action == "editor.content.up" && UseLegacyContentAction(string.Empty,
                out contentPaneId, out _))
        {
            var manager = ActivateContentManager(contentPaneId);
            if (manager?.GoUp() == true)
            {
                ApplyActiveContentSelection();
                CommitContentManagerState(
                    $"{ContentManagerLabel(contentPaneId)} · {manager.CurrentFolderDisplay}");
            }
            return;
        }
        if (TryContentAction(action, "clear", out contentPaneId, out _) ||
            action == "editor.content.clear" && UseLegacyContentAction(string.Empty,
                out contentPaneId, out _))
        {
            var manager = ActivateContentManager(contentPaneId);
            ResetContentManager(manager);
            ApplyActiveContentSelection();
            CommitContentManagerState($"{ContentManagerLabel(contentPaneId)} · filters cleared",
                rebuildDock: true);
            return;
        }
        if (action.StartsWith("editor.create-project:", StringComparison.Ordinal))
        { CreateProject(action["editor.create-project:".Length..]); return; }
        if (action.StartsWith("editor.open-project:", StringComparison.Ordinal))
        { OpenProject(action["editor.open-project:".Length..]); return; }
        switch (action)
        {
            case "editor.play":
                if (!ProjectCodeAvailable) { SetStatus("Project code unavailable; fix code and rebuild before Play"); break; }
                if (PlayState == EditorPlayState.Stopped)
                {
                    BeginComponentPlay();
                }
                else if (PlayState == EditorPlayState.Paused)
                {
                    AudioRuntimeService.SetPaused(false);
                }
                PlayState = EditorPlayState.Playing;
                if (actionHostId == "main" && !_uiRuntime.HasModalScreen)
                {
                    RequestPlayInputCapture();
                }
                SetStatus("Playing — independent Runtime World");
                break;
            case "editor.pause":
                ReleasePlayInputCapture();
                if (PlayState == EditorPlayState.Playing)
                {
                    PlayState = EditorPlayState.Paused;
                    AudioRuntimeService.SetPaused(true);
                    AudioRuntimeService.ClearNativeBuffer();
                    SetStatus("Simulation paused");
                }
                break;
            case "editor.stop":
                ReleasePlayInputCapture();
                if (PlayState != EditorPlayState.Stopped)
                {
                    EndComponentPlay();
                    PlayState = EditorPlayState.Stopped;
                    _seconds = 0;
                    _gizmoDragging = false;
                    _orbiting = false;
                    _panning = false;
                    _rightPointerPending = false;
                    _rightPointerDragging = false;
                    _navigationInitialized = false;
                    _pressedKeys.Clear();
                    _viewportKeyFocus = false;
                    RefreshInspector();
                    SetStatus("Stopped — Authoring World restored");
                }
                break;
            case "editor.save":
                SaveWorld();
                break;
            case "editor.save-scene-json":
                SaveSceneDescription();
                break;
            case "editor.select-scene":
                _selection = EditorSelection.Scene;
                MarkExtensionUiDirty();
                RefreshHierarchy();
                RefreshAssets();
                RefreshInspector();
                RefreshViewportModeUi();
                SetStatus($"Selected {_world.Name}");
                break;
            case "editor.assets-menu":
                var routed = EnsureContentManagerForExternalBrowse();
                ResetContentManager(routed);
                ApplyActiveContentSelection();
                CommitContentManagerState(
                    $"{ContentManagerLabel(_contentManagers!.ActivePaneId)} · {routed?.VisibleEntries.Count ?? 0} items",
                    rebuildDock: true);
                break;
            case "editor.select-camera": SelectEntity(_world.ActiveCameraId); break;
            case "editor.select-light":
                var light = _world.Entities.FirstOrDefault(e => e.Kind == WorldEntityKind.Light);
                if (light is not null) SelectEntity(light.Id);
                break;
            case "editor.tool-move":
            case "editor.tool-rotate":
            case "editor.tool-scale":
                _viewportTool = action.EndsWith("move", StringComparison.Ordinal) ? "move" :
                    action.EndsWith("rotate", StringComparison.Ordinal) ? "rotate" : "scale";
                RefreshViewportModeUi();
                SetStatus($"3D transform tool · {_viewportTool} · select an axis handle and drag");
                break;
            case "editor.new-project":
                SetStatus("Create a project with SharpEngineProject -Command New; project files are generated automatically");
                break;
            case "editor.open-project":
                SetStatus("Open .sharpproject files through SharpEngine Project Selector");
                break;
            default:
                SetStatus($"Action: {action}");
                break;
        }
    }

    /// <summary>Starts a project extension and owns it until the returned handle
    /// is disposed or the editor shuts down. All calls must use the editor thread.</summary>
    public IDisposable RegisterExtension(IEditorExtension extension)
    {
        ArgumentNullException.ThrowIfNull(extension);
        if (_extensions.ContainsKey(extension))
            throw new InvalidOperationException("This editor extension is already registered");
        var registration = new EditorRegistration(() =>
        {
            _extensions.Remove(extension);
            try { extension.Shutdown(); }
            catch (Exception exception)
            { SharpLog.Error("EditorExtension", "Shutdown failed", exception); }
            MarkExtensionUiDirty();
        });
        _extensions.Add(extension, registration);
        try { extension.Startup(_context); }
        catch
        {
            registration.Dispose();
            throw;
        }
        return registration;
    }

    public void Shutdown()
    {
        TrySaveProjectAutoCover();
        ShutdownContentCreation();
        ShutdownContentPacks();
        ShutdownQuickOpenAsset();
        PopupMenus.Clear();
        StopRuntimeInstance();
        ShutdownMcp();
        foreach (var registration in _extensions.Values.Reverse().ToArray())
            registration.Dispose();
        ClearDynamicExtensionSurfaces();
        PropertyInspector.Clear();
        ShutdownDevelopmentSettings();
        ShutdownSourceWizard();
        ShutdownProjectPlugins();
        ShutdownPrefabEditorWindow();
        SubsystemLifetime.Dispose();
        AudioRuntimeService.Dispose();
        _contentManagers?.Dispose();
        _contextMenus.Clear();
        _toolbar.Clear();
        _menus.Clear();
        CustomBarRegistry.Clear();
        PieUiScreenHost.Dispose();
        BuiltInRetainedTools.Dispose();
        MainShell?.Dispose();
        MainShell = null;
        NativeCanvases.Clear();
        AssetOpeners.Clear();
        _commands.Clear();
        RefreshExtensionUi();
        SharpLog.Info("Editor", $"Shutdown after {_frameCount} managed frames",
            new Dictionary<string, string> { ["frames"] = _frameCount.ToString() });
        _logSubscription.Dispose();
        SharpLog.Flush();
    }

    internal bool FocusSelectedEntity()
    {
        if (PlayState != EditorPlayState.Stopped || _world is null || SelectedEntityId is null)
        {
            return false;
        }
        var Entity = _world.Entities.FirstOrDefault(Item =>
            string.Equals(Item.Id, SelectedEntityId, StringComparison.OrdinalIgnoreCase));
        if (Entity is null)
        {
            return false;
        }
        EnsureNavigationState();
        _orbitTarget = EntityWorldPosition(Entity);
        _orbitDistance = Math.Clamp(_orbitDistance, 2.5f, 10.0f);
        ApplyNavigationCamera();
        SetStatus($"Focused {Entity.Name}");
        return true;
    }

    private void SelectEntity(string id)
    {
        var entity = _world!.Entities.FirstOrDefault(e => e.Id == id);
        if (entity is null) return;
        _selection = new EditorSelection(EditorSelectionKind.Entity, entity.Id);
        MarkExtensionUiDirty();
        RefreshHierarchy();
        RefreshAssets();
        RefreshInspector();
        RefreshViewportModeUi();
        SetStatus($"Selected {entity.Name}");
    }

    private void SelectAsset(string id)
    {
        var asset = _assets!.Find(id);
        if (asset is null) return;
        _contentManagers?.Active.Select(asset.Id);
        _selection = new EditorSelection(EditorSelectionKind.Asset, asset.Id,
            asset.RelativePath, asset.Source);
        MarkExtensionUiDirty();
        RefreshHierarchy();
        RefreshInspector();
        RefreshViewportModeUi();
        CommitContentManagerState($"Selected {asset.Id}");
    }

    private void OpenContentEntry(string ManagerId, string Payload, bool OpenEditor = true)
    {
        var Separator = Payload.IndexOf('|');
        var Manager = ActivateContentManager(ManagerId);
        if (Separator <= 0 || Manager is null)
        {
            return;
        }
        var Source = Payload[..Separator].Equals("engine", StringComparison.OrdinalIgnoreCase)
            ? AssetSource.Engine : AssetSource.Project;
        var RelativePath = Payload[(Separator + 1)..];
        var Root = Source == AssetSource.Engine ? _engineRoot : _projectRoot;
        if (Root is null)
        {
            return;
        }
        var BrowserRoot = RelativePath.StartsWith("Plugins/",
            StringComparison.OrdinalIgnoreCase) ? Root : Path.Combine(Root, "Content");
        var FullPath = Path.Combine(BrowserRoot,
            RelativePath.Replace('/', Path.DirectorySeparatorChar));
        if (Directory.Exists(FullPath))
        {
            if (Manager.OpenFolder(RelativePath))
            {
                _selection = new EditorSelection(EditorSelectionKind.Folder, Path: RelativePath,
                    Source: Source);
                MarkExtensionUiDirty();
                RefreshHierarchy();
                RefreshInspector();
                RefreshViewportModeUi();
                CommitContentManagerState(
                    $"{ContentManagerLabel(ManagerId)} · {Manager.CurrentFolderDisplay}");
            }
            return;
        }

        if (!Manager.SelectFile(Source, RelativePath))
        {
            return;
        }
        var Asset = Manager.SelectedAsset;
        if (Asset is not null)
        {
            SelectAsset(Asset.Id);
            if (OpenEditor)
            {
                OpenAsset(Asset.Id);
            }
            return;
        }

        _selection = new EditorSelection(EditorSelectionKind.Asset, Path: RelativePath,
            Source: Source);
        MarkExtensionUiDirty();
        RefreshHierarchy();
        RefreshInspector();
        RefreshViewportModeUi();
        CommitContentManagerState($"Selected Content/{RelativePath}");
        if (OpenEditor)
        {
            AssetOpeners.OpenSourceFile(Manager);
        }
    }

    private bool TryBeginGizmoDrag(int x, int y)
    {
        var selectedEntityId = SelectedEntityId;
        if (PlayState != EditorPlayState.Stopped || _world is null || _authoring is null ||
            string.IsNullOrWhiteSpace(selectedEntityId) ||
            !WorldViewportRenderer.TryPickTransformGizmo(_world, _lastViewport,
                selectedEntityId, x, y, out var hit, _viewportTool)) return false;
        var entity = _world.Entities.FirstOrDefault(candidate =>
            string.Equals(candidate.Id, selectedEntityId, StringComparison.OrdinalIgnoreCase));
        var camera = _world.ActiveCamera;
        if (entity is null || camera is null) return false;
        var matrix = _world.WorldMatrix(entity);
        _gizmoDragging = true;
        _gizmoTransactionGroupId = Guid.NewGuid().ToString("N");
        _gizmoAxis = hit.Axis;
        _gizmoStartPointer = new Vector2(x, y);
        _gizmoScreenDirection = hit.ScreenDirection;
        _gizmoWorldDirection = hit.WorldDirection;
        _gizmoStartWorldPosition = new Vector3(matrix.M41, matrix.M42, matrix.M43);
        _gizmoStartRotation = entity.Rotation;
        _gizmoStartScale = entity.Scale;
        var cameraForward = EntityWorldDirection(camera, -Vector3.UnitZ);
        var depth = MathF.Max(camera.NearPlane,
            Vector3.Dot(_gizmoStartWorldPosition - EntityWorldPosition(camera), cameraForward));
        _gizmoUnitsPerPixel = depth * 2 *
            MathF.Tan(camera.FieldOfView * MathF.PI / 360) /
            MathF.Max(_lastViewport.Height, 1);
        _orbiting = false;
        _panning = false;
        SetStatus($"Gizmo {_viewportTool} {_gizmoAxis} — drag to edit {entity.Name}");
        return true;
    }

    private void UpdateGizmoDrag(int x, int y, uint buttons)
    {
        var selectedEntityId = SelectedEntityId;
        if (!_gizmoDragging || _world is null || selectedEntityId is null) return;
        var entity = _world.Entities.FirstOrDefault(candidate =>
            string.Equals(candidate.Id, selectedEntityId, StringComparison.OrdinalIgnoreCase));
        if (entity is null) return;
        var pointerDelta = new Vector2(x, y) - _gizmoStartPointer;
        var projectedDelta = Vector2.Dot(pointerDelta, _gizmoScreenDirection);
        if (TransformSnapEnabled || (buttons & 0x0004) != 0)
            projectedDelta = MathF.Round(projectedDelta / 10) * 10;
        var transform = new WorldLocalTransform(entity.Position, entity.Rotation, entity.Scale);
        switch (_viewportTool)
        {
            case "move":
                transform = transform with
                {
                    Position = LocalPositionForWorld(entity,
                    _gizmoStartWorldPosition + _gizmoWorldDirection * projectedDelta *
                    _gizmoUnitsPerPixel)
                };
                break;
            case "rotate":
                var degrees = WorldViewportRenderer.GetRotationDragDegrees(
                    _gizmoScreenDirection, pointerDelta);
                if (TransformSnapEnabled || (buttons & 0x0004) != 0)
                    degrees = MathF.Round(degrees / 15) * 15;
                transform = transform with
                {
                    Rotation = AddRotation(_gizmoStartRotation, _gizmoAxis, degrees),
                };
                break;
            case "scale":
                var factor = Math.Clamp(MathF.Exp(projectedDelta * 0.01f), 0.05f, 20f);
                transform = transform with
                {
                    Scale = AddScale(_gizmoStartScale, _gizmoAxis, factor),
                };
                break;
        }
        var result = _authoring!.SetTransform(new WorldTransformRequest(entity.Id, transform,
            _authoring.DocumentRevision, _gizmoTransactionGroupId));
        if (!result.Success)
        {
            SetStatus($"Gizmo rejected: {result.Message}");
            EndGizmoDrag();
            return;
        }
        RefreshWorldTitle();
        RefreshInspector();
        SetText("statusText", $"Gizmo {_viewportTool} {_gizmoAxis} · {entity.Name}");
        SetText("status", $"Gizmo {_viewportTool} {_gizmoAxis}");
    }

    private void EndGizmoDrag()
    {
        if (!_gizmoDragging) return;
        _gizmoDragging = false;
        _gizmoTransactionGroupId = null;
        var entity = _world?.Entities.FirstOrDefault(candidate =>
            string.Equals(candidate.Id, SelectedEntityId, StringComparison.OrdinalIgnoreCase));
        SetStatus(entity is null ? "Gizmo edit finished" :
            $"Gizmo {_viewportTool} applied to {entity.Name}");
    }

    private WorldVector3 LocalPositionForWorld(WorldEntity entity, Vector3 worldPosition)
    {
        if (_world is null || entity.ParentId.Length == 0)
            return ToWorldVector(worldPosition);
        var parent = _world.Entities.FirstOrDefault(candidate =>
            string.Equals(candidate.Id, entity.ParentId, StringComparison.OrdinalIgnoreCase));
        if (parent is null || !Matrix4x4.Invert(_world.WorldMatrix(parent), out var inverse))
            return ToWorldVector(worldPosition);
        return ToWorldVector(Vector3.Transform(worldPosition, inverse));
    }

    private static WorldVector3 AddRotation(WorldVector3 value,
        TransformGizmoAxis axis, float degrees) => axis switch
        {
            TransformGizmoAxis.X => new WorldVector3(value.X + degrees, value.Y, value.Z),
            TransformGizmoAxis.Y => new WorldVector3(value.X, value.Y + degrees, value.Z),
            _ => new WorldVector3(value.X, value.Y, value.Z + degrees),
        };

    private static WorldVector3 AddScale(WorldVector3 value,
        TransformGizmoAxis axis, float factor) => axis switch
        {
            TransformGizmoAxis.X => new WorldVector3(value.X * factor, value.Y, value.Z),
            TransformGizmoAxis.Y => new WorldVector3(value.X, value.Y * factor, value.Z),
            _ => new WorldVector3(value.X, value.Y, value.Z * factor),
        };

    internal void SetStatusFromExtension(string text)
    {
        SetStatus(string.IsNullOrWhiteSpace(text) ? "" : text.Trim());
    }

    internal void MarkDirtyFromExtension()
    {
        if (PlayState == EditorPlayState.Stopped)
        {
            _dirty = true;
            RefreshWorldTitle();
        }
        MarkExtensionUiDirty();
    }

    internal void RefreshUiFromExtension()
    {
        if (_world is not null && _assets is not null)
        {
            RefreshLists();
            RefreshInspector();
            RefreshSettingsUi();
            RefreshViewportModeUi();
        }

        RefreshExtensionUi();
        foreach (var Extension in _extensions.Keys.OfType<IEditorExtensionUiRefresh>().ToArray())
        {
            Extension.RefreshUi();
        }
    }

    internal void SetTextFromExtension(string id, string value)
    {
        SetText(id, value);
    }

    internal void SetMarkupFromExtension(string id, string markup)
    {
        _nativeApi.SetUiMarkup(id, markup);
    }

    internal void SetPropertyFromExtension(string id, string name, string value)
    {
        _nativeApi.SetUiProperty(id, name, value);
    }

    private void MarkExtensionUiDirty()
    {
        _extensionUiDirty = true;
    }

    private void NotifyPropertyInspectorChanged()
    {
        MarkExtensionUiDirty();
        if (_world is not null && Components is not null)
        {
            RefreshComponentInspector(force: true);
        }
        SettingsInspectorRevision++;
        RefreshSettingsUi();
    }

    private static bool TryContentAction(string action, string operation,
        out string paneId, out string value)
    {
        var prefix = $"editor.content.{operation}:";
        paneId = string.Empty;
        value = string.Empty;
        if (!action.StartsWith(prefix, StringComparison.Ordinal)) return false;
        var payload = action[prefix.Length..];
        var separator = payload.IndexOf(':');
        paneId = separator < 0 ? payload : payload[..separator];
        value = separator < 0 ? string.Empty : payload[(separator + 1)..];
        return EditorPaneIds.IsContentManager(paneId);
    }

    private bool UseLegacyContentAction(string value, out string paneId, out string routedValue)
    {
        paneId = _contentManagers?.ActivePaneId ?? EditorPaneIds.Content;
        routedValue = value;
        return true;
    }

    private ContentManager? ActivateContentManager(string paneId)
    {
        if (_contentManagers?.Activate(paneId) != true) return null;
        ApplyActiveContentSelection();
        return _contentManagers.Active;
    }

    private ContentManager? EnsureContentManagerForExternalBrowse()
    {
        if (_contentManagers is null) return null;
        if (!EditorPaneIds.ContentManagers.Any(IsPaneVisible))
        {
            ApplyLayout(new EditorLayoutCommand(EditorLayoutCommandKind.ReopenAsFloating,
                EditorPaneIds.Content));
            _contentManagers.Activate(EditorPaneIds.Content);
        }
        else if (!IsPaneVisible(_contentManagers.ActivePaneId))
        {
            var fallback = _contentManagers.MostRecentlyUsed.First(IsPaneVisible);
            _contentManagers.Activate(fallback);
        }
        var group = FindPaneGroup(_contentManagers.ActivePaneId);
        if (group.GroupId is not null)
            ApplyLayout(new EditorLayoutCommand(EditorLayoutCommandKind.ActivateTab,
                _contentManagers.ActivePaneId, TargetGroupId: group.GroupId,
                TargetHostId: group.HostId));
        ApplyActiveContentSelection();
        return _contentManagers.Active;
    }

    private void ResetContentManager(ContentManager? manager)
    {
        if (manager is null) return;
        manager.SetSearch(string.Empty);
        manager.SetSource(_projectRoot is null
            ? ContentSourceFilter.Engine : ContentSourceFilter.Project);
        manager.SetType(null);
        manager.ResetFolder();
        manager.ClearSelection();
    }

    private void ApplyActiveContentSelection()
    {
        if (_contentManagers is null) return;
        var manager = _contentManagers.Active;
        _selection = ContentManagerContextMenus.SelectionOf(manager);
        MarkExtensionUiDirty();
        RefreshHierarchy();
        RefreshInspector();
        RefreshViewportModeUi();
    }

    private void CommitContentManagerState(string status, bool rebuildDock = false)
    {
        if (_contentManagers is null) return;
        _layout?.UpdateContentManagers(_contentManagers.Capture(),
            _contentManagers.ActivePaneId);
        MarkExtensionUiDirty();
        if (rebuildDock)
        {
            // A user-edited input can differ from the last generated markup even when the model returns to it.
            _dockMarkup.Clear();
            RefreshDockUiAndContents();
        }
        else
        {
            RefreshAssets();
        }
        SetStatus(status);
    }

    private static string ContentManagerLabel(string paneId) =>
        $"Content Manager {EditorPaneIds.ContentManagerNumber(paneId)}";

    private bool IsPaneVisible(string paneId)
    {
        if (_layout is null) return false;
        if (EditorLayoutValidator.EnumeratePanes(_layout.Document.MainHost.Root)
            .Contains(paneId, StringComparer.Ordinal)) return true;
        return _layout.FloatingHosts.Any(host =>
            EditorLayoutValidator.EnumeratePanes(host.Root)
                .Contains(paneId, StringComparer.Ordinal));
    }

    private void HandleDockAction(string actionHostId, string action)
    {
        if (_layout is null) return;
        if (action == "editor.dock-save-layout")
        {
            try
            {
                if (_contentManagers is not null)
                    _layout.UpdateContentManagers(_contentManagers.Capture(),
                        _contentManagers.ActivePaneId);
                _layout.Save(_layoutStore, _engineRoot, _projectRoot);
                var omitted = _layout.FloatingHosts.SelectMany(host =>
                    EditorLayoutValidator.EnumeratePanes(host.Root)).ToArray();
                SetStatus(omitted.Length == 0 ? "Main window layout saved" :
                    $"Main window layout saved · floating panes omitted: {string.Join(", ", omitted)}");
            }
            catch (Exception exception)
            {
                SetStatus($"Layout could not be saved: {exception.Message}");
            }
            return;
        }
        if (action == "editor.dock-reset-layout")
        {
            _layout.ResetToEngineDefault(_defaultLayout!);
            NotifyHiddenDynamicPanesAfterReset();
            var contentLayout = _layout.Document;
            SetContentManagers(new ContentManagerCoordinator(_assets!,
                contentLayout.ContentManagers, contentLayout.ActiveContentManagerId));
            ApplyActiveContentSelection();
            RefreshDockUiAndContents();
            SetStatus("Engine default layout restored for this session");
            return;
        }
        if (action.StartsWith("editor.dock-toggle:", StringComparison.Ordinal))
        {
            var togglePaneId = action["editor.dock-toggle:".Length..];
            ApplyLayout(new EditorLayoutCommand(IsPaneVisible(togglePaneId)
                ? EditorLayoutCommandKind.HidePane
                : EditorLayoutCommandKind.ReopenAsFloating, togglePaneId));
            return;
        }
        if (action.StartsWith("editor.dock-close:", StringComparison.Ordinal))
        {
            ApplyLayout(new EditorLayoutCommand(EditorLayoutCommandKind.HidePane,
                action["editor.dock-close:".Length..]));
            return;
        }
        if (action.StartsWith("editor.dock-activate:", StringComparison.Ordinal))
        {
            var parts = action["editor.dock-activate:".Length..].Split(':', 3);
            if (parts.Length == 3)
            {
                if (EditorPaneIds.IsContentManager(parts[2]))
                    ActivateContentManager(parts[2]);
                ApplyLayout(new EditorLayoutCommand(EditorLayoutCommandKind.ActivateTab,
                    parts[2], TargetGroupId: parts[1], TargetHostId: parts[0]));
            }
            return;
        }
        if (action.StartsWith("editor.dock-resize:", StringComparison.Ordinal))
        {
            var parts = action["editor.dock-resize:".Length..].Split(':', 2);
            if (parts.Length != 2) return;
            var ratios = new List<EditorSplitRatio>();
            foreach (var entry in parts[1].Split(',', StringSplitOptions.RemoveEmptyEntries))
            {
                var pair = entry.Split('=', 2);
                if (pair.Length != 2 || !float.TryParse(pair[1], NumberStyles.Float,
                        CultureInfo.InvariantCulture, out var ratio)) return;
                ratios.Add(new EditorSplitRatio(pair[0], ratio));
            }
            if (ratios.Count != 0)
                ApplyLayout(new EditorLayoutCommand(EditorLayoutCommandKind.ResizeSplit,
                    TargetHostId: parts[0], SplitRatios: ratios));
            return;
        }
        if (!action.StartsWith("editor.dock-drop:", StringComparison.Ordinal)) return;
        var drop = action["editor.dock-drop:".Length..].Split(':', 6);
        if (drop.Length != 6 || !int.TryParse(drop[5], NumberStyles.Integer,
                CultureInfo.InvariantCulture, out var index)) return;
        var paneId = drop[0];
        var sourceHost = drop[1];
        var targetHost = drop[2];
        var target = drop[3];
        var zone = drop[4];
        if (zone == "detach" || targetHost == "none")
        {
            ApplyLayout(new EditorLayoutCommand(EditorLayoutCommandKind.DetachToFloating,
                paneId));
            return;
        }
        if (zone == "center")
        {
            var current = FindPaneGroup(paneId);
            var kind = current.HostId == targetHost && current.GroupId == target
                ? EditorLayoutCommandKind.ReorderTab
                : EditorLayoutCommandKind.MergeIntoCenter;
            ApplyLayout(new EditorLayoutCommand(kind, paneId, TargetGroupId: target,
                Index: index, TargetHostId: targetHost));
            return;
        }
        var edge = zone switch
        {
            "left" => DockEdge.Left,
            "right" => DockEdge.Right,
            "top" => DockEdge.Top,
            "bottom" => DockEdge.Bottom,
            _ => (DockEdge?)null,
        };
        if (edge is not null)
            ApplyLayout(new EditorLayoutCommand(EditorLayoutCommandKind.SplitAtEdge,
                paneId, TargetNodeId: target, Edge: edge.Value, Ratio: 0.25f,
                TargetHostId: targetHost));
    }

    private (string? HostId, string? GroupId) FindPaneGroup(string paneId)
    {
        if (_layout is null) return default;
        static string? Find(DockNodeState node, string id)
        {
            if (node.Kind == DockNodeKind.Tabs && node.TabGroup?.Panes.Any(
                    pane => pane.PaneId == id) == true) return node.TabGroup.GroupId;
            return node.First is null ? null : Find(node.First, id) ??
                (node.Second is null ? null : Find(node.Second, id));
        }
        var document = _layout.Document;
        var group = Find(document.MainHost.Root, paneId);
        if (group is not null) return ("main", group);
        foreach (var host in _layout.FloatingHosts)
        {
            group = Find(host.Root, paneId);
            if (group is not null) return (host.HostId, group);
        }
        return default;
    }

    private void ApplyLayout(EditorLayoutCommand command)
    {
        if (_layout is null) return;
        var result = _layout.Apply(command);
        if (!result.Success)
        {
            SetStatus($"Layout change rejected [{result.Code}]: {result.Message}");
            return;
        }
        if (EditorPaneIds.IsContentManager(command.PaneId) &&
            command.Kind is EditorLayoutCommandKind.ReopenAsFloating or
                EditorLayoutCommandKind.ActivateTab)
            ActivateContentManager(command.PaneId);
        EnsureActiveContentManagerVisible();
        if (_contentManagers is not null)
            _layout.UpdateContentManagers(_contentManagers.Capture(),
                _contentManagers.ActivePaneId);
        RefreshDockUiAndContents();
        SetStatus($"Layout updated · revision {result.AfterRevision}");
    }

    private void EnsureActiveContentManagerVisible()
    {
        if (_contentManagers is null || IsPaneVisible(_contentManagers.ActivePaneId)) return;
        var fallback = _contentManagers.MostRecentlyUsed.FirstOrDefault(IsPaneVisible);
        if (fallback is null) return;
        _contentManagers.Activate(fallback);
        ApplyActiveContentSelection();
    }

    private void RefreshDockUi(bool force = false)
    {
        if (_layout is null || _world is null)
        {
            return;
        }
        if (MainShell is not null)
        {
            MainShell.SyncDockLayout(force);
            _liveDockHosts.Clear();
            foreach (var Floating in _layout.FloatingHosts)
            {
                _liveDockHosts.Add(Floating.HostId);
            }
            BuiltInRetainedTools.SyncDockSurfaces();
            MainShell.Update(0.0f);
            return;
        }
        var title = WorldTabTitle();
        var DynamicTitles = CollectDynamicPaneTitles();
        var document = _layout.Document;
        PublishDockHost(document.MainHost, title, force, DynamicTitles);
        var desired = new HashSet<string>(StringComparer.Ordinal);
        foreach (var floating in _layout.FloatingHosts)
        {
            desired.Add(floating.HostId);
            if (!_liveDockHosts.Contains(floating.HostId))
                _nativeApi.CreateDockWindow(floating.HostId,
                    EditorDockMarkup.PaneLabel(
                        EditorLayoutValidator.EnumeratePanes(floating.Root).First(), title, DynamicTitles));
            PublishDockHost(new DockHostState
            {
                HostId = floating.HostId,
                Root = floating.Root,
            }, title, force, DynamicTitles);
        }
        foreach (var hostId in _liveDockHosts.Where(id => !desired.Contains(id)).ToArray())
        {
            _nativeApi.DestroyDockWindow(hostId);
            _dockMarkup.Remove(hostId);
        }
        _liveDockHosts.Clear();
        foreach (var hostId in desired) _liveDockHosts.Add(hostId);
        BuiltInRetainedTools.SyncDockSurfaces();
    }

    private void PublishDockHost(
        DockHostState host,
        string viewportTitle,
        bool force,
        IReadOnlyDictionary<string, string>? DynamicPaneTitles)
    {
        var markup = EditorDockMarkup.Build(host, viewportTitle,
            _contentManagers?.ActivePaneId ?? EditorPaneIds.Content,
            _contentManagers?.Capture(),
            DynamicPaneTitles);
        if (!force && _dockMarkup.TryGetValue(host.HostId, out var previous) &&
            previous == markup) return;
        if (_nativeApi.SetHostMarkup(host.HostId, "workspace", markup))
            _dockMarkup[host.HostId] = markup;
    }

    private void RefreshDockUiAndContents()
    {
        PopupMenus.Clear();
        RefreshDockUi();
        // Invalidate generated content for rebuilt or moved panes. The native
        // host retains the Inspector subtree during same-host dock rebuilding
        // so a focused input or color picker keeps its uncommitted draft.
        _componentMarkup = "";
        _contentMarkup.Clear();
        _uiText.Clear();
        _extensionUiDirty = true;
        RefreshLists();
        RefreshInspector();
        RefreshSettingsUi();
        RefreshViewportModeUi();
        RefreshUiEditor();
        RefreshLogUi();
        RefreshExtensionUi();
        foreach (var Extension in _extensions.Keys.OfType<IEditorExtensionUiRefresh>().ToArray())
        {
            Extension.RefreshUi();
        }
        RefreshWorldTitle();
    }

    private string WorldTabTitle() => _worldIsUntitled
        ? "Untitled*"
        : $"{_world?.Name ?? "World"}{(IsDirty ? "*" : string.Empty)}";

    private void RefreshWorldTitle()
    {
        if (_world is null)
        {
            return;
        }
        var tabTitle = WorldTabTitle();
        SetText("dock-tab-label-viewport", tabTitle);
        MainShell?.SetWorldTabTitle(tabTitle);
        _nativeApi.SetWindowTitle(_windowHandle, $"SharpEngine - {tabTitle}");
    }

    private bool SaveWorld()
    {
        if (PlayState != EditorPlayState.Stopped)
        {
            SetStatus("Stop simulation before saving Authoring changes");
            return false;
        }
        NativeCanvases.CommitFocusedTextInputDrafts(HostId =>
            string.Equals(HostId, "main", StringComparison.Ordinal) ||
            HostId.StartsWith("dock.", StringComparison.Ordinal));
        if (_world is null || _authoring is null) return false;
        if (_activePrefabPath is not null) return SaveActivePrefab();
        try
        {
            string target;
            if (_worldIsUntitled)
            {
                if (_projectRoot is null || _projectManifest is null)
                    throw new InvalidOperationException(
                        "An Untitled World requires an open project before it can be saved");
                var contentRoot = Path.Combine(_projectRoot, "Content");
                Directory.CreateDirectory(Path.Combine(contentRoot, "Worlds"));
                if (!_nativeApi.TryChooseWorldSavePath(_windowHandle,
                        Path.Combine(contentRoot, "Worlds"), out target))
                {
                    SetStatus("World save canceled");
                    return false;
                }
                var saved = WorldAssetWorkflow.SaveUntitled(_world, _projectRoot,
                    _projectManifest, target);
                target = saved.Path;
                _worldAssetId = saved.AssetId;
                _worldIsUntitled = false;
                var contentStates = _contentManagers?.Capture() ??
                    EditorLayoutDocument.CreateDefaultContentManagers();
                var activeContent = _contentManagers?.ActivePaneId ?? EditorPaneIds.Content;
                _assets = AssetRegistry.Load(_engineRoot, _projectRoot, _projectManifest);
                AudioRuntimeService.BindAssets(_assets);
                PieUiScreenHost.UpdateAssets(_assets);
                _uiRuntime.UpdateAssets(_assets);
                SetContentManagers(new ContentManagerCoordinator(_assets, contentStates,
                    activeContent));
                _authoring.MarkSavepoint();
            }
            else
            {
                target = _world.SourcePath;
                if (!target.EndsWith(".sworld", StringComparison.OrdinalIgnoreCase))
                    throw new InvalidDataException("Only .sworld World assets can be saved");
                _authoring.Save(target);
            }
            _dirty = false;
            AssetThumbnailsService.InvalidateAsset(_worldAssetId);
            RefreshAssets();
            RefreshWorldTitle();
            MarkExtensionUiDirty();
            TrySaveProjectAutoCover();
            SetStatus($"Saved {target}");
            return true;
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException or
            InvalidDataException or InvalidOperationException or JsonException)
        {
            SetStatus($"World could not be saved: {exception.Message}");
            return false;
        }
    }

    private void HandleMainWindowClose()
    {
        if (!ConfirmDevelopmentSettingsClose())
        {
            return;
        }
        if (IsDirty)
        {
            var Choice = NativeEngineApi.PromptUnsavedWorld(_windowHandle, WorldTabTitle());
            if (Choice == UnsavedWorldChoice.Cancel)
            {
                return;
            }
            if (Choice == UnsavedWorldChoice.Save && (!SaveWorld() || IsDirty))
            {
                return;
            }
        }
        if (!AssetOpeners.ConfirmCloseAll())
        {
            return;
        }
        NativeEngineApi.ExitMessageLoop();
    }

    private void SaveSceneDescription()
    {
        var root = _projectRoot ?? _engineRoot;
        var target = Path.Combine(root, "Saved", "Scenes", "Main.scene.json");
        Directory.CreateDirectory(Path.GetDirectoryName(target)!);
        File.WriteAllText(target, DescribeEditorJson());
        SetStatus($"Exported scene description {target}");
    }

    private void RefreshLists() { RefreshHierarchy(); RefreshAssets(); }

    private void RefreshHierarchy()
    {
        _hierarchyRefreshVersion++;
        BuiltInRetainedTools.SyncHierarchyIfVisible();
    }

    private readonly SharpEngine.UI.UiTreeView WorldTreeView = new([]);

    internal string BuildHierarchyMarkup()
    {
        var Entities = _world!.Entities.ToDictionary(Entity => Entity.Id, StringComparer.Ordinal);
        var Nodes = _world.Entities.Select(Entity => new SharpEngine.UI.UiTreeNode(Entity.Id,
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
        var DragEnabled = _hierarchySearch.Length == 0 && PlayState == EditorPlayState.Stopped;
        var Rows = SharpEngine.UI.UiTreeProjection.Visible(Nodes, _collapsedHierarchy, Included).Select(Node =>
        {
            var Entity = Entities[Node.Key];
            return new SharpEngine.UI.UiTreeRow(Node.Key, Entity.Name, Entity.Kind.ToString(),
                EditorResourceUris.ItemIconSource(Entity.Kind.ToString()), Node.Depth, Entity.Id == SelectedEntityId,
                Node.HasChildren, Node.Expanded, "editor.select-entity:" + Entity.Id, "editor.hierarchy-toggle:" + Entity.Id,
                "entity-" + Entity.Id, "entityToggle-" + Entity.Id, Attributes: new Dictionary<string, string>
                {
                    ["data-context-kind"] = "object",
                    ["data-context-id"] = Entity.Id,
                    ["data-hierarchy-entity"] = Entity.Id,
                }, SelectClass: "hierarchy-entity" + (DragEnabled ? " hierarchy-draggable" : string.Empty));
        }).ToArray();
        WorldTreeView.SetRows(Rows);
        return Rows.Length == 0 ? "<div class=\"empty-list\">No matching entities</div>" : WorldTreeView.BuildLayout(default);
    }

    private void HandleHierarchyDrop(string payload)
    {
        if (_authoring is null) return;
        if (_hierarchySearch.Length != 0)
        {
            SetStatus("Clear the Hierarchy search before dragging entities");
            return;
        }
        if (PlayState != EditorPlayState.Stopped)
        {
            SetStatus("Hierarchy editing is disabled while Playing or Paused (current phase)");
            return;
        }
        var parts = payload.Split(':', 3);
        if (parts.Length != 3) return;
        var placement = parts[2] switch
        {
            "inside" => WorldHierarchyPlacement.Inside,
            "before" => WorldHierarchyPlacement.Before,
            "after" => WorldHierarchyPlacement.After,
            "root" => WorldHierarchyPlacement.Root,
            _ => (WorldHierarchyPlacement?)null,
        };
        if (placement is null) return;
        var target = parts[1];
        var request = placement.Value switch
        {
            WorldHierarchyPlacement.Inside => new WorldReparentRequest(parts[0], target,
                placement.Value, null, _authoring.DocumentRevision),
            WorldHierarchyPlacement.Before or WorldHierarchyPlacement.After =>
                new WorldReparentRequest(parts[0], null, placement.Value, target,
                    _authoring.DocumentRevision),
            _ => new WorldReparentRequest(parts[0], null, placement.Value, null,
                _authoring.DocumentRevision),
        };
        var result = ReparentEntity(request);
        if (!result.Success)
        {
            SetStatus($"Hierarchy drop rejected [{result.Code}]: {result.Message}");
            return;
        }
        SetStatus($"Hierarchy updated · revision {result.AfterRevision}");
    }

    /// <summary>Rebuilds the asset registry and the content browsers after the manifest
    /// changed, preserving each browser's folders, filters and selection.</summary>
    internal void ReloadAssetRegistry()
    {
        _assets = AssetRegistry.Load(_engineRoot, _projectRoot, _projectManifest);
        AssetThumbnailsService.Bind(_assets, Components, _projectRoot);
        AudioRuntimeService.BindAssets(_assets);
        PieUiScreenHost.UpdateAssets(_assets);
        _uiRuntime.UpdateAssets(_assets);
        var ContentStates = _contentManagers?.Capture() ??
            EditorLayoutDocument.CreateDefaultContentManagers();
        var ActiveContent = _contentManagers?.ActivePaneId ?? EditorPaneIds.Content;
        SetContentManagers(new ContentManagerCoordinator(_assets, ContentStates, ActiveContent));
        RefreshAssets();
        ReloadInputAssets(out _);
    }

    /// <summary>Connects a browser aggregate's delete intent to the asset workflow that owns
    /// the project manifest. The browser states what the user asked for; this side decides and
    /// performs it.</summary>
    private void AttachContentCommands(ContentManagerCoordinator ContentManagers)
    {
        ContentManagers.DeleteRequested += Asset => DeleteAsset(Asset.Id);
    }

    private void RefreshAssets()
    {
        if (_contentManagers is null)
        {
            return;
        }
        foreach (var paneId in EditorPaneIds.ContentManagers)
            RefreshContentManager(paneId, _contentManagers.Get(paneId));
    }

    private void RefreshContentManager(string paneId, ContentManager manager)
    {
        _contentRefreshVersion++;
        if (!NativeUiBridge.HasWindowShellApi)
        {
            var isActive = paneId == _contentManagers?.ActivePaneId;
            _nativeApi.SetUiProperty($"{paneId}-pane", "border-top-color",
                isActive ? "#68a9f2" : "transparent");
            _nativeApi.SetUiProperty($"dock-tab-{paneId}", "border-top-color",
                isActive ? "#68a9f2" : "transparent");
            _nativeApi.SetUiProperty($"dock-tab-{paneId}", "color",
                isActive ? "#f2f7ff" : "#a7b3c4");
        }
        BuiltInRetainedTools.SyncContentIfVisible(paneId);
    }

    private void RefreshInspector()
    {
        RefreshComponentInspector();
        var Entity = _world?.Entities.FirstOrDefault(E => E.Id == SelectedEntityId);
        if (Entity is not null)
        {
            SetText("selectedObject", Entity.Name);
            SetText("selectedKind", $"{Entity.Kind} · {Entity.Id}");
            SetText("position", Format(Entity.Position));
            SetText("rotation", Format(Entity.Rotation));
            SetText("scale", Format(Entity.Scale));
            SetText("parent", Entity.ParentId.Length == 0 ? "None" : Entity.ParentId);
            BuiltInRetainedTools.SyncInspectorIfVisible();
            return;
        }
        if (_selection.Kind == EditorSelectionKind.Scene)
        {
            SetText("selectedObject", _world?.Name ?? "Scene");
            SetText("selectedKind", $"World · {_world?.Entities.Count ?? 0} entities");
            SetInspectorDetails("-", "-", "-", "-");
            BuiltInRetainedTools.SyncInspectorIfVisible();
            return;
        }
        var Asset = _selection.Id is null ? null : _assets?.Find(_selection.Id);
        if (Asset is not null)
        {
            SetText("selectedObject", Asset.Name);
            SetText("selectedKind",
                $"{Asset.Type} · {Asset.Source} · {(Asset.ReadOnly ? "Read only" : "Editable")}");
            SetInspectorDetails("-", Asset.Id, Asset.RelativePath,
                Asset.Exists ? "Available" : "File missing");
            BuiltInRetainedTools.SyncInspectorIfVisible();
            return;
        }
        if (_selection.Path is not null)
        {
            SetText("selectedObject", Path.GetFileName(_selection.Path));
            SetText("selectedKind", $"{_selection.Kind} · {_selection.Source}");
            SetInspectorDetails("Content", _selection.Path, "-", "Available");
            BuiltInRetainedTools.SyncInspectorIfVisible();
            return;
        }
        SetText("selectedObject", _contentManagers is null
            ? "No selection" : ContentManagerLabel(_contentManagers.ActivePaneId));
        SetText("selectedKind", "No selection");
        SetInspectorDetails("-", "-", "-", "-");
        BuiltInRetainedTools.SyncInspectorIfVisible();
    }

    internal EditorInspectorSelectionSnapshot BuildInspectorSelectionSnapshot()
    {
        var Entity = SelectedEntity;
        if (Entity is not null)
        {
            return new EditorInspectorSelectionSnapshot(
                Entity.Name,
                $"{Entity.Kind} · {Entity.Id}",
                Entity,
                Array.Empty<(string Label, string Value)>(),
                _inspectorStatusMessage,
                _inspectorSourceSummary);
        }
        if (_selection.Kind == EditorSelectionKind.Scene)
        {
            var WorldName = _world?.Name ?? "Scene";
            var EntityCount = _world?.Entities.Count ?? 0;
            var MeshCount = _world?.MeshCount ?? 0;
            var LightCount = _world?.Entities.Count(Candidate => Candidate.Kind == WorldEntityKind.Light) ?? 0;
            return new EditorInspectorSelectionSnapshot(
                WorldName,
                $"World · {EntityCount} entities",
                null,
                new (string Label, string Value)[]
                {
                    ("Entities", EntityCount.ToString(CultureInfo.InvariantCulture)),
                    ("Meshes", MeshCount.ToString(CultureInfo.InvariantCulture)),
                    ("Lights", LightCount.ToString(CultureInfo.InvariantCulture)),
                    ("Source", _world?.SourcePath ?? "Untitled"),
                },
                _inspectorStatusMessage,
                _inspectorSourceSummary);
        }
        var Asset = _selection.Id is null ? null : _assets?.Find(_selection.Id);
        if (Asset is not null)
        {
            return new EditorInspectorSelectionSnapshot(
                Asset.Name,
                $"{Asset.Type} · {Asset.Source} · {(Asset.ReadOnly ? "Read only" : "Editable")}",
                null,
                new (string Label, string Value)[]
                {
                    ("Asset ID", Asset.Id),
                    ("Path", Asset.RelativePath),
                    ("Origin", Asset.Source.ToString()),
                    ("Status", Asset.Exists ? "Available" : "File missing"),
                },
                _inspectorStatusMessage,
                _inspectorSourceSummary);
        }
        if (_selection.Path is not null)
        {
            var FileName = Path.GetFileName(_selection.Path);
            if (string.IsNullOrEmpty(FileName))
            {
                FileName = _selection.Path;
            }
            return new EditorInspectorSelectionSnapshot(
                FileName,
                $"{_selection.Kind} · {_selection.Source}",
                null,
                new (string Label, string Value)[]
                {
                    ("Location", "Content"),
                    ("Path", _selection.Path),
                    ("Origin", _selection.Source?.ToString() ?? "Project"),
                },
                _inspectorStatusMessage,
                _inspectorSourceSummary);
        }
        var FallbackTitle = _contentManagers is null
            ? "No selection"
            : ContentManagerLabel(_contentManagers.ActivePaneId);
        return new EditorInspectorSelectionSnapshot(
            FallbackTitle,
            "No selection",
            null,
            Array.Empty<(string Label, string Value)>(),
            _inspectorStatusMessage,
            _inspectorSourceSummary);
    }

    private void SetInspectorDetails(string parent, string position, string rotation,
        string scale)
    {
        SetText("parent", parent);
        SetText("position", position);
        SetText("rotation", rotation);
        SetText("scale", scale);
    }

    private void RefreshSettingsUi()
    {
        RefreshSettingsWindow(SettingsScope.Engine);
        RefreshSettingsWindow(SettingsScope.Project);
    }

    private void RefreshViewportModeUi()
    {
        if (!NativeUiBridge.HasWindowShellApi)
        {
            var selectedSceneEntity = SelectedEntityId is not null &&
                _world?.Entities.Any(entity => entity.Id == SelectedEntityId) == true;
            foreach (var tool in new[] { "move", "rotate", "scale" })
            {
                var id = $"{tool}Tool";
                _nativeApi.SetUiProperty(id, "display", selectedSceneEntity ? "block" : "none");
                _nativeApi.SetUiProperty(id, "background-color", _viewportTool == tool ? "#315f8b" : "#2a323e");
                _nativeApi.SetUiProperty(id, "border-color", _viewportTool == tool ? "#6a9ed1" : "#48576a");
            }
            _nativeApi.SetUiProperty("viewportProjection", "display", "block");
        }
        SetText("viewportProjection", "Perspective");
        SetText("viewportHelp", BuildNavigationHelp());
        MainShell?.SyncViewportModeUi();
    }

    private void UpdateNavigationMovement(float deltaSeconds)
    {
        if (PlayState != EditorPlayState.Stopped || !_viewportKeyFocus ||
            !float.IsFinite(deltaSeconds) || deltaSeconds <= 0 ||
            _world?.ActiveCamera is not { } camera || _pressedKeys.Count == 0)
        {
            return;
        }
        EnsureNavigationState();
        var forward = EntityWorldDirection(camera, -Vector3.UnitZ);
        var right = Vector3.Normalize(Vector3.Cross(forward, Vector3.UnitY));
        if (!float.IsFinite(right.X) || right.LengthSquared() < 1e-6f) right = Vector3.UnitX;
        var direction = Vector3.Zero;
        if (IsPressedShortcut(Shortcuts.NavigateForward) ||
            IsPressedShortcut(Shortcuts.NavigateForwardAlternate)) direction += forward;
        if (IsPressedShortcut(Shortcuts.NavigateBack) ||
            IsPressedShortcut(Shortcuts.NavigateBackAlternate)) direction -= forward;
        if (IsPressedShortcut(Shortcuts.NavigateRight) ||
            IsPressedShortcut(Shortcuts.NavigateRightAlternate)) direction += right;
        if (IsPressedShortcut(Shortcuts.NavigateLeft) ||
            IsPressedShortcut(Shortcuts.NavigateLeftAlternate)) direction -= right;
        if (IsPressedShortcut(Shortcuts.NavigateUp)) direction += Vector3.UnitY;
        if (IsPressedShortcut(Shortcuts.NavigateDown)) direction -= Vector3.UnitY;
        if (direction.LengthSquared() < 1e-6f) return;
        direction = Vector3.Normalize(direction);
        var speed = MathF.Max(_orbitDistance * 0.75f, 1f);
        if (IsPressedShortcut(Shortcuts.NavigateSpeedModifier)) speed *= 4f;
        var delta = direction * speed * Math.Clamp(deltaSeconds, 0, 0.1f);
        CommitCameraNavigation(camera, LocalPositionForWorld(camera, EntityWorldPosition(camera) + delta), camera.Rotation);
        _orbitTarget += delta;
        SetText("position", Format(camera.Position));
    }

    private bool IsPressed(uint key) => _pressedKeys.Contains(key);

    private void EnsureNavigationState()
    {
        if (_navigationInitialized) return;
        var camera = _world?.ActiveCamera;
        if (camera is null) return;
        _orbitTarget = Vector3.Zero;
        var offset = EntityWorldPosition(camera) - _orbitTarget;
        _orbitDistance = Math.Clamp(offset.Length(), 0.75f, 250f);
        _orbitYaw = MathF.Atan2(offset.X, offset.Z) * 180 / MathF.PI;
        _orbitPitch = MathF.Asin(Math.Clamp(offset.Y / _orbitDistance, -1, 1)) * 180 / MathF.PI;
        _navigationInitialized = true;
    }

    private void ApplyNavigationCamera()
    {
        var camera = _world?.ActiveCamera;
        if (camera is null) return;
        var yaw = _orbitYaw * MathF.PI / 180;
        var pitch = _orbitPitch * MathF.PI / 180;
        var cosine = MathF.Cos(pitch);
        var position = _orbitTarget + new Vector3(
            MathF.Sin(yaw) * cosine * _orbitDistance,
            MathF.Sin(pitch) * _orbitDistance,
            MathF.Cos(yaw) * cosine * _orbitDistance);
        var localPosition = LocalPositionForWorld(camera, position);
        var forward = Vector3.Normalize(_orbitTarget - position);
        var worldRotation = new WorldVector3(
            MathF.Asin(Math.Clamp(forward.Y, -1, 1)) * 180 / MathF.PI,
            MathF.Atan2(-forward.X, -forward.Z) * 180 / MathF.PI,
            0);
        var worldQuaternion = Rotation(worldRotation);
        var localQuaternion = Quaternion.Normalize(worldQuaternion *
            Quaternion.Inverse(ParentWorldRotation(camera)));
        CommitCameraNavigation(camera, localPosition, QuaternionToEuler(localQuaternion));
        RefreshInspector();
    }

    private Vector3 EntityWorldPosition(WorldEntity entity)
    {
        var matrix = _world!.WorldMatrix(entity);
        return new Vector3(matrix.M41, matrix.M42, matrix.M43);
    }
    private Vector3 EntityWorldDirection(WorldEntity entity, Vector3 localDirection)
    {
        var direction = localDirection;
        for (var current = entity; current is not null;)
        {
            direction = Vector3.Transform(direction, Rotation(current.Rotation));
            current = current.ParentId.Length == 0 ? null : _world!.Entities.First(parent =>
                string.Equals(parent.Id, current.ParentId, StringComparison.OrdinalIgnoreCase));
        }
        return Vector3.Normalize(direction);
    }
    private Quaternion ParentWorldRotation(WorldEntity entity)
    {
        var result = Quaternion.Identity;
        var parentId = entity.ParentId;
        while (parentId.Length != 0)
        {
            var parent = _world!.Entities.First(candidate => string.Equals(candidate.Id,
                parentId, StringComparison.OrdinalIgnoreCase));
            result = Quaternion.Normalize(result * Rotation(parent.Rotation));
            parentId = parent.ParentId;
        }
        return result;
    }
    private static Quaternion Rotation(WorldVector3 value) =>
        Quaternion.CreateFromYawPitchRoll(value.Y * MathF.PI / 180,
            value.X * MathF.PI / 180, value.Z * MathF.PI / 180);
    private static WorldVector3 QuaternionToEuler(Quaternion value)
    {
        value = Quaternion.Normalize(value);
        var pitch = MathF.Asin(Math.Clamp(2 * (value.W * value.X - value.Y * value.Z), -1, 1));
        var yaw = MathF.Atan2(2 * (value.W * value.Y + value.X * value.Z),
            1 - 2 * (value.X * value.X + value.Y * value.Y));
        var roll = MathF.Atan2(2 * (value.W * value.Z + value.X * value.Y),
            1 - 2 * (value.X * value.X + value.Z * value.Z));
        const float radiansToDegrees = 180 / MathF.PI;
        return new WorldVector3(pitch * radiansToDegrees, yaw * radiansToDegrees,
            roll * radiansToDegrees);
    }
    private static Vector3 ToVector(WorldVector3 value) => new(value.X, value.Y, value.Z);
    private static WorldVector3 ToWorldVector(Vector3 value) => new(value.X, value.Y, value.Z);

    private void CreateProject(string directory)
    {
        try
        {
            var fullPath = Path.GetFullPath(directory);
            var name = Path.GetFileName(fullPath.TrimEnd(Path.DirectorySeparatorChar));
            var parent = Path.GetDirectoryName(fullPath)!;
            RunTool("powershell.exe", "-NoProfile", "-File",
                Path.Combine(_engineRoot, "Tools", "SharpEngineProject.ps1"),
                "-Command", "New", "-Name", name, "-Directory", parent,
                "-EngineRoot", _engineRoot);
            var manifest = Path.Combine(fullPath, name + ".sharpproject");
            RunTool("powershell.exe", "-NoProfile", "-File",
                Path.Combine(_engineRoot, "Tools", "SharpEngineProject.ps1"),
                "-Command", "Build", "-ProjectFile", manifest,
                "-Target", "Editor", "-Configuration", "Debug", "-Platform", "Win64");
            OpenProject(manifest);
        }
        catch (Exception exception)
        {
            SetStatus($"Create project failed: {exception.Message}");
        }
    }

    private void OpenProject(string manifest)
    {
        try
        {
            var fullPath = Path.GetFullPath(manifest);
            if (!File.Exists(fullPath)) throw new FileNotFoundException("Project manifest was not found", fullPath);
            RunTool("powershell.exe", "-NoProfile", "-ExecutionPolicy", "Bypass",
                "-File", Path.Combine(_engineRoot, "Tools", "SharpEngineProject.ps1"),
                "-Command", "OpenEditor", "-ProjectFile", fullPath,
                "-Configuration", "Debug", "-Platform", "Win64");
            SetStatus($"Opened {Path.GetFileName(Path.GetDirectoryName(Path.GetDirectoryName(fullPath)))} in a new editor window");
        }
        catch (Exception exception)
        {
            SetStatus($"Open project failed: {exception.Message}");
        }
    }

    private void RunTool(string fileName, params string[] arguments)
    {
        var start = new ProcessStartInfo(fileName)
        {
            UseShellExecute = false,
            CreateNoWindow = true,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            WorkingDirectory = _engineRoot,
        };
        foreach (var argument in arguments) start.ArgumentList.Add(argument);
        using var process = Process.Start(start) ?? throw new IOException($"Could not start {fileName}");
        var output = process.StandardOutput.ReadToEndAsync();
        var errors = process.StandardError.ReadToEndAsync();
        process.WaitForExit();
        Task.WaitAll(output, errors);
        if (process.ExitCode != 0) throw new IOException($"{fileName} exited {process.ExitCode}: {errors.Result} {output.Result}");
        if (!string.IsNullOrWhiteSpace(output.Result)) SharpLog.Info("EditorTool", output.Result.Trim());
    }

    private void SetStatus(string value)
    {
        _inspectorStatusMessage = string.IsNullOrWhiteSpace(value) ? "Ready" : value;
        SetText("statusText", value);
        SetText("status", value);
        BuiltInRetainedTools.SyncInspectorIfVisible();
        Log(value);
    }

    private void Log(string value)
    {
        SharpLog.Info("Editor", value);
    }

    private void DrainLogs()
    {
        DrainLogFile();
        var logsChanged = false;
        var pending = new List<SharpLogEvent>();
        while (_pendingLogs.TryDequeue(out var entry)) pending.Add(entry);
        foreach (var entry in pending.OrderBy(value => value.Timestamp))
        {
            _logHistory.Enqueue(entry);
            while (_logHistory.Count > LogHistoryLimit) _logHistory.Dequeue();
            logsChanged = true;
            var value = $"[{entry.LevelName}][{entry.Category}] {entry.Message}";
            _messages.Enqueue(value);
            while (_messages.Count > 6) _messages.Dequeue();
            var isConsole = IsConsoleEntry(entry);
            BuiltInRetainedTools.NotifyLogAppended(in entry, isConsole);
            if (!isConsole) continue;
            _consoleMessages.Enqueue(value);
            while (_consoleMessages.Count > 6) _consoleMessages.Dequeue();
        }
        if (logsChanged) RefreshLogUi();
    }

    private void RefreshLogUi()
    {
        BuiltInRetainedTools.SyncLogsIfVisible();
    }

    private static bool IsConsoleEntry(SharpLogEvent entry) =>
        entry.Category.Equals("Editor", StringComparison.Ordinal) ||
        entry.Category.StartsWith("Editor", StringComparison.Ordinal);

    private void ResetLogFileTail()
    {
        _logFileRemainder = string.Empty;
        _logFilePosition = 0;
        try
        {
            if (SharpLog.FilePath is { } path && File.Exists(path))
                _logFilePosition = new FileInfo(path).Length;
        }
        catch (IOException) { }
        catch (UnauthorizedAccessException) { }
    }

    private void DrainLogFile()
    {
        if (SharpLog.FilePath is not { } path || !File.Exists(path)) return;
        try
        {
            using var stream = new FileStream(path, FileMode.Open, FileAccess.Read,
                FileShare.ReadWrite | FileShare.Delete);
            if (stream.Length < _logFilePosition)
            {
                _logFilePosition = 0;
                _logFileRemainder = string.Empty;
            }
            if (stream.Length == _logFilePosition) return;
            stream.Position = _logFilePosition;
            using var reader = new StreamReader(stream, Encoding.UTF8,
                detectEncodingFromByteOrderMarks: false, bufferSize: 4096, leaveOpen: true);
            var text = _logFileRemainder + reader.ReadToEnd();
            _logFilePosition = stream.Position;
            var lines = text.Split('\n');
            _logFileRemainder = lines[^1];
            foreach (var line in lines[..^1])
            {
                if (TryParseLogEvent(line.TrimEnd('\r'), out var entry) &&
                    _knownLogEntries.TryAdd(LogIdentity(entry), 0))
                    _pendingLogs.Enqueue(entry);
            }
        }
        catch (IOException) { }
        catch (UnauthorizedAccessException) { }
    }

    private static bool TryParseLogEvent(string line, out SharpLogEvent entry)
    {
        entry = default;
        if (string.IsNullOrWhiteSpace(line)) return false;
        try
        {
            using var document = JsonDocument.Parse(line);
            var root = document.RootElement;
            if (!root.TryGetProperty("timestamp", out var timestamp) ||
                !root.TryGetProperty("level", out var level) ||
                !root.TryGetProperty("category", out var category) ||
                !root.TryGetProperty("message", out var message) ||
                !DateTimeOffset.TryParse(timestamp.GetString(), CultureInfo.InvariantCulture,
                    DateTimeStyles.RoundtripKind, out var parsedTimestamp) ||
                !TryParseLogLevel(level.GetString(), out var parsedLevel)) return false;
            var properties = new Dictionary<string, string>(StringComparer.Ordinal);
            if (root.TryGetProperty("properties", out var propertyObject) &&
                propertyObject.ValueKind == JsonValueKind.Object)
            {
                foreach (var property in propertyObject.EnumerateObject())
                    properties[property.Name] = property.Value.ValueKind == JsonValueKind.String
                        ? property.Value.GetString() ?? string.Empty
                        : property.Value.GetRawText();
            }
            var exception = root.TryGetProperty("exception", out var exceptionValue) &&
                exceptionValue.ValueKind != JsonValueKind.Null
                ? exceptionValue.GetString() : null;
            entry = new SharpLogEvent(parsedTimestamp, parsedLevel,
                root.TryGetProperty("source", out var source) ? source.GetString() ?? "Unknown" : "Unknown",
                category.GetString() ?? "General", message.GetString() ?? string.Empty,
                root.TryGetProperty("processId", out var processId) && processId.TryGetInt32(out var pid)
                    ? pid : 0,
                root.TryGetProperty("threadId", out var threadId) && threadId.TryGetInt32(out var tid)
                    ? tid : 0,
                exception, properties);
            return true;
        }
        catch (JsonException) { return false; }
        catch (FormatException) { return false; }
        catch (InvalidOperationException) { return false; }
    }

    private static bool TryParseLogLevel(string? value, out SharpLogLevel level)
    {
        level = value switch
        {
            "trace" => SharpLogLevel.Trace,
            "debug" => SharpLogLevel.Debug,
            "info" => SharpLogLevel.Information,
            "warning" => SharpLogLevel.Warning,
            "error" => SharpLogLevel.Error,
            "critical" => SharpLogLevel.Critical,
            _ => SharpLogLevel.Trace,
        };
        return value is "trace" or "debug" or "info" or "warning" or "error" or "critical";
    }

    private static string LogIdentity(SharpLogEvent entry) =>
        string.Create(CultureInfo.InvariantCulture,
            $"{entry.Timestamp:O}|{entry.LevelName}|{entry.Source}|{entry.Category}|{entry.Message}|{entry.ProcessId}|{entry.ThreadId}|{entry.Exception}");

    private void SetText(string id, string value)
    {
        if (string.Equals(id, "componentError", StringComparison.Ordinal))
        {
            SetInspectorError(value);
            return;
        }
        if (_uiText.TryGetValue(id, out var previous) && previous == value)
        {
            return;
        }
        _uiText[id] = value;
        MainShell?.SetText(id, value);
        if (!NativeUiBridge.HasWindowShellApi)
        {
            _nativeApi.SetUiText(id, value);
        }
    }

    private static string Format(WorldVector3 vector) => string.Create(CultureInfo.InvariantCulture,
        $"X {vector.X:0.##}   Y {vector.Y:0.##}   Z {vector.Z:0.##}");
    private static string Escape(string value) => WebUtility.HtmlEncode(value);

    private static string FindEngineRoot()
    {
        var configured = Environment.GetEnvironmentVariable("SHARPENGINE_ROOT");
        if (!string.IsNullOrWhiteSpace(configured)) return Path.GetFullPath(configured);
        for (var current = new DirectoryInfo(AppContext.BaseDirectory); current is not null; current = current.Parent)
            if (File.Exists(Path.Combine(current.FullName, "engine.json"))) return current.FullName;
        throw new DirectoryNotFoundException("Could not locate engine.json. Set SHARPENGINE_ROOT to the public engine installation.");
    }

    private static string? FindProjectManifest()
    {
        var configured = Environment.GetEnvironmentVariable("SHARPENGINE_PROJECT_MANIFEST");
        if (!string.IsNullOrWhiteSpace(configured)) return Path.GetFullPath(configured);
        var args = Environment.GetCommandLineArgs();
        for (var index = 0; index + 1 < args.Length; index++)
            if (args[index] == "--project") return Path.GetFullPath(args[index + 1]);
        return null;
    }
}
