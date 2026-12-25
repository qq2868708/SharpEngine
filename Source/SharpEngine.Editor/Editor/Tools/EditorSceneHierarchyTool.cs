using System.Text;
using SharpEngine.UI;
using SharpEngine.World;

namespace SharpEngine.Editor;

[UiController("editor.ui.scene-hierarchy", "Editor Scene Hierarchy")]
public sealed partial class EditorSceneHierarchyController : UiControllerBase
{
    internal const string EntityDragKind = "editor.hierarchy-entity";
    internal const string PrefabDragKind = "editor.prefab-asset";

    private static readonly UiInteractiveStyle HierarchyTreeStyle = new()
    {
        StyleId = "editor.hierarchy-tree",
        TargetKind = "TreeView",
        Normal = new UiVisualStateStyle
        {
            Background = UiBrush.Solid(new UiColor(27, 31, 38, 255)),
            BorderColor = new UiColor(45, 52, 64, 255),
            TextColor = new UiColor(210, 219, 232, 255),
        },
        Hovered = new UiVisualStateStyle
        {
            Background = UiBrush.Solid(new UiColor(53, 62, 76, 255)),
            TextColor = new UiColor(240, 246, 255, 255),
        },
        Selected = new UiVisualStateStyle
        {
            Background = UiBrush.Solid(new UiColor(49, 77, 106, 255)),
            BorderColor = new UiColor(93, 148, 210, 255),
            TextColor = new UiColor(238, 245, 255, 255),
        },
        BorderThickness = 1.0f,
        CornerRadius = 3.0f,
        FontSize = 12.0f,
        Parts = new Dictionary<string, UiPartStyle>(StringComparer.Ordinal)
        {
            ["chevron"] = new UiPartStyle(TextColor: new UiColor(143, 161, 182, 255), Size: 1.5f),
        },
    };

    [UiBindWidget("hierarchySearch")]
    private TextInputWidget? SearchInput;

    [UiBindWidget("hierarchyAddEntity")]
    private ButtonWidget? AddEntityButton;

    [UiBindWidget("hierarchyItems")]
    private TreeViewWidget? HierarchyTree;

    private EditorRuntime? Runtime;
    private string LastObservedSearch = string.Empty;
    private string LastStructureSignature = string.Empty;
    private int LastSyncedVersion = -1;
    private bool ForceDirty = true;

    internal int VisibleRowCount
    {
        get
        {
            return HierarchyTree?.Rows.Count ?? 0;
        }
    }

    internal bool CanDragEntities
    {
        get
        {
            return Runtime is not null &&
                Runtime.HierarchySearchText.Length == 0 &&
                Runtime.PlayState == EditorPlayState.Stopped;
        }
    }

    internal void AttachRuntime(EditorRuntime Editor)
    {
        Runtime = Editor;
        ForceDirty = true;
        SyncIfNeeded(true);
    }

    internal void MarkDirty()
    {
        ForceDirty = true;
    }

    protected override void OnMount()
    {
        if (SearchInput is not null)
        {
            SearchInput.KeepFocusOnSubmit = true;
            SearchInput.TextChanged += OnSearchChanged;
            SearchInput.Submitted += OnSearchChanged;
        }
        if (AddEntityButton is not null)
        {
            AddEntityButton.ActionName = "editor.component-create-entity";
            AddEntityButton.Tooltip = "Add entity";
            AddEntityButton.Clicked += OnAddEntityClicked;
        }
        if (HierarchyTree is not null)
        {
            HierarchyTree.Style = HierarchyTreeStyle;
            HierarchyTree.RowSelected += OnRowSelected;
            HierarchyTree.RowToggled += OnRowToggled;
            HierarchyTree.RowRightClicked += OnRowRightClicked;
            HierarchyTree.RowDragFactory = CreateRowDragPayload;
            HierarchyTree.CanAcceptRowDrop = CanAcceptHierarchyDrop;
            HierarchyTree.RowDropped = HandleHierarchyDrop;
        }
    }

