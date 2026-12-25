using System.Globalization;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using SharpEngine.Assets;
using SharpEngine.Components;
using SharpEngine.Editor.Layout;
using SharpEngine.UI;
using SharpEngine.World;

namespace SharpEngine.Editor;

internal sealed class PrefabAssetEditorInstance : IAssetEditorInstance
{
    private static readonly JsonSerializerOptions PrettyJsonOptions = new()
    {
        WriteIndented = true,
    };

    private readonly EditorAssetOpenContext Context;
    private readonly WorldDocument Document;
    private readonly WorldAuthoringSession Authoring;
    private readonly PrefabPreviewWorld PreviewWorld;
    private readonly WorldPreview Preview;
    private readonly AssetEditorRetainedPaneSet RetainedPanes;
    private readonly TreeViewWidget HierarchyTree;
    private readonly HashSet<string> CollapsedTreeNodes = new(StringComparer.Ordinal);
    private ulong PreviewDocumentRevision;
    private string? SelectedEntityId;

    public PrefabAssetEditorInstance(EditorAssetOpenContext Context)
    {
        this.Context = Context;
        var Components = Context.Runtime.Components ?? throw new InvalidOperationException(
            "Component registry is unavailable");
        Document = WorldDocument.Load(Context.Path, Components);
        if (!Document.Data.IsPrefab)
        {
            throw new InvalidDataException("Expected a Prefab document");
        }
        Authoring = new WorldAuthoringSession(Document);
        SelectedEntityId = Document.Entities.FirstOrDefault()?.Id;
        PreviewWorld = new PrefabPreviewWorld(Document, Context.Runtime.Assets ??
            throw new InvalidOperationException("Asset registry is unavailable"), "prefab-preview:" + Context.Asset.Id);

        Preview = new WorldPreview(PreviewWorld.World, Context.Runtime.Assets, "prefabPreviewViewport", "asset-prefab-preview");
        PreviewDocumentRevision = Authoring.DocumentRevision;
        Preview.Viewport.Frame(PreviewWorld.FramePositions());

        HierarchyTree = new TreeViewWidget
        {
            Id = "prefabHierarchyTree",
            Style = AssetEditorRetainedUi.TreeViewStyle,
            EmptyText = "No entities",
            Slot = new UiLayoutSlot
            {
                Width = UiAxisSize.Fill(),
                Height = UiAxisSize.Fill(),
                ClipContent = true,
            },
        };
        HierarchyTree.RowSelected += Row =>
        {
            SelectEntity(Row.Key);
        };
        HierarchyTree.RowToggled += Row =>
        {
            ToggleTreeNode(Row.Key);
        };

        RetainedPanes = new AssetEditorRetainedPaneSet(Context, "prefab-editor", SynchronizePreview);
        RetainedPanes.RegisterPane("hierarchy", BuildHierarchySignature, RebuildHierarchyPane, 260.0f, 540.0f);
        RetainedPanes.RegisterPane("details", BuildDetailsSignature, RebuildDetailsPane, 340.0f, 540.0f);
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
            return "prefab-editor";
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
            return "viewport";
        }
    }

    public bool IsDirty
    {
        get
        {
            return Authoring.IsDirty;
        }
    }

    public bool IsReadOnly
    {
        get
        {
            return Asset.ReadOnly;
        }
    }

    public IReadOnlyList<AssetEditorPaneDefinition> Panes
    {
        get;
    } =
    [
        new("viewport", "Viewport", false),
        new("hierarchy", "Hierarchy"),
        new("details", "Details"),
    ];

    public IReadOnlyList<AssetEditorCommandDefinition> Commands
    {
        get;
    } =
    [
        new("add-entity", "Add Entity", "Edit", 100, "add", true),
        new("undo", "Undo", "Edit", 200, "reset", true),
        new("redo", "Redo", "Edit", 210, "reset", true),
    ];

    internal UiHost? GetPaneUiHost(string PaneId)
    {
        return RetainedPanes.GetHost(PaneId);
    }

    public EditorLayoutDocument CreateDefaultLayout()
    {
        return new EditorLayoutDocument
        {
            MainHost = new DockHostState
            {
                HostId = "main",
                Root = new DockNodeState
                {
                    NodeId = "prefab.root",
                    Kind = DockNodeKind.Split,
                    Orientation = DockSplitOrientation.Horizontal,
                    Ratio = 0.2f,
                    First = Tabs("prefab.hierarchy", "prefab.hierarchy.tabs", "hierarchy"),
                    Second = new DockNodeState
                    {
                        NodeId = "prefab.work",
                        Kind = DockNodeKind.Split,
                        Orientation = DockSplitOrientation.Horizontal,
                        Ratio = 0.76f,
                        First = Tabs("prefab.viewport", "prefab.viewport.tabs", "viewport"),
                        Second = Tabs("prefab.details", "prefab.details.tabs", "details"),
                    },
                },
            },
            HiddenPaneIds = [],
            ActiveContentManagerId = string.Empty,
            ContentManagers = [],
        };
    }

    public bool CanExecuteCommand(string CommandId)
    {
        return CommandId switch
        {
            "add-entity" => !IsReadOnly,
            "undo" => !IsReadOnly && Authoring.CanUndo,
            "redo" => !IsReadOnly && Authoring.CanRedo,
            _ => false,
        };
    }

    public void ExecuteCommand(string CommandId)
    {
        if (CommandId == "add-entity")
        {
            AddEntity();
        }
        else if (CommandId == "undo")
        {
            Authoring.Undo(Authoring.DocumentRevision);
        }
        else if (CommandId == "redo")
        {
            Authoring.Redo(Authoring.DocumentRevision);
        }
        SynchronizePreview();
        RetainedPanes.SyncAll();
    }

    public bool TryHandleAction(string Action)
    {
        const string TreePrefix = "editor.prefab-tree-toggle:";
        if (Action.StartsWith(TreePrefix, StringComparison.Ordinal))
        {
            ToggleTreeNode(Action[TreePrefix.Length..]);
            return true;
        }

        if (Preview.Viewport.TryHandleAction(Action))
        {
            return true;
        }
        const string SelectPrefix = "editor.prefab-select:";
        if (Action.StartsWith(SelectPrefix, StringComparison.Ordinal))
        {
            SelectEntity(Action[SelectPrefix.Length..]);
            return true;
        }
        return false;
    }

    public string BuildPaneMarkup(string PaneId)
    {
        return PaneId switch
        {
            "viewport" => Preview.Viewport.BuildMarkup("Prefab Preview"),
            "hierarchy" => RetainedPanes.BuildViewportMarkup("hierarchy"),
            "details" => RetainedPanes.BuildViewportMarkup("details"),
            _ => string.Empty,
        };
    }

    public void Save()
    {
        if (IsReadOnly)
        {
            throw new InvalidOperationException("This Prefab is read only");
        }
        Authoring.Save(Context.Path);
        RetainedPanes.SyncAll();
    }

    public void Update(float DeltaSeconds)
    {
        try
        {
            SynchronizePreview();
            Preview.Viewport.Render(Context);
        }
        catch (Exception Exception)
        {
            SharpEngine.Logging.SharpLog.Error("PrefabEditor",
                "Prefab preview frame failed", Exception);
        }
        RetainedPanes.UpdateAll(DeltaSeconds);
    }

    public JsonObject Describe()
    {
        return new JsonObject
        {
            ["schemaVersion"] = 1,
            ["assetId"] = Asset.Id,
            ["editorRootId"] = Context.EditorRootId,
            ["previewWorld"] = PreviewWorld.Describe(),
            ["viewport"] = Preview.Viewport.Describe(),
            ["dirty"] = IsDirty,
            ["readOnly"] = IsReadOnly,
            ["documentRevision"] = Authoring.DocumentRevision,
            ["selectedEntityId"] = SelectedEntityId,
            ["collapsedTreeKeys"] = new JsonArray(CollapsedTreeNodes.Order(StringComparer.Ordinal).Select(Key => (JsonNode)Key).ToArray()),
            ["entityCount"] = Document.Entities.Count,
        };
    }

    public void Dispose()
    {
        RetainedPanes.Dispose();
    }

    private void SelectEntity(string EntityId)
    {
        if (Document.Entities.Any(Entity => string.Equals(Entity.Id, EntityId, StringComparison.Ordinal)))
        {
            SelectedEntityId = EntityId;
            RetainedPanes.SyncAll();
        }
    }

    private void ToggleTreeNode(string Key)
    {
        if (!CollapsedTreeNodes.Remove(Key))
        {
            CollapsedTreeNodes.Add(Key);
        }
        RetainedPanes.SyncPane("hierarchy");
    }

    private void SynchronizePreview()
    {
        if (PreviewDocumentRevision != Authoring.DocumentRevision)
        {
            PreviewWorld.Synchronize(Document);
            PreviewDocumentRevision = Authoring.DocumentRevision;
        }
    }

    private void AddEntity()
    {
        string? CreatedId = null;
        var Result = Authoring.Edit("prefab.entity.create", Authoring.DocumentRevision,
            Data =>
            {
                var ParentId = SelectedEntityId ?? Data.Entities[0].EntityId;
                var Entity = Data.CreateEntity(Document.Registry, "Entity", ParentId);
                CreatedId = Entity.EntityId;
            }, []);
        if (Result.Success)
        {
            SelectedEntityId = CreatedId;
        }
        else
        {
            Context.SetStatus(Result.Message);
        }
    }

    private string BuildHierarchySignature()
    {
        var Builder = new StringBuilder(128);
        Builder.Append(Authoring.DocumentRevision.ToString(CultureInfo.InvariantCulture))
            .Append('|')
            .Append(SelectedEntityId ?? string.Empty);
        foreach (var Key in CollapsedTreeNodes.Order(StringComparer.Ordinal))
        {
            Builder.Append('|').Append(Key);
        }
        return Builder.ToString();
    }

    private string BuildDetailsSignature()
    {
        return Authoring.DocumentRevision.ToString(CultureInfo.InvariantCulture) + "|" +
            (SelectedEntityId ?? string.Empty);
    }

    private void RebuildHierarchyPane(UiHost Host)
    {
        var Entities = Document.Entities.ToDictionary(Entity => Entity.Id, StringComparer.Ordinal);
        var Nodes = Document.Entities.Select(Entity => new UiTreeNode(Entity.Id,
            string.IsNullOrEmpty(Entity.ParentId) ? null : Entity.ParentId)).ToArray();
        var Projected = UiTreeProjection.Visible(Nodes, CollapsedTreeNodes);
        var Rows = new UiTreeRow[Projected.Count];
        for (var Index = 0; Index < Projected.Count; Index++)
        {
            var Node = Projected[Index];
            var Entity = Entities[Node.Key];
            Rows[Index] = new UiTreeRow(
                Key: Node.Key,
                Name: Entity.Name,
                Detail: "Entity",
                Icon: EditorResourceUris.IconSource("prefab"),
                Depth: Node.Depth,
                Selected: string.Equals(Node.Key, SelectedEntityId, StringComparison.Ordinal),
                HasChildren: Node.HasChildren,
                Expanded: Node.Expanded,
                SelectAction: "editor.prefab-select:" + Node.Key,
                ToggleAction: Node.HasChildren ? "editor.prefab-tree-toggle:" + Node.Key : string.Empty,
                ElementId: "prefabNode-" + Node.Key,
                ToggleId: Node.HasChildren ? "prefabToggle-" + Node.Key : string.Empty);
        }
        HierarchyTree.SetRows(Rows);
        if (!ReferenceEquals(Host.Root, HierarchyTree))
        {
            Host.Root = HierarchyTree;
        }
    }

    private void RebuildDetailsPane(UiHost Host)
    {
        var (Scroll, Content) = AssetEditorRetainedUi.CreateScrollRoot("prefabDetailsScroll");
        var Entity = Document.Entities.FirstOrDefault(Candidate =>
            string.Equals(Candidate.Id, SelectedEntityId, StringComparison.Ordinal));
        if (Entity is null)
        {
            var EmptyCard = new PanelWidget
            {
                Slot = new UiLayoutSlot
                {
                    Width = UiAxisSize.Fill(),
                    Height = UiAxisSize.Auto,
                },
                LocalStyle = new UiLocalStyleOverrides
                {
                    BackgroundColor = AssetEditorRetainedUi.SurfaceColor,
                    BorderColor = AssetEditorRetainedUi.BorderColor,
                    BorderThickness = 1.0f,
                    CornerRadius = 4.0f,
                    Padding = UiThickness.All(10.0f),
                },
            };
            EmptyCard.AddChild(new TextWidget
            {
                Text = "Select an entity",
                HitTestVisible = false,
                Slot = new UiLayoutSlot
                {
                    Width = UiAxisSize.Fill(),
                    Height = UiAxisSize.Auto,
                },
                LocalStyle = new UiLocalStyleOverrides
                {
                    FontSize = 11.5f,
                    TextColor = AssetEditorRetainedUi.TextMutedColor,
                },
            });
            Content.AddChild(EmptyCard);
            Host.Root = Scroll;
            return;
        }

        var (EntityCard, EntityBody) = AssetEditorRetainedUi.CreateSectionCard(
            Entity.Name,
            Entity.Components.Count.ToString(CultureInfo.InvariantCulture) + " components");
        EntityBody.AddChild(AssetEditorRetainedUi.CreateReadOnlyFieldRow(
            "Entity ID",
            Entity.Id,
            "prefabEntityId"));
        EntityBody.AddChild(AssetEditorRetainedUi.CreateReadOnlyFieldRow(
            "Parent",
            string.IsNullOrEmpty(Entity.ParentId) ? "(Root)" : Entity.ParentId,
            "prefabEntityParent"));
        Content.AddChild(EntityCard);

        for (var Index = 0; Index < Entity.Components.Count; Index++)
        {
            var Component = Entity.Components[Index];
            var (ComponentCard, ComponentBody) = AssetEditorRetainedUi.CreateSectionCard(
                Component.TypeId);
            if (Component.State.Count == 0)
            {
                ComponentBody.AddChild(new TextWidget
                {
                    Text = "(Default state)",
                    HitTestVisible = false,
                    Slot = new UiLayoutSlot
                    {
                        Width = UiAxisSize.Fill(),
                        Height = UiAxisSize.Auto,
                    },
                    LocalStyle = new UiLocalStyleOverrides
                    {
                        FontSize = 11.0f,
                        TextColor = AssetEditorRetainedUi.TextMutedColor,
                    },
                });
            }
            else
            {
                var HasComplexNested = false;
                foreach (var Property in Component.State)
                {
                    if (Property.Value is JsonObject)
                    {
                        HasComplexNested = true;
                        break;
                    }
                }
                if (HasComplexNested)
                {
                    var Pretty = Component.State.ToJsonString(PrettyJsonOptions);
                    ComponentBody.AddChild(new TextWidget
                    {
                        Text = Pretty,
                        HitTestVisible = false,
                        Slot = new UiLayoutSlot
                        {
                            Width = UiAxisSize.Fill(),
                            Height = UiAxisSize.Auto,
                        },
                        LocalStyle = new UiLocalStyleOverrides
                        {
                            BackgroundColor = AssetEditorRetainedUi.RecessedWellColor,
                            BorderColor = AssetEditorRetainedUi.BorderColor,
                            BorderThickness = 1.0f,
                            CornerRadius = 3.0f,
                            Padding = UiThickness.Symmetric(7.0f, 6.0f),
                            FontRole = UiFontRole.Mono,
                            FontSize = 11.0f,
                            TextColor = AssetEditorRetainedUi.TextPrimaryColor,
                            TextOverflow = UiTextOverflow.Wrap,
                        },
                    });
                }
                else
                {
                    foreach (var Property in Component.State)
                    {
                        var ValueText = FormatPropertyValue(Property.Value);
                        ComponentBody.AddChild(AssetEditorRetainedUi.CreateReadOnlyFieldRow(
                            Property.Key,
                            ValueText));
                    }
                }
            }
            Content.AddChild(ComponentCard);
        }

        Host.Root = Scroll;
    }

    private static string FormatPropertyValue(JsonNode? Node)
    {
        if (Node is null)
        {
            return "null";
        }
        var Scalar = Node as JsonValue;
        if (Scalar is not null)
        {
            return Scalar.ToString();
        }
        return Node.ToJsonString();
    }

    private static DockNodeState Tabs(string NodeId, string GroupId, string PaneId)
    {
        return new DockNodeState
        {
            NodeId = NodeId,
            Kind = DockNodeKind.Tabs,
            TabGroup = new DockTabGroupState
            {
                GroupId = GroupId,
                ActivePaneId = PaneId,
                Panes =
                [
                    new DockPaneState
                    {
                        PaneId = PaneId,
                    },
                ],
            },
        };
    }
}
