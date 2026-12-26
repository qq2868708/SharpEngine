using System.Globalization;
using System.Numerics;
using System.Text;
using System.Text.Json.Nodes;
using SharpEngine.Animation;
using SharpEngine.Assets;
using SharpEngine.Editor.Layout;
using SharpEngine.UI;

namespace SharpEngine.Editor;

internal sealed partial class MeshAssetEditorInstance : IAssetEditorInstance, IAssetEditorLivePreview
{
    private readonly EditorAssetOpenContext Context;
    private readonly JsonAssetAuthoringDocument Document;
    private readonly AssetPreviewWorld PreviewWorld;
    private readonly WorldPreview Preview;
    private readonly Dictionary<string, string> SocketPreviewMeshes = new(StringComparer.Ordinal);
    private readonly AssetEditorRetainedPaneSet RetainedPanes;
    private readonly TreeViewWidget? SocketTreeWidget;
    private readonly TreeViewWidget? BoneTreeWidget;
    private StaticMeshAsset? StaticMesh;
    private SkeletalMeshAsset? SkeletalMesh;

    private bool HasFramed;

    public MeshAssetEditorInstance(EditorAssetOpenContext Context)
    {
        this.Context = Context;
        PreviewWorld = new AssetPreviewWorld(Context.Runtime.Components ??
            throw new InvalidOperationException("Component registry is unavailable"), "mesh-preview:" + Context.Asset.Id);
        Preview = new WorldPreview(PreviewWorld.World, Context.Runtime.Assets, "meshPreviewViewport", "asset-mesh-preview");
        Preview.Viewport.PointerInput = IsStatic;
        Preview.Content.Overlay = DecoratePreview;

        Document = new JsonAssetAuthoringDocument(Context.Asset, Context.Path,
            Validate);
        RefreshAsset();
        var PaneValues = new List<AssetEditorPaneDefinition>
        {
            new("preview", "Preview", false),
            new("details", "Details"),
            new("diagnostics", "Diagnostics"),
        };
        if (IsStatic)
        {
            PaneValues.Add(new AssetEditorPaneDefinition("sockets", "Sockets"));
        }
        if (IsSkeletal)
        {
            PaneValues.Add(new AssetEditorPaneDefinition("skeleton", "Skeleton"));
        }
        Panes = PaneValues;

        RetainedPanes = new AssetEditorRetainedPaneSet(Context, "mesh-editor");
        if (IsStatic)
        {
            SocketTreeWidget = new TreeViewWidget
            {
                Id = "meshSocketTree",
                Style = AssetEditorRetainedUi.TreeViewStyle,
                EmptyText = "No sockets",
                Slot = new UiLayoutSlot
                {
                    Width = UiAxisSize.Fill(),
                    Height = UiAxisSize.Fill(),
                    ClipContent = true,
                },
            };
            SocketTreeWidget.RowSelected += Row =>
            {
                if (!string.IsNullOrEmpty(Row.SelectAction))
                {
                    TryHandleAction(Row.SelectAction);
                }
            };
            SocketTreeWidget.RowToggled += Row =>
            {
                if (!string.IsNullOrEmpty(Row.ToggleAction))
                {
                    TryHandleAction(Row.ToggleAction);
                }
            };
            RetainedPanes.RegisterPane("sockets", BuildSocketsSignature, RebuildSocketsPane, 260.0f, 540.0f);
        }
        if (IsSkeletal)
        {
            BoneTreeWidget = new TreeViewWidget
            {
                Id = "meshBoneTree",
                Style = AssetEditorRetainedUi.TreeViewStyle,
                EmptyText = "No skeleton",
                Slot = new UiLayoutSlot
                {
                    Width = UiAxisSize.Fill(),
                    Height = UiAxisSize.Fill(),
                    ClipContent = true,
                },
            };
            BoneTreeWidget.RowToggled += Row =>
            {
                if (!string.IsNullOrEmpty(Row.ToggleAction))
                {
                    TryHandleAction(Row.ToggleAction);
                }
            };
            RetainedPanes.RegisterPane("skeleton", BuildSkeletonSignature, RebuildSkeletonPane, 260.0f, 540.0f);
        }
        RetainedPanes.RegisterPane("details", BuildDetailsSignature, RebuildDetailsPane, 360.0f, 540.0f);
        RetainedPanes.RegisterPane("diagnostics", BuildDiagnosticsSignature, RebuildDiagnosticsPane, 640.0f, 220.0f);
        RetainedPanes.SyncAll(Force: true);
    }

