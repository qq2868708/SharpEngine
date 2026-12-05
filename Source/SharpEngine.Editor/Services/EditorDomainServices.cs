using System.Text.Json.Nodes;
using SharpEngine.Assets;
using SharpEngine.Components;
using SharpEngine.UI;
using SharpEngine.World;

namespace SharpEngine.Editor;

/// <summary>Decoupled editor selection domain service exposed to extensions and asset editors.</summary>
public interface IEditorSelectionService
{
    EditorSelection Current
    {
        get;
    }

    string? SelectedEntityId
    {
        get;
    }

    WorldEntity? SelectedEntity
    {
        get;
    }

    AssetDescriptor? SelectedAsset
    {
        get;
    }

    string? SelectedFolderPath
    {
        get;
    }

    void SelectEntity(string? EntityId);

    void SelectScene();

    void SelectAsset(string AssetId);
}

/// <summary>Decoupled world authoring mutation service hiding internal editor runtime state.</summary>
public interface IWorldAuthoringService
{
    WorldDocument? World
    {
        get;
    }

    ulong DocumentRevision
    {
        get;
    }

    bool IsDirty
    {
        get;
    }

    bool CanAuthor
    {
        get;
    }

    WorldEditResult EditWorld(
        string Kind,
        ulong ExpectedRevision,
        Action<SceneData> Edit,
        string[] AffectedEntityIds);

    WorldEditResult ReparentEntity(WorldReparentRequest Request);

    JsonObject CreateEntity(string Name = "Entity", string? ParentId = null);

    JsonObject DestroyEntity(string EntityId);

    JsonObject AddComponent(string EntityId, string TypeId, JsonObject? State = null);

    JsonObject RemoveComponent(string EntityId, string ComponentId);

    JsonObject PatchComponent(string EntityId, string ComponentId, JsonObject Patch);

    bool Undo();

    bool Redo();

    bool SaveWorld();
}

/// <summary>Decoupled play-in-editor simulation control service.</summary>
public interface IEditorPlayService
{
    EditorPlayState State
    {
        get;
    }

    bool CanPlay
    {
        get;
    }

    void Play();

    void Pause();

    void Stop();

    void Step();
}

/// <summary>Context passed to a retained-UI dockable pane extension.</summary>
public sealed class EditorPaneContext
{
    internal EditorPaneContext(
        string PaneId,
        string SlotId,
        UiHost CanvasHost,
        EditorContext Editor,
        IEditorSelectionService Selection,
        IWorldAuthoringService WorldAuthoring,
        IEditorPlayService Play,
        AssetRegistry? Assets)
    {
        this.PaneId = PaneId;
        this.SlotId = SlotId;
        this.CanvasHost = CanvasHost;
        this.Editor = Editor;
        this.Selection = Selection;
        this.WorldAuthoring = WorldAuthoring;
        this.Play = Play;
        this.Assets = Assets;
    }

    public string PaneId
    {
        get;
    }

    public string SlotId
    {
        get;
    }

    public UiHost CanvasHost
    {
        get;
    }

    public EditorContext Editor
    {
        get;
    }

    public IEditorSelectionService Selection
    {
        get;
    }

    public IWorldAuthoringService WorldAuthoring
    {
        get;
    }

    public IEditorPlayService Play
    {
        get;
    }

    public AssetRegistry? Assets
    {
        get;
    }
}

/// <summary>Dockable retained-UI pane contributed by an editor module or project plugin.</summary>
public interface IEditorPaneExtension
{
    string PaneId
    {
        get;
    }

    string Title
    {
        get;
    }

    bool DefaultVisible
    {
        get
        {
            return false;
        }
    }

    UiWidget BuildRoot(EditorPaneContext Context);

    void Tick(EditorPaneContext Context, float DeltaSeconds)
    {
    }

    void OnClosed(EditorPaneContext Context)
    {
    }
}

/// <summary>Decoupled dock layout and dynamic pane registration service.</summary>
public interface IEditorDockService
{
    bool IsPaneVisible(string PaneId);

    void ShowPane(string PaneId);

    void HidePane(string PaneId);

    IDisposable RegisterPane(IEditorPaneExtension Extension);
}

/// <summary>Corner anchor for viewport retained-UI overlays.</summary>
public enum EditorViewportOverlayAnchor
{
    TopLeft,
    TopRight,
    BottomLeft,
    BottomRight,
}

