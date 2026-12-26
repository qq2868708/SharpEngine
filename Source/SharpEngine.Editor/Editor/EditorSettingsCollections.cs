using System.Globalization;
using System.Text.Json.Nodes;
using SharpEngine.Settings;
using SharpEngine.UI;

namespace SharpEngine.Editor;

public sealed partial class EditorRuntime
{
    private readonly HashSet<string> CollapsedSettingCollections = new(StringComparer.Ordinal);
    private string SettingsCollectionFingerprint = string.Empty;
    private readonly HashSet<SettingsScope> SettingsCollectionRefreshPending = new();
    private readonly HashSet<SettingsScope> SettingsValueEditing = new();
    private readonly HashSet<SettingsScope> SettingsValuePointerCommit = new();
    private readonly Dictionary<string, List<string>> SettingsMapOrders = new(StringComparer.Ordinal);
    private readonly Dictionary<string, bool> SettingsMapExpanded = new(StringComparer.Ordinal);

    private bool HandleSettingsValueAction(string HostId, string Action)
    {
        var IsSettingsHost = TryScopeFromHost(HostId, out var Scope);
        if (!IsSettingsHost || !Action.StartsWith("ui.value-", StringComparison.Ordinal))
        {
            return false;
        }
        switch (Action)
        {
            case "ui.value-focus":
                SettingsValueEditing.Add(Scope);
                break;
            case "ui.value-end":
                SettingsValueEditing.Remove(Scope);
                SettingsCollectionRefreshPending.Add(Scope);
                break;
            case "ui.value-end-pointer":
                SettingsValueEditing.Remove(Scope);
                SettingsValuePointerCommit.Add(Scope);
                SettingsCollectionRefreshPending.Add(Scope);
                break;
            case "ui.value-release":
                SettingsValuePointerCommit.Remove(Scope);
                break;
            default:
                return false;
        }
        return true;
    }

    private void FlushSettingsCollectionRefreshes()
    {
        foreach (var Scope in SettingsCollectionRefreshPending.ToArray())
        {
            if (!SettingsValueEditing.Contains(Scope) && !SettingsValuePointerCommit.Contains(Scope))
            {
                SettingsCollectionRefreshPending.Remove(Scope);
                RefreshSettingsWindow(Scope);
            }
        }
    }

