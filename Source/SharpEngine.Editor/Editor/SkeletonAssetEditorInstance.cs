using System.Globalization;
using System.Numerics;
using System.Text;
using System.Text.Json.Nodes;
using SharpEngine.Animation;
using SharpEngine.Editor.Layout;
using SharpEngine.UI;

namespace SharpEngine.Editor;

internal sealed partial class SkeletonAssetEditorInstance : IAssetEditorInstance, IAssetEditorLivePreview
{
    private readonly EditorAssetOpenContext Context;
    private readonly JsonAssetAuthoringDocument Document;
    private readonly AssetPreviewWorld PreviewWorld;
    private readonly WorldPreview Preview;
    private readonly AssetEditorRetainedPaneSet RetainedPanes;
    private readonly TreeViewWidget SkeletonTree;
    private readonly HashSet<string> CollapsedTreeNodes = new(StringComparer.Ordinal);
    private readonly Dictionary<string, string> SocketPreviewMeshes = new(StringComparer.Ordinal);
    private SkeletonAsset Skeleton = null!;
    private SkeletalMeshAsset? PreviewMesh;
    private bool HasFramed;
    private string? FramedMeshId;

    public SkeletonAssetEditorInstance(EditorAssetOpenContext Context)
    {
        this.Context = Context;
        PreviewWorld = new AssetPreviewWorld(Context.Runtime.Components ??
            throw new InvalidOperationException("Component registry is unavailable"), "skeleton-preview:" + Context.Asset.Id);
        Preview = new WorldPreview(PreviewWorld.World, Context.Runtime.Assets, "skeletonPreviewViewport", "asset-skeleton-preview");
        Preview.Viewport.PointerInput = true;
        Preview.Content.Overlay = DecoratePreview;

        Document = new JsonAssetAuthoringDocument(Context.Asset, Context.Path,
            Validate);
        RefreshAsset();

        SkeletonTree = new TreeViewWidget
        {
            Id = "skeletonTree",
            Style = AssetEditorRetainedUi.TreeViewStyle,
            EmptyText = "No skeleton nodes",
            Slot = new UiLayoutSlot
            {
                Width = UiAxisSize.Fill(),
                Height = UiAxisSize.Fill(),
                ClipContent = true,
            },
        };
        SkeletonTree.RowSelected += HandleTreeRowSelected;
        SkeletonTree.RowToggled += HandleTreeRowToggled;

        RetainedPanes = new AssetEditorRetainedPaneSet(Context, "skeleton-editor", HandleAfterRetainedInput);
        RetainedPanes.RegisterPane("tree", BuildTreeSignature, RebuildTreePane, 640.0f, 220.0f);
        RetainedPanes.RegisterPane("details", BuildDetailsSignature, RebuildDetailsPane, 340.0f, 540.0f);
        RetainedPanes.RegisterPane("source", BuildSourceSignature, RebuildSourcePane, 640.0f, 240.0f);
        RetainedPanes.RegisterPane("diagnostics", BuildDiagnosticsSignature, RebuildDiagnosticsPane, 640.0f, 220.0f);
        RetainedPanes.SyncAll(Force: true);
    }

    internal UiHost? GetPaneUiHost(string PaneId)
    {
        return RetainedPanes.GetHost(PaneId);
    }

    public SharpEngine.Assets.AssetDescriptor Asset => Context.Asset;
    public string EditorId => "skeleton-editor";
    public string Title => Asset.Name;
    public string PrimaryPaneId => "preview";
    public bool IsDirty => Document.IsDirty;
    public bool IsReadOnly => Document.IsReadOnly;
    public IReadOnlyList<AssetEditorPaneDefinition> Panes { get; } =
    [
        new("preview", "Preview", false),
        new("tree", "Skeleton Tree"),
        new("details", "Details"),
        new("source", "Source"),
        new("diagnostics", "Diagnostics"),
    ];
    public IReadOnlyList<AssetEditorCommandDefinition> Commands { get; } =
    [
        new("undo", "Undo", "Edit", 100, "reset", true),
        new("redo", "Redo", "Edit", 110, "reset", true),
        new("add-socket", "Add Socket", "Skeleton", 200, "add", true),
        new("add-virtual-bone", "Add Virtual Bone", "Skeleton", 210, "add", true),
        new("duplicate", "Duplicate Selected", "Skeleton", 220, "copy", false),
        new("remove", "Remove Selected", "Skeleton", 230, "delete", false),
        new("move", "Move", "Socket", 300, null, true, "Drag a Socket axis to move"),
        new("rotate", "Rotate", "Socket", 310, null, true, "Drag a Socket ring to rotate"),
        new("scale", "Scale", "Socket", 320, null, true, "Drag a Socket box to scale"),
    ];

