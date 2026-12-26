using SharpEngine.Rendering;
using System.Text.Json.Nodes;
using SharpEngine.Assets;
using SharpEngine.Components;
using SharpEngine.Editor.Layout;
using SharpEngine.Interop;
using SharpEngine.Logging;
using SharpEngine.Modules;
using SharpEngine.UI;

namespace SharpEngine.Editor;

internal sealed class EditorAssetOpenCanceledException(string Message) : Exception(Message);

public sealed record EditorAssetOpenResult(bool Success, string Code, string AssetId,
    string? OpenerId, string Message);

public sealed class EditorAssetOpenContext : SharpEngine.UI.IViewport3DHost
{
    internal EditorAssetOpenContext(EditorRuntime Runtime, AssetDescriptor Asset, string Path,
        string EditorId, string EditorRootId, bool IsSourceFile = false)
    {
        this.Runtime = Runtime;
        this.Asset = Asset;
        this.Path = Path;
        this.EditorId = EditorId;
        this.EditorRootId = EditorRootId;
        this.IsSourceFile = IsSourceFile;
    }

    internal EditorRuntime Runtime { get; }
    public AssetDescriptor Asset { get; }
    public string Path { get; }
    public string EditorId { get; }
    public string EditorRootId { get; }
    /// <summary>A transient source-file preview, outside the manifest-backed asset registry.</summary>
    public bool IsSourceFile
    {
        get;
    }
    public AssetRegistry? Assets
    {
        get
        {
            return Runtime.Assets;
        }
    }
    public ComponentRegistry? Components
    {
        get
        {
            return Runtime.Components;
        }
    }
    public string? ProjectRoot
    {
        get
        {
            return Runtime.ProjectRoot;
        }
    }
    public IUiRuntime UiRuntime
    {
        get
        {
            return Runtime.UiRuntime;
        }
    }
    public IEditorSelectionService SelectionService
    {
        get
        {
            return Runtime.Services;
        }
    }
    public IWorldAuthoringService WorldAuthoring
    {
        get
        {
            return Runtime.Services;
        }
    }
    public void ShowPane(string PaneId) => Runtime.ShowPane(PaneId);

    public UiHost CreateCanvasHost(string SlotId)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(SlotId);
        var CanvasHost = new UiHost(EditorRootId, SlotId);
        CanvasHost.EmbeddedOnly = NativeUiBridge.HasWindowShellApi;
        CanvasHost.TexturePathResolver = UriOrPath =>
            UiEditorHostBridge.ResolveTexturePath(Runtime.Assets, UriOrPath);
        Runtime.NativeCanvases.Register(SlotId, CanvasHost);
        return CanvasHost;
    }

    public void DestroyCanvasHost(string SlotId)
    {
        if (string.IsNullOrWhiteSpace(SlotId))
        {
            return;
        }
        Runtime.NativeCanvases.Unregister(SlotId);
    }

    public void UpdateCanvasHost(
        UiHost Host,
        string ViewportElementId,
        float DeltaSeconds,
        float FallbackWidth = 800.0f,
        float FallbackHeight = 600.0f)
    {
        ArgumentNullException.ThrowIfNull(Host);
        ArgumentException.ThrowIfNullOrWhiteSpace(ViewportElementId);
        UiEditorHostBridge.UpdateCanvasHost(
            this,
            Host,
            ViewportElementId,
            DeltaSeconds,
            FallbackWidth,
            FallbackHeight);
    }
    public bool TryGetElementRect(string ElementId, out SharpEngine.UI.UiRect Bounds)
    {
        string? _;
        return TryGetElementHostAndRect(ElementId, out _, out Bounds);
    }

    internal bool TryGetElementHostAndRect(string ElementId, out string? HostId, out SharpEngine.UI.UiRect Bounds)
    {
        if (NativeUiBridge.HasWindowShellApi)
        {
            return Runtime.AssetOpeners.TryGetRetainedElementHostAndRect(EditorRootId, ElementId, out HostId, out Bounds);
        }
        var Found = Runtime.TryGetAssetEditorElementRect(EditorRootId, ElementId, out Bounds);
        if (Found)
        {
            HostId = EditorRootId;
            return true;
        }
        return Runtime.AssetOpeners.TryGetFloatingHostForElement(EditorRootId, ElementId, out HostId, out Bounds);
    }
    internal JsonObject? ReadElementLayout(string ElementId) => Runtime.ReadAssetEditorElementLayout(EditorRootId, ElementId);
    public void SubmitViewportFrame(string Kind, ViewportFrame Frame) =>
        Runtime.SubmitAssetEditorViewportFrame(EditorRootId, Kind, Frame);

    public bool SupportsGpuScene
    {
        get
        {
            return Runtime.SupportsAssetEditorGpuScene(EditorRootId);
        }
    }

    public bool TrySubmitViewportGpuScene(string Kind, ViewportGpuScene Scene)
    {
        return Runtime.TrySubmitAssetEditorGpuScene(EditorRootId, Kind, Scene);
    }

    public void SetStatus(string Message) => Runtime.SetStatusFromExtension(Message);

    internal void FlushRetainedPaneInput()
    {
        Runtime.AssetOpeners.RefreshEditorChrome(EditorRootId);
    }
}

