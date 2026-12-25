using SharpEngine.UI;
using SharpEngine.World;

namespace SharpEngine.Editor;

[UiController("editor.ui.scene-hierarchy", "Editor Scene Hierarchy")]
public sealed partial class EditorSceneHierarchyController : UiControllerBase
{
    internal const string EntityDragKind = "editor.hierarchy-entity";
    internal const string PrefabDragKind = "editor.prefab-asset";

    private sealed class HierarchyEntityDragDropBehavior : UiBehaviorBase
    {
        private readonly EditorSceneHierarchyController Controller;
        private readonly string EntityId;
        private readonly string EntityName;
        private readonly bool CanDrag;
        private readonly bool Selected;

        public HierarchyEntityDragDropBehavior(
            EditorSceneHierarchyController Controller,
            string EntityId,
            string EntityName,
            bool CanDrag,
            bool Selected)
        {
            this.Controller = Controller;
            this.EntityId = EntityId;
            this.EntityName = EntityName;
            this.CanDrag = CanDrag;
            this.Selected = Selected;
        }

        protected override UiDragPayload? TryBeginDrag(float X, float Y)
        {
            if (!CanDrag)
            {
                return null;
            }
            return new UiDragPayload(
                EntityDragKind,
                EntityId,
                EntityName,
                Owner,
                new UiColor(97, 156, 224, 255));
        }

        protected override void OnDragCompleted(UiDragPayload Payload, bool Accepted)
        {
        }

        protected override bool CanAcceptDrop(UiDragPayload Payload)
        {
            if (string.Equals(Payload.Kind, PrefabDragKind, StringComparison.Ordinal) &&
                Payload.Data is string PrefabAssetId &&
                !string.IsNullOrWhiteSpace(PrefabAssetId))
            {
                return true;
            }
            if (CanDrag &&
                string.Equals(Payload.Kind, EntityDragKind, StringComparison.Ordinal) &&
                Payload.Data is string SourceEntityId &&
                !string.IsNullOrWhiteSpace(SourceEntityId) &&
                !string.Equals(SourceEntityId, EntityId, StringComparison.Ordinal))
            {
                return true;
            }
            return false;
        }

        protected override void OnDragHoverChanged(UiDragPayload? Payload, bool IsHovered)
        {
            var Button = Owner as ButtonWidget;
            if (Button is null)
            {
                return;
            }
            if (IsHovered && Payload is not null)
            {
                Button.LocalStyle = CreateDropHoverRowStyle();
            }
            else
            {
                Button.LocalStyle = CreateEntityRowStyle(Selected);
            }
        }

        protected override bool OnDrop(UiDragPayload Payload, float X, float Y)
        {
            if (string.Equals(Payload.Kind, PrefabDragKind, StringComparison.Ordinal) &&
                Payload.Data is string PrefabAssetId &&
                !string.IsNullOrWhiteSpace(PrefabAssetId))
            {
                Controller.HandlePrefabDrop(PrefabAssetId, EntityId);
                return true;
            }
            if (CanDrag &&
                string.Equals(Payload.Kind, EntityDragKind, StringComparison.Ordinal) &&
                Payload.Data is string SourceEntityId &&
                !string.IsNullOrWhiteSpace(SourceEntityId) &&
                !string.Equals(SourceEntityId, EntityId, StringComparison.Ordinal))
            {
                var Placement = "inside";
                if (Owner is not null && Owner.ArrangedBounds.Height > 4.0f)
                {
                    var LocalRatio = (Y - Owner.ArrangedBounds.Y) / Owner.ArrangedBounds.Height;
                    if (LocalRatio < 0.25f)
                    {
                        Placement = "before";
                    }
                    else if (LocalRatio > 0.75f)
                    {
                        Placement = "after";
                    }
                }
                Controller.HandleEntityDrop(SourceEntityId, EntityId, Placement);
                return true;
            }
            return false;
        }
    }

    private sealed class HierarchyRootDropBehavior : UiBehaviorBase
    {
        private readonly EditorSceneHierarchyController Controller;

        public HierarchyRootDropBehavior(EditorSceneHierarchyController Controller)
        {
            this.Controller = Controller;
        }