    public EditorLayoutDocument CreateDefaultLayout() =>
        AssetEditorInstanceUtilities.CreatePreviewLayout("preview", "details",
            "tree", "source", "diagnostics");

    public bool CanExecuteCommand(string CommandId)
    {
        return CommandId switch
        {
            "undo" => !IsReadOnly && Document.CanUndo,
            "redo" => !IsReadOnly && Document.CanRedo,
            "add-socket" or "add-virtual-bone" => !IsReadOnly,
            "duplicate" or "remove" => !IsReadOnly && SelectedKind != "bone",
            "move" or "rotate" or "scale" => !IsReadOnly && SelectedKind == "socket",
            _ => false,
        };
    }

    public void ExecuteCommand(string CommandId)
    {
        CancelGizmoDrag();
        if (CommandId is "move" or "rotate" or "scale")
        {
            GizmoTool = CommandId;
            InteractionRevision++;
            return;
        }
        if (CommandId is not ("undo" or "redo"))
        {
            HandleRigAction(CommandId);
            return;
        }
        var Changed = CommandId == "undo" ? Document.Undo() :
            CommandId == "redo" && Document.Redo();
        if (Changed)
        {
            Diagnostic = string.Empty;
            RefreshAsset();
            RetainedPanes.SyncAll();
        }
    }

    public bool TryHandleAction(string Action)
    {
        if (TryHandleGizmoAction(Action))
        {
            return true;
        }
        if (Action == "ui.viewport3d:skeletonPreviewViewport:focus")
        {
            CancelGizmoDrag();
            FramePreview();
            return true;
        }
        if (Preview.Viewport.TryHandleAction(Action))
        {
            CancelGizmoDrag();
            return true;
        }
        const string TreePrefix = "editor.skeleton-tree-toggle:";
        if (Action.StartsWith(TreePrefix, StringComparison.Ordinal))
        {
            ToggleTreeNode(Action[TreePrefix.Length..]);
            return true;
        }
        const string RigPrefix = "editor.skeleton:";
        if (Action.StartsWith(RigPrefix, StringComparison.Ordinal))
        {
            InvokeRigAction(Action[RigPrefix.Length..]);
            return true;
        }
        const string SocketPreviewPrefix = "editor.skeleton-socket-preview:";
        if (Action.StartsWith(SocketPreviewPrefix, StringComparison.Ordinal))
        {
            var Payload = Action[SocketPreviewPrefix.Length..];
            var Separator = Payload.IndexOf(':');
            if (Separator <= 0)
            {
                return true;
            }
            var SocketId = Uri.UnescapeDataString(Payload[..Separator]);
            var MeshAssetId = Payload[(Separator + 1)..];
            ApplySocketPreviewMesh(SocketId, MeshAssetId);
            return true;
        }
        const string Prefix = "editor.skeleton-preview-mesh:";
        if (!Action.StartsWith(Prefix, StringComparison.Ordinal))
        {
            return false;
        }

        ApplyPreviewMesh(Action[Prefix.Length..]);
        return true;
    }

    public string BuildPaneMarkup(string PaneId)
    {
        return PaneId switch
        {
            "preview" => Preview.Viewport.BuildMarkup(Skeleton.Name + " · Socket " + GizmoTool + " · Esc cancels drag"),
            "tree" => RetainedPanes.BuildViewportMarkup("tree"),
            "details" => RetainedPanes.BuildViewportMarkup("details"),
            "source" => RetainedPanes.BuildViewportMarkup("source"),
            "diagnostics" => RetainedPanes.BuildViewportMarkup("diagnostics"),
            _ => string.Empty,
        };
    }

    public void Save()
    {
        CancelGizmoDrag();
        EditRig("schema-upgrade", _ =>
        {
        }, DeferSync: true);
        Document.Save();
        InteractionRevision++;
        SharpEngine.World.SceneRenderer.InvalidateAssets(Context.Runtime.Assets ??
            throw new InvalidOperationException("Asset registry is unavailable"));
        RefreshAsset();
        RetainedPanes.SyncAll();
    }