    internal void SyncIfNeeded(bool Force)
    {
        if (Runtime is null || HierarchyTree is null)
        {
            return;
        }
        var CurrentVersion = Runtime.HierarchyRefreshVersion;
        if (!Force && !ForceDirty && CurrentVersion == LastSyncedVersion)
        {
            return;
        }
        LastSyncedVersion = CurrentVersion;
        ForceDirty = false;

        var ModelSearch = Runtime.HierarchySearchText;
        if (SearchInput is not null && !string.Equals(ModelSearch, LastObservedSearch, StringComparison.Ordinal))
        {
            LastObservedSearch = ModelSearch;
            SearchInput.SetText(ModelSearch);
        }

        var World = Runtime.World;
        if (World is null)
        {
            if (HierarchyTree.Rows.Count > 0 || !string.Equals(HierarchyTree.EmptyText, "No active world", StringComparison.Ordinal))
            {
                LastStructureSignature = "EMPTY|No active world";
                HierarchyTree.EmptyText = "No active world";
                HierarchyTree.SetRows(Array.Empty<UiTreeRow>());
            }
            return;
        }

        var Projected = Runtime.BuildHierarchyRowsSnapshot();
        var SelectedId = Runtime.SelectedHierarchyEntityId;
        var DragEnabled = CanDragEntities;
        var Signature = BuildStructureSignature(Projected, SelectedId, DragEnabled);

        if (string.Equals(Signature, LastStructureSignature, StringComparison.Ordinal))
        {
            return;
        }

        LastStructureSignature = Signature;

        if (Projected.Count == 0)
        {
            HierarchyTree.EmptyText = "No matching entities";
            HierarchyTree.SetRows(Array.Empty<UiTreeRow>());
            return;
        }

        HierarchyTree.EmptyText = string.Empty;
        var Rows = new UiTreeRow[Projected.Count];
        for (var Index = 0; Index < Projected.Count; Index++)
        {
            var Row = Projected[Index];
            var Selected = string.Equals(Row.EntityId, SelectedId, StringComparison.Ordinal);
            Rows[Index] = new UiTreeRow(
                Key: Row.EntityId,
                Name: Row.Name,
                Detail: Row.KindLabel,
                Icon: Row.IconSource,
                Depth: Row.Depth,
                Selected: Selected,
                HasChildren: Row.HasChildren,
                Expanded: Row.Expanded,
                SelectAction: "editor.select-entity:" + Row.EntityId,
                ToggleAction: Row.HasChildren ? "editor.hierarchy-toggle:" + Row.EntityId : string.Empty,
                ElementId: "entity-" + Row.EntityId,
                ToggleId: Row.HasChildren ? "entityToggle-" + Row.EntityId : string.Empty);
        }
        HierarchyTree.SetRows(Rows);
    }

    private void OnSearchChanged(string Value)
    {
        var Trimmed = Value?.Trim() ?? string.Empty;
        LastObservedSearch = Trimmed;
        Runtime?.SetHierarchySearchFromRetained(Trimmed);
    }

    private void OnAddEntityClicked()
    {
        Runtime?.InvokeUiAction("editor.component-create-entity");
    }

    private void OnRowSelected(UiTreeRow Row)
    {
        if (!string.IsNullOrEmpty(Row.SelectAction))
        {
            Runtime?.InvokeUiAction(Row.SelectAction);
        }
    }

    private void OnRowToggled(UiTreeRow Row)
    {
        if (!string.IsNullOrEmpty(Row.ToggleAction))
        {
            Runtime?.InvokeUiAction(Row.ToggleAction);
        }
    }

    private void OnRowRightClicked(UiTreeRow? Row, float LocalX, float LocalY)
    {
        ShowContextMenuAtLocal(Row?.Key, LocalX, LocalY);
    }

    private UiDragPayload? CreateRowDragPayload(UiTreeRow Row)
    {
        if (!CanDragEntities || string.IsNullOrWhiteSpace(Row.Key))
        {
            return null;
        }
        return new UiDragPayload(
            EntityDragKind,
            Row.Key,
            Row.Name,
            HierarchyTree,
            new UiColor(97, 156, 224, 255));
    }

    private bool CanAcceptHierarchyDrop(UiDragPayload Payload, UiTreeRow? TargetRow, string Placement)
    {
        if (string.Equals(Payload.Kind, PrefabDragKind, StringComparison.Ordinal))
        {
            var PrefabAssetId = Payload.Data as string;
            return !string.IsNullOrWhiteSpace(PrefabAssetId);
        }
        if (CanDragEntities && string.Equals(Payload.Kind, EntityDragKind, StringComparison.Ordinal))
        {
            var SourceEntityId = Payload.Data as string;
            if (string.IsNullOrWhiteSpace(SourceEntityId))
            {
                return false;
            }
            if (TargetRow is not null && string.Equals(SourceEntityId, TargetRow.Key, StringComparison.Ordinal))
            {
                return false;
            }
            return true;
        }
        return false;
    }