        protected override bool CanAcceptDrop(UiDragPayload Payload)
        {
            if (string.Equals(Payload.Kind, PrefabDragKind, StringComparison.Ordinal) &&
                Payload.Data is string PrefabAssetId &&
                !string.IsNullOrWhiteSpace(PrefabAssetId))
            {
                return true;
            }
            if (Controller.CanDragEntities &&
                string.Equals(Payload.Kind, EntityDragKind, StringComparison.Ordinal) &&
                Payload.Data is string SourceEntityId &&
                !string.IsNullOrWhiteSpace(SourceEntityId))
            {
                return true;
            }
            return false;
        }

        protected override void OnDragHoverChanged(UiDragPayload? Payload, bool IsHovered)
        {
            if (Owner is null)
            {
                return;
            }
            if (IsHovered && Payload is not null)
            {
                Owner.LocalStyle = new UiLocalStyleOverrides
                {
                    BackgroundColor = new UiColor(31, 46, 64, 255),
                    BorderColor = new UiColor(112, 169, 223, 255),
                    BorderThickness = 2.0f,
                    CornerRadius = 3.0f,
                };
            }
            else
            {
                Owner.LocalStyle = new UiLocalStyleOverrides
                {
                    BackgroundColor = new UiColor(27, 31, 38, 255),
                    BorderColor = new UiColor(45, 52, 64, 255),
                    BorderThickness = 1.0f,
                    CornerRadius = 3.0f,
                };
            }
        }

        protected override bool OnDrop(UiDragPayload Payload, float X, float Y)
        {
            if (string.Equals(Payload.Kind, PrefabDragKind, StringComparison.Ordinal) &&
                Payload.Data is string PrefabAssetId &&
                !string.IsNullOrWhiteSpace(PrefabAssetId))
            {
                Controller.HandlePrefabDrop(PrefabAssetId, null);
                return true;
            }
            if (Controller.CanDragEntities &&
                string.Equals(Payload.Kind, EntityDragKind, StringComparison.Ordinal) &&
                Payload.Data is string SourceEntityId &&
                !string.IsNullOrWhiteSpace(SourceEntityId))
            {
                Controller.HandleEntityDrop(SourceEntityId, string.Empty, "root");
                return true;
            }
            return false;
        }
    }

    private sealed record RenderedRowEntry(string EntityId, ButtonWidget SelectButton);

    private static readonly UiInteractiveStyle EntityRowInteractiveStyle = new()
    {
        Normal = new UiVisualStateStyle
        {
            Background = UiBrush.Solid(UiColor.Transparent),
            BorderColor = UiColor.Transparent,
            TextColor = new UiColor(210, 219, 232, 255),
        },
        Hovered = new UiVisualStateStyle
        {
            Background = UiBrush.Solid(new UiColor(53, 62, 76, 255)),
            BorderColor = UiColor.Transparent,
            TextColor = new UiColor(240, 246, 255, 255),
        },
        Pressed = new UiVisualStateStyle
        {
            Background = UiBrush.Solid(new UiColor(45, 72, 100, 255)),
            BorderColor = UiColor.Transparent,
            TextColor = new UiColor(245, 250, 255, 255),
        },
        BorderThickness = 0.0f,
        CornerRadius = 2.0f,
        FontSize = 12.0f,
        Padding = UiThickness.Symmetric(6.0f, 2.0f),
        TransitionSeconds = 0.06f,
    };

    private static readonly UiInteractiveStyle ToggleInteractiveStyle = new()
    {
        Normal = new UiVisualStateStyle
        {
            Background = UiBrush.Solid(UiColor.Transparent),
            BorderColor = UiColor.Transparent,
            TextColor = new UiColor(143, 161, 182, 255),
        },
        Hovered = new UiVisualStateStyle
        {
            Background = UiBrush.Solid(new UiColor(50, 59, 73, 255)),
            BorderColor = UiColor.Transparent,
            TextColor = new UiColor(228, 236, 245, 255),
        },
        Pressed = new UiVisualStateStyle
        {
            Background = UiBrush.Solid(new UiColor(43, 62, 84, 255)),
            BorderColor = UiColor.Transparent,
            TextColor = new UiColor(240, 246, 255, 255),
        },
        BorderThickness = 0.0f,
        CornerRadius = 2.0f,
        FontSize = 11.0f,
        Padding = new UiThickness(3.0f, 5.0f, 3.0f, 5.0f),
        TransitionSeconds = 0.05f,
    };

    [UiBindWidget("hierarchySearch")]
    private TextInputWidget? SearchInput;

    [UiBindWidget("hierarchyAddEntity")]
    private ButtonWidget? AddEntityButton;

    [UiBindWidget("hierarchyItems")]
    private ScrollViewWidget? ItemsScroll;