    public void Update(float DeltaSeconds)
    {
        Preview.Viewport.Render(Context);
        RetainedPanes.UpdateAll(DeltaSeconds);
    }

    public JsonObject Describe()
    {
        return new JsonObject
        {
            ["schemaVersion"] = 3,
            ["stateRevision"] = Document.Revision + InteractionRevision +
                Preview.Viewport.Describe()["stateRevision"]!.GetValue<ulong>(),
            ["assetId"] = Asset.Id,
            ["editorRootId"] = Context.EditorRootId,
            ["dirty"] = IsDirty,
            ["readOnly"] = IsReadOnly,
            ["documentRevision"] = Document.Revision,
            ["savepointRevision"] = Document.SavepointRevision,
            ["previewWorld"] = PreviewWorld.Describe(),
            ["viewport"] = Preview.Viewport.Describe(),
            ["boneCount"] = Skeleton.Bones.Count,
            ["previewMeshId"] = Skeleton.PreviewMeshId,
            ["previewMeshAvailable"] = PreviewMesh is not null,
            ["selectedKind"] = SelectedKind,
            ["selectedId"] = SelectedId,
            ["socketPreviewMeshes"] = AssetEditorInstanceUtilities.DescribeSocketPreviewMeshes(SocketPreviewMeshes),
            ["collapsedTreeKeys"] = new JsonArray(CollapsedTreeNodes.Order(StringComparer.Ordinal).Select(Key => (JsonNode)Key).ToArray()),
            ["diagnostic"] = Diagnostic,
            ["document"] = Skeleton.ToJson(),
            ["rigPose"] = new SkeletonRigPose(Skeleton).ToJson(),
            ["gizmo"] = DescribeGizmo(),
        };
    }

    public void Dispose()
    {
        CancelGizmoDrag();
        RetainedPanes.Dispose();
    }

    private void Validate(JsonObject Root)
    {
        var Value = SkeletonAsset.Parse(Root.ToJsonString(), Context.Path);
        if (!Value.AssetId.Equals(Asset.Id, StringComparison.OrdinalIgnoreCase))
        {
            throw new InvalidDataException("Skeleton assetId does not match the manifest");
        }
        ResolvePreviewMesh(Value, true);
    }

    private void RefreshAsset()
    {
        Skeleton = SkeletonAsset.Parse(Document.Snapshot.ToJsonString(), Context.Path);
        EnsureSelection();
        var ValidSocketIds = Skeleton.Sockets.Select(Socket => Socket.SocketId).ToHashSet(StringComparer.Ordinal);
        foreach (var Key in SocketPreviewMeshes.Keys.Where(Key => !ValidSocketIds.Contains(Key)).ToArray())
        {
            SocketPreviewMeshes.Remove(Key);
        }
        PreviewMesh = ResolvePreviewMesh(Skeleton, false);
        if (PreviewMesh is null)
        {
            PreviewWorld.SetSkeleton(Skeleton);
        }
        else
        {
            PreviewWorld.SetMesh(PreviewMesh.AssetId, "engine.skeletal-mesh", PreviewMesh.DefaultMaterial, PreviewMesh, Skeleton);
        }
        SyncSocketPreviewAttachments();
        if (!HasFramed || FramedMeshId != PreviewMesh?.AssetId)
        {
            FramePreview();
        }
    }

    private void SyncSocketPreviewAttachments()
    {
        var Pose = new SkeletonRigPose(GizmoCandidate ?? Skeleton);
        PreviewWorld.SetSocketAttachments(SocketPreviewMeshes, Pose.SocketModelMatrices);
    }

    private void FramePreview()
    {
        var MeshPositions = PreviewMesh?.Positions.Select(Position => new Vector3(Position.X, Position.Y, Position.Z)) ?? [];
        Preview.Viewport.Frame(MeshPositions.Concat(PreviewWorld.SkeletonPositions));
        HasFramed = true;
        FramedMeshId = PreviewMesh?.AssetId;
    }