/// <summary>One type-wide default or asset-specific override. Higher priority wins;
/// equal priorities use the most recent registration. Asset-specific handlers win first.</summary>
public sealed class EditorAssetOpener
{
    private EditorAssetOpener(string Id, string AssetType, int Priority,
        string? AssetId, Func<JsonObject>? GetState, string? EditorId,
        Func<AssetDescriptor, bool>? CanOpen)
    {
        this.Id = EditorExtensionIds.Validate(Id, nameof(Id));
        this.AssetType = EditorExtensionIds.RequireLabel(AssetType, nameof(AssetType));
        this.AssetId = AssetId is null ? null : EditorExtensionIds.Validate(AssetId, nameof(AssetId));
        this.EditorId = EditorExtensionIds.Validate(EditorId ?? Id, nameof(EditorId));
        this.Priority = Priority;
        this.GetState = GetState;
        this.CanOpen = CanOpen;
    }

    public EditorAssetOpener(string Id, string AssetType, Action<EditorAssetOpenContext> Open,
        int Priority = 0, string? AssetId = null, Func<JsonObject>? GetState = null,
        string? EditorId = null, Func<AssetDescriptor, bool>? CanOpen = null)
        : this(Id, AssetType, Priority, AssetId, GetState, EditorId, CanOpen)
    {
        ArgumentNullException.ThrowIfNull(Open);
        var Owner = ModuleRegistrationScope.Current;
        this.Open = Context =>
        {
            using var Scope = Owner?.Enter();
            Open(Context);
        };
    }

    public EditorAssetOpener(string Id, string AssetType,
        Func<EditorAssetOpenContext, IAssetEditorInstance> Create,
        int Priority = 0, string? AssetId = null, string? EditorId = null,
        Func<AssetDescriptor, bool>? CanOpen = null)
        : this(Id, AssetType, Priority, AssetId, null, EditorId, CanOpen)
    {
        ArgumentNullException.ThrowIfNull(Create);
        var Owner = ModuleRegistrationScope.Current;
        this.Create = Context =>
        {
            using var Scope = Owner?.Enter();
            return Create(Context);
        };
    }

    public string Id { get; }
    public string AssetType { get; }
    public string? AssetId { get; }
    public string EditorId { get; }
    public int Priority { get; }
    internal Action<EditorAssetOpenContext>? Open { get; }
    internal Func<EditorAssetOpenContext, IAssetEditorInstance>? Create { get; }
    internal Func<JsonObject>? GetState { get; }
    internal Func<AssetDescriptor, bool>? CanOpen { get; }
}

public sealed class EditorAssetOpenerRegistry
{
    private readonly EditorRuntime Runtime;
    private readonly List<EditorAssetOpener> Entries = new();
    private readonly Dictionary<string, AssetEditorHost> Editors =
        new(StringComparer.OrdinalIgnoreCase);
    private readonly int OwnerThreadId = Environment.CurrentManagedThreadId;

    internal EditorAssetOpenerRegistry(EditorRuntime Runtime)
    {
        this.Runtime = Runtime;
    }