/// <summary>Context passed to a retained-UI viewport overlay extension.</summary>
public sealed class EditorViewportOverlayContext
{
    internal EditorViewportOverlayContext(
        string OverlayId,
        string SlotId,
        UiHost CanvasHost,
        EditorContext Editor,
        IEditorSelectionService Selection,
        IWorldAuthoringService WorldAuthoring,
        IEditorPlayService Play)
    {
        this.OverlayId = OverlayId;
        this.SlotId = SlotId;
        this.CanvasHost = CanvasHost;
        this.Editor = Editor;
        this.Selection = Selection;
        this.WorldAuthoring = WorldAuthoring;
        this.Play = Play;
    }

    public string OverlayId
    {
        get;
    }

    public string SlotId
    {
        get;
    }

    public UiHost CanvasHost
    {
        get;
    }

    public EditorContext Editor
    {
        get;
    }

    public IEditorSelectionService Selection
    {
        get;
    }

    public IWorldAuthoringService WorldAuthoring
    {
        get;
    }

    public IEditorPlayService Play
    {
        get;
    }
}

/// <summary>Retained-UI overlay mounted over the main 3D viewport without blocking scene picking outside its bounds.</summary>
public interface IViewportOverlayExtension
{
    string Id
    {
        get;
    }

    int Order
    {
        get
        {
            return 0;
        }
    }

    EditorViewportOverlayAnchor Anchor
    {
        get
        {
            return EditorViewportOverlayAnchor.TopRight;
        }
    }

    int Width
    {
        get
        {
            return 220;
        }
    }

    int Height
    {
        get
        {
            return 96;
        }
    }

    bool IsVisible(EditorViewportOverlayContext Context)
    {
        return true;
    }

    UiWidget BuildRoot(EditorViewportOverlayContext Context);

    void Tick(EditorViewportOverlayContext Context, float DeltaSeconds)
    {
    }
}

/// <summary>Decoupled registration service for retained-UI viewport overlays.</summary>
public interface IViewportOverlayService
{
    IDisposable RegisterOverlay(IViewportOverlayExtension Extension);
}

/// <summary>Decoupled inspector customization service supporting property drawers and component inspector extensions.</summary>
public interface IEditorInspectorService
{
    IDisposable RegisterPropertyDrawer(IPropertyDrawer Drawer);

    IDisposable RegisterComponentExtension(IComponentInspectorExtension Extension);

    void RefreshInspector();
}