    public AssetDescriptor Asset
    {
        get
        {
            return Context.Asset;
        }
    }
    public string EditorId
    {
        get
        {
            return IsSkeletal ? "skeletal-mesh-editor" : "mesh-editor";
        }
    }
    public string Title
    {
        get
        {
            return Asset.Name;
        }
    }
    public string PrimaryPaneId
    {
        get
        {
            return "preview";
        }
    }
    public bool IsDirty
    {
        get
        {
            return Document.IsDirty;
        }
    }
    public bool IsReadOnly
    {
        get
        {
            return Document.IsReadOnly;
        }
    }
    public IReadOnlyList<AssetEditorPaneDefinition> Panes
    {
        get;
    }
    public IReadOnlyList<AssetEditorCommandDefinition> Commands
    {
        get
        {
            return IsStatic ?
            [
                new("undo", "Undo", "Edit", 100, "reset", true),
                new("redo", "Redo", "Edit", 110, "reset", true),
                new("add-socket", "Add Socket", "Socket", 200, "add", true),
                new("duplicate", "Duplicate Selected", "Socket", 210, null, true),
                new("remove", "Remove Selected", "Socket", 220, "trash", true),
                new("move", "Move", "Socket", 300, null, true),
                new("rotate", "Rotate", "Socket", 310, null, true),
                new("scale", "Scale", "Socket", 320, null, true),
            ] :
            [
                new("undo", "Undo", "Edit", 100, "reset", true),
                new("redo", "Redo", "Edit", 110, "reset", true),
            ];
        }
    }
    private bool IsSkeletal
    {
        get
        {
            return Asset.Type.Equals("SkeletalMesh", StringComparison.OrdinalIgnoreCase);
        }
    }
    private bool IsStatic
    {
        get
        {
            return Asset.Type.Equals("StaticMesh", StringComparison.OrdinalIgnoreCase);
        }
    }

    internal UiHost? GetPaneUiHost(string PaneId)
    {
        return RetainedPanes.GetHost(PaneId);
    }

    public EditorLayoutDocument CreateDefaultLayout()
    {
        var Center = AssetEditorInstanceUtilities.Tabs("asset.preview", "asset.preview.tabs", "preview");
        if (IsStatic || IsSkeletal)
        {
            Center = new DockNodeState
            {
                NodeId = "asset.center",
                Kind = DockNodeKind.Split,
                Orientation = DockSplitOrientation.Horizontal,
                Ratio = 0.18f,
                First = AssetEditorInstanceUtilities.Tabs("asset.tree", "asset.tree.tabs", IsStatic ? "sockets" : "skeleton"),
                Second = Center,
            };
        }
        return new EditorLayoutDocument
        {
            MainHost = new DockHostState
            {
                HostId = "main",
                Root = new DockNodeState
                {
                    NodeId = "asset.root",
                    Kind = DockNodeKind.Split,
                    Orientation = DockSplitOrientation.Horizontal,
                    Ratio = 0.76f,
                    First = Center,
                    Second = AssetEditorInstanceUtilities.Tabs("asset.details", "asset.details.tabs", "details"),
                },
            },
            HiddenPaneIds = ["diagnostics"],
            ActiveContentManagerId = string.Empty,
            ContentManagers = [],
        };
    }

    public bool CanExecuteCommand(string CommandId)
    {
        return CommandId switch
        {
            "undo" => !IsReadOnly && Document.CanUndo,
            "redo" => !IsReadOnly && Document.CanRedo,
            "add-socket" => IsStatic && !IsReadOnly,
            "remove" => IsStatic && !IsReadOnly && SelectedSocketId is not null && !StaticMesh!.SocketHierarchy.HasChildren(SelectedSocketId),
            "duplicate" or "move" or "rotate" or "scale" => IsStatic && !IsReadOnly && SelectedSocketId is not null,
            _ => false,
        };
    }