    internal bool TryGetShellHost(string HostId, out UiHost? Host)
    {
        EnsureOwnerThread();
        if (!string.IsNullOrWhiteSpace(HostId))
        {
            foreach (var Editor in Editors.Values)
            {
                if (Editor.TryGetShellHost(HostId, out Host) && Host is not null)
                {
                    return true;
                }
            }
        }
        Host = null;
        return false;
    }

    internal bool TryGetRetainedElementHostAndRect(
        string RootId,
        string ElementId,
        out string? HostId,
        out UiRect Bounds)
    {
        foreach (var Editor in Editors.Values)
        {
            if (string.Equals(Editor.RootId, RootId, StringComparison.Ordinal))
            {
                return Editor.TryGetRetainedElementHostAndRect(ElementId, out HostId, out Bounds);
            }
        }
        HostId = null;
        Bounds = default;
        return false;
    }

    internal bool TryGetRetainedElementRectInHost(
        string HostId,
        string ElementId,
        out UiRect Bounds)
    {
        if (!string.IsNullOrWhiteSpace(HostId))
        {
            foreach (var Editor in Editors.Values)
            {
                if (Editor.TryGetRetainedElementRectInHost(HostId, ElementId, out Bounds))
                {
                    return true;
                }
            }
        }
        Bounds = default;
        return false;
    }

    internal bool TryGetFloatingElementRect(string RootId, string ElementId, out SharpEngine.UI.UiRect Bounds)
    {
        string? _;
        return TryGetFloatingHostForElement(RootId, ElementId, out _, out Bounds);
    }

    internal bool TryGetFloatingHostForElement(string RootId, string ElementId, out string? HostId, out SharpEngine.UI.UiRect Bounds)
    {
        foreach (var Editor in Editors.Values)
        {
            if (Editor.RootId == RootId)
            {
                return Editor.TryGetFloatingHostForElement(ElementId, out HostId, out Bounds);
            }
        }
        HostId = null;
        Bounds = default;
        return false;
    }

    internal void RefreshEditorChrome(string RootId)
    {
        EnsureOwnerThread();
        foreach (var Editor in Editors.Values)
        {
            if (string.Equals(Editor.RootId, RootId, StringComparison.Ordinal))
            {
                Editor.RefreshChromeAfterRetainedInput();
                return;
            }
        }
    }

    public IReadOnlyList<EditorAssetOpener> Openers => Entries.ToArray();
    public EditorAssetOpenResult? LastResult { get; private set; }

    public IDisposable Register(EditorAssetOpener Opener)
    {
        EnsureOwnerThread();
        ArgumentNullException.ThrowIfNull(Opener);
        if (Entries.Any(Entry => string.Equals(Entry.Id, Opener.Id, StringComparison.OrdinalIgnoreCase)))
        {
            throw new InvalidOperationException($"Asset opener '{Opener.Id}' is already registered");
        }

        Entries.Add(Opener);
        return new EditorRegistration(() =>
        {
            EnsureOwnerThread();
            Entries.Remove(Opener);
            foreach (var Editor in Editors.Values.Where(Editor =>
                Editor.OpenerId.Equals(Opener.Id,
                    StringComparison.OrdinalIgnoreCase)).ToArray())
            {
                Close(Editor);
            }
        });
    }

    public EditorAssetOpener? Resolve(AssetDescriptor Asset)
    {
        return Entries.AsEnumerable().Reverse()
            .Where(Entry => (string.Equals(Entry.AssetType, Asset.Type,
                    StringComparison.OrdinalIgnoreCase) || Entry.AssetType == "*") &&
                (Entry.CanOpen is null || Entry.CanOpen(Asset)) &&
                (Entry.AssetId is null || string.Equals(Entry.AssetId, Asset.Id, StringComparison.OrdinalIgnoreCase)))
            .OrderByDescending(Entry => Entry.AssetId is not null)
            .ThenByDescending(Entry => Entry.AssetType != "*")
            .ThenByDescending(Entry => Entry.Priority).FirstOrDefault();
    }

