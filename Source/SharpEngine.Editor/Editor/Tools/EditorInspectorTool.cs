using System.Globalization;
using System.Text;
using System.Text.Json.Nodes;
using SharpEngine.Components;
using SharpEngine.UI;
using SharpEngine.World;

namespace SharpEngine.Editor;

[UiController("editor.ui.inspector", "Editor Inspector")]
public sealed partial class EditorInspectorController : UiControllerBase
{
    private sealed class InlineColorPickerDraft
    {
        public float Hue;
        public float Saturation;
        public float Value;
        public float Alpha;
    }

    private sealed record ComponentEnabledBinding(
        string ComponentId,
        CheckBoxWidget CheckBox);

    private sealed record FieldInputBinding(
        string ComponentId,
        string Path,
        Type ValueType,
        TextInputWidget Input);

    private sealed record FieldSliderBinding(
        string ComponentId,
        string Path,
        Type ValueType,
        SliderWidget Slider);

    private sealed record FieldBoolBinding(
        string ComponentId,
        string Path,
        CheckBoxWidget CheckBox);

    private sealed record FieldSelectBinding(
        string ComponentId,
        string Path,
        SelectWidget Select);

    private sealed record ColorSwatchBinding(
        string ComponentId,
        string Path,
        PanelWidget SwatchPanel,
        TextWidget HexLabel);

    private static readonly Color[] QuickPaletteColors =
    {
        new Color(1.0f, 1.0f, 1.0f, 1.0f),
        new Color(0.0f, 0.0f, 0.0f, 1.0f),
        new Color(1.0f, 0.0f, 0.0f, 1.0f),
        new Color(0.0f, 1.0f, 0.0f, 1.0f),
        new Color(0.0f, 0.0f, 1.0f, 1.0f),
        new Color(1.0f, 1.0f, 0.0f, 1.0f),
        new Color(0.0f, 1.0f, 1.0f, 1.0f),
        new Color(1.0f, 0.0f, 1.0f, 1.0f),
    };

    private static readonly UiColor[] AxisColors =
    {
        new UiColor(224, 90, 90, 255),
        new UiColor(90, 196, 110, 255),
        new UiColor(90, 155, 224, 255),
        new UiColor(212, 164, 85, 255),
    };

    private static readonly UiInteractiveStyle NeutralButtonStyle = CreateButtonStyle(
        new UiColor(48, 53, 62, 255),
        new UiColor(66, 73, 84, 255),
        new UiColor(212, 220, 232, 255),
        new UiColor(60, 68, 82, 255),
        new UiColor(92, 112, 138, 255),
        new UiColor(44, 68, 96, 255));

    private static readonly UiInteractiveStyle AccentButtonStyle = CreateButtonStyle(
        new UiColor(49, 95, 139, 255),
        new UiColor(104, 169, 242, 255),
        new UiColor(235, 244, 255, 255),
        new UiColor(60, 114, 166, 255),
        new UiColor(126, 186, 250, 255),
        new UiColor(39, 78, 116, 255));

    private static readonly UiInteractiveStyle AddButtonStyle = CreateButtonStyle(
        new UiColor(40, 83, 72, 255),
        new UiColor(71, 155, 133, 255),
        new UiColor(232, 246, 242, 255),
        new UiColor(50, 102, 88, 255),
        new UiColor(94, 184, 160, 255),
        new UiColor(32, 68, 59, 255));

    private static readonly UiInteractiveStyle DangerButtonStyle = CreateButtonStyle(
        new UiColor(78, 38, 46, 255),
        new UiColor(158, 68, 82, 255),
        new UiColor(255, 212, 218, 255),
        new UiColor(102, 46, 56, 255),
        new UiColor(196, 86, 102, 255),
        new UiColor(64, 30, 36, 255));

    private static readonly UiInteractiveStyle HeaderToggleButtonStyle = new()
    {
        Normal = new UiVisualStateStyle
        {
            Background = UiBrush.Solid(UiColor.Transparent),
            BorderColor = UiColor.Transparent,
            TextColor = new UiColor(232, 238, 248, 255),
        },
        Hovered = new UiVisualStateStyle
        {
            Background = UiBrush.Solid(new UiColor(56, 65, 79, 255)),
            BorderColor = UiColor.Transparent,
            TextColor = new UiColor(246, 250, 255, 255),
        },
        Pressed = new UiVisualStateStyle
        {
            Background = UiBrush.Solid(new UiColor(44, 56, 72, 255)),
            BorderColor = UiColor.Transparent,
            TextColor = new UiColor(246, 250, 255, 255),
        },
        BorderThickness = 0.0f,
        CornerRadius = 3.0f,
        FontSize = 12.0f,
        Padding = new UiThickness(4.0f, 2.0f, 4.0f, 2.0f),
        TransitionSeconds = 0.05f,
    };

    private static readonly UiInteractiveStyle MenuItemButtonStyle = new()
    {
        Normal = new UiVisualStateStyle
        {
            Background = UiBrush.Solid(new UiColor(31, 36, 44, 255)),
            BorderColor = new UiColor(45, 52, 64, 255),
            TextColor = new UiColor(214, 222, 234, 255),
        },
        Hovered = new UiVisualStateStyle
        {
            Background = UiBrush.Solid(new UiColor(49, 77, 106, 255)),
            BorderColor = new UiColor(93, 148, 210, 255),
            TextColor = new UiColor(242, 248, 255, 255),
        },
        Pressed = new UiVisualStateStyle
        {
            Background = UiBrush.Solid(new UiColor(39, 64, 92, 255)),
            BorderColor = new UiColor(104, 169, 242, 255),
            TextColor = new UiColor(246, 251, 255, 255),
        },
        Disabled = new UiVisualStateStyle
        {
            Background = UiBrush.Solid(new UiColor(25, 29, 36, 255)),
            BorderColor = new UiColor(38, 43, 52, 255),
            TextColor = new UiColor(104, 114, 128, 255),
        },
        BorderThickness = 1.0f,
        CornerRadius = 3.0f,
        FontSize = 11.5f,
        Padding = new UiThickness(8.0f, 3.0f, 8.0f, 3.0f),
        TransitionSeconds = 0.05f,
    };

    [UiBindWidget("inspectorContent")]
    private ScrollViewWidget? ContentScroll;

    [UiBindWidget("selectedObject")]
    private TextWidget? SelectedObjectText;

    [UiBindWidget("selectedKind")]
    private TextWidget? SelectedKindText;

    [UiBindWidget("inspector-context-badge")]
    private TextWidget? ContextBadgeText;

    [UiBindWidget("entity-active")]
    private CheckBoxWidget? EntityActiveCheckBox;

    [UiBindWidget("inspector-components-host")]
    private VerticalStackWidget? ComponentsHost;

    [UiBindWidget("componentError")]
    private TextWidget? ErrorBannerText;

    [UiBindWidget("inspector-status-value")]
    private TextWidget? StatusValueText;

    [UiBindWidget("inspector-source-value")]
    private TextWidget? SourceValueText;

    private readonly Dictionary<string, InlineColorPickerDraft> OpenColorPickers = new(StringComparer.Ordinal);
    private readonly List<ComponentEnabledBinding> EnabledBindings = new();
    private readonly List<FieldInputBinding> InputBindings = new();
    private readonly List<FieldSliderBinding> SliderBindings = new();
    private readonly List<FieldBoolBinding> BoolBindings = new();
    private readonly List<FieldSelectBinding> SelectBindings = new();
    private readonly List<ColorSwatchBinding> ColorSwatchBindings = new();

    private EditorRuntime? Runtime;
    private TextInputWidget? ComponentSearchInput;
    private VerticalStackWidget? AddComponentResultsContainer;
    private string LastStructureSignature = string.Empty;
    private string LastAddMenuSignature = string.Empty;
    private string LastObservedSearch = string.Empty;
    private string? LastSelectedEntityId;
    private int LastSyncedVersion = -1;
    private bool ForceDirty = true;
    private bool Syncing;
    private bool ResyncRequested;
    private bool SuppressHeaderEvents;
    private bool SuppressInPlaceEvents;
    private int RenderedComponentCount;

    internal int ComponentCardCount
    {
        get
        {
            return RenderedComponentCount;
        }
    }