    private SkeletalMeshAsset? ResolvePreviewMesh(SkeletonAsset Value, bool ValidateOnly)
    {
        if (Value.PreviewMeshId is null)
        {
            return null;
        }
        var Assets = Context.Runtime.Assets ?? throw new InvalidOperationException(
            "Asset registry is unavailable");
        var Mesh = SkeletalMeshContent.Load(Assets, Value.PreviewMeshId);
        if (!Mesh.SkeletonId.Equals(Value.AssetId, StringComparison.OrdinalIgnoreCase))
        {
            throw new InvalidDataException(
                $"Preview mesh '{Mesh.AssetId}' uses skeleton '{Mesh.SkeletonId}'");
        }
        return ValidateOnly ? null : Mesh;
    }

    private void HandleAfterRetainedInput()
    {
        EnsureSelection();
        RetainedPanes.SyncAll();
    }

    private void HandleTreeRowSelected(UiTreeRow Row)
    {
        const string RigPrefix = "editor.skeleton:";
        if (Row.SelectAction.StartsWith(RigPrefix, StringComparison.Ordinal))
        {
            InvokeRigAction(Row.SelectAction[RigPrefix.Length..]);
        }
    }

    private void HandleTreeRowToggled(UiTreeRow Row)
    {
        ToggleTreeNode(Row.Key);
    }

    private void ToggleTreeNode(string Key)
    {
        if (!CollapsedTreeNodes.Remove(Key))
        {
            CollapsedTreeNodes.Add(Key);
        }
        InteractionRevision++;
        RetainedPanes.SyncPane("tree");
    }

    private void InvokeRigAction(string Operation)
    {
        CancelGizmoDrag();
        InteractionRevision++;
        HandleRigAction(Operation);
    }

    private void ApplyPreviewMesh(string RawValue)
    {
        var Value = (RawValue ?? string.Empty).Trim();
        CancelGizmoDrag();
        EditRig("preview-mesh", Root =>
        {
            Root["previewMeshId"] = Value.Length == 0 ? null : Value;
        });
    }

    private void ApplySocketPreviewMesh(string SocketId, string MeshAssetId)
    {
        CancelGizmoDrag();
        InteractionRevision++;
        var SocketExists = Skeleton.Sockets.Any(Socket => Socket.SocketId == SocketId);
        var Updated = AssetEditorInstanceUtilities.TryUpdateSocketPreviewMesh(
            SocketPreviewMeshes, SocketId, MeshAssetId, SocketExists, Context.Runtime.Assets,
            "SKELETON_SOCKET_PREVIEW", out var PreviewDiagnostic);
        Diagnostic = PreviewDiagnostic;
        if (Updated)
        {
            SyncSocketPreviewAttachments();
            RetainedPanes.SyncAll();
        }
        else
        {
            if (Diagnostic.Length != 0)
            {
                Context.SetStatus(Diagnostic);
            }
            RetainedPanes.SyncPane("details", Force: true);
            RetainedPanes.SyncPane("diagnostics");
        }
    }

    private string BuildTreeSignature()
    {
        var Builder = new StringBuilder(128);
        Builder.Append(Document.Revision.ToString(CultureInfo.InvariantCulture))
            .Append('|')
            .Append(SelectedKind)
            .Append('|')
            .Append(SelectedId);
        foreach (var Key in CollapsedTreeNodes.Order(StringComparer.Ordinal))
        {
            Builder.Append('|').Append(Key);
        }
        return Builder.ToString();
    }

    private string BuildDetailsSignature()
    {
        var PreviewMeshOptionCount = CountStaticMeshPreviewAssets();
        var SocketPreviewId = SelectedKind == "socket"
            ? (SocketPreviewMeshes.GetValueOrDefault(SelectedId) ?? string.Empty)
            : string.Empty;
        return string.Concat(
            Document.Revision.ToString(CultureInfo.InvariantCulture), "|",
            IsReadOnly ? "1" : "0", "|",
            SelectedKind, "|",
            SelectedId, "|",
            Diagnostic, "|",
            SocketPreviewId, "|",
            PreviewMeshOptionCount.ToString(CultureInfo.InvariantCulture));
    }

    private string BuildSourceSignature()
    {
        return Document.Revision.ToString(CultureInfo.InvariantCulture);
    }

    private string BuildDiagnosticsSignature()
    {
        return Diagnostic;
    }

    private int CountStaticMeshPreviewAssets()
    {
        var Assets = Context.Runtime.Assets?.Assets;
        if (Assets is null)
        {
            return 0;
        }
        var Count = 0;
        foreach (var Descriptor in Assets)
        {
            if (Descriptor.Exists &&
                (Descriptor.Type.Equals("StaticMesh", StringComparison.OrdinalIgnoreCase) ||
                    Descriptor.Type.Equals("Mesh", StringComparison.OrdinalIgnoreCase)))
            {
                Count++;
            }
        }
        return Count;
    }