    private bool HandleSettingsCollectionAction(string Action)
    {
        if (HandleSettingsMapAction(Action))
        {
            return true;
        }
        const string Prefix = "editor.settings-collection:";
        if (!Action.StartsWith(Prefix, StringComparison.Ordinal))
        {
            return false;
        }
        SettingsScope? ResolvedScope = null;
        try
        {
            var Parts = Action[Prefix.Length..].Split(':', 2);
            var Payload = JsonNode.Parse(Uri.UnescapeDataString(Parts[0]))!;
            var Scope = Enum.Parse<SettingsScope>(Payload["scope"]!.GetValue<string>());
            ResolvedScope = Scope;
            var Id = Payload["page"]!.GetValue<string>();
            var FieldPath = Payload["field"]!.GetValue<string>();
            var Path = Payload["path"]!.AsArray().Select(Node => Node!.GetValue<string>()).ToArray();
            var Descriptor = _developmentSettings!.Find(Scope, Id) ?? throw new InvalidDataException("Unknown settings page");
            object? Current = Descriptor.Current;
            var Type = Descriptor.Type;
            foreach (var Segment in FieldPath.Split('/'))
            {
                var Field = GetSettingFields(Type).Single(Field => Field.Attribute.Id == Segment);
                Current = Field.Property.GetValue(Current);
                Type = Field.Property.PropertyType;
            }
            var Root = JsonNode.Parse(_developmentSettings.EditorValue(Type, Current));
            var Operation = Payload["operation"]!.GetValue<string>();
            if (Operation == "fold")
            {
                var Key = Payload["key"]!.GetValue<string>();
                if (!CollapsedSettingCollections.Add(Key))
                {
                    CollapsedSettingCollections.Remove(Key);
                }
                SettingsInspectorRevision++;
                RefreshSettingsWindow(Scope);
                return true;
            }
            if (CollectionEditing.Fingerprint(Root) != Payload["expected"]!.GetValue<string>())
            {
                throw new InvalidDataException("REVISION_CONFLICT: collection changed while editing");
            }
            JsonNode? Cursor = Root;
            JsonNode? Parent = null;
            foreach (var Segment in Path)
            {
                Parent = Cursor;
                var MapValue = MapEditing.ValueType(Type);
                var ElementType = CollectionEditing.ElementType(Type);
                if (MapValue is not null)
                {
                    Type = MapValue;
                    Cursor = Cursor?[Segment];
                }
                else if (ElementType is not null)
                {
                    Type = ElementType;
                    Cursor = Cursor!.AsArray()[int.Parse(Segment, CultureInfo.InvariantCulture)];
                }
                else
                {
                    Type = GetSettingFields(Type).Single(Field => Field.Attribute.Id == Segment).Property.PropertyType;
                    Cursor = Cursor?[Segment];
                }
            }
            JsonNode? Result;
            if (Operation == "value")
            {
                var Text = Parts.Length > 1 ? Parts[1] : string.Empty;
                Result = Type == typeof(string) || Type.IsEnum ? JsonValue.Create(Text) : JsonNode.Parse(Text);
            }
            else
            {
                var ElementType = CollectionEditing.ElementType(Type) ?? throw new InvalidDataException("Unsupported settings collection");
                Result = CollectionEditing.Apply(Cursor, Operation, () =>
                {
                    object? Value = ElementType == typeof(string)
                        ? string.Empty
                        : ElementType.IsEnum
                            ? Enum.GetValues(ElementType).GetValue(0)
                            : CollectionEditing.ElementType(ElementType) is not null
                                ? null
                                : Activator.CreateInstance(ElementType);
                    var Text = _developmentSettings.EditorValue(ElementType, Value);
                    return ElementType == typeof(string) || ElementType.IsEnum ? JsonValue.Create(Text) : JsonNode.Parse(Text);
                });
                if (Cursor is not null)
                {
                    Result = Cursor;
                }
            }
            if (!ReferenceEquals(Result, Cursor))
            {
                var Array = Parent as JsonArray;
                if (Path.Length == 0)
                {
                    Root = Result;
                }
                else if (Array is not null)
                {
                    Array[int.Parse(Path[^1], CultureInfo.InvariantCulture)] = Result;
                }
                else
                {
                    Parent!.AsObject()[Path[^1]] = Result;
                }
            }
            var Changed = _developmentSettings.TrySet(Scope, Id, FieldPath, Root?.ToJsonString() ?? "null", out var Error);
            if (!Changed)
            {
                throw new InvalidDataException(Error);
            }
            SettingsFeedbackOverrides.Remove(Scope);
            SettingsInspectorRevision++;
            if (!SettingsValueEditing.Contains(Scope))
            {
                RefreshSettingsWindow(Scope);
            }
            else
            {
                SettingsCollectionRefreshPending.Add(Scope);
            }
            MarkExtensionUiDirty();
        }
        catch (Exception Error) when (Error is ArgumentException or InvalidOperationException or
            InvalidDataException or System.Text.Json.JsonException or FormatException or OverflowException)
        {
            SetStatus(Error.Message);
            if (ResolvedScope.HasValue)
            {
                SettingsFeedbackOverrides[ResolvedScope.Value] = Error.Message;
                SettingsViewRevision++;
                if (!SettingsValueEditing.Contains(ResolvedScope.Value))
                {
                    RefreshSettingsWindow(ResolvedScope.Value);
                }
            }
        }
        return true;
    }