    internal int OpenColorPickerCount
    {
        get
        {
            return OpenColorPickers.Count;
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
        if (ContentScroll is not null)
        {
            ContentScroll.SemanticId = "inspectorContent";
            ContentScroll.WheelStep = 40.0f;
        }
        if (SelectedObjectText is not null)
        {
            SelectedObjectText.SemanticId = "selectedObject";
            SelectedObjectText.HitTestVisible = false;
        }
        if (SelectedKindText is not null)
        {
            SelectedKindText.SemanticId = "selectedKind";
            SelectedKindText.HitTestVisible = false;
        }
        if (ContextBadgeText is not null)
        {
            ContextBadgeText.HitTestVisible = false;
        }
        if (EntityActiveCheckBox is not null)
        {
            EntityActiveCheckBox.SemanticId = "entity-active";
            EntityActiveCheckBox.ActionName = "editor.component-active:";
            EntityActiveCheckBox.Tooltip = "Toggle entity active state";
            EntityActiveCheckBox.CheckedChanged += OnEntityActiveChanged;
        }
        if (ErrorBannerText is not null)
        {
            ErrorBannerText.SemanticId = "componentError";
        }
        if (StatusValueText is not null)
        {
            StatusValueText.HitTestVisible = false;
        }
        if (SourceValueText is not null)
        {
            SourceValueText.HitTestVisible = false;
        }
    }

    internal void SyncIfNeeded(bool Force)
    {
        if (Runtime is null || ComponentsHost is null)
        {
            return;
        }
        if (Syncing)
        {
            ResyncRequested = true;
            return;
        }
        var CurrentVersion = Runtime.InspectorRefreshVersion;
        if (!Force && !ForceDirty && CurrentVersion == LastSyncedVersion)
        {
            return;
        }

        Syncing = true;
        try
        {
            do
            {
                ResyncRequested = false;
                LastSyncedVersion = Runtime.InspectorRefreshVersion;
                ForceDirty = false;
                SyncCore();
            }
            while (ResyncRequested);
        }
        finally
        {
            Syncing = false;
        }
    }

    private void SyncCore()
    {
        if (Runtime is null || ComponentsHost is null)
        {
            return;
        }

        var Selection = Runtime.BuildInspectorSelectionSnapshot();
        var Entity = Selection.Entity;
        var CurrentEntityId = Entity?.Id;
        if (!string.Equals(LastSelectedEntityId, CurrentEntityId, StringComparison.Ordinal))
        {
            FlushFocusedDraftIfNeeded();
            OpenColorPickers.Clear();
            LastSelectedEntityId = CurrentEntityId;
        }

        SyncHeaderAndFooter(Selection);

        var Signature = BuildStructureSignature(Selection);
        if (!string.Equals(Signature, LastStructureSignature, StringComparison.Ordinal))
        {
            FlushFocusedDraftIfNeeded();
            RebuildBody(Selection);
            LastStructureSignature = Signature;
            LastAddMenuSignature = string.Empty;
        }
        else
        {
            SyncValuesInPlace(Entity);
        }

        if (Entity is not null && Runtime.IsAddComponentMenuOpen)
        {
            SyncAddComponentMenu(Entity);
        }
    }

    private void SyncHeaderAndFooter(EditorInspectorSelectionSnapshot Selection)
    {
        if (Runtime is null)
        {
            return;
        }
        if (SelectedObjectText is not null)
        {
            SelectedObjectText.Text = Selection.Title;
        }
        if (SelectedKindText is not null)
        {
            SelectedKindText.Text = Selection.KindSubtitle;
        }
        if (ContextBadgeText is not null)
        {
            var IsPie = Runtime.IsRuntimePlayContext;
            ContextBadgeText.Text = IsPie ? "PIE Runtime" : "Authoring";
            ContextBadgeText.LocalStyle = ContextBadgeText.LocalStyle with
            {
                BackgroundColor = IsPie
                    ? new UiColor(92, 62, 26, 255)
                    : new UiColor(43, 70, 100, 255),
                BorderColor = IsPie
                    ? new UiColor(204, 144, 62, 255)
                    : new UiColor(77, 124, 176, 255),
                TextColor = IsPie
                    ? new UiColor(255, 232, 194, 255)
                    : new UiColor(220, 234, 248, 255),
            };
        }
        if (EntityActiveCheckBox is not null)
        {
            var HasEntity = Selection.Entity is not null;
            EntityActiveCheckBox.Visible = HasEntity;
            if (HasEntity)
            {
                SuppressHeaderEvents = true;
                try
                {
                    EntityActiveCheckBox.Checked = Selection.Entity!.ActiveSelf;
                }
                finally
                {
                    SuppressHeaderEvents = false;
                }
            }
        }
        if (ErrorBannerText is not null)
        {
            var Error = Runtime.LastInspectorError;
            ErrorBannerText.Text = Error;
            ErrorBannerText.Visible = !string.IsNullOrEmpty(Error);
        }
        if (StatusValueText is not null)
        {
            StatusValueText.Text = Selection.StatusText;
        }
        if (SourceValueText is not null)
        {
            SourceValueText.Text = Selection.SourceText;
        }
    }

    private void FlushFocusedDraftIfNeeded()
    {
        var Focused = ContentScroll?.Host?.Focused as TextInputWidget;
        if (Focused is null || ReferenceEquals(Focused, ComponentSearchInput))
        {
            return;
        }
        if (Focused.HasUncommittedDraft)
        {
            Focused.CommitPendingDraft();
        }
    }

    private void OnEntityActiveChanged(bool Checked)
    {
        if (SuppressHeaderEvents || Runtime is null)
        {
            return;
        }
        Runtime.InvokeUiAction("editor.component-active:" + (Checked ? "true" : "false"));
    }

    private string BuildStructureSignature(EditorInspectorSelectionSnapshot Selection)
    {
        if (Runtime is null)
        {
            return string.Empty;
        }
        var Builder = new StringBuilder(256);
        Builder.Append(Runtime.IsRuntimePlayContext ? "R|" : "A|");
        var Entity = Selection.Entity;
        if (Entity is null || Runtime.Components is null)
        {
            Builder.Append("NONE|")
                .Append(Selection.Title)
                .Append('|')
                .Append(Selection.KindSubtitle);
            for (var Index = 0; Index < Selection.DetailRows.Count; Index++)
            {
                Builder.Append('|')
                    .Append(Selection.DetailRows[Index].Label)
                    .Append('=')
                    .Append(Selection.DetailRows[Index].Value);
            }
            return Builder.ToString();
        }

        Builder.Append("ENTITY|").Append(Entity.Id);
        for (var Index = 0; Index < Entity.Components.Count; Index++)
        {
            var Component = Entity.Components[Index];
            var Descriptor = Runtime.Components.Find(Component.TypeId);
            if (Descriptor is null)
            {
                continue;
            }
            var Collapsed = Runtime.IsComponentCollapsed(Component.ComponentId);
            var CustomCount = Runtime.CountComponentCustomizations(Entity, Component, Descriptor);
            Builder.Append("|C:")
                .Append(Component.ComponentId)
                .Append(':')
                .Append(Component.TypeId)
                .Append(':')
                .Append(Collapsed ? '1' : '0')
                .Append(':')
                .Append(CustomCount);
            if (!Collapsed)
            {
                if (Component.TypeId == "engine.transform")
                {
                    Builder.Append(":T");
                }
                else
                {
                    for (var FieldIdx = 0; FieldIdx < Descriptor.Fields.Count; FieldIdx++)
                    {
                        var Field = Descriptor.Fields[FieldIdx];
                        if (Field.Hidden)
                        {
                            continue;
                        }
                        AppendFieldStructureSignature(
                            Builder,
                            Component,
                            Field.Name,
                            Component.State[Field.Name],
                            Field.ValueType);
                    }
                }
            }
        }
        Builder.Append("|ADD:").Append(Runtime.IsAddComponentMenuOpen ? '1' : '0');
        return Builder.ToString();
    }

    private void AppendFieldStructureSignature(
        StringBuilder Builder,
        ComponentRecord Component,
        string Path,
        JsonNode? Value,
        Type ValueType)
    {
        if (Runtime is null || Runtime.Components is null)
        {
            return;
        }
        var Schema = ComponentValue.Schema(ValueType, Runtime.Components);
        var IsVector = Schema["x-sharpengine-control"] is not null;
        var FoldId = Component.ComponentId + "-" + Uri.EscapeDataString(Path);

        if (Value is null &&
            !ValueType.IsValueType &&
            ValueType != typeof(string) &&
            !ComponentValue.IsReference(ValueType) &&
            !ValueType.IsArray &&
            !(ValueType.IsGenericType && ValueType.GetGenericTypeDefinition() == typeof(List<>)))
        {
            Builder.Append(";N:").Append(Path);
            return;
        }

        var NestedObject = Value as JsonObject;
        if (NestedObject is not null)
        {
            var Expanded = !Runtime.IsFieldCollapsed(FoldId);
            Builder.Append(";S:").Append(Path).Append(':').Append(Expanded ? '1' : '0');
            if (Expanded)
            {
                foreach (var Child in Runtime.Components.Data(ValueType).Fields)
                {
                    if (Child.Hidden)
                    {
                        continue;
                    }
                    AppendFieldStructureSignature(
                        Builder,
                        Component,
                        Path + "/" + Child.Name,
                        NestedObject[Child.Name],
                        Child.ValueType);
                }
            }
            return;
        }

        var IsCollection = !IsVector &&
            (Value is JsonArray ||
             (Value is null && (ValueType.IsArray || (ValueType.IsGenericType && ValueType.GetGenericTypeDefinition() == typeof(List<>)))));
        if (IsCollection)
        {
            var ElementType = CollectionEditing.ElementType(ValueType);
            var Expanded = !Runtime.IsFieldCollapsed(FoldId);
            var ArrayValue = Value as JsonArray;
            var Count = ArrayValue?.Count ?? -1;
            Builder.Append(";L:").Append(Path).Append(':').Append(Expanded ? '1' : '0').Append(':').Append(Count);
            if (Expanded && ArrayValue is not null && ElementType is not null)
            {
                for (var Index = 0; Index < ArrayValue.Count; Index++)
                {
                    AppendFieldStructureSignature(
                        Builder,
                        Component,
                        Path + "/" + Index.ToString(CultureInfo.InvariantCulture),
                        ArrayValue[Index],
                        ElementType);
                }
            }
            return;
        }

        if (ValueType == typeof(Color))
        {
            var PickerId = BuildColorPickerId(Component.ComponentId, Path);
            Builder.Append(";COL:").Append(Path).Append(':').Append(OpenColorPickers.ContainsKey(PickerId) ? '1' : '0');
            return;
        }

        var IsReference = Schema["x-sharpengine-reference"] is not null;
        if (ValueType.IsEnum || IsReference)
        {
            var Options = Runtime.BuildChoiceOrReferenceOptions(ValueType, IsReference);
            Builder.Append(";OPT:").Append(Path).Append(':').Append(Options.Count);
            return;
        }

        Builder.Append(";F:").Append(Path);
    }

    private void RebuildBody(EditorInspectorSelectionSnapshot Selection)
    {
        if (Runtime is null || ComponentsHost is null)
        {
            return;
        }

        ComponentsHost.ClearChildren();
        EnabledBindings.Clear();
        InputBindings.Clear();
        SliderBindings.Clear();
        BoolBindings.Clear();
        SelectBindings.Clear();
        ColorSwatchBindings.Clear();
        ComponentSearchInput = null;
        AddComponentResultsContainer = null;
        RenderedComponentCount = 0;

        var Entity = Selection.Entity;
        if (Entity is null || Runtime.Components is null)
        {
            BuildNonEntitySummary(Selection);
            return;
        }

        for (var Index = 0; Index < Entity.Components.Count; Index++)
        {
            var Component = Entity.Components[Index];
            var Descriptor = Runtime.Components.Find(Component.TypeId);
            if (Descriptor is null)
            {
                continue;
            }
            var Card = BuildComponentCard(Entity, Component, Descriptor, Index);
            ComponentsHost.AddChild(Card);
            RenderedComponentCount++;
        }

        var AddButton = CreateStyledButton(
            "add-component",
            "Add Component",
            EditorResourceUris.IconSource("add"),
            "editor.component-menu",
            AddButtonStyle,
            28.0f);
        AddButton.Tooltip = "Toggle Add Component menu";
        AddButton.Clicked += () => Runtime?.InvokeUiAction("editor.component-menu");
        ComponentsHost.AddChild(AddButton);

        if (Runtime.IsAddComponentMenuOpen)
        {
            ComponentsHost.AddChild(BuildAddComponentPanel(Entity));
        }

        ComponentsHost.AddChild(BuildEntityActionsRow());
    }

    private void BuildNonEntitySummary(EditorInspectorSelectionSnapshot Selection)
    {
        if (ComponentsHost is null)
        {
            return;
        }
        if (Selection.DetailRows.Count == 0)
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
                    BackgroundColor = new UiColor(33, 38, 48, 255),
                    BorderColor = new UiColor(46, 53, 66, 255),
                    BorderThickness = 1.0f,
                    CornerRadius = 4.0f,
                    Padding = new UiThickness(10.0f, 10.0f, 10.0f, 10.0f),
                },
            };
            EmptyCard.AddChild(new TextWidget
            {
                Text = "Select an entity in the Hierarchy or an asset in Content Manager to inspect properties.",
                HitTestVisible = false,
                Slot = new UiLayoutSlot
                {
                    Width = UiAxisSize.Fill(),
                    Height = UiAxisSize.Auto,
                },
                LocalStyle = new UiLocalStyleOverrides
                {
                    FontSize = 11.5f,
                    TextColor = new UiColor(138, 154, 176, 255),
                    TextOverflow = UiTextOverflow.Wrap,
                },
            });
            ComponentsHost.AddChild(EmptyCard);
            return;
        }

        var DetailsCard = new PanelWidget
        {
            Slot = new UiLayoutSlot
            {
                Width = UiAxisSize.Fill(),
                Height = UiAxisSize.Auto,
            },
            LocalStyle = new UiLocalStyleOverrides
            {
                BackgroundColor = new UiColor(35, 40, 50, 255),
                BorderColor = new UiColor(50, 58, 72, 255),
                BorderThickness = 1.0f,
                CornerRadius = 4.0f,
                Padding = new UiThickness(8.0f, 7.0f, 8.0f, 7.0f),
            },
        };
        var Stack = new VerticalStackWidget
        {
            Gap = 5.0f,
            Slot = new UiLayoutSlot
            {
                Width = UiAxisSize.Fill(),
                Height = UiAxisSize.Auto,
            },
        };
        Stack.AddChild(new TextWidget
        {
            Text = "DETAILS",
            HitTestVisible = false,
            Slot = new UiLayoutSlot
            {
                Width = UiAxisSize.Fill(),
                Height = UiAxisSize.Fixed(16.0f),
            },
            LocalStyle = new UiLocalStyleOverrides
            {
                FontSize = 10.0f,
                TextColor = new UiColor(125, 142, 163, 255),
                VerticalAlignment = UiVerticalAlignment.Center,
            },
        });
        for (var Index = 0; Index < Selection.DetailRows.Count; Index++)
        {
            var Item = Selection.DetailRows[Index];
            var Row = new HorizontalStackWidget
            {
                Gap = 6.0f,
                Slot = new UiLayoutSlot
                {
                    Width = UiAxisSize.Fill(),
                    Height = UiAxisSize.Fixed(18.0f),
                },
            };
            Row.AddChild(CreateFieldLabel(Item.Label, 72.0f));
            Row.AddChild(new TextWidget
            {
                Text = Item.Value,
                HitTestVisible = false,
                Slot = new UiLayoutSlot
                {
                    Width = UiAxisSize.Fill(),
                    Height = UiAxisSize.Fill(),
                },
                LocalStyle = new UiLocalStyleOverrides
                {
                    FontSize = 11.5f,
                    TextColor = new UiColor(214, 224, 238, 255),
                    VerticalAlignment = UiVerticalAlignment.Center,
                    TextOverflow = UiTextOverflow.Ellipsis,
                },
            });
            Stack.AddChild(Row);
        }
        DetailsCard.AddChild(Stack);
        ComponentsHost.AddChild(DetailsCard);
    }

    private PanelWidget BuildComponentCard(
        WorldEntity Entity,
        ComponentRecord Component,
        ComponentDescriptor Descriptor,
        int ComponentIndex)
    {
        var CompId = Component.ComponentId;
        var Collapsed = Runtime!.IsComponentCollapsed(CompId);
        var Card = new PanelWidget
        {
            Id = "component-card-" + CompId,
            Slot = new UiLayoutSlot
            {
                Width = UiAxisSize.Fill(),
                Height = UiAxisSize.Auto,
            },
            LocalStyle = new UiLocalStyleOverrides
            {
                BackgroundColor = new UiColor(35, 40, 50, 255),
                BorderColor = new UiColor(50, 58, 72, 255),
                BorderThickness = 1.0f,
                CornerRadius = 4.0f,
                Padding = UiThickness.Zero,
            },
        };

        var CardStack = new VerticalStackWidget
        {
            Gap = 0.0f,
            Slot = new UiLayoutSlot
            {
                Width = UiAxisSize.Fill(),
                Height = UiAxisSize.Auto,
            },
        };

        var HeaderBar = new PanelWidget
        {
            Slot = new UiLayoutSlot
            {
                Width = UiAxisSize.Fill(),
                Height = UiAxisSize.Fixed(30.0f),
            },
            LocalStyle = new UiLocalStyleOverrides
            {
                BackgroundColor = new UiColor(42, 48, 61, 255),
                BorderColor = new UiColor(54, 63, 78, 255),
                BorderThickness = Collapsed ? 0.0f : 1.0f,
                CornerRadius = 3.0f,
                Padding = new UiThickness(4.0f, 3.0f, 6.0f, 3.0f),
            },
        };
        var HeaderRow = new HorizontalStackWidget
        {
            Gap = 4.0f,
            Slot = new UiLayoutSlot
            {
                Width = UiAxisSize.Fill(),
                Height = UiAxisSize.Fill(),
            },
        };

        var CollapseButton = new ButtonWidget
        {
            Id = "component-collapse-" + CompId,
            ActionName = "editor.component-collapse:" + CompId,
            Tooltip = Descriptor.DisplayName,
            IsExpanded = !Collapsed,
            Style = HeaderToggleButtonStyle,
            Slot = new UiLayoutSlot
            {
                Width = UiAxisSize.Fill(),
                Height = UiAxisSize.Fill(),
            },
        };
        var CollapseInner = new HorizontalStackWidget
        {
            Gap = 5.0f,
            HitTestVisible = false,
            Slot = new UiLayoutSlot
            {
                Width = UiAxisSize.Fill(),
                Height = UiAxisSize.Fill(),
            },
        };
        CollapseInner.AddChild(new ImageWidget
        {
            ImageAsset = EditorResourceUris.IconSource(Collapsed ? "chevron-right" : "chevron-down"),
            PreserveAspect = true,
            HitTestVisible = false,
            Slot = new UiLayoutSlot
            {
                Width = UiAxisSize.Fixed(12.0f),
                Height = UiAxisSize.Fixed(12.0f),
                VerticalAlignment = UiAlignment.Center,
            },
        });
        CollapseInner.AddChild(new ImageWidget
        {
            ImageAsset = EditorResourceUris.IconSource(EditorRuntime.ResolveComponentIconName(Component.TypeId)),
            PreserveAspect = true,
            HitTestVisible = false,
            Slot = new UiLayoutSlot
            {
                Width = UiAxisSize.Fixed(14.0f),
                Height = UiAxisSize.Fixed(14.0f),
                VerticalAlignment = UiAlignment.Center,
            },
        });
        CollapseInner.AddChild(new TextWidget
        {
            Text = EditorRuntime.FormatInspectorComponentTitle(Descriptor.DisplayName),
            HitTestVisible = false,
            Slot = new UiLayoutSlot
            {
                Width = UiAxisSize.Fill(),
                Height = UiAxisSize.Fill(),
            },
            LocalStyle = new UiLocalStyleOverrides
            {
                FontSize = 12.0f,
                TextColor = new UiColor(232, 239, 248, 255),
                VerticalAlignment = UiVerticalAlignment.Center,
                TextOverflow = UiTextOverflow.Ellipsis,
            },
        });
        CollapseButton.AddChild(CollapseInner);
        CollapseButton.Clicked += () => Runtime?.InvokeUiAction("editor.component-collapse:" + CompId);
        HeaderRow.AddChild(CollapseButton);

        if (Component.TypeId != "engine.transform")
        {
            var EnabledBox = new CheckBoxWidget
            {
                Id = "component-enabled-" + CompId,
                ActionName = "editor.component-enabled:" + CompId + ":",
                Checked = Component.Enabled,
                Tooltip = "Enable or disable component",
                Slot = new UiLayoutSlot
                {
                    Width = UiAxisSize.Fixed(20.0f),
                    Height = UiAxisSize.Fixed(20.0f),
                    VerticalAlignment = UiAlignment.Center,
                },
                LocalStyle = new UiLocalStyleOverrides
                {
                    BackgroundColor = new UiColor(24, 28, 34, 255),
                    BorderColor = new UiColor(72, 82, 98, 255),
                    BorderThickness = 1.0f,
                    CornerRadius = 3.0f,
                    Padding = new UiThickness(2.0f, 2.0f, 2.0f, 2.0f),
                },
            };
            EnabledBox.CheckedChanged += Checked =>
            {
                if (SuppressInPlaceEvents)
                {
                    return;
                }
                Runtime?.InvokeUiAction("editor.component-enabled:" + CompId + ":" + (Checked ? "true" : "false"));
            };
            EnabledBindings.Add(new ComponentEnabledBinding(CompId, EnabledBox));
            HeaderRow.AddChild(EnabledBox);
        }

        HeaderBar.AddChild(HeaderRow);
        CardStack.AddChild(HeaderBar);

        if (!Collapsed)
        {
            var Body = new VerticalStackWidget
            {
                Gap = 6.0f,
                Padding = new UiThickness(8.0f, 8.0f, 8.0f, 8.0f),
                Slot = new UiLayoutSlot
                {
                    Width = UiAxisSize.Fill(),
                    Height = UiAxisSize.Auto,
                },
            };

            if (Component.TypeId == "engine.transform")
            {
                Body.AddChild(BuildVectorFieldRow(Component, "Position", "Position", Component.State["Position"] as JsonArray, "XYZ", string.Empty));
                Body.AddChild(BuildVectorFieldRow(Component, "Rotation", "Rotation", Component.State["Rotation"] as JsonArray, "XYZ", string.Empty));
                Body.AddChild(BuildVectorFieldRow(Component, "Scale", "Scale", Component.State["Scale"] as JsonArray, "XYZ", string.Empty));
            }
            else
            {
                for (var FieldIdx = 0; FieldIdx < Descriptor.Fields.Count; FieldIdx++)
                {
                    var Field = Descriptor.Fields[FieldIdx];
                    if (Field.Hidden)
                    {
                        continue;
                    }
                    if (!string.IsNullOrEmpty(Field.Header))
                    {
                        Body.AddChild(new TextWidget
                        {
                            Text = Field.Header.ToUpperInvariant(),
                            HitTestVisible = false,
                            Slot = new UiLayoutSlot
                            {
                                Width = UiAxisSize.Fill(),
                                Height = UiAxisSize.Fixed(16.0f),
                            },
                            LocalStyle = new UiLocalStyleOverrides
                            {
                                FontSize = 10.0f,
                                TextColor = new UiColor(126, 146, 170, 255),
                                VerticalAlignment = UiVerticalAlignment.Center,
                                Padding = new UiThickness(0.0f, 2.0f, 0.0f, 0.0f),
                            },
                        });
                    }
                    var FieldWidget = BuildComponentFieldWidget(
                        Component,
                        Field,
                        Field.Name,
                        Component.State[Field.Name],
                        Field.ValueType,
                        string.Empty);
                    Body.AddChild(FieldWidget);
                }
            }

            var CustomCount = Runtime.CountComponentCustomizations(Entity, Component, Descriptor);
            if (CustomCount > 0)
            {
                var ExtRow = new PanelWidget
                {
                    Slot = new UiLayoutSlot
                    {
                        Width = UiAxisSize.Fill(),
                        Height = UiAxisSize.Fixed(22.0f),
                    },
                    LocalStyle = new UiLocalStyleOverrides
                    {
                        BackgroundColor = new UiColor(38, 54, 72, 255),
                        BorderColor = new UiColor(72, 114, 158, 255),
                        BorderThickness = 1.0f,
                        CornerRadius = 3.0f,
                        Padding = new UiThickness(6.0f, 2.0f, 6.0f, 2.0f),
                    },
                };
                ExtRow.AddChild(new TextWidget
                {
                    Text = CustomCount == 1
                        ? "1 inspector extension active"
                        : $"{CustomCount} inspector extensions active",
                    HitTestVisible = false,
                    Slot = new UiLayoutSlot
                    {
                        Width = UiAxisSize.Fill(),
                        Height = UiAxisSize.Fill(),
                    },
                    LocalStyle = new UiLocalStyleOverrides
                    {
                        FontSize = 10.5f,
                        TextColor = new UiColor(186, 216, 246, 255),
                        VerticalAlignment = UiVerticalAlignment.Center,
                        TextOverflow = UiTextOverflow.Ellipsis,
                    },
                });
                Body.AddChild(ExtRow);
            }

            Body.AddChild(BuildComponentFooterActions(Entity, Component, ComponentIndex));
            CardStack.AddChild(Body);
        }

        Card.AddChild(CardStack);
        return Card;
    }

    private HorizontalStackWidget BuildComponentFooterActions(
        WorldEntity Entity,
        ComponentRecord Component,
        int ComponentIndex)
    {
        var CompId = Component.ComponentId;
        var ActionsRow = new HorizontalStackWidget
        {
            Gap = 4.0f,
            Padding = new UiThickness(0.0f, 4.0f, 0.0f, 0.0f),
            Slot = new UiLayoutSlot
            {
                Width = UiAxisSize.Fill(),
                Height = UiAxisSize.Fixed(28.0f),
            },
        };

        var ResetBtn = CreateStyledButton(
            "component-reset-" + CompId,
            "Reset",
            EditorResourceUris.IconSource("reset"),
            "editor.component-reset:" + CompId,
            NeutralButtonStyle,
            24.0f,
            UiAxisSize.Auto);
        ResetBtn.Tooltip = "Reset component to defaults";
        ResetBtn.Clicked += () => Runtime?.InvokeUiAction("editor.component-reset:" + CompId);
        ActionsRow.AddChild(ResetBtn);

        ActionsRow.AddChild(new PanelWidget
        {
            HitTestVisible = false,
            Slot = new UiLayoutSlot
            {
                Width = UiAxisSize.Fill(),
                Height = UiAxisSize.Fill(),
            },
            LocalStyle = new UiLocalStyleOverrides
            {
                BackgroundColor = UiColor.Transparent,
                BorderColor = UiColor.Transparent,
                BorderThickness = 0.0f,
            },
        });

        if (!Runtime!.IsRuntimePlayContext)
        {
            if (ComponentIndex > 0)
            {
                var UpAction = "editor.component-reorder:" + CompId + ":" + (ComponentIndex - 1).ToString(CultureInfo.InvariantCulture);
                var UpBtn = CreateIconButton(
                    "component-up-" + CompId,
                    EditorResourceUris.IconSource("up"),
                    UpAction,
                    "Move component up",
                    NeutralButtonStyle);
                UpBtn.Clicked += () => Runtime?.InvokeUiAction(UpAction);
                ActionsRow.AddChild(UpBtn);
            }
            if (ComponentIndex + 1 < Entity.Components.Count)
            {
                var DownAction = "editor.component-reorder:" + CompId + ":" + (ComponentIndex + 1).ToString(CultureInfo.InvariantCulture);
                var DownBtn = CreateIconButton(
                    "component-down-" + CompId,
                    EditorResourceUris.IconSource("down"),
                    DownAction,
                    "Move component down",
                    NeutralButtonStyle);
                DownBtn.Clicked += () => Runtime?.InvokeUiAction(DownAction);
                ActionsRow.AddChild(DownBtn);
            }
        }

        if (Component.TypeId != "engine.transform")
        {
            string? Reason;
            var CanRemove = Runtime.TryValidateComponentRemoval(Entity, Component, out Reason);
            var RemoveAction = "editor.component-remove:" + CompId;
            var RemoveBtn = CreateIconButton(
                "component-remove-" + CompId,
                EditorResourceUris.IconSource("trash"),
                RemoveAction,
                Reason ?? "Remove component",
                DangerButtonStyle);
            RemoveBtn.Enabled = CanRemove;
            RemoveBtn.Clicked += () => Runtime?.InvokeUiAction(RemoveAction);
            ActionsRow.AddChild(RemoveBtn);
        }

        return ActionsRow;
    }

    private UiWidget BuildComponentFieldWidget(
        ComponentRecord Component,
        ComponentField Field,
        string Path,
        JsonNode? Value,
        Type ValueType,
        string ActionGuardPrefix)
    {
        var Name = Path.Contains('/') ? Path.Split('/').Last() : Field.DisplayName ?? Field.Name;
        var Schema = ComponentValue.Schema(ValueType, Runtime!.Components!);
        var IsVector = Schema["x-sharpengine-control"] is not null;
        var FoldId = Component.ComponentId + "-" + Uri.EscapeDataString(Path);

        if (Value is null &&
            !ValueType.IsValueType &&
            ValueType != typeof(string) &&
            !ComponentValue.IsReference(ValueType) &&
            !ValueType.IsArray &&
            !(ValueType.IsGenericType && ValueType.GetGenericTypeDefinition() == typeof(List<>)))
        {
            var CreateAction = Runtime.BuildNullObjectCreateAction(Component, Path, ValueType, ActionGuardPrefix);
            var CreateBtn = CreateStyledButton(
                "component-create-" + FoldId,
                "Create",
                string.Empty,
                CreateAction,
                NeutralButtonStyle,
                24.0f,
                UiAxisSize.Auto);
            CreateBtn.Clicked += () => Runtime?.InvokeUiAction(CreateAction);
            return BuildTwoColumnRow(Name + " (null)", CreateBtn, Field.Tooltip);
        }

        var NestedObject = Value as JsonObject;
        if (NestedObject is not null)
        {
            return BuildStructEditor(Component, FoldId, Path, Name, NestedObject, ValueType, ActionGuardPrefix);
        }

        var IsCollection = !IsVector &&
            (Value is JsonArray ||
             (Value is null && (ValueType.IsArray || (ValueType.IsGenericType && ValueType.GetGenericTypeDefinition() == typeof(List<>)))));
        if (IsCollection)
        {
            var ElementType = CollectionEditing.ElementType(ValueType) ??
                throw new InvalidOperationException("Unsupported collection type");
            return BuildCollectionEditor(Component, Field, Path, Value, ElementType, Name, ActionGuardPrefix);
        }

        if (IsVector)
        {
            var ArrayValues = Value as JsonArray ?? new JsonArray();
            if (ValueType == typeof(Color))
            {
                return BuildColorFieldEditor(Component, Path, Name, ArrayValues, Field.Tooltip);
            }
            return BuildVectorFieldRow(Component, Path, Name, ArrayValues, "XYZW", Field.Tooltip);
        }

        var ControlId = "component-field-" + Component.ComponentId + "-" + Uri.EscapeDataString(Path);
        var IsReference = Schema["x-sharpengine-reference"] is not null;
        if (ValueType.IsEnum || IsReference)
        {
            var Options = Runtime.BuildChoiceOrReferenceOptions(ValueType, IsReference);
            var Selected = Value?.GetValue<string>() ?? string.Empty;
            var Select = new SelectWidget
            {
                Id = ControlId,
                SelectedValue = Selected,
                Tooltip = Field.Tooltip ?? string.Empty,
                Slot = new UiLayoutSlot
                {
                    Width = UiAxisSize.Fill(),
                    Height = UiAxisSize.Fixed(24.0f),
                },
                LocalStyle = new UiLocalStyleOverrides
                {
                    BackgroundColor = new UiColor(24, 28, 34, 255),
                    BorderColor = new UiColor(54, 62, 74, 255),
                    BorderThickness = 1.0f,
                    CornerRadius = 3.0f,
                    TextColor = new UiColor(220, 229, 240, 255),
                    FontSize = 11.5f,
                    Padding = new UiThickness(6.0f, 2.0f, 6.0f, 2.0f),
                },
            };
            var SelectOptions = new UiSelectOption[Options.Count];
            for (var Index = 0; Index < Options.Count; Index++)
            {
                SelectOptions[Index] = new UiSelectOption(Options[Index].Id, Options[Index].Label);
            }
            Select.SetOptions(SelectOptions);
            var ValueKind = IsReference ? "reference" : "enum";
            var CompId = Component.ComponentId;
            Select.SelectionChanged += NextValue =>
            {
                if (SuppressInPlaceEvents)
                {
                    return;
                }
                string? Error;
                Runtime?.TryCommitInspectorField(CompId, Path, ValueKind, NextValue, out Error);
            };
            SelectBindings.Add(new FieldSelectBinding(CompId, Path, Select));
            return BuildTwoColumnRow(Name, Select, Field.Tooltip);
        }

        if (ValueType == typeof(bool))
        {
            var CheckedNow = Value?.GetValue<bool>() == true;
            var Check = new CheckBoxWidget
            {
                Id = ControlId,
                Checked = CheckedNow,
                Tooltip = Field.Tooltip ?? string.Empty,
                Slot = new UiLayoutSlot
                {
                    Width = UiAxisSize.Auto,
                    Height = UiAxisSize.Fixed(22.0f),
                    VerticalAlignment = UiAlignment.Center,
                },
                LocalStyle = new UiLocalStyleOverrides
                {
                    BackgroundColor = new UiColor(24, 28, 34, 255),
                    BorderColor = new UiColor(64, 74, 90, 255),
                    BorderThickness = 1.0f,
                    CornerRadius = 3.0f,
                    Padding = new UiThickness(2.0f, 2.0f, 2.0f, 2.0f),
                },
            };
            var CompId = Component.ComponentId;
            Check.CheckedChanged += Checked =>
            {
                if (SuppressInPlaceEvents)
                {
                    return;
                }
                string? Error;
                Runtime?.TryCommitInspectorField(CompId, Path, "json", Checked ? "true" : "false", out Error);
            };
            BoolBindings.Add(new FieldBoolBinding(CompId, Path, Check));
            return BuildTwoColumnRow(Name, Check, Field.Tooltip);
        }

        var TextKind = ValueType == typeof(string) ? "string" : "json";
        if (Field.Minimum is not null && Field.Maximum is not null)
        {
            return BuildRangeFieldRow(
                Component,
                Path,
                Name,
                ControlId,
                Value,
                ValueType,
                Field.Minimum.Value,
                Field.Maximum.Value,
                Field.Tooltip);
        }

        var Input = CreateFieldTextInput(
            ControlId,
            Component.ComponentId,
            Path,
            TextKind,
            Value,
            ValueType,
            Field.Tooltip);
        return BuildTwoColumnRow(Name, Input, Field.Tooltip);
    }

    private HorizontalStackWidget BuildTwoColumnRow(string Label, UiWidget Editor, string? Tooltip)
    {
        var Row = new HorizontalStackWidget
        {
            Gap = 6.0f,
            Slot = new UiLayoutSlot
            {
                Width = UiAxisSize.Fill(),
                Height = UiAxisSize.Auto,
            },
        };
        var LabelWidget = CreateFieldLabel(Label, 92.0f);
        if (!string.IsNullOrEmpty(Tooltip))
        {
            LabelWidget.Tooltip = Tooltip;
        }
        Row.AddChild(LabelWidget);
        Row.AddChild(Editor);
        return Row;
    }

    private VerticalStackWidget BuildVectorFieldRow(
        ComponentRecord Component,
        string Path,
        string Label,
        JsonArray? Values,
        string AxisLetters,
        string? Tooltip)
    {
        var Container = new VerticalStackWidget
        {
            Gap = 3.0f,
            Slot = new UiLayoutSlot
            {
                Width = UiAxisSize.Fill(),
                Height = UiAxisSize.Auto,
            },
        };
        var LabelWidget = new TextWidget
        {
            Text = Label,
            HitTestVisible = false,
            Tooltip = Tooltip ?? string.Empty,
            Slot = new UiLayoutSlot
            {
                Width = UiAxisSize.Fill(),
                Height = UiAxisSize.Fixed(16.0f),
            },
            LocalStyle = new UiLocalStyleOverrides
            {
                FontSize = 11.0f,
                TextColor = new UiColor(164, 179, 198, 255),
                VerticalAlignment = UiVerticalAlignment.Center,
                TextOverflow = UiTextOverflow.Ellipsis,
            },
        };
        Container.AddChild(LabelWidget);

        var AxisRow = new HorizontalStackWidget
        {
            Gap = 4.0f,
            Slot = new UiLayoutSlot
            {
                Width = UiAxisSize.Fill(),
                Height = UiAxisSize.Fixed(24.0f),
            },
        };
        var Count = Values?.Count ?? 3;
        for (var Index = 0; Index < Count; Index++)
        {
            var Cell = new HorizontalStackWidget
            {
                Gap = 0.0f,
                Slot = new UiLayoutSlot
                {
                    Width = UiAxisSize.Fill(1.0f),
                    Height = UiAxisSize.Fill(),
                },
            };
            var AxisLetter = Index < AxisLetters.Length
                ? AxisLetters[Index].ToString()
                : Index.ToString(CultureInfo.InvariantCulture);
            var AxisColor = Index < AxisColors.Length
                ? AxisColors[Index]
                : new UiColor(148, 162, 180, 255);
            Cell.AddChild(new TextWidget
            {
                Text = AxisLetter,
                HitTestVisible = false,
                Slot = new UiLayoutSlot
                {
                    Width = UiAxisSize.Fixed(15.0f),
                    Height = UiAxisSize.Fill(),
                },
                LocalStyle = new UiLocalStyleOverrides
                {
                    BackgroundColor = new UiColor(29, 34, 42, 255),
                    BorderColor = new UiColor(54, 62, 74, 255),
                    BorderThickness = 1.0f,
                    CornerRadius = 2.0f,
                    FontSize = 10.5f,
                    TextColor = AxisColor,
                    TextAlignment = UiTextAlignment.Center,
                    VerticalAlignment = UiVerticalAlignment.Center,
                },
            });
            var AxisPath = Path + "/" + Index.ToString(CultureInfo.InvariantCulture);
            var ControlId = "component-field-" + Component.ComponentId + "-" + Uri.EscapeDataString(AxisPath);
            var AxisInput = CreateFieldTextInput(
                ControlId,
                Component.ComponentId,
                AxisPath,
                "json",
                Values is not null && Index < Values.Count ? Values[Index] : null,
                typeof(float),
                Tooltip);
            Cell.AddChild(AxisInput);
            AxisRow.AddChild(Cell);
        }
        Container.AddChild(AxisRow);
        return Container;
    }

    private HorizontalStackWidget BuildRangeFieldRow(
        ComponentRecord Component,
        string Path,
        string Name,
        string ControlId,
        JsonNode? Value,
        Type ValueType,
        double Minimum,
        double Maximum,
        string? Tooltip)
    {
        var IsFloating = ValueType == typeof(float) || ValueType == typeof(double);
        var CurrentValue = TryParseDouble(Value, Minimum);
        var CompId = Component.ComponentId;

        var Pair = new HorizontalStackWidget
        {
            Gap = 6.0f,
            Slot = new UiLayoutSlot
            {
                Width = UiAxisSize.Fill(),
                Height = UiAxisSize.Fixed(24.0f),
            },
        };

        var Slider = new SliderWidget
        {
            Id = ControlId + "-range",
            Min = Minimum,
            Max = Maximum,
            Step = IsFloating ? 0.01 : 1.0,
            Value = CurrentValue,
            ShowValueText = false,
            Tooltip = Tooltip ?? string.Empty,
            Slot = new UiLayoutSlot
            {
                Width = UiAxisSize.Fill(1.0f),
                Height = UiAxisSize.Fixed(22.0f),
                VerticalAlignment = UiAlignment.Center,
            },
            LocalStyle = new UiLocalStyleOverrides
            {
                BackgroundColor = new UiColor(24, 28, 34, 255),
            },
        };

        var Input = CreateFieldTextInput(
            ControlId,
            CompId,
            Path,
            "json",
            Value,
            ValueType,
            Tooltip,
            UiAxisSize.Fixed(60.0f));

        string? GestureGroup = null;
        Slider.ValueChanged += NextNumber =>
        {
            if (SuppressInPlaceEvents || Runtime is null)
            {
                return;
            }
            GestureGroup ??= Guid.NewGuid().ToString("N");
            var Formatted = FormatNumericForCommit(NextNumber, IsFloating);
            if (!Input.IsFocused)
            {
                Input.Value = Formatted;
            }
            string? Error;
            Runtime.TryCommitInspectorField(CompId, Path, "json", Formatted, out Error, GestureGroup);
        };
        Slider.ValueCommitted += FinalNumber =>
        {
            if (SuppressInPlaceEvents || Runtime is null)
            {
                GestureGroup = null;
                return;
            }
            var Group = GestureGroup;
            GestureGroup = null;
            var Formatted = FormatNumericForCommit(FinalNumber, IsFloating);
            if (!Input.IsFocused)
            {
                Input.Value = Formatted;
            }
            string? Error;
            Runtime.TryCommitInspectorField(CompId, Path, "json", Formatted, out Error, Group);
        };

        SliderBindings.Add(new FieldSliderBinding(CompId, Path, ValueType, Slider));
        Pair.AddChild(Slider);
        Pair.AddChild(Input);
        return BuildTwoColumnRow(Name, Pair, Tooltip);
    }

    private VerticalStackWidget BuildColorFieldEditor(
        ComponentRecord Component,
        string Path,
        string Name,
        JsonArray Values,
        string? Tooltip)
    {
        var CompId = Component.ComponentId;
        var PickerId = BuildColorPickerId(CompId, Path);
        var Rgba = ReadRgbaArray(Values);
        var SwatchColor = RgbaToUiColor(Rgba.R, Rgba.G, Rgba.B, Rgba.A);

        var Root = new VerticalStackWidget
        {
            Gap = 4.0f,
            Slot = new UiLayoutSlot
            {
                Width = UiAxisSize.Fill(),
                Height = UiAxisSize.Auto,
            },
        };

        var OpenButton = new ButtonWidget
        {
            Id = PickerId + "-open",
            Style = NeutralButtonStyle,
            Tooltip = Tooltip ?? "Open color picker",
            IsExpanded = OpenColorPickers.ContainsKey(PickerId),
            Slot = new UiLayoutSlot
            {
                Width = UiAxisSize.Fill(),
                Height = UiAxisSize.Fixed(24.0f),
            },
        };
        var OpenContent = new HorizontalStackWidget
        {
            Gap = 6.0f,
            HitTestVisible = false,
            Slot = new UiLayoutSlot
            {
                Width = UiAxisSize.Fill(),
                Height = UiAxisSize.Fill(),
            },
        };
        var SwatchPanel = new PanelWidget
        {
            HitTestVisible = false,
            Slot = new UiLayoutSlot
            {
                Width = UiAxisSize.Fixed(26.0f),
                Height = UiAxisSize.Fixed(14.0f),
                VerticalAlignment = UiAlignment.Center,
            },
            LocalStyle = new UiLocalStyleOverrides
            {
                BackgroundColor = SwatchColor,
                BorderColor = new UiColor(168, 182, 200, 255),
                BorderThickness = 1.0f,
                CornerRadius = 2.0f,
            },
        };
        var HexLabel = new TextWidget
        {
            Text = FormatRgbaPreview(Rgba.R, Rgba.G, Rgba.B, Rgba.A),
            HitTestVisible = false,
            Slot = new UiLayoutSlot
            {
                Width = UiAxisSize.Fill(),
                Height = UiAxisSize.Fill(),
            },
            LocalStyle = new UiLocalStyleOverrides
            {
                FontRole = UiFontRole.Mono,
                FontSize = 11.0f,
                TextColor = new UiColor(220, 229, 240, 255),
                VerticalAlignment = UiVerticalAlignment.Center,
                TextOverflow = UiTextOverflow.Ellipsis,
            },
        };
        OpenContent.AddChild(SwatchPanel);
        OpenContent.AddChild(HexLabel);
        OpenButton.AddChild(OpenContent);
        OpenButton.Clicked += () =>
        {
            if (OpenColorPickers.ContainsKey(PickerId))
            {
                OpenColorPickers.Remove(PickerId);
            }
            else
            {
                var LatestNode = LookupComponentFieldValue(CompId, Path) as JsonArray;
                var Latest = ReadRgbaArray(LatestNode ?? Values);
                float H;
                float S;
                float V;
                RgbaToHsv(Latest.R, Latest.G, Latest.B, out H, out S, out V);
                OpenColorPickers[PickerId] = new InlineColorPickerDraft
                {
                    Hue = H,
                    Saturation = S,
                    Value = V,
                    Alpha = Math.Clamp(Latest.A, 0.0f, 1.0f),
                };
            }
            ForceDirty = true;
            SyncIfNeeded(true);
        };
        ColorSwatchBindings.Add(new ColorSwatchBinding(CompId, Path, SwatchPanel, HexLabel));
        Root.AddChild(BuildTwoColumnRow(Name, OpenButton, Tooltip));

        InlineColorPickerDraft? Draft;
        if (OpenColorPickers.TryGetValue(PickerId, out Draft) && Draft is not null)
        {
            Root.AddChild(BuildInlineColorPickerPanel(CompId, Path, PickerId, Draft));
        }

        var ChannelRow = new HorizontalStackWidget
        {
            Gap = 4.0f,
            Slot = new UiLayoutSlot
            {
                Width = UiAxisSize.Fill(),
                Height = UiAxisSize.Fixed(22.0f),
            },
        };
        var ChannelNames = "RGBA";
        for (var Index = 0; Index < 4; Index++)
        {
            var Cell = new HorizontalStackWidget
            {
                Gap = 0.0f,
                Slot = new UiLayoutSlot
                {
                    Width = UiAxisSize.Fill(1.0f),
                    Height = UiAxisSize.Fill(),
                },
            };
            Cell.AddChild(new TextWidget
            {
                Text = ChannelNames[Index].ToString(),
                HitTestVisible = false,
                Slot = new UiLayoutSlot
                {
                    Width = UiAxisSize.Fixed(13.0f),
                    Height = UiAxisSize.Fill(),
                },
                LocalStyle = new UiLocalStyleOverrides
                {
                    BackgroundColor = new UiColor(29, 34, 42, 255),
                    BorderColor = new UiColor(54, 62, 74, 255),
                    BorderThickness = 1.0f,
                    CornerRadius = 2.0f,
                    FontSize = 10.0f,
                    TextColor = AxisColors[Index],
                    TextAlignment = UiTextAlignment.Center,
                    VerticalAlignment = UiVerticalAlignment.Center,
                },
            });
            var ChannelPath = Path + "/" + Index.ToString(CultureInfo.InvariantCulture);
            var ControlId = "component-field-" + CompId + "-" + Uri.EscapeDataString(ChannelPath);
            var ChannelInput = CreateFieldTextInput(
                ControlId,
                CompId,
                ChannelPath,
                "json",
                Index < Values.Count ? Values[Index] : JsonValue.Create(Index == 3 ? 1.0f : 0.0f),
                typeof(float),
                Tooltip);
            Cell.AddChild(ChannelInput);
            ChannelRow.AddChild(Cell);
        }
        Root.AddChild(ChannelRow);

        var PaletteRow = new HorizontalStackWidget
        {
            Gap = 4.0f,
            Slot = new UiLayoutSlot
            {
                Width = UiAxisSize.Fill(),
                Height = UiAxisSize.Fixed(16.0f),
            },
        };
        for (var Index = 0; Index < QuickPaletteColors.Length; Index++)
        {
            var Preset = QuickPaletteColors[Index];
            var PresetBtn = new ButtonWidget
            {
                Id = PickerId + "-preset-" + Index.ToString(CultureInfo.InvariantCulture),
                Tooltip = "Choose preset color",
                Slot = new UiLayoutSlot
                {
                    Width = UiAxisSize.Fill(1.0f),
                    Height = UiAxisSize.Fill(),
                },
                LocalStyle = new UiLocalStyleOverrides
                {
                    BackgroundColor = RgbaToUiColor(Preset.R, Preset.G, Preset.B, 1.0f),
                    BorderColor = new UiColor(74, 84, 98, 255),
                    BorderThickness = 1.0f,
                    CornerRadius = 2.0f,
                    Padding = UiThickness.Zero,
                },
            };
            var PresetJson = FormatRgbaJson(Preset.R, Preset.G, Preset.B, Preset.A);
            PresetBtn.Clicked += () =>
            {
                string? Error;
                Runtime?.TryCommitInspectorField(CompId, Path, "json", PresetJson, out Error);
            };
            PaletteRow.AddChild(PresetBtn);
        }
        Root.AddChild(PaletteRow);
        return Root;
    }

    private PanelWidget BuildInlineColorPickerPanel(
        string CompId,
        string Path,
        string PickerId,
        InlineColorPickerDraft Draft)
    {
        var Panel = new PanelWidget
        {
            Id = PickerId + "-panel",
            Slot = new UiLayoutSlot
            {
                Width = UiAxisSize.Fill(),
                Height = UiAxisSize.Auto,
            },
            LocalStyle = new UiLocalStyleOverrides
            {
                BackgroundColor = new UiColor(24, 28, 36, 255),
                BorderColor = new UiColor(64, 78, 98, 255),
                BorderThickness = 1.0f,
                CornerRadius = 4.0f,
                Padding = new UiThickness(8.0f, 8.0f, 8.0f, 8.0f),
            },
        };
        var Stack = new VerticalStackWidget
        {
            Gap = 6.0f,
            Slot = new UiLayoutSlot
            {
                Width = UiAxisSize.Fill(),
                Height = UiAxisSize.Auto,
            },
        };

        var PreviewSwatch = new PanelWidget
        {
            HitTestVisible = false,
            Slot = new UiLayoutSlot
            {
                Width = UiAxisSize.Fixed(28.0f),
                Height = UiAxisSize.Fixed(18.0f),
                VerticalAlignment = UiAlignment.Center,
            },
            LocalStyle = new UiLocalStyleOverrides
            {
                BackgroundColor = DraftToUiColor(Draft),
                BorderColor = new UiColor(168, 182, 200, 255),
                BorderThickness = 1.0f,
                CornerRadius = 2.0f,
            },
        };

        var PreviewText = new TextWidget
        {
            Id = PickerId + "-preview",
            Text = FormatDraftPreview(Draft),
            HitTestVisible = false,
            Slot = new UiLayoutSlot
            {
                Width = UiAxisSize.Fill(),
                Height = UiAxisSize.Fill(),
            },
            LocalStyle = new UiLocalStyleOverrides
            {
                FontRole = UiFontRole.Mono,
                FontSize = 11.5f,
                TextColor = new UiColor(220, 229, 240, 255),
                VerticalAlignment = UiVerticalAlignment.Center,
                TextOverflow = UiTextOverflow.Ellipsis,
            },
        };

        void RefreshDraftVisuals(CustomPaintWidget SvRef, CustomPaintWidget HueRef)
        {
            PreviewText.Text = FormatDraftPreview(Draft);
            PreviewSwatch.LocalStyle = PreviewSwatch.LocalStyle with
            {
                BackgroundColor = DraftToUiColor(Draft),
            };
            SvRef.InvalidatePaint();
            HueRef.InvalidatePaint();
        }

        var SvWidget = new CustomPaintWidget
        {
            Id = PickerId + "-sv",
            Tooltip = "Pick saturation and brightness",
            Slot = new UiLayoutSlot
            {
                Width = UiAxisSize.Fill(),
                Height = UiAxisSize.Fixed(104.0f),
            },
        };

        var HueWidget = new CustomPaintWidget
        {
            Id = PickerId + "-hue",
            Tooltip = "Pick hue",
            Slot = new UiLayoutSlot
            {
                Width = UiAxisSize.Fill(),
                Height = UiAxisSize.Fixed(16.0f),
            },
        };

        var DraggingSv = false;
        void UpdateSvFromPointer(float PointerX, float PointerY)
        {
            var Bounds = SvWidget.ArrangedBounds;
            if (Bounds.Width <= 0.0f || Bounds.Height <= 0.0f)
            {
                return;
            }
            Draft.Saturation = Math.Clamp((PointerX - Bounds.X) / Bounds.Width, 0.0f, 1.0f);
            Draft.Value = 1.0f - Math.Clamp((PointerY - Bounds.Y) / Bounds.Height, 0.0f, 1.0f);
            RefreshDraftVisuals(SvWidget, HueWidget);
        }

        SvWidget.PaintCustom += (DrawList, Bounds) =>
        {
            const int Grid = 14;
            var CellW = Bounds.Width / Grid;
            var CellH = Bounds.Height / Grid;
            for (var Row = 0; Row < Grid; Row++)
            {
                var V = 1.0f - (Row + 0.5f) / Grid;
                for (var Col = 0; Col < Grid; Col++)
                {
                    var S = (Col + 0.5f) / Grid;
                    var CellColor = UiColorUtilities.FromHsv(Draft.Hue, S, V, 255);
                    DrawList.AddRectFilled(
                        new UiRect(Bounds.X + Col * CellW, Bounds.Y + Row * CellH, CellW + 0.6f, CellH + 0.6f),
                        CellColor);
                }
            }
            DrawList.AddRoundedRectBorder(
                Bounds,
                new UiBorderSpec(1.0f, new UiColor(72, 84, 102, 255)),
                UiCornerRadius.All(2.0f));
            var CursorX = Bounds.X + Draft.Saturation * Bounds.Width;
            var CursorY = Bounds.Y + (1.0f - Draft.Value) * Bounds.Height;
            DrawList.AddRoundedRectBorder(
                new UiRect(CursorX - 6.0f, CursorY - 6.0f, 12.0f, 12.0f),
                new UiBorderSpec(1.5f, new UiColor(16, 20, 26, 255)),
                UiCornerRadius.All(6.0f));
            DrawList.AddRoundedRectBorder(
                new UiRect(CursorX - 5.0f, CursorY - 5.0f, 10.0f, 10.0f),
                new UiBorderSpec(1.5f, UiColor.White),
                UiCornerRadius.All(5.0f));
        };
        SvWidget.PointerDownCustom += (Px, Py, Button, Modifiers) =>
        {
            if (Button != 1)
            {
                return false;
            }
            DraggingSv = true;
            SvWidget.Host?.CapturePointer(SvWidget);
            UpdateSvFromPointer(Px, Py);
            return true;
        };
        SvWidget.PointerMoveCustom += (Px, Py, Buttons, Modifiers) =>
        {
            if (!DraggingSv)
            {
                return false;
            }
            UpdateSvFromPointer(Px, Py);
            return true;
        };
        SvWidget.PointerUpCustom += (Px, Py, Button, Modifiers) =>
        {
            if (!DraggingSv || Button != 1)
            {
                return false;
            }
            UpdateSvFromPointer(Px, Py);
            DraggingSv = false;
            SvWidget.Host?.ReleasePointerCapture(SvWidget);
            return true;
        };

        var DraggingHue = false;
        void UpdateHueFromPointer(float PointerX)
        {
            var Bounds = HueWidget.ArrangedBounds;
            if (Bounds.Width <= 0.0f)
            {
                return;
            }
            var Fraction = Math.Clamp((PointerX - Bounds.X) / Bounds.Width, 0.0f, 1.0f);
            Draft.Hue = Fraction * 360.0f;
            RefreshDraftVisuals(SvWidget, HueWidget);
        }

        HueWidget.PaintCustom += (DrawList, Bounds) =>
        {
            const int Segments = 36;
            var SegW = Bounds.Width / Segments;
            for (var Index = 0; Index < Segments; Index++)
            {
                var HueDeg = (Index + 0.5f) / Segments * 360.0f;
                var StripColor = UiColorUtilities.FromHsv(HueDeg, 1.0f, 1.0f, 255);
                DrawList.AddRectFilled(
                    new UiRect(Bounds.X + Index * SegW, Bounds.Y, SegW + 0.6f, Bounds.Height),
                    StripColor);
            }
            DrawList.AddRoundedRectBorder(
                Bounds,
                new UiBorderSpec(1.0f, new UiColor(72, 84, 102, 255)),
                UiCornerRadius.All(2.0f));
            var ThumbX = Bounds.X + Math.Clamp(Draft.Hue / 360.0f, 0.0f, 1.0f) * Bounds.Width;
            DrawList.AddRectFilled(
                new UiRect(ThumbX - 2.0f, Bounds.Y - 1.0f, 4.0f, Bounds.Height + 2.0f),
                UiColor.White);
            DrawList.AddRoundedRectBorder(
                new UiRect(ThumbX - 2.5f, Bounds.Y - 1.0f, 5.0f, Bounds.Height + 2.0f),
                new UiBorderSpec(1.0f, new UiColor(16, 20, 26, 255)),
                UiCornerRadius.All(1.0f));
        };
        HueWidget.PointerDownCustom += (Px, Py, Button, Modifiers) =>
        {
            if (Button != 1)
            {
                return false;
            }
            DraggingHue = true;
            HueWidget.Host?.CapturePointer(HueWidget);
            UpdateHueFromPointer(Px);
            return true;
        };
        HueWidget.PointerMoveCustom += (Px, Py, Buttons, Modifiers) =>
        {
            if (!DraggingHue)
            {
                return false;
            }
            UpdateHueFromPointer(Px);
            return true;
        };
        HueWidget.PointerUpCustom += (Px, Py, Button, Modifiers) =>
        {
            if (!DraggingHue || Button != 1)
            {
                return false;
            }
            UpdateHueFromPointer(Px);
            DraggingHue = false;
            HueWidget.Host?.ReleasePointerCapture(HueWidget);
            return true;
        };

        var AlphaSlider = new SliderWidget
        {
            Id = PickerId + "-alpha",
            Min = 0.0,
            Max = 1.0,
            Step = 0.001,
            Value = Draft.Alpha,
            ShowValueText = false,
            Tooltip = "Opacity",
            Slot = new UiLayoutSlot
            {
                Width = UiAxisSize.Fill(),
                Height = UiAxisSize.Fixed(20.0f),
            },
            LocalStyle = new UiLocalStyleOverrides
            {
                BackgroundColor = new UiColor(30, 36, 46, 255),
            },
        };
        AlphaSlider.ValueChanged += NextAlpha =>
        {
            Draft.Alpha = (float)Math.Clamp(NextAlpha, 0.0, 1.0);
            RefreshDraftVisuals(SvWidget, HueWidget);
        };

        var PreviewRow = new HorizontalStackWidget
        {
            Gap = 8.0f,
            Slot = new UiLayoutSlot
            {
                Width = UiAxisSize.Fill(),
                Height = UiAxisSize.Fixed(20.0f),
            },
        };
        PreviewRow.AddChild(PreviewSwatch);
        PreviewRow.AddChild(PreviewText);

        var ButtonsRow = new HorizontalStackWidget
        {
            Gap = 6.0f,
            Slot = new UiLayoutSlot
            {
                Width = UiAxisSize.Fill(),
                Height = UiAxisSize.Fixed(26.0f),
            },
        };
        var CancelBtn = CreateStyledButton(
            PickerId + "-cancel",
            "Cancel",
            string.Empty,
            null,
            NeutralButtonStyle,
            26.0f);
        CancelBtn.Clicked += () =>
        {
            OpenColorPickers.Remove(PickerId);
            ForceDirty = true;
            SyncIfNeeded(true);
        };
        var ApplyBtn = CreateStyledButton(
            PickerId + "-apply",
            "Apply",
            string.Empty,
            null,
            AccentButtonStyle,
            26.0f);
        ApplyBtn.Clicked += () =>
        {
            var Rgba = HsvaToRgba(Draft.Hue, Draft.Saturation, Draft.Value, Draft.Alpha);
            var ColorJson = FormatRgbaJson(Rgba.R, Rgba.G, Rgba.B, Rgba.A);
            OpenColorPickers.Remove(PickerId);
            string? Error;
            Runtime?.TryCommitInspectorField(CompId, Path, "json", ColorJson, out Error);
            ForceDirty = true;
            SyncIfNeeded(true);
        };
        ButtonsRow.AddChild(CancelBtn);
        ButtonsRow.AddChild(ApplyBtn);

        Stack.AddChild(SvWidget);
        Stack.AddChild(HueWidget);
        Stack.AddChild(AlphaSlider);
        Stack.AddChild(PreviewRow);
        Stack.AddChild(ButtonsRow);
        Panel.AddChild(Stack);
        return Panel;
    }

    private PanelWidget BuildStructEditor(
        ComponentRecord Component,
        string FoldId,
        string Path,
        string Name,
        JsonObject NestedObject,
        Type ValueType,
        string ActionGuardPrefix)
    {
        var Expanded = !Runtime!.IsFieldCollapsed(FoldId);
        var FoldAction = "editor.component-fold:" + FoldId;
        var Container = new PanelWidget
        {
            Id = "component-struct-" + FoldId,
            Slot = new UiLayoutSlot
            {
                Width = UiAxisSize.Fill(),
                Height = UiAxisSize.Auto,
            },
            LocalStyle = new UiLocalStyleOverrides
            {
                BackgroundColor = new UiColor(29, 34, 43, 255),
                BorderColor = new UiColor(48, 56, 70, 255),
                BorderThickness = 1.0f,
                CornerRadius = 3.0f,
                Padding = new UiThickness(6.0f, 4.0f, 6.0f, 6.0f),
            },
        };
        var Stack = new VerticalStackWidget
        {
            Gap = 5.0f,
            Slot = new UiLayoutSlot
            {
                Width = UiAxisSize.Fill(),
                Height = UiAxisSize.Auto,
            },
        };

        var ToggleBtn = CreateStyledButton(
            "component-struct-toggle-" + FoldId,
            Name,
            EditorResourceUris.IconSource(Expanded ? "chevron-down" : "chevron-right"),
            FoldAction,
            HeaderToggleButtonStyle,
            22.0f);
        ToggleBtn.IsExpanded = Expanded;
        ToggleBtn.LocalStyle = ToggleBtn.LocalStyle with
        {
            TextAlignment = UiTextAlignment.Left,
        };
        ToggleBtn.Clicked += () => Runtime?.InvokeUiAction(FoldAction);
        Stack.AddChild(ToggleBtn);

        if (Expanded)
        {
            foreach (var Child in Runtime.Components!.Data(ValueType).Fields)
            {
                if (Child.Hidden)
                {
                    continue;
                }
                Stack.AddChild(BuildComponentFieldWidget(
                    Component,
                    Child,
                    Path + "/" + Child.Name,
                    NestedObject[Child.Name],
                    Child.ValueType,
                    ActionGuardPrefix));
            }
        }
        Container.AddChild(Stack);
        return Container;
    }

    private PanelWidget BuildCollectionEditor(
        ComponentRecord Component,
        ComponentField Field,
        string Path,
        JsonNode? Value,
        Type ElementType,
        string Name,
        string ActionGuardPrefix)
    {
        var Values = Value as JsonArray ?? new JsonArray();
        var FoldId = Component.ComponentId + "-" + Uri.EscapeDataString(Path);
        var CollectionId = "component-collection-" + FoldId;
        var Expanded = !Runtime!.IsFieldCollapsed(FoldId);
        var FoldAction = "editor.component-fold:" + FoldId;
        var GuardPrefix = Runtime.BuildCollectionGuardPrefix(Component, Path, Value, ActionGuardPrefix);
        var ListActionPrefix = Runtime.BuildCollectionActionPrefix(Component, Path, Value, ElementType, ActionGuardPrefix);

        var Container = new PanelWidget
        {
            Id = CollectionId,
            Slot = new UiLayoutSlot
            {
                Width = UiAxisSize.Fill(),
                Height = UiAxisSize.Auto,
            },
            LocalStyle = new UiLocalStyleOverrides
            {
                BackgroundColor = new UiColor(29, 34, 43, 255),
                BorderColor = new UiColor(48, 56, 70, 255),
                BorderThickness = 1.0f,
                CornerRadius = 3.0f,
                Padding = new UiThickness(6.0f, 4.0f, 6.0f, 6.0f),
            },
        };
        var Stack = new VerticalStackWidget
        {
            Gap = 5.0f,
            Slot = new UiLayoutSlot
            {
                Width = UiAxisSize.Fill(),
                Height = UiAxisSize.Auto,
            },
        };

        var HeaderRow = new HorizontalStackWidget
        {
            Gap = 4.0f,
            Slot = new UiLayoutSlot
            {
                Width = UiAxisSize.Fill(),
                Height = UiAxisSize.Fixed(24.0f),
            },
        };
        var CountSuffix = Value is null
            ? " (null)"
            : $" ({Values.Count})";
        var ToggleBtn = CreateStyledButton(
            CollectionId + "-toggle",
            Name + CountSuffix,
            EditorResourceUris.IconSource(Expanded ? "chevron-down" : "chevron-right"),
            FoldAction,
            HeaderToggleButtonStyle,
            24.0f);
        ToggleBtn.IsExpanded = Expanded;
        ToggleBtn.LocalStyle = ToggleBtn.LocalStyle with
        {
            TextAlignment = UiTextAlignment.Left,
        };
        ToggleBtn.Clicked += () => Runtime?.InvokeUiAction(FoldAction);
        HeaderRow.AddChild(ToggleBtn);

        var AddAction = ListActionPrefix + "add";
        var AddItemBtn = CreateIconButton(
            CollectionId + "-add",
            EditorResourceUris.IconSource("add"),
            AddAction,
            "Add element",
            AddButtonStyle);
        AddItemBtn.Clicked += () => Runtime?.InvokeUiAction(AddAction);
        HeaderRow.AddChild(AddItemBtn);
        Stack.AddChild(HeaderRow);

        if (Expanded)
        {
            if (Values.Count == 0)
            {
                Stack.AddChild(new TextWidget
                {
                    Text = Value is null ? "Collection is null" : "No items",
                    HitTestVisible = false,
                    Slot = new UiLayoutSlot
                    {
                        Width = UiAxisSize.Fill(),
                        Height = UiAxisSize.Fixed(18.0f),
                    },
                    LocalStyle = new UiLocalStyleOverrides
                    {
                        FontSize = 11.0f,
                        TextColor = new UiColor(126, 140, 158, 255),
                        VerticalAlignment = UiVerticalAlignment.Center,
                        Padding = new UiThickness(4.0f, 0.0f, 0.0f, 0.0f),
                    },
                });
            }
            for (var Index = 0; Index < Values.Count; Index++)
            {
                var ItemIndexText = Index.ToString(CultureInfo.InvariantCulture);
                var ItemCard = new PanelWidget
                {
                    Id = CollectionId + "-item-" + ItemIndexText,
                    Slot = new UiLayoutSlot
                    {
                        Width = UiAxisSize.Fill(),
                        Height = UiAxisSize.Auto,
                    },
                    LocalStyle = new UiLocalStyleOverrides
                    {
                        BackgroundColor = new UiColor(35, 41, 51, 255),
                        BorderColor = new UiColor(50, 58, 72, 255),
                        BorderThickness = 1.0f,
                        CornerRadius = 3.0f,
                        Padding = new UiThickness(6.0f, 4.0f, 6.0f, 4.0f),
                    },
                };
                var ItemStack = new VerticalStackWidget
                {
                    Gap = 4.0f,
                    Slot = new UiLayoutSlot
                    {
                        Width = UiAxisSize.Fill(),
                        Height = UiAxisSize.Auto,
                    },
                };
                var ElementField = Field with
                {
                    DisplayName = ItemIndexText,
                    Minimum = null,
                    Maximum = null,
                };
                ItemStack.AddChild(BuildComponentFieldWidget(
                    Component,
                    ElementField,
                    Path + "/" + ItemIndexText,
                    Values[Index],
                    ElementType,
                    GuardPrefix));

                var ItemButtons = new HorizontalStackWidget
                {
                    Gap = 4.0f,
                    Slot = new UiLayoutSlot
                    {
                        Width = UiAxisSize.Fill(),
                        Height = UiAxisSize.Fixed(22.0f),
                    },
                };
                ItemButtons.AddChild(new PanelWidget
                {
                    HitTestVisible = false,
                    Slot = new UiLayoutSlot
                    {
                        Width = UiAxisSize.Fill(),
                        Height = UiAxisSize.Fill(),
                    },
                    LocalStyle = new UiLocalStyleOverrides
                    {
                        BackgroundColor = UiColor.Transparent,
                        BorderColor = UiColor.Transparent,
                        BorderThickness = 0.0f,
                    },
                });
                if (Index > 0)
                {
                    var UpAction = ListActionPrefix + "up," + ItemIndexText;
                    var UpBtn = CreateIconButton(
                        CollectionId + "-up-" + ItemIndexText,
                        EditorResourceUris.IconSource("up"),
                        UpAction,
                        "Move item up",
                        NeutralButtonStyle,
                        22.0f);
                    UpBtn.Clicked += () => Runtime?.InvokeUiAction(UpAction);
                    ItemButtons.AddChild(UpBtn);
                }
                if (Index + 1 < Values.Count)
                {
                    var DownAction = ListActionPrefix + "down," + ItemIndexText;
                    var DownBtn = CreateIconButton(
                        CollectionId + "-down-" + ItemIndexText,
                        EditorResourceUris.IconSource("down"),
                        DownAction,
                        "Move item down",
                        NeutralButtonStyle,
                        22.0f);
                    DownBtn.Clicked += () => Runtime?.InvokeUiAction(DownAction);
                    ItemButtons.AddChild(DownBtn);
                }
                var RemoveAction = ListActionPrefix + "remove," + ItemIndexText;
                var RemoveBtn = CreateIconButton(
                    CollectionId + "-remove-" + ItemIndexText,
                    EditorResourceUris.IconSource("trash"),
                    RemoveAction,
                    "Remove item",
                    DangerButtonStyle,
                    22.0f);
                RemoveBtn.Clicked += () => Runtime?.InvokeUiAction(RemoveAction);
                ItemButtons.AddChild(RemoveBtn);

                ItemStack.AddChild(ItemButtons);
                ItemCard.AddChild(ItemStack);
                Stack.AddChild(ItemCard);
            }
        }

        Container.AddChild(Stack);
        return Container;
    }

    private PanelWidget BuildAddComponentPanel(WorldEntity Entity)
    {
        var Panel = new PanelWidget
        {
            Id = "add-component-panel",
            Slot = new UiLayoutSlot
            {
                Width = UiAxisSize.Fill(),
                Height = UiAxisSize.Auto,
            },
            LocalStyle = new UiLocalStyleOverrides
            {
                BackgroundColor = new UiColor(31, 36, 45, 255),
                BorderColor = new UiColor(58, 72, 92, 255),
                BorderThickness = 1.0f,
                CornerRadius = 4.0f,
                Padding = new UiThickness(6.0f, 6.0f, 6.0f, 6.0f),
            },
        };
        var Stack = new VerticalStackWidget
        {
            Gap = 6.0f,
            Slot = new UiLayoutSlot
            {
                Width = UiAxisSize.Fill(),
                Height = UiAxisSize.Auto,
            },
        };

        ComponentSearchInput = new TextInputWidget
        {
            Id = "component-search",
            Placeholder = "Search components",
            KeepFocusOnSubmit = true,
            Slot = new UiLayoutSlot
            {
                Width = UiAxisSize.Fill(),
                Height = UiAxisSize.Fixed(26.0f),
            },
            LocalStyle = new UiLocalStyleOverrides
            {
                BackgroundColor = new UiColor(24, 28, 34, 255),
                BorderColor = new UiColor(54, 62, 74, 255),
                BorderThickness = 1.0f,
                CornerRadius = 3.0f,
                TextColor = new UiColor(220, 229, 240, 255),
                FontSize = 11.5f,
                Padding = new UiThickness(6.0f, 3.0f, 6.0f, 3.0f),
            },
        };
        LastObservedSearch = Runtime?.ComponentSearchText ?? string.Empty;
        ComponentSearchInput.SetText(LastObservedSearch);
        ComponentSearchInput.TextChanged += Value =>
        {
            var Next = Value ?? string.Empty;
            LastObservedSearch = Next;
            Runtime?.SetComponentSearchFromRetained(Next);
        };
        Stack.AddChild(ComponentSearchInput);

        AddComponentResultsContainer = new VerticalStackWidget
        {
            Id = "componentMenuResults",
            Gap = 3.0f,
            Slot = new UiLayoutSlot
            {
                Width = UiAxisSize.Fill(),
                Height = UiAxisSize.Auto,
            },
        };
        Stack.AddChild(AddComponentResultsContainer);
        Panel.AddChild(Stack);
        return Panel;
    }

    private void SyncAddComponentMenu(WorldEntity Entity)
    {
        if (Runtime is null || AddComponentResultsContainer is null)
        {
            return;
        }
        var ModelSearch = Runtime.ComponentSearchText;
        if (ComponentSearchInput is not null &&
            !ComponentSearchInput.IsFocused &&
            !string.Equals(ModelSearch, LastObservedSearch, StringComparison.Ordinal))
        {
            LastObservedSearch = ModelSearch;
            ComponentSearchInput.SetText(ModelSearch);
        }

        var Candidates = Runtime.BuildAddComponentCandidates(Entity);
        var SigBuilder = new StringBuilder(Candidates.Count * 32 + 16);
        SigBuilder.Append(Entity.Id).Append('|').Append(ModelSearch);
        for (var Index = 0; Index < Candidates.Count; Index++)
        {
            var Item = Candidates[Index];
            SigBuilder.Append('|')
                .Append(Item.TypeId)
                .Append(':')
                .Append(Item.DisabledReason ?? string.Empty)
                .Append(':')
                .Append(Item.Dependencies);
        }
        var MenuSignature = SigBuilder.ToString();
        if (string.Equals(MenuSignature, LastAddMenuSignature, StringComparison.Ordinal))
        {
            return;
        }
        LastAddMenuSignature = MenuSignature;
        AddComponentResultsContainer.ClearChildren();

        if (Candidates.Count == 0)
        {
            AddComponentResultsContainer.AddChild(new TextWidget
            {
                Text = "No matching components",
                HitTestVisible = false,
                Slot = new UiLayoutSlot
                {
                    Width = UiAxisSize.Fill(),
                    Height = UiAxisSize.Fixed(20.0f),
                },
                LocalStyle = new UiLocalStyleOverrides
                {
                    FontSize = 11.0f,
                    TextColor = new UiColor(130, 144, 162, 255),
                    VerticalAlignment = UiVerticalAlignment.Center,
                    Padding = new UiThickness(4.0f, 0.0f, 0.0f, 0.0f),
                },
            });
            return;
        }

        for (var Index = 0; Index < Candidates.Count; Index++)
        {
            var Candidate = Candidates[Index];
            var Label = string.IsNullOrEmpty(Candidate.Dependencies)
                ? Candidate.MenuPath
                : $"{Candidate.MenuPath} (+ {Candidate.Dependencies})";
            var AddAction = "editor.component-add:" + Uri.EscapeDataString(Candidate.TypeId);
            var ItemBtn = new ButtonWidget
            {
                Id = "component-add-item-" + Uri.EscapeDataString(Candidate.TypeId),
                Text = Label,
                ActionName = AddAction,
                Enabled = Candidate.DisabledReason is null,
                Tooltip = Candidate.DisabledReason ?? (string.IsNullOrEmpty(Candidate.Dependencies)
                    ? Candidate.ModuleId
                    : "Also adds: " + Candidate.Dependencies),
                Style = MenuItemButtonStyle,
                Slot = new UiLayoutSlot
                {
                    Width = UiAxisSize.Fill(),
                    Height = UiAxisSize.Fixed(24.0f),
                },
                LocalStyle = new UiLocalStyleOverrides
                {
                    TextAlignment = UiTextAlignment.Left,
                },
            };
            ItemBtn.Clicked += () => Runtime?.InvokeUiAction(AddAction);
            AddComponentResultsContainer.AddChild(ItemBtn);
        }
    }

    private HorizontalStackWidget BuildEntityActionsRow()
    {
        var Row = new HorizontalStackWidget
        {
            Gap = 6.0f,
            Slot = new UiLayoutSlot
            {
                Width = UiAxisSize.Fill(),
                Height = UiAxisSize.Fixed(28.0f),
            },
        };
        var PrefabBtn = CreateStyledButton(
            "inspector-prefab-export",
            "Save as Prefab",
            EditorResourceUris.IconSource("export"),
            "editor.prefab-export",
            NeutralButtonStyle,
            28.0f);
        PrefabBtn.Tooltip = "Export selected entity as Prefab asset";
        PrefabBtn.Clicked += () => Runtime?.InvokeUiAction("editor.prefab-export");
        Row.AddChild(PrefabBtn);

        var DeleteBtn = CreateIconButton(
            "inspector-delete-entity",
            EditorResourceUris.IconSource("trash"),
            "editor.component-destroy-entity",
            "Delete entity",
            DangerButtonStyle,
            28.0f);
        DeleteBtn.Clicked += () => Runtime?.InvokeUiAction("editor.component-destroy-entity");
        Row.AddChild(DeleteBtn);
        return Row;
    }

    private void SyncValuesInPlace(WorldEntity? Entity)
    {
        if (Entity is null)
        {
            return;
        }
        SuppressInPlaceEvents = true;
        try
        {
            for (var Index = 0; Index < EnabledBindings.Count; Index++)
            {
                var Binding = EnabledBindings[Index];
                var Component = Entity.Components.FirstOrDefault(Candidate =>
                    string.Equals(Candidate.ComponentId, Binding.ComponentId, StringComparison.Ordinal));
                if (Component is not null)
                {
                    Binding.CheckBox.Checked = Component.Enabled;
                }
            }
            for (var Index = 0; Index < InputBindings.Count; Index++)
            {
                var Binding = InputBindings[Index];
                if (Binding.Input.IsFocused)
                {
                    continue;
                }
                var ValueNode = LookupComponentFieldValue(Binding.ComponentId, Binding.Path);
                var Formatted = EditorRuntime.FormatInspectorFieldText(ValueNode, Binding.ValueType);
                Binding.Input.Value = Formatted;
            }
            for (var Index = 0; Index < SliderBindings.Count; Index++)
            {
                var Binding = SliderBindings[Index];
                var ValueNode = LookupComponentFieldValue(Binding.ComponentId, Binding.Path);
                Binding.Slider.Value = TryParseDouble(ValueNode, Binding.Slider.Min);
            }
            for (var Index = 0; Index < BoolBindings.Count; Index++)
            {
                var Binding = BoolBindings[Index];
                var ValueNode = LookupComponentFieldValue(Binding.ComponentId, Binding.Path);
                Binding.CheckBox.Checked = ValueNode?.GetValue<bool>() == true;
            }
            for (var Index = 0; Index < SelectBindings.Count; Index++)
            {
                var Binding = SelectBindings[Index];
                var ValueNode = LookupComponentFieldValue(Binding.ComponentId, Binding.Path);
                Binding.Select.SelectedValue = ValueNode?.GetValue<string>() ?? string.Empty;
            }
            for (var Index = 0; Index < ColorSwatchBindings.Count; Index++)
            {
                var Binding = ColorSwatchBindings[Index];
                var ValueNode = LookupComponentFieldValue(Binding.ComponentId, Binding.Path) as JsonArray;
                if (ValueNode is not null)
                {
                    var Rgba = ReadRgbaArray(ValueNode);
                    Binding.SwatchPanel.LocalStyle = Binding.SwatchPanel.LocalStyle with
                    {
                        BackgroundColor = RgbaToUiColor(Rgba.R, Rgba.G, Rgba.B, Rgba.A),
                    };
                    Binding.HexLabel.Text = FormatRgbaPreview(Rgba.R, Rgba.G, Rgba.B, Rgba.A);
                }
            }
        }
        finally
        {
            SuppressInPlaceEvents = false;
        }
    }

    private TextInputWidget CreateFieldTextInput(
        string ControlId,
        string ComponentId,
        string Path,
        string ValueKind,
        JsonNode? Value,
        Type ValueType,
        string? Tooltip,
        UiAxisSize? WidthOverride = null)
    {
        var Formatted = EditorRuntime.FormatInspectorFieldText(Value, ValueType);
        var Input = new TextInputWidget
        {
            Id = ControlId,
            KeepFocusOnSubmit = true,
            Tooltip = Tooltip ?? string.Empty,
            Slot = new UiLayoutSlot
            {
                Width = WidthOverride ?? UiAxisSize.Fill(),
                Height = UiAxisSize.Fixed(24.0f),
            },
            LocalStyle = new UiLocalStyleOverrides
            {
                BackgroundColor = new UiColor(24, 28, 34, 255),
                BorderColor = new UiColor(54, 62, 74, 255),
                BorderThickness = 1.0f,
                CornerRadius = 3.0f,
                TextColor = new UiColor(220, 229, 240, 255),
                FontSize = 11.5f,
                Padding = new UiThickness(6.0f, 2.0f, 6.0f, 2.0f),
            },
        };
        Input.SetText(Formatted);
        Input.CommitValidator = DraftText =>
        {
            if (Runtime is null)
            {
                return false;
            }
            string? Error;
            return Runtime.TryCommitInspectorField(ComponentId, Path, ValueKind, DraftText, out Error);
        };
        Input.EditCancelled += () =>
        {
            Runtime?.ClearLastInspectorError();
        };
        InputBindings.Add(new FieldInputBinding(ComponentId, Path, ValueType, Input));
        return Input;
    }

    private JsonNode? LookupComponentFieldValue(string ComponentId, string Path)
    {
        var World = Runtime?.World;
        if (World is null)
        {
            return null;
        }
        var Component = World.Data.Entities
            .SelectMany(Entity => Entity.Components)
            .FirstOrDefault(Candidate => string.Equals(Candidate.ComponentId, ComponentId, StringComparison.Ordinal));
        if (Component is null)
        {
            return null;
        }
        JsonNode? Cursor = Component.State;
        var Segments = Path.Split('/');
        for (var Index = 0; Index < Segments.Length; Index++)
        {
            if (Cursor is null)
            {
                return null;
            }
            var ArrayCursor = Cursor as JsonArray;
            if (ArrayCursor is not null)
            {
                int ElementIndex;
                if (!int.TryParse(Segments[Index], NumberStyles.Integer, CultureInfo.InvariantCulture, out ElementIndex) ||
                    ElementIndex < 0 ||
                    ElementIndex >= ArrayCursor.Count)
                {
                    return null;
                }
                Cursor = ArrayCursor[ElementIndex];
            }
            else
            {
                Cursor = Cursor[Segments[Index]];
            }
        }
        return Cursor;
    }

    private static TextWidget CreateFieldLabel(string TextValue, float Width)
    {
        return new TextWidget
        {
            Text = TextValue,
            HitTestVisible = false,
            Slot = new UiLayoutSlot
            {
                Width = UiAxisSize.Fixed(Width),
                Height = UiAxisSize.Fixed(22.0f),
                VerticalAlignment = UiAlignment.Center,
            },
            LocalStyle = new UiLocalStyleOverrides
            {
                FontSize = 11.5f,
                TextColor = new UiColor(164, 179, 198, 255),
                VerticalAlignment = UiVerticalAlignment.Center,
                TextOverflow = UiTextOverflow.Ellipsis,
            },
        };
    }

    private static ButtonWidget CreateStyledButton(
        string Id,
        string Text,
        string IconAsset,
        string? ActionName,
        UiInteractiveStyle Style,
        float Height,
        UiAxisSize? Width = null)
    {
        return new ButtonWidget
        {
            Id = Id,
            Text = Text,
            ImageAsset = IconAsset,
            ActionName = ActionName,
            Style = Style,
            Slot = new UiLayoutSlot
            {
                Width = Width ?? UiAxisSize.Fill(),
                Height = UiAxisSize.Fixed(Height),
            },
        };
    }

    private static ButtonWidget CreateIconButton(
        string Id,
        string IconAsset,
        string ActionName,
        string Tooltip,
        UiInteractiveStyle Style,
        float Size = 24.0f)
    {
        return new ButtonWidget
        {
            Id = Id,
            Text = string.Empty,
            ImageAsset = IconAsset,
            ActionName = ActionName,
            Tooltip = Tooltip,
            Style = Style,
            Slot = new UiLayoutSlot
            {
                Width = UiAxisSize.Fixed(Size),
                Height = UiAxisSize.Fixed(Size),
            },
            LocalStyle = new UiLocalStyleOverrides
            {
                Padding = new UiThickness(4.0f, 4.0f, 4.0f, 4.0f),
            },
        };
    }

    private static UiInteractiveStyle CreateButtonStyle(
        UiColor NormalBg,
        UiColor NormalBorder,
        UiColor TextColor,
        UiColor HoverBg,
        UiColor HoverBorder,
        UiColor PressedBg)
    {
        return new UiInteractiveStyle
        {
            Normal = new UiVisualStateStyle
            {
                Background = UiBrush.Solid(NormalBg),
                BorderColor = NormalBorder,
                TextColor = TextColor,
            },
            Hovered = new UiVisualStateStyle
            {
                Background = UiBrush.Solid(HoverBg),
                BorderColor = HoverBorder,
                TextColor = new UiColor(246, 250, 255, 255),
            },
            Pressed = new UiVisualStateStyle
            {
                Background = UiBrush.Solid(PressedBg),
                BorderColor = HoverBorder,
                TextColor = new UiColor(246, 250, 255, 255),
            },
            Disabled = new UiVisualStateStyle
            {
                Background = UiBrush.Solid(new UiColor(34, 38, 46, 255)),
                BorderColor = new UiColor(48, 54, 64, 255),
                TextColor = new UiColor(102, 112, 126, 255),
            },
            BorderThickness = 1.0f,
            CornerRadius = 3.0f,
            FontSize = 11.5f,
            Padding = new UiThickness(8.0f, 3.0f, 8.0f, 3.0f),
            TransitionSeconds = 0.05f,
        };
    }

    private static string BuildColorPickerId(string ComponentId, string Path)
    {
        return "color-picker-" + ComponentId + "-" + Uri.EscapeDataString(Path);
    }

    private static (float R, float G, float B, float A) ReadRgbaArray(JsonArray? Array)
    {
        if (Array is null || Array.Count < 3)
        {
            return (1.0f, 1.0f, 1.0f, 1.0f);
        }
        var R = (float)TryParseDouble(Array[0], 1.0);
        var G = (float)TryParseDouble(Array[1], 1.0);
        var B = (float)TryParseDouble(Array[2], 1.0);
        var A = Array.Count >= 4 ? (float)TryParseDouble(Array[3], 1.0) : 1.0f;
        return (Math.Clamp(R, 0.0f, 1.0f), Math.Clamp(G, 0.0f, 1.0f), Math.Clamp(B, 0.0f, 1.0f), Math.Clamp(A, 0.0f, 1.0f));
    }

    private static void RgbaToHsv(float R, float G, float B, out float Hue, out float Saturation, out float Value)
    {
        var Max = MathF.Max(R, MathF.Max(G, B));
        var Min = MathF.Min(R, MathF.Min(G, B));
        var Delta = Max - Min;
        Value = Max;
        Saturation = Max <= 0.0001f ? 0.0f : Delta / Max;
        if (Delta <= 0.0001f)
        {
            Hue = 0.0f;
            return;
        }
        if (Max == R)
        {
            Hue = ((G - B) / Delta) % 6.0f;
        }
        else if (Max == G)
        {
            Hue = (B - R) / Delta + 2.0f;
        }
        else
        {
            Hue = (R - G) / Delta + 4.0f;
        }
        Hue *= 60.0f;
        if (Hue < 0.0f)
        {
            Hue += 360.0f;
        }
    }

    private static (float R, float G, float B, float A) HsvaToRgba(float HueDeg, float Saturation, float Value, float Alpha)
    {
        var H = ((HueDeg % 360.0f) + 360.0f) % 360.0f;
        var S = Math.Clamp(Saturation, 0.0f, 1.0f);
        var V = Math.Clamp(Value, 0.0f, 1.0f);
        var A = Math.Clamp(Alpha, 0.0f, 1.0f);
        var C = V * S;
        var X = C * (1.0f - MathF.Abs((H / 60.0f) % 2.0f - 1.0f));
        var M = V - C;
        var R = 0.0f;
        var G = 0.0f;
        var B = 0.0f;
        if (H < 60.0f)
        {
            R = C;
            G = X;
        }
        else if (H < 120.0f)
        {
            R = X;
            G = C;
        }
        else if (H < 180.0f)
        {
            G = C;
            B = X;
        }
        else if (H < 240.0f)
        {
            G = X;
            B = C;
        }
        else if (H < 300.0f)
        {
            R = X;
            B = C;
        }
        else
        {
            R = C;
            B = X;
        }
        return (R + M, G + M, B + M, A);
    }

    private static UiColor RgbaToUiColor(float R, float G, float B, float A)
    {
        return new UiColor(
            (byte)Math.Clamp((int)MathF.Round(R * 255.0f), 0, 255),
            (byte)Math.Clamp((int)MathF.Round(G * 255.0f), 0, 255),
            (byte)Math.Clamp((int)MathF.Round(B * 255.0f), 0, 255),
            (byte)Math.Clamp((int)MathF.Round(A * 255.0f), 0, 255));
    }

    private static UiColor DraftToUiColor(InlineColorPickerDraft Draft)
    {
        var Rgba = HsvaToRgba(Draft.Hue, Draft.Saturation, Draft.Value, Draft.Alpha);
        return RgbaToUiColor(Rgba.R, Rgba.G, Rgba.B, Rgba.A);
    }

    private static string FormatDraftPreview(InlineColorPickerDraft Draft)
    {
        var Rgba = HsvaToRgba(Draft.Hue, Draft.Saturation, Draft.Value, Draft.Alpha);
        return FormatRgbaPreview(Rgba.R, Rgba.G, Rgba.B, Rgba.A);
    }

    private static string FormatRgbaPreview(float R, float G, float B, float A)
    {
        var R8 = (byte)Math.Clamp((int)MathF.Round(R * 255.0f), 0, 255);
        var G8 = (byte)Math.Clamp((int)MathF.Round(G * 255.0f), 0, 255);
        var B8 = (byte)Math.Clamp((int)MathF.Round(B * 255.0f), 0, 255);
        var AlphaPct = (int)MathF.Round(Math.Clamp(A, 0.0f, 1.0f) * 100.0f);
        return string.Create(CultureInfo.InvariantCulture, $"#{R8:X2}{G8:X2}{B8:X2} / {AlphaPct}%");
    }

    private static string FormatRgbaJson(float R, float G, float B, float A)
    {
        return string.Create(
            CultureInfo.InvariantCulture,
            $"[{MathF.Round(R, 4):0.####},{MathF.Round(G, 4):0.####},{MathF.Round(B, 4):0.####},{MathF.Round(A, 4):0.####}]");
    }

    private static string FormatNumericForCommit(double Value, bool IsFloating)
    {
        if (IsFloating)
        {
            return Math.Round(Value, 4).ToString("G6", CultureInfo.InvariantCulture);
        }
        return Math.Round(Value).ToString("0", CultureInfo.InvariantCulture);
    }

    private static double TryParseDouble(JsonNode? Node, double Fallback)
    {
        if (Node is null)
        {
            return Fallback;
        }
        double Parsed;
        if (double.TryParse(Node.ToJsonString(), NumberStyles.Float, CultureInfo.InvariantCulture, out Parsed) &&
            double.IsFinite(Parsed))
        {
            return Parsed;
        }
        return Fallback;
    }
}

internal readonly record struct EditorInspectorSelectionSnapshot(
    string Title,
    string KindSubtitle,
    WorldEntity? Entity,
    IReadOnlyList<(string Label, string Value)> DetailRows,
    string StatusText,
    string SourceText);

internal readonly record struct InspectorAddComponentCandidate(
    string TypeId,
    string MenuPath,
    string ModuleId,
    string Dependencies,
    string? DisabledReason);
