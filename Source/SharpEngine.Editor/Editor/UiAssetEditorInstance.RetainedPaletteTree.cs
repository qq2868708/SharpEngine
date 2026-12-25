using SharpEngine.Assets;
using SharpEngine.UI;

namespace SharpEngine.Editor;

internal sealed partial class UiAssetEditorInstance
{
    private static readonly UiInteractiveStyle PaletteTreeSearchInputStyle = new()
    {
        StyleId = "ui-editor.palette-tree-search",
        TargetKind = "TextInput",
        Normal = new UiVisualStateStyle
        {
            Background = UiBrush.Solid(AssetEditorRetainedUi.InputBackgroundColor),
            BorderColor = AssetEditorRetainedUi.InputBorderColor,
            TextColor = AssetEditorRetainedUi.TextPrimaryColor,
        },
        Hovered = new UiVisualStateStyle
        {
            Background = UiBrush.Solid(new UiColor(28, 33, 41, 255)),
            BorderColor = new UiColor(78, 92, 112, 255),
            TextColor = AssetEditorRetainedUi.TextPrimaryColor,
        },
        Focused = new UiVisualStateStyle
        {
            Background = UiBrush.Solid(new UiColor(22, 26, 33, 255)),
            BorderColor = AssetEditorRetainedUi.AccentColor,
            TextColor = AssetEditorRetainedUi.TextPrimaryColor,
        },
        BorderThickness = 1.0f,
        CornerRadius = 3.0f,
        FontSize = 11.5f,
        Padding = UiThickness.Symmetric(6.0f, 3.0f),
        TransitionSeconds = 0.05f,
    };

    private static readonly UiInteractiveStyle PaletteCategoryHeaderStyle = new()
    {
        StyleId = "ui-editor.palette-category",
        TargetKind = "Button",
        Normal = new UiVisualStateStyle
        {
            Background = UiBrush.Solid(new UiColor(37, 42, 52, 255)),
            BorderColor = AssetEditorRetainedUi.BorderColor,
            TextColor = AssetEditorRetainedUi.TextPrimaryColor,
        },
        Hovered = new UiVisualStateStyle
        {
            Background = UiBrush.Solid(new UiColor(47, 54, 68, 255)),
            BorderColor = new UiColor(72, 84, 102, 255),
            TextColor = new UiColor(246, 250, 255, 255),
        },
        Pressed = new UiVisualStateStyle
        {
            Background = UiBrush.Solid(new UiColor(40, 48, 60, 255)),
            BorderColor = AssetEditorRetainedUi.AccentColor,
            TextColor = new UiColor(246, 250, 255, 255),
        },
        BorderThickness = 1.0f,
        CornerRadius = 3.0f,
        FontRole = UiFontRole.Bold,
        FontSize = 11.5f,
        Padding = new UiThickness(6.0f, 3.0f, 8.0f, 3.0f),
        TransitionSeconds = 0.05f,
    };

    private static readonly UiInteractiveStyle PaletteItemButtonStyle = new()
    {
        StyleId = "ui-editor.palette-item",
        TargetKind = "Button",
        Normal = new UiVisualStateStyle
        {
            Background = UiBrush.Solid(AssetEditorRetainedUi.SurfaceColor),
            BorderColor = AssetEditorRetainedUi.BorderColor,
            TextColor = AssetEditorRetainedUi.TextPrimaryColor,
        },
        Hovered = new UiVisualStateStyle
        {
            Background = UiBrush.Solid(new UiColor(47, 55, 68, 255)),
            BorderColor = new UiColor(78, 92, 112, 255),
            TextColor = new UiColor(246, 250, 255, 255),
        },
        Pressed = new UiVisualStateStyle
        {
            Background = UiBrush.Solid(new UiColor(39, 46, 58, 255)),
            BorderColor = AssetEditorRetainedUi.AccentColor,
            TextColor = new UiColor(246, 250, 255, 255),
        },
        Disabled = new UiVisualStateStyle
        {
            Background = UiBrush.Solid(AssetEditorRetainedUi.RecessedWellColor),
            BorderColor = AssetEditorRetainedUi.BorderColor,
            TextColor = AssetEditorRetainedUi.TextMutedColor,
        },
        BorderThickness = 1.0f,
        CornerRadius = 3.0f,
        FontSize = 11.5f,
        Padding = new UiThickness(8.0f, 3.0f, 8.0f, 3.0f),
        TransitionSeconds = 0.05f,
    };