    private bool HandleHierarchyDrop(UiDragPayload Payload, UiTreeRow? TargetRow, string Placement)
    {
        if (string.Equals(Payload.Kind, PrefabDragKind, StringComparison.Ordinal))
        {
            var PrefabAssetId = Payload.Data as string;
            if (!string.IsNullOrWhiteSpace(PrefabAssetId))
            {
                HandlePrefabDrop(PrefabAssetId, TargetRow?.Key);
                return true;
            }
            return false;
        }
        if (CanDragEntities && string.Equals(Payload.Kind, EntityDragKind, StringComparison.Ordinal))
        {
            var SourceEntityId = Payload.Data as string;
            if (string.IsNullOrWhiteSpace(SourceEntityId))
            {
                return false;
            }
            if (TargetRow is not null)
            {
                if (string.Equals(SourceEntityId, TargetRow.Key, StringComparison.Ordinal))
                {
                    return false;
                }
                HandleEntityDrop(SourceEntityId, TargetRow.Key, Placement);
                return true;
            }
            HandleEntityDrop(SourceEntityId, string.Empty, "root");
            return true;
        }
        return false;
    }

    private void ShowContextMenuAtLocal(string? EntityId, float LocalX, float LocalY)
    {
        if (Runtime is null)
        {
            return;
        }
        var OwningHostId = Runtime.ResolvePaneHostId(Layout.EditorPaneIds.Hierarchy);
        UiRect SlotBounds;
        var HasRect = Runtime.TryGetNativeElementRect(
            OwningHostId,
            EditorBuiltInRetainedTools.HierarchyElementId,
            out SlotBounds);
        var HostX = HasRect ? (int)MathF.Round(SlotBounds.X + LocalX) : (int)MathF.Round(LocalX);
        var HostY = HasRect ? (int)MathF.Round(SlotBounds.Y + LocalY) : (int)MathF.Round(LocalY);
        Runtime.ShowHierarchyContextMenuFromRetained(OwningHostId, HostX, HostY, EntityId);
        Runtime.FlushRetainedInputUi();
    }

    internal void HandleEntityDrop(string SourceEntityId, string TargetEntityId, string Placement)
    {
        Runtime?.InvokeUiAction($"editor.hierarchy-drop:{SourceEntityId}:{TargetEntityId}:{Placement}");
    }

    internal void HandlePrefabDrop(string PrefabAssetId, string? TargetParentEntityId)
    {
        var Encoded = Uri.EscapeDataString(PrefabAssetId);
        var ParentSuffix = TargetParentEntityId ?? string.Empty;
        Runtime?.InvokeUiAction($"editor.prefab-instantiate:{Encoded}|{ParentSuffix}");
    }

    private static string BuildStructureSignature(
        IReadOnlyList<EditorHierarchyRowSnapshot> Rows,
        string? SelectedEntityId,
        bool DragEnabled)
    {
        var Builder = new StringBuilder(Rows.Count * 40 + 32);
        Builder.Append(DragEnabled ? '1' : '0')
            .Append('|')
            .Append(SelectedEntityId ?? string.Empty);
        for (var Index = 0; Index < Rows.Count; Index++)
        {
            var Row = Rows[Index];
            Builder.Append('|')
                .Append(Row.EntityId)
                .Append(':')
                .Append(Row.Name)
                .Append(':')
                .Append(Row.KindLabel)
                .Append(':')
                .Append(Row.IconSource)
                .Append(':')
                .Append(Row.Depth)
                .Append(':')
                .Append(Row.HasChildren ? '1' : '0')
                .Append(':')
                .Append(Row.Expanded ? '1' : '0');
        }
        return Builder.ToString();
    }
}

internal readonly record struct EditorHierarchyRowSnapshot(
    string EntityId,
    string Name,
    string KindLabel,
    string IconSource,
    int Depth,
    bool HasChildren,
    bool Expanded);