    public void ExecuteCommand(string CommandId)
    {
        CancelGizmoDrag();
        EndTextInput();
        if (!CanExecuteCommand(CommandId))
        {
            return;
        }
        if (CommandId is "move" or "rotate" or "scale")
        {
            GizmoTool = CommandId;
            InteractionRevision++;
            return;
        }
        if (CommandId is "add-socket" or "duplicate" or "remove")
        {
            HandleSocketAction(CommandId);
            RetainedPanes.SyncAll();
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
        const string BeginInputPrefix = "editor.mesh-input:begin:";
        const string EndInputPrefix = "editor.mesh-input:end:";
        if (Action.StartsWith(BeginInputPrefix, StringComparison.Ordinal))
        {
            CancelGizmoDrag();
            ActiveInputId = Action[BeginInputPrefix.Length..];
            InteractionRevision++;
            return true;
        }
        if (Action.StartsWith(EndInputPrefix, StringComparison.Ordinal))
        {
            if (ActiveInputId == Action[EndInputPrefix.Length..])
            {
                EndTextInput();
            }
            return true;
        }
        if (IsStatic && TryHandleGizmoAction(Action))
        {
            return true;
        }
        if (IsStatic && Action == "ui.viewport3d:meshPreviewViewport:focus")
        {
            CancelGizmoDrag();
            EndTextInput();
            FrameMeshPreview();
            return true;
        }
        if (Preview.Viewport.TryHandleAction(Action))
        {
            CancelGizmoDrag();
            EndTextInput();
            return true;
        }
        const string TreePrefix = "editor.mesh-tree-toggle:";
        if (Action.StartsWith(TreePrefix, StringComparison.Ordinal))
        {
            var Key = Action[TreePrefix.Length..];
            if (!CollapsedSocketNodes.Remove(Key))
            {
                CollapsedSocketNodes.Add(Key);
            }
            CollapsedRevision++;
            InteractionRevision++;
            if (IsStatic)
            {
                RetainedPanes.SyncPane("sockets");
            }
            else if (IsSkeletal)
            {
                RetainedPanes.SyncPane("skeleton");
            }
            return true;
        }
        const string SocketPrefix = "editor.mesh-socket:";
        if (IsStatic && Action.StartsWith(SocketPrefix, StringComparison.Ordinal))
        {
            CancelGizmoDrag();
            HandleSocketAction(Action[SocketPrefix.Length..]);
            RetainedPanes.SyncAll();
            return true;
        }
        const string SocketPreviewPrefix = "editor.mesh-socket-preview:";
        if (IsStatic && Action.StartsWith(SocketPreviewPrefix, StringComparison.Ordinal))
        {
            var Payload = Action[SocketPreviewPrefix.Length..];
            var Separator = Payload.IndexOf(':');
            if (Separator <= 0)
            {
                return true;
            }
            var SocketId = Uri.UnescapeDataString(Payload[..Separator]);
            var MeshAssetId = Payload[(Separator + 1)..];
            CancelGizmoDrag();
            EndTextInput();
            InteractionRevision++;
            var SocketExists = StaticMesh!.Sockets.Any(Socket => Socket.SocketId == SocketId);
            var Updated = AssetEditorInstanceUtilities.TryUpdateSocketPreviewMesh(
                SocketPreviewMeshes, SocketId, MeshAssetId, SocketExists, Context.Runtime.Assets,
                "STATIC_MESH_SOCKET_PREVIEW", out var PreviewDiagnostic);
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
                RetainedPanes.SyncAll();
                RetainedPanes.SyncPane("details", Force: true);
            }
            return true;
        }
        const string MaterialPrefix = "editor.mesh-default-material:";
        if (!Action.StartsWith(MaterialPrefix, StringComparison.Ordinal))
        {
            return false;
        }

        var Value = Action[MaterialPrefix.Length..].Trim();
        CancelGizmoDrag();
        var Changed = Document.Edit("default-material", Root =>
        {
            Root["defaultMaterial"] = Value.Length == 0 ? null : Value;
        }, out var Message);
        if (Changed)
        {
            RefreshAsset();
            RetainedPanes.SyncAll();
        }
        else
        {
            if (Message.Length != 0)
            {
                Context.SetStatus(Message);
            }
            RetainedPanes.SyncPane("details", Force: true);
        }
        return true;
    }

    public string BuildPaneMarkup(string PaneId)
    {
        return PaneId switch
        {
            "preview" => BuildPreviewMarkup(),
            "details" => RetainedPanes.BuildViewportMarkup("details"),
            "sockets" => IsStatic ? RetainedPanes.BuildViewportMarkup("sockets") : string.Empty,
            "skeleton" => IsSkeletal ? RetainedPanes.BuildViewportMarkup("skeleton") : string.Empty,
            "diagnostics" => RetainedPanes.BuildViewportMarkup("diagnostics"),
            _ => string.Empty,
        };
    }