    [UiBindWidget("hierarchyRows")]
    private VerticalStackWidget? RowsContainer;

    private EditorRuntime? Runtime;
    private readonly List<RenderedRowEntry> RenderedRows = new();
    private string LastObservedSearch = string.Empty;
    private string LastStructureSignature = string.Empty;
    private string? LastSelectedEntityId;
    private int LastSyncedVersion = -1;
    private bool ForceDirty = true;

    internal int VisibleRowCount
    {
        get
        {
            return RenderedRows.Count;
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
        if (ItemsScroll is not null)
        {
            ItemsScroll.RightClicked += OnBackgroundRightClicked;
            ItemsScroll.AddBehavior(new HierarchyRootDropBehavior(this));
        }
    }

    internal void SyncIfNeeded(bool Force)
    {
        if (Runtime is null || RowsContainer is null)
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
            if (RenderedRows.Count > 0 || RowsContainer.Children.Count == 0)
            {
                RebuildEmptyState("No active world");
            }
            return;
        }

        var Projected = Runtime.BuildHierarchyRowsSnapshot();
        var SelectedId = Runtime.SelectedHierarchyEntityId;
        var DragEnabled = CanDragEntities;
        var Signature = BuildStructureSignature(Projected, DragEnabled);

        if (string.Equals(Signature, LastStructureSignature, StringComparison.Ordinal))
        {
            if (!string.Equals(SelectedId, LastSelectedEntityId, StringComparison.Ordinal))
            {
                UpdateSelectionInPlace(SelectedId);
            }
            return;
        }

        LastStructureSignature = Signature;
        LastSelectedEntityId = SelectedId;
        RenderedRows.Clear();
        RowsContainer.ClearChildren();

        if (Projected.Count == 0)
        {
            RebuildEmptyState("No matching entities");
            return;
        }

        for (var Index = 0; Index < Projected.Count; Index++)
        {
            var Row = Projected[Index];
            var Selected = string.Equals(Row.EntityId, SelectedId, StringComparison.Ordinal);
            var RowWidget = BuildRowWidget(Row, Selected, DragEnabled, out var SelectButton);
            RowsContainer.AddChild(RowWidget);
            RenderedRows.Add(new RenderedRowEntry(Row.EntityId, SelectButton));
        }
    }

    private void RebuildEmptyState(string Message)
    {
        LastStructureSignature = "EMPTY|" + Message;
        LastSelectedEntityId = null;
        RenderedRows.Clear();
        if (RowsContainer is null)
        {
            return;
        }
        RowsContainer.ClearChildren();
        RowsContainer.AddChild(new TextWidget
        {
            Text = Message,
            HitTestVisible = false,
            Slot = new UiLayoutSlot
            {
                Width = UiAxisSize.Fill(),
                Height = UiAxisSize.Fixed(28.0f),
            },
            LocalStyle = new UiLocalStyleOverrides
            {
                FontSize = 11.5f,
                TextColor = new UiColor(112, 128, 148, 255),
                TextAlignment = UiTextAlignment.Left,
                VerticalAlignment = UiVerticalAlignment.Center,
                Padding = UiThickness.Symmetric(8.0f, 4.0f),
            },
        });
    }

    private void UpdateSelectionInPlace(string? SelectedId)
    {
        LastSelectedEntityId = SelectedId;
        for (var Index = 0; Index < RenderedRows.Count; Index++)
        {
            var Entry = RenderedRows[Index];
            var Selected = string.Equals(Entry.EntityId, SelectedId, StringComparison.Ordinal);
            if (Entry.SelectButton.IsSelected != Selected)
            {
                Entry.SelectButton.IsSelected = Selected;
                Entry.SelectButton.LocalStyle = CreateEntityRowStyle(Selected);
            }
        }
    }