    private static readonly (string Key, string Label, string Badge, string[] Types)[] BuiltinPaletteCategories =
    [
        ("Panel", "Panel", "Panel", ["Canvas", "Overlay", "HorizontalStack", "VerticalStack", "WrapStack", "UniformGrid", "ScrollView", "SplitPanel"]),
        ("Common", "Common", "Common", ["Panel", "Text", "Image", "Button", "CheckBox", "ProgressBar", "Slider"]),
        ("Input", "Input", "Input", ["TextInput", "NumberInput", "Select", "ColorPicker", "TreeView", "ListView"]),
        ("Primitives", "Primitives", "Template", ["Slot", "WidgetUse", "If", "Repeat"]),
    ];

    private TreeViewWidget? RetainedWidgetTree;

    private sealed record PaletteEntry(
        string Id,
        string Label,
        string Badge,
        string Action,
        string IconUri,
        string SearchKey,
        bool Enabled);

    private string GetElementsSignature()
    {
        return $"{Document.Revision}|{SelectedNodeId}|{IsReadOnly}|{TreeSearch}|{TreeStateRevision}|{CurrentDocument?.Controller}|{UiControllerRegistry.AllMetadata().Count}|{UiBehaviorRegistry.AllMetadata().Count}";
    }

    private void RebuildElementsPane(UiHost Host)
    {
        var Root = new VerticalStackWidget
        {
            Id = "uiElementsPaneRoot",
            Padding = UiThickness.All(8.0f),
            Gap = 6.0f,
            Slot = new UiLayoutSlot
            {
                Width = UiAxisSize.Fill(),
                Height = UiAxisSize.Fill(),
            },
            LocalStyle = new UiLocalStyleOverrides
            {
                BackgroundColor = AssetEditorRetainedUi.RecessedWellColor,
            },
        };

        if (CurrentDocument is null)
        {
            var EmptyCard = new PanelWidget
            {
                Id = "uiElementsEmptyCard",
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
                Text = "Parse error in .sui document.",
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
                    TextOverflow = UiTextOverflow.Wrap,
                },
            });
            Root.AddChild(EmptyCard);
            Host.Root = Root;
            return;
        }

        var SearchBar = new HorizontalStackWidget
        {
            Id = "uiTreeSearchBar",
            Gap = 4.0f,
            Slot = new UiLayoutSlot
            {
                Width = UiAxisSize.Fill(),
                Height = UiAxisSize.Auto,
            },
        };

        var TreeSearchInput = new TextInputWidget
        {
            Id = "uiTreeSearch",
            Value = TreeSearch,
            Placeholder = "Search name, type or id",
            ActionName = "editor.ui-tree-search:",
            Enabled = true,
            Focusable = true,
            KeepFocusOnSubmit = true,
            Style = PaletteTreeSearchInputStyle,
            Slot = new UiLayoutSlot
            {
                Width = UiAxisSize.Fill(),
                Height = UiAxisSize.Fixed(24.0f),
                VerticalAlignment = UiAlignment.Center,
            },
        };
        TreeSearchInput.TextCommitted += Value =>
        {
            TryHandleAction("editor.ui-tree-search:" + Value);
        };
        SearchBar.AddChild(TreeSearchInput);

        if (!string.IsNullOrWhiteSpace(TreeSearch))
        {
            var ClearButton = CreateCompactToolButton(
                "uiTreeClear",
                "Clear",
                () =>
                {
                    TryHandleAction("editor.ui-tree-search:");
                },
                Enabled: true,
                ActionName: "editor.ui-tree-search:",
                Height: 24.0f);
            SearchBar.AddChild(ClearButton);
        }
        Root.AddChild(SearchBar);

        var ActionBar = new WrapStackWidget
        {
            Id = "uiTreeActionBar",
            Gap = 4.0f,
            RowGap = 4.0f,
            Slot = new UiLayoutSlot
            {
                Width = UiAxisSize.Fill(),
                Height = UiAxisSize.Auto,
            },
        };

        ActionBar.AddChild(CreateCompactToolButton(
            "uiTreeExpand",
            "Expand",
            () =>
            {
                TryHandleAction("editor.ui-tree-expand");
            },
            Enabled: true,
            ActionName: "editor.ui-tree-expand"));

        ActionBar.AddChild(CreateCompactToolButton(
            "uiTreeCollapse",
            "Collapse",
            () =>
            {
                TryHandleAction("editor.ui-tree-collapse");
            },
            Enabled: true,
            ActionName: "editor.ui-tree-collapse"));

        var CanMoveUp = !IsReadOnly && CanExecuteCommand("move-up");
        ActionBar.AddChild(CreateCompactToolButton(
            "uiTreeMoveUp",
            "Up",
            () =>
            {
                ExecuteCommand("move-up");
            },
            Enabled: CanMoveUp,
            ActionName: "editor.asset-command:move-up"));

        var CanMoveDown = !IsReadOnly && CanExecuteCommand("move-down");
        ActionBar.AddChild(CreateCompactToolButton(
            "uiTreeMoveDown",
            "Down",
            () =>
            {
                ExecuteCommand("move-down");
            },
            Enabled: CanMoveDown,
            ActionName: "editor.asset-command:move-down"));

        var CanDuplicate = !IsReadOnly && CanExecuteCommand("duplicate");
        ActionBar.AddChild(CreateCompactToolButton(
            "uiTreeDuplicate",
            "Dup",
            () =>
            {
                ExecuteCommand("duplicate");
            },
            Enabled: CanDuplicate,
            ActionName: "editor.asset-command:duplicate"));

        var CanDelete = !IsReadOnly && CanExecuteCommand("delete");
        ActionBar.AddChild(CreateCompactToolButton(
            "uiTreeDelete",
            "Del",
            () =>
            {
                ExecuteCommand("delete");
            },
            Enabled: CanDelete,
            Danger: true,
            ActionName: "editor.asset-command:delete"));

        var Selected = FindSelectedNode();
        var IsSelectedRef = Selected is not null &&
            string.Equals(Selected.Type, "WidgetUse", StringComparison.Ordinal) &&
            !string.IsNullOrWhiteSpace(Selected.Props.ComponentAsset);
        if (IsSelectedRef)
        {
            var OpenRefAction = "editor.ui-open-ref:" + Uri.EscapeDataString(Selected!.Props.ComponentAsset!);
            ActionBar.AddChild(CreateCompactToolButton(
                "uiTreeOpenRef-" + Selected.Id,
                "Open Ref",
                () =>
                {
                    TryHandleAction(OpenRefAction);
                },
                Enabled: true,
                Accent: true,
                ActionName: OpenRefAction));
        }

        Root.AddChild(ActionBar);

        var BoundNodeIds = CollectBoundNodeIds(CurrentDocument);
        var TreeNodes = new List<UiTreeNode>();
        var ByKey = new Dictionary<string, UiWidgetNode>(StringComparer.Ordinal);
        CollectTreeNodes(CurrentDocument.Root, null, TreeNodes, ByKey);

        var Included = string.IsNullOrEmpty(TreeSearch) ? null : ComputeIncludedTreeKeys(CurrentDocument.Root);
        var Visible = UiTreeProjection.Visible(TreeNodes, CollapsedTreeNodes, Included);
        var Rows = new UiTreeRow[Visible.Count];
        for (var Index = 0; Index < Visible.Count; Index++)
        {
            var Entry = Visible[Index];
            var Node = ByKey[Entry.Key];
            var IsRef = string.Equals(Node.Type, "WidgetUse", StringComparison.Ordinal);
            var Display = string.IsNullOrWhiteSpace(Node.Name) ? Node.Id : Node.Name;
            var Detail = IsRef
                ? $"REF / {Node.Props.ComponentAsset} / #{Node.Id}"
                : $"{Node.Type} / #{Node.Id}";
            if (BoundNodeIds.Contains(Node.Id))
            {
                Detail += " · [C# Bound]";
            }
            if (Node.Behaviors.Count == 1)
            {
                Detail += " · [1 Behavior]";
            }
            else if (Node.Behaviors.Count > 1)
            {
                Detail += $" · [{Node.Behaviors.Count} Behaviors]";
            }

            Rows[Index] = new UiTreeRow(
                Key: Node.Id,
                Name: Display,
                Detail: Detail,
                Icon: EditorResourceUris.IconSource(ResolveWidgetIcon(Node.Type)),
                Depth: Entry.Depth,
                Selected: string.Equals(Node.Id, SelectedNodeId, StringComparison.Ordinal),
                HasChildren: Entry.HasChildren,
                Expanded: Entry.Expanded,
                SelectAction: "editor.ui-select:" + Uri.EscapeDataString(Node.Id),
                ToggleAction: Entry.HasChildren ? "editor.ui-tree-toggle:" + Uri.EscapeDataString(Node.Id) : string.Empty,
                ElementId: "uiTreeNode-" + Node.Id,
                ToggleId: Entry.HasChildren ? "uiTreeToggle-" + Node.Id : string.Empty,
                Enabled: true,
                ToggleEnabled: string.IsNullOrEmpty(TreeSearch),
                RowClass: IsRef ? "reference" : string.Empty);
        }

        var Tree = EnsureRetainedWidgetTree();
        Tree.EmptyText = string.IsNullOrWhiteSpace(TreeSearch) ? "No widgets" : "No matching widgets";
        Tree.SetRows(Rows);
        Tree.Parent?.RemoveChild(Tree);
        Root.AddChild(Tree);

        Host.Root = Root;
    }

    private string GetControlsSignature()
    {
        return $"{IsReadOnly}|{PaletteSearch}|{PaletteStateRevision}|{Context.Runtime.Assets?.Assets.Count ?? 0}|{UiCustomWidgetRegistry.AllMetadata().Count}";
    }

    private void RebuildControlsPane(UiHost Host)
    {
        var HasQuery = !string.IsNullOrWhiteSpace(PaletteSearch);
        var Query = PaletteSearch.Trim();

        var Root = new VerticalStackWidget
        {
            Id = "uiControlsPaneRoot",
            Padding = UiThickness.All(8.0f),
            Gap = 6.0f,
            Slot = new UiLayoutSlot
            {
                Width = UiAxisSize.Fill(),
                Height = UiAxisSize.Fill(),
            },
            LocalStyle = new UiLocalStyleOverrides
            {
                BackgroundColor = AssetEditorRetainedUi.RecessedWellColor,
            },
        };

        var SearchBar = new HorizontalStackWidget
        {
            Id = "uiPaletteSearchBar",
            Gap = 4.0f,
            Slot = new UiLayoutSlot
            {
                Width = UiAxisSize.Fill(),
                Height = UiAxisSize.Auto,
            },
        };

        var PaletteSearchInput = new TextInputWidget
        {
            Id = "uiPaletteSearch",
            Value = PaletteSearch,
            Placeholder = "Search Palette",
            ActionName = "editor.ui-palette-search:",
            Enabled = true,
            Focusable = true,
            KeepFocusOnSubmit = true,
            Style = PaletteTreeSearchInputStyle,
            Slot = new UiLayoutSlot
            {
                Width = UiAxisSize.Fill(),
                Height = UiAxisSize.Fixed(24.0f),
                VerticalAlignment = UiAlignment.Center,
            },
        };
        PaletteSearchInput.TextCommitted += Value =>
        {
            TryHandleAction("editor.ui-palette-search:" + Value);
        };
        SearchBar.AddChild(PaletteSearchInput);

        if (HasQuery)
        {
            var ClearButton = CreateCompactToolButton(
                "uiPaletteClear",
                "Clear",
                () =>
                {
                    TryHandleAction("editor.ui-palette-search:");
                },
                Enabled: true,
                ActionName: "editor.ui-palette-search:",
                Height: 24.0f);
            SearchBar.AddChild(ClearButton);
        }
        Root.AddChild(SearchBar);

        var PaletteScroll = new ScrollViewWidget
        {
            Id = "uiEditorPalette",
            AllowVertical = true,
            AllowHorizontal = false,
            WheelStep = 40.0f,
            Slot = new UiLayoutSlot
            {
                Width = UiAxisSize.Fill(),
                Height = UiAxisSize.Fill(),
                ClipContent = true,
            },
            LocalStyle = new UiLocalStyleOverrides
            {
                BackgroundColor = AssetEditorRetainedUi.RecessedWellColor,
            },
        };

        var ScrollContent = new VerticalStackWidget
        {
            Id = "uiPaletteScrollContent",
            Padding = new UiThickness(0.0f, 0.0f, 2.0f, 0.0f),
            Gap = 4.0f,
            Slot = new UiLayoutSlot
            {
                Width = UiAxisSize.Fill(),
                Height = UiAxisSize.Auto,
            },
        };

        var RenderedCategories = 0;

        foreach (var Category in BuiltinPaletteCategories)
        {
            var Entries = new List<PaletteEntry>(Category.Types.Length);
            for (var Index = 0; Index < Category.Types.Length; Index++)
            {
                var TypeName = Category.Types[Index];
                Entries.Add(new PaletteEntry(
                    "uiPalette-" + TypeName,
                    TypeName,
                    Category.Badge,
                    "editor.ui-add:" + TypeName,
                    EditorResourceUris.IconSource(ResolveWidgetIcon(TypeName)),
                    $"{TypeName} {Category.Label}",
                    !IsReadOnly));
            }
            if (AppendRetainedPaletteCategory(ScrollContent, Category.Key, Category.Label, Entries, HasQuery, Query, ShowEmptyNote: false))
            {
                RenderedCategories++;
            }
        }

        var Customs = UiCustomWidgetRegistry.AllMetadata();
        var CustomGroups = new Dictionary<string, List<PaletteEntry>>(StringComparer.OrdinalIgnoreCase);
        var UserCreatedEntries = new List<PaletteEntry>();

        var Assets = Context.Runtime.Assets?.Assets;
        if (Assets is not null)
        {
            var ReusableDocs = Assets
                .Where(Item => Item.Exists &&
                    string.Equals(Item.Type, "UiDocument", StringComparison.OrdinalIgnoreCase) &&
                    !string.Equals(Item.Id, Asset.Id, StringComparison.OrdinalIgnoreCase) &&
                    !string.Equals(Item.Id, "engine://ui/main", StringComparison.OrdinalIgnoreCase))
                .OrderBy(Item => Item.Name, StringComparer.OrdinalIgnoreCase)
                .ThenBy(Item => Item.Id, StringComparer.OrdinalIgnoreCase);

            foreach (var DocDesc in ReusableDocs)
            {
                var Cyclic = WouldReferenceCreateCycle(DocDesc.Id);
                UserCreatedEntries.Add(new PaletteEntry(
                    "uiPaletteAsset-" + SanitizeDomId(DocDesc.Id),
                    DocDesc.Name,
                    Cyclic ? "Cycle" : "Sub-UI",
                    "editor.ui-add-ref:" + Uri.EscapeDataString(DocDesc.Id),
                    EditorResourceUris.IconSource("control-reference"),
                    $"{DocDesc.Name} {DocDesc.Id} User Created Sub-UI",
                    !IsReadOnly && !Cyclic));
            }
        }

        for (var Index = 0; Index < Customs.Count; Index++)
        {
            var Meta = Customs[Index];
            var Payload = "CustomWidget:" + Uri.EscapeDataString(Meta.TypeId);
            var Entry = new PaletteEntry(
                "uiPaletteCustom-" + SanitizeDomId(Meta.TypeId),
                Meta.DisplayName,
                "C#",
                "editor.ui-add:" + Payload,
                EditorResourceUris.IconSource("ui"),
                $"{Meta.DisplayName} {Meta.TypeId} {Meta.Category}",
                !IsReadOnly);

            if (string.IsNullOrWhiteSpace(Meta.Category) ||
                string.Equals(Meta.Category, "Custom", StringComparison.OrdinalIgnoreCase) ||
                string.Equals(Meta.Category, "User Created", StringComparison.OrdinalIgnoreCase))
            {
                UserCreatedEntries.Add(Entry);
            }
            else
            {
                List<PaletteEntry>? Bucket;
                if (!CustomGroups.TryGetValue(Meta.Category, out Bucket) || Bucket is null)
                {
                    Bucket = new List<PaletteEntry>();
                    CustomGroups[Meta.Category] = Bucket;
                }
                Bucket.Add(Entry);
            }
        }

        foreach (var Group in CustomGroups.OrderBy(Pair => Pair.Key, StringComparer.OrdinalIgnoreCase))
        {
            if (AppendRetainedPaletteCategory(ScrollContent, "Custom-" + Group.Key, Group.Key, Group.Value, HasQuery, Query, ShowEmptyNote: false))
            {
                RenderedCategories++;
            }
        }

        if (AppendRetainedPaletteCategory(ScrollContent, "UserCreated", "User Created", UserCreatedEntries, HasQuery, Query, ShowEmptyNote: true))
        {
            RenderedCategories++;
        }

        if (HasQuery && RenderedCategories == 0)
        {
            ScrollContent.AddChild(new TextWidget
            {
                Id = "uiPaletteEmptySearch",
                Text = "No matching palette items.",
                HitTestVisible = false,
                Slot = new UiLayoutSlot
                {
                    Width = UiAxisSize.Fill(),
                    Height = UiAxisSize.Auto,
                },
                LocalStyle = new UiLocalStyleOverrides
                {
                    Padding = UiThickness.Symmetric(4.0f, 6.0f),
                    FontSize = 11.5f,
                    TextColor = AssetEditorRetainedUi.TextMutedColor,
                    TextOverflow = UiTextOverflow.Wrap,
                },
            });
        }

        PaletteScroll.AddChild(ScrollContent);
        Root.AddChild(PaletteScroll);
        Host.Root = Root;
    }

    private TreeViewWidget EnsureRetainedWidgetTree()
    {
        if (RetainedWidgetTree is not null)
        {
            return RetainedWidgetTree;
        }

        var Tree = new TreeViewWidget
        {
            Id = "uiWidgetTree",
            Style = AssetEditorRetainedUi.TreeViewStyle,
            EmptyText = "No widgets",
            Slot = new UiLayoutSlot
            {
                Width = UiAxisSize.Fill(),
                Height = UiAxisSize.Fill(),
                ClipContent = true,
            },
        };
        Tree.RowSelected += Row =>
        {
            if (!string.IsNullOrEmpty(Row.SelectAction))
            {
                TryHandleAction(Row.SelectAction);
            }
        };
        Tree.RowToggled += Row =>
        {
            if (!string.IsNullOrEmpty(Row.ToggleAction))
            {
                TryHandleAction(Row.ToggleAction);
            }
        };

        RetainedWidgetTree = Tree;
        return Tree;
    }

    private bool AppendRetainedPaletteCategory(
        VerticalStackWidget Container,
        string CategoryKey,
        string CategoryLabel,
        IReadOnlyList<PaletteEntry> Entries,
        bool HasQuery,
        string Query,
        bool ShowEmptyNote)
    {
        var Filtered = new List<PaletteEntry>(Entries.Count);
        for (var Index = 0; Index < Entries.Count; Index++)
        {
            var Entry = Entries[Index];
            if (!HasQuery ||
                Entry.Label.Contains(Query, StringComparison.OrdinalIgnoreCase) ||
                Entry.SearchKey.Contains(Query, StringComparison.OrdinalIgnoreCase) ||
                CategoryLabel.Contains(Query, StringComparison.OrdinalIgnoreCase))
            {
                Filtered.Add(Entry);
            }
        }

        if (HasQuery && Filtered.Count == 0)
        {
            return false;
        }

        var Expanded = HasQuery || !CollapsedPaletteCategories.Contains(CategoryKey);
        var ToggleAction = "editor.ui-palette-toggle:" + Uri.EscapeDataString(CategoryKey);
        var HeaderButton = new ButtonWidget
        {
            Id = "uiPaletteCat-" + SanitizeDomId(CategoryKey),
            Text = $"{CategoryLabel} ({Filtered.Count})",
            ImageAsset = EditorResourceUris.IconSource(Expanded ? "chevron-down" : "chevron-right"),
            IsExpanded = Expanded,
            Enabled = true,
            Focusable = true,
            ActionName = ToggleAction,
            Style = PaletteCategoryHeaderStyle,
            LocalStyle = new UiLocalStyleOverrides
            {
                TextAlignment = UiTextAlignment.Left,
            },
            Slot = new UiLayoutSlot
            {
                Width = UiAxisSize.Fill(),
                Height = UiAxisSize.Fixed(24.0f),
            },
        };
        HeaderButton.Clicked += () =>
        {
            TryHandleAction(ToggleAction);
        };
        Container.AddChild(HeaderButton);

        if (!Expanded)
        {
            return true;
        }

        var GroupStack = new VerticalStackWidget
        {
            Gap = 3.0f,
            Padding = new UiThickness(6.0f, 2.0f, 0.0f, 4.0f),
            Slot = new UiLayoutSlot
            {
                Width = UiAxisSize.Fill(),
                Height = UiAxisSize.Auto,
            },
        };

        if (Filtered.Count == 0 && ShowEmptyNote)
        {
            GroupStack.AddChild(new TextWidget
            {
                Text = "Create a sub .sui asset or [UiWidget] class to quick-add here.",
                HitTestVisible = false,
                Slot = new UiLayoutSlot
                {
                    Width = UiAxisSize.Fill(),
                    Height = UiAxisSize.Auto,
                },
                LocalStyle = new UiLocalStyleOverrides
                {
                    Padding = UiThickness.Symmetric(4.0f, 3.0f),
                    FontSize = 11.0f,
                    TextColor = AssetEditorRetainedUi.TextMutedColor,
                    TextOverflow = UiTextOverflow.Wrap,
                },
            });
        }
        else
        {
            for (var Index = 0; Index < Filtered.Count; Index++)
            {
                var Entry = Filtered[Index];
                var DisplayText = string.IsNullOrEmpty(Entry.Badge)
                    ? Entry.Label
                    : $"{Entry.Label}  [{Entry.Badge}]";
                var ItemAction = Entry.Action;
                var ItemButton = new ButtonWidget
                {
                    Id = Entry.Id,
                    Text = DisplayText,
                    ImageAsset = Entry.IconUri,
                    Tooltip = string.IsNullOrEmpty(Entry.Badge) ? Entry.Label : $"{Entry.Label} ({Entry.Badge})",
                    Enabled = Entry.Enabled,
                    Focusable = Entry.Enabled,
                    ActionName = Entry.Enabled ? ItemAction : string.Empty,
                    Style = PaletteItemButtonStyle,
                    LocalStyle = new UiLocalStyleOverrides
                    {
                        TextAlignment = UiTextAlignment.Left,
                    },
                    Slot = new UiLayoutSlot
                    {
                        Width = UiAxisSize.Fill(),
                        Height = UiAxisSize.Fixed(24.0f),
                    },
                };
                if (Entry.Enabled)
                {
                    ItemButton.Clicked += () =>
                    {
                        TryHandleAction(ItemAction);
                    };
                }
                GroupStack.AddChild(ItemButton);
            }
        }

        Container.AddChild(GroupStack);
        return true;
    }

    private static ButtonWidget CreateCompactToolButton(
        string Id,
        string Label,
        Action OnClick,
        bool Enabled,
        bool Accent = false,
        bool Danger = false,
        string? ActionName = null,
        float Height = 22.0f)
    {
        var Button = AssetEditorRetainedUi.CreateButton(
            Id,
            Label,
            OnClick,
            Enabled: Enabled,
            Accent: Accent,
            Danger: Danger,
            Selected: false,
            ActionName: ActionName,
            Height: Height);
        Button.LocalStyle = new UiLocalStyleOverrides
        {
            Padding = UiThickness.Symmetric(7.0f, 2.0f),
            FontSize = 11.0f,
        };
        return Button;
    }

    private static HashSet<string> CollectBoundNodeIds(UiDocumentAsset Doc)
    {
        var BoundNodeIds = new HashSet<string>(StringComparer.Ordinal);
        if (string.IsNullOrWhiteSpace(Doc.Controller))
        {
            return BoundNodeIds;
        }
        UiControllerMetadata? CtrlMeta = null;
        if (UiControllerRegistry.TryGetMetadata(Doc.Controller, out CtrlMeta) && CtrlMeta is not null)
        {
            for (var Index = 0; Index < CtrlMeta.WidgetSlots.Count; Index++)
            {
                BoundNodeIds.Add(CtrlMeta.WidgetSlots[Index].WidgetId);
            }
            for (var Index = 0; Index < CtrlMeta.ControllerSlots.Count; Index++)
            {
                BoundNodeIds.Add(CtrlMeta.ControllerSlots[Index].NodeId);
            }
        }
        return BoundNodeIds;
    }

    private static void CollectTreeNodes(
        UiWidgetNode Node,
        string? ParentId,
        List<UiTreeNode> Output,
        Dictionary<string, UiWidgetNode> ByKey)
    {
        Output.Add(new UiTreeNode(Node.Id, ParentId));
        ByKey[Node.Id] = Node;
        if (string.Equals(Node.Type, "WidgetUse", StringComparison.Ordinal))
        {
            return;
        }
        for (var Index = 0; Index < Node.Children.Count; Index++)
        {
            CollectTreeNodes(Node.Children[Index], Node.Id, Output, ByKey);
        }
    }

    private HashSet<string> ComputeIncludedTreeKeys(UiWidgetNode Root)
    {
        var Included = new HashSet<string>(StringComparer.Ordinal);
        Visit(Root, []);
        return Included;

        void Visit(UiWidgetNode Node, List<string> Ancestors)
        {
            var MatchText = $"{Node.Name} {Node.Type} {Node.Id} {Node.StyleId} {Node.Props.ComponentAsset}";
            var Matches = MatchText.Contains(TreeSearch, StringComparison.OrdinalIgnoreCase);
            if (Matches)
            {
                Included.Add(Node.Id);
                for (var Index = 0; Index < Ancestors.Count; Index++)
                {
                    Included.Add(Ancestors[Index]);
                }
            }
            if (string.Equals(Node.Type, "WidgetUse", StringComparison.Ordinal))
            {
                return;
            }
            Ancestors.Add(Node.Id);
            for (var Index = 0; Index < Node.Children.Count; Index++)
            {
                Visit(Node.Children[Index], Ancestors);
            }
            Ancestors.RemoveAt(Ancestors.Count - 1);
        }
    }

    private static string ResolveWidgetIcon(string TypeName)
    {
        return TypeName switch
        {
            "Canvas" or "Overlay" or "ScrollView" or "SplitPanel" or "Panel" or "WrapStack" or "UniformGrid" => "control-container",
            "HorizontalStack" => "control-horizontal",
            "VerticalStack" => "control-vertical",
            "Slot" => "control-slot",
            "WidgetUse" => "control-reference",
            "If" => "filter",
            "Repeat" => "reset",
            "Text" => "control-text",
            "Image" => "texture",
            "Button" => "control-button",
            "TextInput" or "NumberInput" => "control-input",
            "CheckBox" => "control-checkbox",
            "Select" => "list",
            "Slider" => "control-slider",
            "ProgressBar" => "control-progress",
            "ColorPicker" => "style",
            "TreeView" or "ListView" => "list",
            _ => "ui",
        };
    }
}