    internal EditorAssetOpenResult Open(string AssetId)
    {
        EnsureOwnerThread();
        var Asset = Runtime.Assets?.Find(AssetId);
        if (Asset is null)
        {
            return Complete(false, "ASSET_NOT_FOUND", AssetId, null, "Asset was not found");
        }
        try
        {
            return OpenDocument(Asset, Runtime.Assets!.ResolvePath(Asset), false);
        }
        catch (InvalidDataException Error)
        {
            return Complete(false, "ASSET_OPEN_FAILED", Asset.Id, null, Error.Message);
        }
    }

    internal EditorAssetOpenResult? OpenSourceFile(ContentManager Manager)
    {
        EnsureOwnerThread();
        var Preview = Manager.SelectedSourcePreview();
        return Preview is null ? null : OpenDocument(Preview.Value.Asset, Preview.Value.Path, true);
    }

    private EditorAssetOpenResult OpenDocument(AssetDescriptor Asset, string? Path, bool IsSourceFile)
    {
        var Opener = Resolve(Asset);
        if (Opener is null)
        {
            return Complete(false, "ASSET_OPENER_UNAVAILABLE", Asset.Id, null,
                $"No editor tool is registered for {Asset.Type}");
        }

        try
        {
            if (Path is null || !File.Exists(Path))
            {
                return Complete(false, "ASSET_FILE_MISSING", Asset.Id, Opener.Id, "Asset file is missing");
            }

            if (Editors.TryGetValue(Asset.Id, out var Existing))
            {
                Existing.Focus();
                return Complete(true, "ASSET_EDITOR_REUSED", Asset.Id, Opener.Id,
                    $"Focused {Asset.Name}");
            }

            var RootId = AssetEditorHost.CreateRootId(Asset.Id);
            var Context = new EditorAssetOpenContext(Runtime, Asset, Path, Opener.EditorId,
                RootId, IsSourceFile);
            if (Opener.Create is not null)
            {
                var Instance = Opener.Create(Context);
                if (!Instance.Asset.Id.Equals(Asset.Id, StringComparison.OrdinalIgnoreCase) ||
                    !Instance.EditorId.Equals(Opener.EditorId, StringComparison.OrdinalIgnoreCase))
                {
                    Instance.Dispose();
                    throw new InvalidOperationException(
                        "Asset editor instance identity does not match its opener context");
                }

                var Host = new AssetEditorHost(Runtime, Opener, Instance, RootId, Close);
                Editors.Add(Asset.Id, Host);
                try
                {
                    Host.Open();
                }
                catch
                {
                    Editors.Remove(Asset.Id);
                    Host.Dispose();
                    throw;
                }
            }
            else
            {
                Opener.Open!(Context);
            }
            return Complete(true, "ASSET_OPENED", Asset.Id, Opener.Id,
                $"Opened {Asset.Name}");
        }
        catch (EditorAssetOpenCanceledException Error)
        {
            return Complete(false, "ASSET_OPEN_CANCELLED", Asset.Id, Opener.Id,
                Error.Message);
        }
        catch (Exception Error)
        {
            SharpLog.Error("AssetEditor", $"Asset opener '{Opener.Id}' failed for {Asset.Id}", Error);
            return Complete(false, "ASSET_OPEN_FAILED", Asset.Id, Opener.Id,
                $"Could not open {Asset.Name}: {Error.Message}");
        }
    }

    internal object Describe()
    {
        return new
        {
            schemaVersion = 2,
            lastResult = LastResult,
            openers = Entries.Select(Entry => new
            {
                id = Entry.Id,
                editorId = Entry.EditorId,
                assetType = Entry.AssetType,
                assetId = Entry.AssetId,
                priority = Entry.Priority,
                state = ReadState(Entry),
            }).ToArray(),
            editors = Editors.Values.OrderBy(Editor => Editor.AssetId,
                StringComparer.OrdinalIgnoreCase).Select(Editor => Editor.Describe()).ToArray(),
        };
    }

    internal IReadOnlyList<JsonObject> DescribeShortcutScopes() => Editors.Values
        .OrderBy(Editor => Editor.AssetId, StringComparer.OrdinalIgnoreCase)
        .Select(Editor => Editor.DescribeShortcutScope()).ToArray();

    internal bool TryHandleHostAction(string HostId, string Action)
    {
        EnsureOwnerThread();
        foreach (var Editor in Editors.Values.ToArray())
        {
            if (Editor.TryHandleAction(HostId, Action))
            {
                return true;
            }
        }

        return false;
    }