    public void Save()
    {
        CancelGizmoDrag();
        EndTextInput();
        if (IsStatic)
        {
            EditSockets("schema-upgrade", _ =>
            {
            });
        }
        Document.Save();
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
            ["stateRevision"] = Document.Revision + InteractionRevision + Preview.Viewport.Describe()["stateRevision"]!.GetValue<ulong>(),
            ["assetId"] = Asset.Id,
            ["editorRootId"] = Context.EditorRootId,
            ["assetType"] = Asset.Type,
            ["previewWorld"] = PreviewWorld.Describe(),
            ["viewport"] = Preview.Viewport.Describe(),
            ["dirty"] = IsDirty,
            ["readOnly"] = IsReadOnly,
            ["documentRevision"] = Document.Revision,
            ["savepointRevision"] = Document.SavepointRevision,
            ["vertexCount"] = IsSkeletal ? SkeletalMesh!.Positions.Count :
                StaticMesh!.Positions.Count,
            ["triangleCount"] = (IsSkeletal ? SkeletalMesh!.Indices.Count :
                StaticMesh!.Indices.Count) / 3,
            ["boneCount"] = SkeletalMesh?.Bones.Count ?? 0,
            ["socketCount"] = IsStatic ? StaticMesh!.Sockets.Count : 0,
            ["selectedSocketId"] = SelectedSocketId,
            ["socketPreviewMeshes"] = IsStatic ? AssetEditorInstanceUtilities.DescribeSocketPreviewMeshes(SocketPreviewMeshes) : null,
            ["activeInputId"] = ActiveInputId,
            ["hierarchy"] = IsStatic ? DescribeSocketTree() : null,
            ["socketPose"] = IsStatic ? StaticMesh!.SocketHierarchy.ToJson() : null,
            ["document"] = IsStatic ? StaticMesh!.ToJson() : null,
            ["diagnostic"] = Diagnostic,
            ["diagnostics"] = DescribeSocketDiagnostics(),
            ["gizmo"] = IsStatic ? DescribeGizmo() : null,
            ["defaultMaterial"] = IsSkeletal ? SkeletalMesh!.DefaultMaterial :
                StaticMesh!.DefaultMaterial,
        };
    }

    public void Dispose()
    {
        CancelGizmoDrag();
        EndTextInput();
        RetainedPanes.Dispose();
    }

    private void Validate(JsonObject Root)
    {
        var Source = Root.ToJsonString();
        if (IsSkeletal)
        {
            var Value = SkeletalMeshAsset.Parse(Source, Context.Path);
            if (!Value.AssetId.Equals(Asset.Id, StringComparison.OrdinalIgnoreCase))
            {
                throw new InvalidDataException("Skeletal mesh assetId does not match the manifest");
            }
            ValidateMaterial(Value.DefaultMaterial);
            return;
        }

        var Mesh = StaticMeshAsset.Parse(Source, Context.Path, Asset.Id);
        if (!Mesh.AssetId.Equals(Asset.Id, StringComparison.OrdinalIgnoreCase))
        {
            throw new InvalidDataException("Static mesh assetId does not match the manifest");
        }
        ValidateMaterial(Mesh.DefaultMaterial);
    }

    private void ValidateMaterial(string? MaterialId)
    {
        if (string.IsNullOrWhiteSpace(MaterialId))
        {
            return;
        }

        var Material = Context.Runtime.Assets?.Find(MaterialId);
        if (Material is null || !Material.Exists ||
            !Material.Type.Equals("Material", StringComparison.OrdinalIgnoreCase))
        {
            throw new InvalidDataException(
                $"Default material is missing or not a Material asset: {MaterialId}");
        }
    }

    private void RefreshAsset()
    {
        var Source = Document.Snapshot.ToJsonString();
        if (IsSkeletal)
        {
            SkeletalMesh = SkeletalMeshAsset.Parse(Source, Context.Path);
            StaticMesh = null;
            SocketPreviewMeshes.Clear();
        }
        else
        {
            StaticMesh = StaticMeshAsset.Parse(Source, Context.Path, Asset.Id);
            SkeletalMesh = null;
            EnsureSocketSelection();
            var ValidSocketIds = StaticMesh.Sockets.Select(Socket => Socket.SocketId).ToHashSet(StringComparer.Ordinal);
            foreach (var Key in SocketPreviewMeshes.Keys.Where(Key => !ValidSocketIds.Contains(Key)).ToArray())
            {
                SocketPreviewMeshes.Remove(Key);
            }
        }
        PreviewWorld.SetMesh(Asset.Id, IsSkeletal ? "engine.skeletal-mesh" :
            Asset.Type == "StaticMesh" ? "engine.static-mesh" : "engine.mesh-renderer",
            IsSkeletal ? SkeletalMesh!.DefaultMaterial : StaticMesh!.DefaultMaterial, SkeletalMesh);
        if (IsStatic)
        {
            SyncSocketPreviewAttachments();
        }
        if (!HasFramed)
        {
            FrameMeshPreview();
            HasFramed = true;
        }
    }

    private void SyncSocketPreviewAttachments()
    {
        if (StaticMesh is null)
        {
            return;
        }
        var Hierarchy = GizmoCandidate ?? StaticMesh.SocketHierarchy;
        PreviewWorld.SetSocketAttachments(SocketPreviewMeshes, Hierarchy.ModelMatrices);
    }

    private void FrameMeshPreview()
    {
        var Positions = IsSkeletal ? SkeletalMesh!.Positions : StaticMesh!.Positions;
        var Points = Positions.Select(Position => new Vector3(Position.X, Position.Y, Position.Z));
        var SocketPoints = IsStatic ? StaticMesh!.SocketHierarchy.ModelMatrices.Values.Select(Matrix => Matrix.Translation) : [];
        Preview.Viewport.Frame(Points.Concat(SocketPoints));
    }

    private string BuildPreviewMarkup()
    {
        return Preview.Viewport.BuildMarkup(Asset.Name);
    }

    private string BuildDetailsSignature()
    {
        var Builder = new StringBuilder(96);
        Builder.Append(Document.Revision.ToString(CultureInfo.InvariantCulture))
            .Append('|')
            .Append(IsReadOnly ? '1' : '0')
            .Append('|')
            .Append(SelectedSocketId ?? string.Empty)
            .Append('|')
            .Append(Diagnostic);
        if (IsStatic)
        {
            var PreviewMeshId = SelectedSocketId is not null
                ? (SocketPreviewMeshes.GetValueOrDefault(SelectedSocketId) ?? string.Empty)
                : string.Empty;
            Builder.Append('|')
                .Append(SocketPreviewMeshes.Count.ToString(CultureInfo.InvariantCulture))
                .Append('|')
                .Append(PreviewMeshId)
                .Append('|')
                .Append(CountStaticMeshPreviewAssets().ToString(CultureInfo.InvariantCulture));
        }
        return Builder.ToString();
    }

    private string BuildSkeletonSignature()
    {
        return Document.Revision.ToString(CultureInfo.InvariantCulture) + "|" +
            CollapsedRevision.ToString(CultureInfo.InvariantCulture);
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
        for (var Index = 0; Index < Assets.Count; Index++)
        {
            var Descriptor = Assets[Index];
            if (Descriptor.Exists &&
                (Descriptor.Type.Equals("StaticMesh", StringComparison.OrdinalIgnoreCase) ||
                 Descriptor.Type.Equals("Mesh", StringComparison.OrdinalIgnoreCase)))
            {
                Count++;
            }
        }
        return Count;
    }

    private void RebuildDetailsPane(UiHost Host)
    {
        var (Scroll, Content) = AssetEditorRetainedUi.CreateScrollRoot("meshDetails");
        if (IsStatic && SelectedSocketId is not null)
        {
            AppendSocketDetails(Content);
        }

        var VertexCount = IsSkeletal ? SkeletalMesh!.Positions.Count : StaticMesh!.Positions.Count;
        var IndexCount = IsSkeletal ? SkeletalMesh!.Indices.Count : StaticMesh!.Indices.Count;
        var Material = IsSkeletal ? SkeletalMesh!.DefaultMaterial : StaticMesh!.DefaultMaterial;

        var (MeshCard, MeshBody) = AssetEditorRetainedUi.CreateSectionCard(
            IsSkeletal ? "Skeletal Mesh" : "Static Mesh",
            IsReadOnly ? "Read-Only" : null);
        MeshBody.AddChild(AssetEditorRetainedUi.CreateReadOnlyFieldRow(
            "Asset ID",
            Asset.Id,
            "meshAssetId"));
        MeshBody.AddChild(AssetEditorRetainedUi.CreateReadOnlyFieldRow(
            "Vertices",
            VertexCount.ToString(CultureInfo.InvariantCulture),
            "meshVertexCount"));
        MeshBody.AddChild(AssetEditorRetainedUi.CreateReadOnlyFieldRow(
            "Triangles",
            (IndexCount / 3).ToString(CultureInfo.InvariantCulture),
            "meshTriangleCount"));
        if (IsSkeletal)
        {
            MeshBody.AddChild(AssetEditorRetainedUi.CreateReadOnlyFieldRow(
                "Skeleton",
                SkeletalMesh!.SkeletonId));
            MeshBody.AddChild(AssetEditorRetainedUi.CreateReadOnlyFieldRow(
                "Bones",
                SkeletalMesh.Bones.Count.ToString(CultureInfo.InvariantCulture)));
            MeshBody.AddChild(AssetEditorRetainedUi.CreateReadOnlyFieldRow(
                "Influence sets",
                SkeletalMesh.Influences.Count.ToString(CultureInfo.InvariantCulture)));
        }
        else
        {
            MeshBody.AddChild(AssetEditorRetainedUi.CreateReadOnlyFieldRow(
                "Primitive",
                StaticMesh!.Primitive));
            MeshBody.AddChild(AssetEditorRetainedUi.CreateReadOnlyFieldRow(
                "Coordinates",
                StaticMesh.CoordinateSystem));
        }
        MeshBody.AddChild(AssetEditorRetainedUi.CreateTextFieldRow(
            "Default Material",
            Material ?? string.Empty,
            IsReadOnly,
            Value =>
            {
                TryHandleAction("editor.mesh-default-material:" + Value);
            },
            "meshDefaultMaterial",
            "Stable Material asset URI",
            "editor.mesh-default-material:"));
        Content.AddChild(MeshCard);

        if (IsStatic && SelectedSocketId is null)
        {
            AppendSocketDetails(Content);
        }

        Host.Root = Scroll;
    }

    private void RebuildSkeletonPane(UiHost Host)
    {
        if (SkeletalMesh is null)
        {
            BoneTreeWidget!.SetRows(Array.Empty<UiTreeRow>());
        }
        else
        {
            var Nodes = new UiTreeNode[SkeletalMesh.Bones.Count];
            for (var Index = 0; Index < SkeletalMesh.Bones.Count; Index++)
            {
                var Bone = SkeletalMesh.Bones[Index];
                Nodes[Index] = new UiTreeNode(Bone.BoneId, Bone.ParentBoneId);
            }
            var ById = SkeletalMesh.Bones.ToDictionary(Bone => Bone.BoneId, StringComparer.Ordinal);
            var Projected = UiTreeProjection.Visible(Nodes, CollapsedSocketNodes);
            var Rows = new UiTreeRow[Projected.Count];
            for (var Index = 0; Index < Projected.Count; Index++)
            {
                var Node = Projected[Index];
                Rows[Index] = new UiTreeRow(
                    Key: Node.Key,
                    Name: ById[Node.Key].Name,
                    Detail: Node.Key,
                    Icon: EditorResourceUris.IconSource("mesh"),
                    Depth: Node.Depth,
                    Selected: false,
                    HasChildren: Node.HasChildren,
                    Expanded: Node.Expanded,
                    SelectAction: string.Empty,
                    ToggleAction: Node.HasChildren ? "editor.mesh-tree-toggle:" + Node.Key : string.Empty,
                    ElementId: "meshBone-" + Node.Key,
                    ToggleId: Node.HasChildren ? "meshBoneToggle-" + Node.Key : string.Empty);
            }
            BoneTreeWidget!.SetRows(Rows);
        }
        if (!ReferenceEquals(Host.Root, BoneTreeWidget))
        {
            Host.Root = BoneTreeWidget;
        }
    }

    private void RebuildDiagnosticsPane(UiHost Host)
    {
        Host.Root = AssetEditorRetainedUi.BuildDiagnosticsViewRoot(SocketDiagnostics());
    }
}