    private PanelWidget BuildSettingsCollectionWidget(
        DevelopmentSettingsDescriptor Descriptor,
        string FieldPath,
        string Label,
        Type Type,
        JsonNode? Value,
        JsonNode? Root,
        string[] Path,
        float CumulativeLeftInset)
    {
        if (Path.Length == 0)
        {
            SettingsCollectionFingerprint = CollectionEditing.Fingerprint(Root);
        }
        var ElementType = CollectionEditing.ElementType(Type)!;
        var Items = Value as JsonArray ?? new JsonArray();
        var Id = "setting-collection-" + Uri.EscapeDataString(Descriptor.Attribute.Scope + ":" +
            Descriptor.Attribute.Id + ":" + FieldPath + ":" + string.Join('/', Path));
        var Expanded = !CollapsedSettingCollections.Contains(Id);
        var InnerLeftInset = CumulativeLeftInset + SettingsGroupCardPaddingLeft;

        var Container = new PanelWidget
        {
            Id = Id,
            Slot = new UiLayoutSlot
            {
                Width = UiAxisSize.Fill(),
                Height = UiAxisSize.Auto,
            },
            LocalStyle = new UiLocalStyleOverrides
            {
                BackgroundColor = SettingsGroupBackgroundColor,
                BorderColor = SettingsGroupBorderColor,
                BorderThickness = 1.0f,
                CornerRadius = 4.0f,
                Padding = new UiThickness(SettingsGroupCardPaddingLeft, 6.0f, 8.0f, 6.0f),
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

        var Header = new HorizontalStackWidget
        {
            Gap = 6.0f,
            Slot = new UiLayoutSlot
            {
                Width = UiAxisSize.Fill(),
                Height = UiAxisSize.Auto,
            },
        };

        var FoldAction = SettingsCollectionBinding(Descriptor, FieldPath, Root, Path, "fold", Id);
        Header.AddChild(CreateSettingsSectionToggleButton(
            Id + "-toggle",
            Label,
            Expanded,
            FoldAction,
            InnerLeftInset,
            () => HandleSettingsCollectionAction(FoldAction)));
        Header.AddChild(CreateSettingsBadgeText(
            Value is null ? "null" : Items.Count.ToString(CultureInfo.InvariantCulture)));
        Header.AddChild(new HorizontalStackWidget
        {
            HitTestVisible = false,
            Slot = new UiLayoutSlot
            {
                Width = UiAxisSize.Fill(),
                Height = UiAxisSize.Fixed(1.0f),
            },
        });
        var AddAction = SettingsCollectionBinding(Descriptor, FieldPath, Root, Path, "add", Id);
        Header.AddChild(CreateSettingsCompactButton(
            Id + "-add",
            "Add",
            () => HandleSettingsCollectionAction(AddAction),
            Enabled: true,
            AddAction,
            SettingsSmallAccentButtonStyle));
        Stack.AddChild(Header);

        if (Expanded)
        {
            if (Value is null)
            {
                Stack.AddChild(CreateSettingsMutedNoteText("Null collection"));
            }
            else if (Items.Count == 0)
            {
                Stack.AddChild(CreateSettingsMutedNoteText("Empty collection"));
            }
            else
            {
                var ItemsStack = new VerticalStackWidget
                {
                    Id = Id + "-items",
                    Gap = 4.0f,
                    Padding = new UiThickness(SettingsGroupChildrenIndent, 2.0f, 0.0f, 0.0f),
                    Slot = new UiLayoutSlot
                    {
                        Width = UiAxisSize.Fill(),
                        Height = UiAxisSize.Auto,
                    },
                };
                var ItemsLeftInset = InnerLeftInset + SettingsGroupChildrenIndent;
                for (var Index = 0; Index < Items.Count; Index++)
                {
                    var IndexText = Index.ToString(CultureInfo.InvariantCulture);
                    var ItemPath = Path.Append(IndexText).ToArray();
                    var ItemId = Id + "-item-" + IndexText;
                    var UpEnabled = Index > 0;
                    var DownEnabled = Index + 1 < Items.Count;
                    var UpAction = UpEnabled
                        ? SettingsCollectionBinding(Descriptor, FieldPath, Root, Path, "up," + IndexText, Id)
                        : string.Empty;
                    var DownAction = DownEnabled
                        ? SettingsCollectionBinding(Descriptor, FieldPath, Root, Path, "down," + IndexText, Id)
                        : string.Empty;
                    var RemoveAction = SettingsCollectionBinding(Descriptor, FieldPath, Root, Path, "remove," + IndexText, Id);

                    var ItemPanel = new PanelWidget
                    {
                        Id = ItemId,
                        Slot = new UiLayoutSlot
                        {
                            Width = UiAxisSize.Fill(),
                            Height = UiAxisSize.Auto,
                        },
                        LocalStyle = new UiLocalStyleOverrides
                        {
                            BackgroundColor = SettingsItemBackgroundColor,
                            BorderColor = SettingsItemBorderColor,
                            BorderThickness = 1.0f,
                            CornerRadius = 3.0f,
                            Padding = new UiThickness(SettingsItemCardPaddingLeft, 5.0f, 6.0f, 5.0f),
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
                    var ItemToolbar = new HorizontalStackWidget
                    {
                        Gap = 4.0f,
                        Slot = new UiLayoutSlot
                        {
                            Width = UiAxisSize.Fill(),
                            Height = UiAxisSize.Auto,
                        },
                    };
                    ItemToolbar.AddChild(new TextWidget
                    {
                        Text = "[" + IndexText + "]",
                        HitTestVisible = false,
                        Slot = new UiLayoutSlot
                        {
                            Width = UiAxisSize.Fill(),
                            Height = UiAxisSize.Fixed(20.0f),
                            VerticalAlignment = UiAlignment.Center,
                        },
                        LocalStyle = new UiLocalStyleOverrides
                        {
                            FontRole = UiFontRole.Mono,
                            FontSize = 10.5f,
                            TextColor = AssetEditorRetainedUi.TextMutedColor,
                            VerticalAlignment = UiVerticalAlignment.Center,
                        },
                    });
                    ItemToolbar.AddChild(CreateSettingsCompactButton(
                        ItemId + "-up",
                        "Up",
                        () => HandleSettingsCollectionAction(UpAction),
                        UpEnabled,
                        UpAction,
                        SettingsSmallNeutralButtonStyle));
                    ItemToolbar.AddChild(CreateSettingsCompactButton(
                        ItemId + "-down",
                        "Down",
                        () => HandleSettingsCollectionAction(DownAction),
                        DownEnabled,
                        DownAction,
                        SettingsSmallNeutralButtonStyle));
                    ItemToolbar.AddChild(CreateSettingsCompactButton(
                        ItemId + "-remove",
                        "Remove",
                        () => HandleSettingsCollectionAction(RemoveAction),
                        Enabled: true,
                        RemoveAction,
                        SettingsSmallDangerButtonStyle));
                    ItemStack.AddChild(ItemToolbar);

                    var ItemInnerLeftInset = ItemsLeftInset + SettingsItemCardPaddingLeft;
                    ItemStack.AddChild(BuildSettingsCollectionValueWidget(
                        Descriptor,
                        FieldPath,
                        ElementType,
                        Items[Index],
                        Root,
                        ItemPath,
                        Id + "-value-" + IndexText,
                        ItemInnerLeftInset));
                    ItemPanel.AddChild(ItemStack);
                    ItemsStack.AddChild(ItemPanel);
                }
                Stack.AddChild(ItemsStack);
            }
        }

        Container.AddChild(Stack);
        return Container;
    }

    private UiWidget BuildSettingsCollectionValueWidget(
        DevelopmentSettingsDescriptor Descriptor,
        string FieldPath,
        Type Type,
        JsonNode? Value,
        JsonNode? Root,
        string[] Path,
        string Id,
        float CumulativeLeftInset,
        string Label = "Value")
    {
        Type = Nullable.GetUnderlyingType(Type) ?? Type;
        if (IsSettingsNumericType(Type))
        {
            return BuildSettingsNumericValueWidget(
                Descriptor,
                FieldPath,
                Path,
                Label,
                Type,
                Value,
                Root,
                Id,
                CumulativeLeftInset);
        }
        if (MapEditing.ValueType(Type) is not null)
        {
            return BuildSettingsMapWidget(
                Descriptor,
                FieldPath,
                Label,
                Type,
                Value,
                Root,
                Path,
                CumulativeLeftInset);
        }
        if (CollectionEditing.ElementType(Type) is not null)
        {
            return BuildSettingsCollectionWidget(
                Descriptor,
                FieldPath,
                Label,
                Type,
                Value,
                Root,
                Path,
                CumulativeLeftInset);
        }
        var Object = Value as JsonObject;
        if (IsSettingsObject(Type) && Object is not null)
        {
            return BuildSettingsStructureWidget(
                Descriptor,
                FieldPath,
                Path,
                Label,
                CumulativeLeftInset,
                (MembersStack, ChildLeftInset) =>
                {
                    foreach (var Field in GetSettingFields(Type))
                    {
                        MembersStack.AddChild(BuildSettingsCollectionValueWidget(
                            Descriptor,
                            FieldPath,
                            Field.Property.PropertyType,
                            Object[Field.Attribute.Id],
                            Root,
                            Path.Append(Field.Attribute.Id).ToArray(),
                            Id + "-" + Field.Attribute.Id,
                            ChildLeftInset,
                            Field.Attribute.DisplayName ?? Field.Property.Name));
                    }
                });
        }

        var Binding = SettingsCollectionBinding(Descriptor, FieldPath, Root, Path, "value", Id);
        return BuildSettingsJsonValueRowWidget(
            Label,
            Id,
            Type,
            Value,
            CumulativeLeftInset,
            Binding,
            _ => string.Empty,
            string.Empty,
            HandledAction => HandleSettingsCollectionAction(HandledAction));
    }

    private string SettingsCollectionBinding(
        DevelopmentSettingsDescriptor Descriptor,
        string FieldPath,
        JsonNode? Root,
        string[] Path,
        string Operation,
        string Key)
    {
        return "editor.settings-collection:" + Uri.EscapeDataString(new JsonObject
        {
            ["scope"] = Descriptor.Attribute.Scope.ToString(),
            ["page"] = Descriptor.Attribute.Id,
            ["field"] = FieldPath,
            ["path"] = new JsonArray(Path.Select(Segment => (JsonNode?)JsonValue.Create(Segment)).ToArray()),
            ["expected"] = SettingsCollectionFingerprint,
            ["operation"] = Operation,
            ["key"] = Key,
        }.ToJsonString()) + ":";
    }
}