    private void RebuildTreePane(UiHost Host)
    {
        var Entries = Skeleton.Bones.Select(Bone => (Id: Bone.BoneId, Parent: Bone.ParentBoneId, Bone.Name, Kind: "bone"))
            .Concat(Skeleton.VirtualBones.Select(Bone => (Id: Bone.BoneId, Parent: (string?)Bone.SourceBoneId, Bone.Name, Kind: "virtual")))
            .Concat(Skeleton.Sockets.Select(Socket => (Id: Socket.SocketId, Parent: (string?)Socket.ParentBoneId, Socket.Name, Kind: "socket")))
            .ToArray();
        var Nodes = Entries.Select(Entry => new UiTreeNode(Entry.Id, Entry.Parent)).ToArray();
        var ById = Entries.ToDictionary(Entry => Entry.Id, StringComparer.Ordinal);
        var Projected = UiTreeProjection.Visible(Nodes, CollapsedTreeNodes);
        var Rows = new UiTreeRow[Projected.Count];
        for (var Index = 0; Index < Projected.Count; Index++)
        {
            var Node = Projected[Index];
            var Entry = ById[Node.Key];
            Rows[Index] = new UiTreeRow(
                Key: Node.Key,
                Name: Entry.Name,
                Detail: Entry.Kind + " / " + Entry.Id,
                Icon: EditorResourceUris.IconSource(Entry.Kind == "socket" ? "move" : "mesh"),
                Depth: Node.Depth,
                Selected: string.Equals(SelectedKind, Entry.Kind, StringComparison.Ordinal) &&
                    string.Equals(SelectedId, Entry.Id, StringComparison.Ordinal),
                HasChildren: Node.HasChildren,
                Expanded: Node.Expanded,
                SelectAction: "editor.skeleton:select:" + Entry.Kind + ":" + Entry.Id,
                ToggleAction: "editor.skeleton-tree-toggle:" + Entry.Id,
                ElementId: "skeletonNode-" + Entry.Id,
                ToggleId: "skeletonToggle-" + Entry.Id);
        }
        SkeletonTree.SetRows(Rows);
        if (!ReferenceEquals(Host.Root, SkeletonTree))
        {
            Host.Root = SkeletonTree;
        }
    }

    private void RebuildDetailsPane(UiHost Host)
    {
        var (Scroll, Content) = AssetEditorRetainedUi.CreateScrollRoot("skeletonDetails");

        var (AssetCard, AssetBody) = AssetEditorRetainedUi.CreateSectionCard(
            "Skeleton",
            IsReadOnly ? "Read-Only" : null);
        AssetBody.AddChild(AssetEditorRetainedUi.CreateReadOnlyFieldRow(
            "Asset ID",
            Asset.Id));
        AssetBody.AddChild(AssetEditorRetainedUi.CreateReadOnlyFieldRow(
            "Bones",
            Skeleton.Bones.Count.ToString(CultureInfo.InvariantCulture)));
        AssetBody.AddChild(AssetEditorRetainedUi.CreateTextFieldRow(
            "Preview Mesh",
            Skeleton.PreviewMeshId ?? string.Empty,
            IsReadOnly,
            ApplyPreviewMesh,
            "skeletonField-previewMesh",
            "Compatible SkeletalMesh asset URI",
            "editor.skeleton-preview-mesh:"));
        Content.AddChild(AssetCard);

        BuildRigDetails(Content);
        Host.Root = Scroll;
    }

    private void RebuildSourcePane(UiHost Host)
    {
        Host.Root = AssetEditorRetainedUi.BuildSourceViewRoot(Document.Source);
    }

    private void RebuildDiagnosticsPane(UiHost Host)
    {
        IReadOnlyList<AssetDocumentDiagnostic> Items;
        if (Diagnostic.Length == 0)
        {
            Items = Array.Empty<AssetDocumentDiagnostic>();
        }
        else
        {
            Items =
            [
                new AssetDocumentDiagnostic("error", "SKELETON_AUTHORING_INVALID", Diagnostic),
            ];
        }
        Host.Root = AssetEditorRetainedUi.BuildDiagnosticsViewRoot(Items);
    }
}