    private HorizontalStackWidget BuildRowWidget(
        EditorHierarchyRowSnapshot Row,
        bool Selected,
        bool DragEnabled,
        out ButtonWidget SelectButton)
    {
        var Indent = 4.0f + Row.Depth * 14.0f;
        var RowContainer = new HorizontalStackWidget
        {
            Gap = 2.0f,
            Padding = new UiThickness(Indent, 1.0f, 4.0f, 1.0f),
            Slot = new UiLayoutSlot
            {
                Width = UiAxisSize.Fill(),
                Height = UiAxisSize.Fixed(26.0f),
            },
        };

        if (Row.HasChildren)
        {
            var EntityId = Row.EntityId;
            var ToggleButton = new ButtonWidget
            {
                Id = "entityToggle-" + EntityId,
                ActionName = "editor.hierarchy-toggle:" + EntityId,
                IsExpanded = Row.Expanded,
                Text = string.Empty,
                ImageAsset = EditorResourceUris.IconSource(Row.Expanded ? "chevron-down" : "chevron-right"),
                Style = ToggleInteractiveStyle,
                Slot = new UiLayoutSlot
                {
                    Width = UiAxisSize.Fixed(18.0f),
                    Height = UiAxisSize.Fixed(24.0f),
                },
            };
            ToggleButton.Clicked += () =>
            {
                Runtime?.InvokeUiAction("editor.hierarchy-toggle:" + EntityId);
            };
            RowContainer.AddChild(ToggleButton);
        }
        else
        {
            RowContainer.AddChild(new PanelWidget
            {
                HitTestVisible = false,
                Slot = new UiLayoutSlot
                {
                    Width = UiAxisSize.Fixed(18.0f),
                    Height = UiAxisSize.Fixed(24.0f),
                },
            });
        }

        var TargetEntityId = Row.EntityId;
        SelectButton = new ButtonWidget
        {
            Id = "entity-" + TargetEntityId,
            ActionName = "editor.select-entity:" + TargetEntityId,
            IsSelected = Selected,
            Text = Row.Name,
            ImageAsset = Row.IconSource,
            Tooltip = $"{Row.Name} ({Row.KindLabel})",
            Style = EntityRowInteractiveStyle,
            LocalStyle = CreateEntityRowStyle(Selected),
            Slot = new UiLayoutSlot
            {
                Width = UiAxisSize.Fill(),
                Height = UiAxisSize.Fixed(24.0f),
            },
        };
        SelectButton.Clicked += () =>
        {
            Runtime?.InvokeUiAction("editor.select-entity:" + TargetEntityId);
        };
        SelectButton.RightClicked += (LocalX, LocalY) =>
        {
            ShowContextMenuAtLocal(TargetEntityId, LocalX, LocalY);
        };
        SelectButton.AddBehavior(new HierarchyEntityDragDropBehavior(
            this,
            TargetEntityId,
            Row.Name,
            DragEnabled,
            Selected));

        RowContainer.AddChild(SelectButton);
        return RowContainer;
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

    private void OnBackgroundRightClicked(float LocalX, float LocalY)
    {
        ShowContextMenuAtLocal(null, LocalX, LocalY);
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
        bool DragEnabled)
    {
        var Builder = new System.Text.StringBuilder(Rows.Count * 40 + 16);
        Builder.Append(DragEnabled ? '1' : '0');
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
                .Append(Row.Depth)
                .Append(':')
                .Append(Row.HasChildren ? '1' : '0')
                .Append(':')
                .Append(Row.Expanded ? '1' : '0');
        }
        return Builder.ToString();
    }

    private static UiLocalStyleOverrides CreateEntityRowStyle(bool Selected)
    {
        if (Selected)
        {
            return new UiLocalStyleOverrides
            {
                BackgroundColor = new UiColor(49, 77, 106, 255),
                BorderColor = new UiColor(93, 148, 210, 255),
                BorderThickness = 1.0f,
                CornerRadius = 2.0f,
                TextColor = new UiColor(238, 245, 255, 255),
                TextAlignment = UiTextAlignment.Left,
                VerticalAlignment = UiVerticalAlignment.Center,
                FontSize = 12.0f,
                Padding = UiThickness.Symmetric(6.0f, 2.0f),
            };
        }
        return new UiLocalStyleOverrides
        {
            TextAlignment = UiTextAlignment.Left,
            VerticalAlignment = UiVerticalAlignment.Center,
            FontSize = 12.0f,
            Padding = UiThickness.Symmetric(6.0f, 2.0f),
        };
    }

    private static UiLocalStyleOverrides CreateDropHoverRowStyle()
    {
        return new UiLocalStyleOverrides
        {
            BackgroundColor = new UiColor(49, 95, 139, 255),
            BorderColor = new UiColor(112, 169, 223, 255),
            BorderThickness = 1.5f,
            CornerRadius = 2.0f,
            TextColor = new UiColor(244, 250, 255, 255),
            TextAlignment = UiTextAlignment.Left,
            VerticalAlignment = UiVerticalAlignment.Center,
            FontSize = 12.0f,
            Padding = UiThickness.Symmetric(6.0f, 2.0f),
        };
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