    internal void Update(float DeltaSeconds)
    {
        EnsureOwnerThread();
        foreach (var Editor in Editors.Values.ToArray())
        {
            Editor.Update(DeltaSeconds);
        }
    }

    internal bool ConfirmCloseAll()
    {
        EnsureOwnerThread();
        foreach (var Editor in Editors.Values.OrderBy(Editor => Editor.AssetId,
            StringComparer.OrdinalIgnoreCase))
        {
            if (!Editor.ConfirmClose())
            {
                return false;
            }
        }

        return true;
    }

    internal IReadOnlyList<JsonObject> DescribeEditors(string EditorId)
    {
        EnsureOwnerThread();
        return Editors.Values.Where(Editor => Editor.Instance.EditorId.Equals(EditorId,
                StringComparison.OrdinalIgnoreCase))
            .OrderBy(Editor => Editor.AssetId, StringComparer.OrdinalIgnoreCase)
            .Select(Editor => Editor.Describe().DeepClone().AsObject()).ToArray();
    }

    /// <summary>True when an open document for this asset still has unsaved changes, which a
    /// deletion must never discard silently.</summary>
    internal bool IsDirty(string AssetId)
    {
        EnsureOwnerThread();
        return Editors.TryGetValue(AssetId, out var Editor) && Editor.Instance.IsDirty;
    }

    /// <summary>Withdraws the editor for an asset whose manifest record is being removed. The
    /// caller has already established that the document has no unsaved changes.</summary>
    internal bool CloseAsset(string AssetId)
    {
        EnsureOwnerThread();
        if (!Editors.Remove(AssetId, out var Editor))
        {
            return false;
        }
        Editor.Dispose();
        return true;
    }

    internal void Clear()
    {
        foreach (var Editor in Editors.Values.ToArray())
        {
            Editor.Dispose();
        }

        Entries.Clear();
        Editors.Clear();
    }

    private void Close(AssetEditorHost Editor)
    {
        Editors.Remove(Editor.AssetId);
        Editor.Dispose();
    }

    private static JsonObject? ReadState(EditorAssetOpener Entry)
    {
        try
        {
            return Entry.GetState?.Invoke().DeepClone().AsObject();
        }
        catch (Exception Error)
        {
            SharpLog.Error("AssetEditor", $"Asset tool '{Entry.Id}' snapshot failed", Error);
            return new JsonObject
            {
                ["schemaVersion"] = 1,
                ["code"] = "ASSET_TOOL_SNAPSHOT_FAILED",
            };
        }
    }

    private EditorAssetOpenResult Complete(bool Success, string Code, string AssetId,
        string? OpenerId, string Message)
    {
        LastResult = new EditorAssetOpenResult(Success, Code, AssetId, OpenerId, Message);
        if (!Success)
        {
            Runtime.SetStatusFromExtension($"[{Code}] {Message}");
        }
        return LastResult;
    }

    private void EnsureOwnerThread()
    {
        if (Environment.CurrentManagedThreadId != OwnerThreadId)
        {
            throw new InvalidOperationException("Asset opening and registration must use the editor thread");
        }
    }
}

public sealed partial class EditorRuntime
{
    public EditorAssetOpenResult OpenAsset(string AssetId)
    {
        return AssetOpeners.Open(AssetId);
    }

    public void ShowPane(string PaneId)
    {
        if (_layout is null || (!EditorPaneIds.IsBuiltIn(PaneId) && !IsDynamicPaneRegistered(PaneId)))
        {
            throw new ArgumentException($"Unknown editor pane '{PaneId}'", nameof(PaneId));
        }
        if (!IsPaneVisible(PaneId))
        {
            ApplyLayout(new EditorLayoutCommand(EditorLayoutCommandKind.ReopenAsFloating, PaneId));
        }

        var Location = FindPaneGroup(PaneId);
        if (Location.GroupId is not null)
        {
            ApplyLayout(new EditorLayoutCommand(EditorLayoutCommandKind.ActivateTab,
                PaneId, TargetGroupId: Location.GroupId, TargetHostId: Location.HostId));
        }
    }
}