internal sealed class EditorServiceHub :
    IEditorSelectionService,
    IWorldAuthoringService,
    IEditorPlayService,
    IEditorDockService,
    IViewportOverlayService,
    IEditorInspectorService
{
    private readonly EditorRuntime Runtime;

    internal EditorServiceHub(EditorRuntime Runtime)
    {
        this.Runtime = Runtime;
    }

    public EditorSelection Current
    {
        get
        {
            return Runtime.Selection;
        }
    }

    public string? SelectedEntityId
    {
        get
        {
            return Runtime.SelectedEntityId;
        }
    }

    public WorldEntity? SelectedEntity
    {
        get
        {
            return Runtime.SelectedEntity;
        }
    }

    public AssetDescriptor? SelectedAsset
    {
        get
        {
            return Runtime.SelectedAsset;
        }
    }

    public string? SelectedFolderPath
    {
        get
        {
            return Runtime.SelectedFolderPath;
        }
    }

    public void SelectEntity(string? EntityId)
    {
        if (string.IsNullOrWhiteSpace(EntityId))
        {
            Runtime.SelectSceneFromExtension();
            return;
        }
        Runtime.SelectEntityFromExtension(EntityId);
    }

    public void SelectScene()
    {
        Runtime.SelectSceneFromExtension();
    }

    public void SelectAsset(string AssetId)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(AssetId);
        Runtime.SelectAssetFromExtension(AssetId);
    }

    public WorldDocument? World
    {
        get
        {
            return Runtime.World;
        }
    }

    public ulong DocumentRevision
    {
        get
        {
            return Runtime.DocumentRevision;
        }
    }

    public bool IsDirty
    {
        get
        {
            return Runtime.IsDirty;
        }
    }

    public bool CanAuthor
    {
        get
        {
            return Runtime.PlayState == EditorPlayState.Stopped && Runtime.World is not null;
        }
    }

    public WorldEditResult EditWorld(
        string Kind,
        ulong ExpectedRevision,
        Action<SceneData> Edit,
        string[] AffectedEntityIds)
    {
        return Runtime.EditWorld(Kind, ExpectedRevision, Edit, AffectedEntityIds);
    }

    public WorldEditResult ReparentEntity(WorldReparentRequest Request)
    {
        return Runtime.ReparentEntity(Request);
    }

    public JsonObject CreateEntity(string Name = "Entity", string? ParentId = null)
    {
        var Request = BuildComponentRequest("create-entity");
        Request["name"] = string.IsNullOrWhiteSpace(Name) ? "Entity" : Name;
        if (!string.IsNullOrWhiteSpace(ParentId))
        {
            Request["parentId"] = ParentId;
        }
        return Runtime.EditComponent(Request);
    }

    public JsonObject DestroyEntity(string EntityId)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(EntityId);
        var Request = BuildComponentRequest("destroy-entity");
        Request["entityId"] = EntityId;
        return Runtime.EditComponent(Request);
    }

    public JsonObject AddComponent(string EntityId, string TypeId, JsonObject? State = null)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(EntityId);
        ArgumentException.ThrowIfNullOrWhiteSpace(TypeId);
        var Request = BuildComponentRequest("add");
        Request["entityId"] = EntityId;
        Request["typeId"] = TypeId;
        if (State is not null)
        {
            Request["state"] = State.DeepClone();
        }
        return Runtime.EditComponent(Request);
    }

    public JsonObject RemoveComponent(string EntityId, string ComponentId)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(EntityId);
        ArgumentException.ThrowIfNullOrWhiteSpace(ComponentId);
        var Request = BuildComponentRequest("remove");
        Request["entityId"] = EntityId;
        Request["componentId"] = ComponentId;
        return Runtime.EditComponent(Request);
    }

    public JsonObject PatchComponent(string EntityId, string ComponentId, JsonObject Patch)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(EntityId);
        ArgumentException.ThrowIfNullOrWhiteSpace(ComponentId);
        ArgumentNullException.ThrowIfNull(Patch);
        var Request = BuildComponentRequest("patch");
        Request["entityId"] = EntityId;
        Request["componentId"] = ComponentId;
        Request["state"] = Patch.DeepClone();
        return Runtime.EditComponent(Request);
    }

    public bool Undo()
    {
        return Runtime.UndoWorldFromExtension();
    }

    public bool Redo()
    {
        return Runtime.RedoWorldFromExtension();
    }

    public bool SaveWorld()
    {
        return Runtime.SaveWorldFromExtension();
    }

    public EditorPlayState State
    {
        get
        {
            return Runtime.PlayState;
        }
    }

    public bool CanPlay
    {
        get
        {
            return Runtime.CanPlayFromExtension && Runtime.World is not null;
        }
    }

    public void Play()
    {
        Runtime.InvokeUiAction("editor.play");
    }

    public void Pause()
    {
        Runtime.InvokeUiAction("editor.pause");
    }

    public void Stop()
    {
        Runtime.InvokeUiAction("editor.stop");
    }

    public void Step()
    {
        Runtime.StepPlayFromExtension();
    }

    public bool IsPaneVisible(string PaneId)
    {
        return Runtime.IsPaneVisibleFromExtension(PaneId);
    }

    public void ShowPane(string PaneId)
    {
        Runtime.ShowPane(PaneId);
    }

    public void HidePane(string PaneId)
    {
        Runtime.HidePane(PaneId);
    }

    public IDisposable RegisterPane(IEditorPaneExtension Extension)
    {
        return Runtime.RegisterDynamicPane(Extension);
    }

    public IDisposable RegisterOverlay(IViewportOverlayExtension Extension)
    {
        return Runtime.RegisterViewportOverlay(Extension);
    }

    public IDisposable RegisterPropertyDrawer(IPropertyDrawer Drawer)
    {
        return Runtime.PropertyInspector.RegisterPropertyDrawer(Drawer);
    }

    public IDisposable RegisterComponentExtension(IComponentInspectorExtension Extension)
    {
        return Runtime.PropertyInspector.RegisterComponentExtension(Extension);
    }

    public void RefreshInspector()
    {
        Runtime.RefreshInspectorFromExtension();
    }

    private JsonObject BuildComponentRequest(string Operation)
    {
        return new JsonObject
        {
            ["context"] = Runtime.IsRuntimeWorldActive ? "runtime" : "authoring",
            ["expectedRevision"] = Runtime.ComponentMutationRevision,
            ["operation"] = Operation,
        };
    }
}
