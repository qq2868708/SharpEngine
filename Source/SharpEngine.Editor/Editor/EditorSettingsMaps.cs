using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using SharpEngine.Components;
using SharpEngine.Settings;
using SharpEngine.UI;

namespace SharpEngine.Editor;

public sealed partial class EditorRuntime
{
    private bool HandleSettingsMapAction(string Action)
    {
        const string Prefix = "editor.settings-map:";
        if (!Action.StartsWith(Prefix, StringComparison.Ordinal))
        {
            return false;
        }
        SettingsScope? ResolvedScope = null;
        try
        {
            var Parts = Action[Prefix.Length..].Split(':', 2);
            var Payload = JsonNode.Parse(Uri.UnescapeDataString(Parts[0]))!.AsObject();
            var Scope = Enum.Parse<SettingsScope>(Payload["scope"]!.GetValue<string>());
            ResolvedScope = Scope;
            var Id = Payload["page"]!.GetValue<string>();
            var FieldPath = Payload["field"]!.GetValue<string>();
            var Path = Payload["path"]!.AsArray()
                .Select(Node => Node!.GetValue<string>()).ToArray();
            var ValuePath = Payload["valuePath"]!.AsArray()
                .Select(Node => Node!.GetValue<string>()).ToArray();
            var Key = Payload["key"]!.GetValue<string>();
            var Operation = Payload["operation"]!.GetValue<string>();
            var Descriptor = _developmentSettings?.Find(Scope, Id) ??
                throw new InvalidDataException("Unknown settings page");
            var (FieldType, FieldValue) = ResolveSettingsField(Descriptor, FieldPath);
            var Root = JsonNode.Parse(_developmentSettings!.EditorValue(FieldType, FieldValue));
            var CurrentMapNode = MapEditing.GetAt(Root, Path);
            if (CurrentMapNode is not null && CurrentMapNode is not JsonObject)
            {
                throw new InvalidDataException("MAP_TYPE: an object or null is required");
            }
            var Expected = Payload["expected"]!.GetValue<string>();
            if (!string.Equals(MapEditing.Fingerprint(CurrentMapNode), Expected,
                    StringComparison.Ordinal))
            {
                throw new InvalidDataException("REVISION_CONFLICT: Map changed while editing");
            }

            var ViewId = SettingsMapViewId(Scope, Id, FieldPath, Path);
            SettingsMapOrders.TryGetValue(ViewId, out var ExistingOrder);
            var Order = MapEditing.ReconcileOrder(CurrentMapNode as JsonObject, ExistingOrder);
            SettingsMapOrders[ViewId] = Order;
            if (Operation == "fold")
            {
                var Expanded = !SettingsMapExpanded.GetValueOrDefault(ViewId, true);
                SettingsMapExpanded[ViewId] = Expanded;
                SettingsInspectorRevision++;
                RefreshSettingsWindow(Scope);
                MarkExtensionUiDirty();
                return true;
            }
            if (Operation is "view-up" or "view-down")
            {
                MoveSettingsMapEntry(Order, Key, Operation);
                SettingsInspectorRevision++;
                RefreshSettingsWindow(Scope);
                MarkExtensionUiDirty();
                return true;
            }

            var PreviousKeys = (CurrentMapNode as JsonObject)?.Select(Property => Property.Key)
                .ToHashSet(StringComparer.Ordinal) ?? new HashSet<string>(StringComparer.Ordinal);
            var Text = Parts.Length > 1 ? Parts[1] : string.Empty;
            var MapType = ResolveSettingsPathType(FieldType, Path);
            var EntryType = MapEditing.ValueType(MapType) ??
                throw new InvalidDataException("MAP_TYPE: unsupported map type");
            var Map = CurrentMapNode as JsonObject;
            if (Map is null)
            {
                if (Operation != "add")
                {
                    throw new InvalidDataException("MAP_TYPE: null Map can only be initialized by Add");
                }
                MapEditing.SetAt(ref Root, Path, new JsonObject());
                Map = MapEditing.GetAt(Root, Path)!.AsObject();
            }

            if (Operation == "add")
            {
                var NewKey = MapEditing.UniqueKey(Map, Key);
                Map[NewKey] = DefaultSettingsMapValue(EntryType);
            }
            else if (Operation == "remove")
            {
                if (!Map.Remove(Key))
                {
                    throw new InvalidDataException("MAP_KEY: entry no longer exists");
                }
            }
            else if (Operation == "rename")
            {
                MapEditing.Rename(Map, Key, Text);
            }
            else if (Operation == "value" || Operation == "color" ||
                Operation.StartsWith("axis,", StringComparison.Ordinal))
            {
                MapEditing.SetValue(Map, new[] { Key }.Concat(ValuePath).ToArray(),
                    Operation, Text, EntryType, GetSettingsMemberType);
            }
            else
            {
                throw new InvalidDataException("MAP_OPERATION: unsupported operation");
            }

            var Updated = _developmentSettings.TrySet(Scope, Id, FieldPath,
                Root?.ToJsonString() ?? "null", out var Error);
            if (!Updated)
            {
                throw new InvalidDataException(Error);
            }
            SettingsFeedbackOverrides.Remove(Scope);
            SettingsInspectorRevision++;
            UpdateSettingsMapOrder(ViewId, Order, Map, Key, Operation, Text, PreviousKeys);
            if (!SettingsValueEditing.Contains(Scope))
            {
                RefreshSettingsWindow(Scope);
            }
            else
            {
                SettingsCollectionRefreshPending.Add(Scope);
            }
            MarkExtensionUiDirty();
            SetStatus($"Settings map changed · {Id}/{FieldPath}");
        }
        catch (Exception Error) when (Error is ArgumentException or InvalidOperationException or
            InvalidDataException or JsonException or FormatException or OverflowException)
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

    private PanelWidget BuildSettingsMapWidget(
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
        var Map = Value as JsonObject;
        var EntryType = MapEditing.ValueType(Type) ??
            throw new InvalidDataException("MAP_TYPE: unsupported map type");
        var ViewId = SettingsMapViewId(Descriptor.Attribute.Scope,
            Descriptor.Attribute.Id, FieldPath, Path);
        SettingsMapOrders.TryGetValue(ViewId, out var ExistingOrder);
        var Order = MapEditing.ReconcileOrder(Map, ExistingOrder);
        SettingsMapOrders[ViewId] = Order;
        var Expanded = SettingsMapExpanded.GetValueOrDefault(ViewId, true);
        var Fingerprint = MapEditing.Fingerprint(Value);
        var Id = "setting-map-" + Uri.EscapeDataString(ViewId);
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
        var FoldAction = SettingsMapAction(Descriptor, FieldPath, Path, Array.Empty<string>(),
            Fingerprint, "fold", string.Empty);
        Header.AddChild(CreateSettingsSectionToggleButton(
            Id + "-toggle",
            Label,
            Expanded,
            FoldAction,
            InnerLeftInset,
            () => HandleSettingsMapAction(FoldAction)));
        Header.AddChild(CreateSettingsBadgeText(
            Value is null ? "null" : Order.Count.ToString(CultureInfo.InvariantCulture)));
        Header.AddChild(new HorizontalStackWidget
        {
            HitTestVisible = false,
            Slot = new UiLayoutSlot
            {
                Width = UiAxisSize.Fill(),
                Height = UiAxisSize.Fixed(1.0f),
            },
        });
        var AddAction = SettingsMapAction(Descriptor, FieldPath, Path, Array.Empty<string>(),
            Fingerprint, "add", MapEditing.UniqueKey(Map ?? new JsonObject()));
        Header.AddChild(CreateSettingsCompactButton(
            Id + "-add",
            "Add",
            () => HandleSettingsMapAction(AddAction),
            Enabled: true,
            AddAction,
            SettingsSmallAccentButtonStyle));
        Stack.AddChild(Header);

        if (Expanded)
        {
            if (Value is null)
            {
                Stack.AddChild(CreateSettingsMutedNoteText("Null map"));
            }
            else if (Order.Count == 0 || Map is null)
            {
                Stack.AddChild(CreateSettingsMutedNoteText("Empty map"));
            }
            else
            {
                var EntriesStack = new VerticalStackWidget
                {
                    Id = Id + "-entries",
                    Gap = 4.0f,
                    Padding = new UiThickness(SettingsGroupChildrenIndent, 2.0f, 0.0f, 0.0f),
                    Slot = new UiLayoutSlot
                    {
                        Width = UiAxisSize.Fill(),
                        Height = UiAxisSize.Auto,
                    },
                };
                var EntriesLeftInset = InnerLeftInset + SettingsGroupChildrenIndent;
                for (var Index = 0; Index < Order.Count; Index++)
                {
                    var Key = Order[Index];
                    var EntryId = Id + "-entry-" + Convert.ToHexString(
                        SHA256.HashData(Encoding.UTF8.GetBytes(Key)))[..10];
                    var RenameAction = SettingsMapAction(Descriptor, FieldPath, Path,
                        Array.Empty<string>(), Fingerprint, "rename", Key);
                    var UpEnabled = Index > 0;
                    var DownEnabled = Index + 1 < Order.Count;
                    var UpAction = UpEnabled
                        ? SettingsMapAction(Descriptor, FieldPath, Path, Array.Empty<string>(), Fingerprint, "view-up", Key)
                        : string.Empty;
                    var DownAction = DownEnabled
                        ? SettingsMapAction(Descriptor, FieldPath, Path, Array.Empty<string>(), Fingerprint, "view-down", Key)
                        : string.Empty;
                    var RemoveAction = SettingsMapAction(Descriptor, FieldPath, Path,
                        Array.Empty<string>(), Fingerprint, "remove", Key);

                    var EntryPanel = new PanelWidget
                    {
                        Id = EntryId,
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
                    var EntryStack = new VerticalStackWidget
                    {
                        Gap = 4.0f,
                        Slot = new UiLayoutSlot
                        {
                            Width = UiAxisSize.Fill(),
                            Height = UiAxisSize.Auto,
                        },
                    };
                    var KeyToolbar = new HorizontalStackWidget
                    {
                        Gap = 4.0f,
                        Slot = new UiLayoutSlot
                        {
                            Width = UiAxisSize.Fill(),
                            Height = UiAxisSize.Auto,
                        },
                    };
                    var KeyInput = new TextInputWidget
                    {
                        Id = EntryId + "-key",
                        Value = Key,
                        ReadOnly = false,
                        Enabled = true,
                        Focusable = true,
                        KeepFocusOnSubmit = true,
                        ActionName = RenameAction,
                        Style = SettingsFieldInputStyle,
                        Slot = new UiLayoutSlot
                        {
                            Width = UiAxisSize.Fill(),
                            Height = UiAxisSize.Fixed(SettingsRowHeight),
                        },
                    };
                    var BoundRenameAction = RenameAction;
                    KeyInput.TextCommitted += NextKey =>
                    {
                        HandleSettingsMapAction(BoundRenameAction + NextKey);
                    };
                    KeyToolbar.AddChild(KeyInput);
                    KeyToolbar.AddChild(CreateSettingsCompactButton(
                        EntryId + "-up",
                        "Up",
                        () => HandleSettingsMapAction(UpAction),
                        UpEnabled,
                        UpAction,
                        SettingsSmallNeutralButtonStyle));
                    KeyToolbar.AddChild(CreateSettingsCompactButton(
                        EntryId + "-down",
                        "Down",
                        () => HandleSettingsMapAction(DownAction),
                        DownEnabled,
                        DownAction,
                        SettingsSmallNeutralButtonStyle));
                    KeyToolbar.AddChild(CreateSettingsCompactButton(
                        EntryId + "-remove",
                        "Remove",
                        () => HandleSettingsMapAction(RemoveAction),
                        Enabled: true,
                        RemoveAction,
                        SettingsSmallDangerButtonStyle));
                    EntryStack.AddChild(KeyToolbar);

                    var EntryInnerLeftInset = EntriesLeftInset + SettingsItemCardPaddingLeft;
                    EntryStack.AddChild(BuildSettingsMapValueWidget(
                        Descriptor,
                        FieldPath,
                        EntryType,
                        Map[Key],
                        Root,
                        Path,
                        Key,
                        Array.Empty<string>(),
                        EntryId + "-value",
                        Fingerprint,
                        EntryInnerLeftInset));
                    EntryPanel.AddChild(EntryStack);
                    EntriesStack.AddChild(EntryPanel);
                }
                Stack.AddChild(EntriesStack);
            }
        }

        Container.AddChild(Stack);
        return Container;
    }

    private UiWidget BuildSettingsMapValueWidget(
        DevelopmentSettingsDescriptor Descriptor,
        string FieldPath,
        Type Type,
        JsonNode? Value,
        JsonNode? Root,
        string[] MapPath,
        string Key,
        string[] ValuePath,
        string Id,
        string Fingerprint,
        float CumulativeLeftInset,
        string Label = "Value")
    {
        Type = Nullable.GetUnderlyingType(Type) ?? Type;
        if (CollectionEditing.ElementType(Type) is not null)
        {
            return BuildSettingsCollectionWidget(
                Descriptor,
                FieldPath,
                Label,
                Type,
                Value,
                Root,
                MapPath.Append(Key).Concat(ValuePath).ToArray(),
                CumulativeLeftInset);
        }
        var MapValueType = MapEditing.ValueType(Type);
        if (MapValueType is not null)
        {
            var NestedPath = MapPath.Append(Key).Concat(ValuePath).ToArray();
            return BuildSettingsMapWidget(
                Descriptor,
                FieldPath,
                Label,
                Type,
                Value,
                Root,
                NestedPath,
                CumulativeLeftInset);
        }
        var Object = Value as JsonObject;
        var Fields = IsSettingsObject(Type) ? GetSettingFields(Type) : [];
        if (Object is not null && Fields.Count != 0)
        {
            return BuildSettingsStructureWidget(
                Descriptor,
                FieldPath,
                MapPath.Append(Key).Concat(ValuePath).ToArray(),
                Label,
                CumulativeLeftInset,
                (MembersStack, ChildLeftInset) =>
                {
                    foreach (var Field in Fields)
                    {
                        var NestedValuePath = ValuePath.Append(Field.Attribute.Id).ToArray();
                        MembersStack.AddChild(BuildSettingsMapValueWidget(
                            Descriptor,
                            FieldPath,
                            Field.Property.PropertyType,
                            Object[Field.Attribute.Id],
                            Root,
                            MapPath,
                            Key,
                            NestedValuePath,
                            Id + "-" + Field.Attribute.Id,
                            Fingerprint,
                            ChildLeftInset,
                            Field.Attribute.DisplayName ?? Field.Property.Name));
                    }
                });
        }

        var Editable = IsSettingsMapValueEditable(Type);
        if (!Editable)
        {
            return BuildSettingsJsonValueRowWidget(
                Label,
                Id,
                Type,
                Value,
                CumulativeLeftInset,
                string.Empty,
                _ => string.Empty,
                string.Empty,
                _ =>
                {
                },
                Description: "This settings Map value is read-only because its type is not editable",
                ReadOnly: true);
        }

        var Operation = Type == typeof(Color) ? "color" : "value";
        var Action = SettingsMapAction(Descriptor, FieldPath, MapPath, ValuePath,
            Fingerprint, Operation, Key);
        return BuildSettingsJsonValueRowWidget(
            Label,
            Id,
            Type,
            Value,
            CumulativeLeftInset,
            Action,
            Axis => SettingsMapAction(Descriptor, FieldPath, MapPath, ValuePath,
                Fingerprint, "axis," + Axis.ToString(CultureInfo.InvariantCulture), Key),
            Action,
            HandledAction => HandleSettingsMapAction(HandledAction));
    }

    private string SettingsMapAction(
        DevelopmentSettingsDescriptor Descriptor,
        string FieldPath,
        string[] Path,
        string[] ValuePath,
        string Fingerprint,
        string Operation,
        string Key)
    {
        var Payload = new JsonObject
        {
            ["scope"] = Descriptor.Attribute.Scope.ToString(),
            ["page"] = Descriptor.Attribute.Id,
            ["field"] = FieldPath,
            ["path"] = new JsonArray(Path.Select(Segment =>
                (JsonNode?)JsonValue.Create(Segment)).ToArray()),
            ["valuePath"] = new JsonArray(ValuePath.Select(Segment =>
                (JsonNode?)JsonValue.Create(Segment)).ToArray()),
            ["expected"] = Fingerprint,
            ["operation"] = Operation,
            ["key"] = Key,
        };
        return "editor.settings-map:" + Uri.EscapeDataString(Payload.ToJsonString()) + ":";
    }

    private static string SettingsMapViewId(
        SettingsScope Scope,
        string Id,
        string FieldPath,
        string[] Path)
    {
        return Scope + ":" + Id + ":" + FieldPath + ":" + JsonSerializer.Serialize(Path);
    }

    private (Type Type, object? Value) ResolveSettingsField(
        DevelopmentSettingsDescriptor Descriptor,
        string FieldPath)
    {
        object? Value = Descriptor.Current;
        var Type = Descriptor.Type;
        foreach (var Segment in FieldPath.Split('/'))
        {
            var Field = GetSettingFields(Type).SingleOrDefault(Field =>
                Field.Attribute.Id == Segment) ??
                throw new InvalidDataException("Unknown settings field '" + Segment + "'");
            Value = Field.Property.GetValue(Value);
            Type = Field.Property.PropertyType;
        }
        return (Type, Value);
    }

    private Type ResolveSettingsPathType(Type Type, IEnumerable<string> Path)
    {
        foreach (var Segment in Path)
        {
            Type = Nullable.GetUnderlyingType(Type) ?? Type;
            var MapValueType = MapEditing.ValueType(Type);
            if (MapValueType is not null)
            {
                Type = MapValueType;
                continue;
            }
            var ElementType = CollectionEditing.ElementType(Type);
            if (ElementType is not null)
            {
                _ = int.Parse(Segment, CultureInfo.InvariantCulture);
                Type = ElementType;
                continue;
            }
            Type = GetSettingsMemberType(Type, Segment);
        }
        return Type;
    }

    private Type GetSettingsMemberType(Type Type, string Name)
    {
        Type = Nullable.GetUnderlyingType(Type) ?? Type;
        return GetSettingFields(Type).SingleOrDefault(Field => Field.Attribute.Id == Name)
            ?.Property.PropertyType ??
            throw new InvalidDataException("MAP_PATH: settings field was not found: " + Name);
    }

    private JsonNode? DefaultSettingsMapValue(Type Type)
    {
        Type = Nullable.GetUnderlyingType(Type) ?? Type;
        if (Type == typeof(string))
        {
            return JsonValue.Create(string.Empty);
        }
        if (Type.IsEnum)
        {
            return JsonValue.Create(Enum.GetNames(Type)[0]);
        }
        if (CollectionEditing.ElementType(Type) is not null || MapEditing.ValueType(Type) is not null)
        {
            return null;
        }
        object? Value = null;
        if (Type.IsValueType)
        {
            Value = Activator.CreateInstance(Type);
        }
        else if (IsSettingsObject(Type))
        {
            Value = Activator.CreateInstance(Type);
        }
        var Text = _developmentSettings!.EditorValue(Type, Value);
        if (Type == typeof(string) || Type.IsEnum)
        {
            return JsonValue.Create(Text);
        }
        return JsonNode.Parse(Text);
    }

    private static bool IsSettingsMapValueEditable(Type Type)
    {
        Type = Nullable.GetUnderlyingType(Type) ?? Type;
        if (Type == typeof(string) || Type == typeof(bool) || Type.IsEnum ||
            Type == typeof(Guid) || Type == typeof(Uri) || Type == typeof(DateTime) ||
            Type == typeof(DateTimeOffset) || Type == typeof(TimeSpan) || Type == typeof(decimal) ||
            Type.IsPrimitive || Type == typeof(System.Numerics.Vector2) ||
            Type == typeof(System.Numerics.Vector3) || Type == typeof(System.Numerics.Vector4) ||
            Type == typeof(System.Numerics.Quaternion) || Type == typeof(Color))
        {
            return true;
        }
        if (Type.IsGenericType && Type.GetGenericTypeDefinition() == typeof(AssetRef<>))
        {
            return false;
        }
        var Fields = IsSettingsObject(Type) ? GetSettingFields(Type) : [];
        return Fields.Count != 0 && Fields.All(Field =>
            IsSettingsMapValueEditable(Field.Property.PropertyType));
    }

    private static void MoveSettingsMapEntry(
        List<string> Order,
        string Key,
        string Operation)
    {
        var Index = Order.IndexOf(Key);
        var Target = Index + (Operation == "view-up" ? -1 : 1);
        if (Index < 0 || Target < 0 || Target >= Order.Count)
        {
            throw new InvalidOperationException("MAP_VIEW_INDEX: entry no longer exists");
        }
        (Order[Index], Order[Target]) = (Order[Target], Order[Index]);
    }

    private void UpdateSettingsMapOrder(
        string ViewId,
        List<string> Order,
        JsonObject Map,
        string Key,
        string Operation,
        string Text,
        IReadOnlySet<string> PreviousKeys)
    {
        if (Operation == "remove")
        {
            Order.Remove(Key);
        }
        else if (Operation == "rename")
        {
            var Index = Order.IndexOf(Key);
            if (Index >= 0)
            {
                Order[Index] = Text;
            }
        }
        else if (Operation == "add")
        {
            var AddedKey = Map.Select(Property => Property.Key)
                .Except(PreviousKeys, StringComparer.Ordinal).SingleOrDefault();
            if (AddedKey is not null)
            {
                Order.Add(AddedKey);
            }
        }
        SettingsMapOrders[ViewId] = MapEditing.ReconcileOrder(Map, Order);
    }
}
