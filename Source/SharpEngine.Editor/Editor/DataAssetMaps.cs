using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using SharpEngine.Assets;
using SharpEngine.Components;
using SharpEngine.UI;

namespace SharpEngine.Editor;

internal sealed partial class DataAssetEditorInstance
{
    private sealed class MountedMapCard
    {
        public MountedMapCard(
            string Id,
            PanelWidget Container,
            VerticalStackWidget Stack,
            ButtonWidget ToggleButton,
            UiWidget? Body,
            Type EntryType,
            string[] Path,
            float InnerLeftInset,
            bool ReadOnly)
        {
            this.Id = Id;
            this.Container = Container;
            this.Stack = Stack;
            this.ToggleButton = ToggleButton;
            this.Body = Body;
            this.EntryType = EntryType;
            this.Path = Path;
            this.InnerLeftInset = InnerLeftInset;
            this.ReadOnly = ReadOnly;
        }

        public string Id
        {
            get;
        }

        public PanelWidget Container
        {
            get;
        }

        public VerticalStackWidget Stack
        {
            get;
        }

        public ButtonWidget ToggleButton
        {
            get;
        }

        public UiWidget? Body;

        public Type EntryType
        {
            get;
        }

        public string[] Path
        {
            get;
        }

        public float InnerLeftInset
        {
            get;
        }

        public bool ReadOnly
        {
            get;
        }
    }

    private readonly Dictionary<string, MapEditing.ViewState> MapViews = new(StringComparer.Ordinal);
    private readonly Dictionary<string, MountedMapCard> MountedMaps = new(StringComparer.Ordinal);

    private string MapAction(MapEditing.ViewState View, string[] MapPath,
        string[] ValuePath, string Operation, string Key)
    {
        var Payload = new JsonObject
        {
            ["path"] = PathJson(MapPath),
            ["valuePath"] = PathJson(ValuePath),
            ["key"] = Key,
            ["operation"] = Operation,
            ["expected"] = View.Fingerprint,
            ["containerExpected"] = View.ContainerFingerprint,
        };
        return "editor.data-asset-map:" + Uri.EscapeDataString(Payload.ToJsonString()) + ":";
    }

    private bool TryHandleMapAction(string Action)
    {
        const string Prefix = "editor.data-asset-map:";
        if (!Action.StartsWith(Prefix, StringComparison.Ordinal))
        {
            return false;
        }
        try
        {
            var Parts = Action[Prefix.Length..].Split(':', 2);
            var Payload = JsonNode.Parse(Uri.UnescapeDataString(Parts[0]))!.AsObject();
            var Path = Payload["path"]!.AsArray()
                .Select(Node => Node!.GetValue<string>()).ToArray();
            var ValuePath = Payload["valuePath"]!.AsArray()
                .Select(Node => Node!.GetValue<string>()).ToArray();
            var Key = Payload["key"]!.GetValue<string>();
            var Operation = Payload["operation"]!.GetValue<string>();
            var Expected = Payload["expected"]!.GetValue<string>();
            var ViewKey = MapEditing.ViewKey(Asset.Id, Path);
            var HasView = MapViews.TryGetValue(ViewKey, out var View);
            if (!HasView || View is null)
            {
                throw new InvalidOperationException(
                    "MAP_VIEW_MISSING: reopen the editor to refresh Map order");
            }
            var Snapshot = CachedDetailsSnapshot is not null &&
                CachedDetailsSnapshotRevision == Document.Revision
                ? CachedDetailsSnapshot
                : Document.Snapshot;
            if (Path.Length == 0 || MapEditing.Fingerprint(Snapshot[Path[0]]) !=
                Payload["containerExpected"]!.GetValue<string>())
            {
                throw new InvalidDataException("REVISION_CONFLICT: Map container changed while editing");
            }
            var CurrentMapNode = MapAt(Snapshot, Path);
            if (CurrentMapNode is not null && CurrentMapNode is not JsonObject)
            {
                throw new InvalidDataException("MAP_TYPE: an object or null is required");
            }
            if (!string.Equals(MapEditing.Fingerprint(CurrentMapNode), Expected,
                    StringComparison.Ordinal))
            {
                throw new InvalidOperationException(
                    "REVISION_CONFLICT: Map data changed while editing");
            }

            if (Operation == "fold")
            {
                View.Order = MapEditing.ReconcileOrder(CurrentMapNode as JsonObject, View.Order);
                View.Expanded = !View.Expanded;
                if (!TryRefreshMapInPlace(ViewKey, View))
                {
                    BumpViewRevision();
                }
                return true;
            }
            if (Operation is "view-up" or "view-down")
            {
                MoveMapViewEntry(View, Key, Operation);
                if (!TryRefreshMapInPlace(ViewKey, View))
                {
                    BumpViewRevision();
                }
                return true;
            }

            var PreviousKeys = (CurrentMapNode as JsonObject)?.Select(Property => Property.Key)
                .ToHashSet(StringComparer.Ordinal) ?? new HashSet<string>(StringComparer.Ordinal);
            var Changed = Document.Edit("data-asset-map", Root =>
            {
                EnsureDataPathEditable(Path);
                var MapNode = MapAt(Root, Path);
                if (!string.Equals(MapEditing.Fingerprint(MapNode), Expected,
                        StringComparison.Ordinal))
                {
                    throw new InvalidDataException(
                        "REVISION_CONFLICT: Map data changed while editing");
                }
                var Map = MapNode as JsonObject;
                if (MapNode is not null && Map is null)
                {
                    throw new InvalidDataException("MAP_TYPE: an object or null is required");
                }
                if (Map is null)
                {
                    if (Operation != "add")
                    {
                        throw new InvalidDataException(
                            "MAP_TYPE: null Map can only be initialized by Add");
                    }
                    JsonNode? RootNode = Root;
                    MapEditing.SetAt(ref RootNode, Path, new JsonObject());
                    Map = MapAt(Root, Path)!.AsObject();
                }

                var MapType = MapContainerType(Path);
                var EntryType = MapEditing.ValueType(MapType) ??
                    throw new InvalidDataException("MAP_TYPE: unsupported map type");
                var Text = Parts.Length > 1 ? Parts[1] : string.Empty;
                if (Operation == "add")
                {
                    var NewKey = MapEditing.UniqueKey(Map, Key);
                    Map[NewKey] = DefaultMapValue(EntryType);
                    return;
                }
                if (Operation == "remove")
                {
                    if (!Map.Remove(Key))
                    {
                        throw new InvalidDataException("MAP_KEY: entry no longer exists");
                    }
                    return;
                }
                if (Operation == "rename")
                {
                    MapEditing.Rename(Map, Key, Text);
                    return;
                }
                if (Operation == "value" || Operation == "color" ||
                    Operation.StartsWith("axis,", StringComparison.Ordinal))
                {
                    EnsureDataPathEditable(Path.Append(Key).Concat(ValuePath).ToArray());
                    MapEditing.SetValue(Map, new[] { Key }.Concat(ValuePath).ToArray(),
                        Operation, Text, EntryType, GetDataPropertyType);
                    return;
                }
                throw new InvalidDataException("MAP_OPERATION: unsupported operation");
            }, out var Message);
            if (!Changed)
            {
                if (Message.Length != 0)
                {
                    Context.SetStatus(Message);
                }
                BumpViewRevision();
                return true;
            }

            var NewMap = MapAt(Document.Snapshot, Path) as JsonObject;
            if (NewMap is not null)
            {
                if (Operation == "remove")
                {
                    View.Order.Remove(Key);
                }
                else if (Operation == "rename" && Parts.Length > 1)
                {
                    var Index = View.Order.IndexOf(Key);
                    if (Index >= 0)
                    {
                        View.Order[Index] = Parts[1];
                    }
                }
                else if (Operation == "add")
                {
                    var AddedKey = NewMap.Select(Property => Property.Key)
                        .Except(PreviousKeys, StringComparer.Ordinal).SingleOrDefault();
                    if (AddedKey is not null)
                    {
                        View.Order.Add(AddedKey);
                    }
                }
                View.Order = MapEditing.ReconcileOrder(NewMap, View.Order);
                View.Fingerprint = MapEditing.Fingerprint(NewMap);
            }
            InvalidatePropertiesCache();
        }
        catch (Exception Error) when (Error is ArgumentException or InvalidOperationException or
            InvalidDataException or JsonException or FormatException or OverflowException)
        {
            Context.SetStatus(Error.Message);
            BumpViewRevision();
        }
        return true;
    }

    private static void MoveMapViewEntry(MapEditing.ViewState View, string Key,
        string Operation)
    {
        var Index = View.Order.IndexOf(Key);
        var Target = Index + (Operation == "view-up" ? -1 : 1);
        if (Index < 0 || Target < 0 || Target >= View.Order.Count)
        {
            throw new InvalidOperationException("MAP_VIEW_INDEX: entry no longer exists");
        }
        (View.Order[Index], View.Order[Target]) = (View.Order[Target], View.Order[Index]);
    }

    private JsonNode? MapAt(JsonObject Root, IEnumerable<string> Path)
    {
        return MapEditing.GetAt(Root, Path);
    }

    private Type MapContainerType(string[] Path)
    {
        if (Path.Length == 0)
        {
            throw new InvalidDataException("MAP_PATH: a map property path is required");
        }
        var Type = Descriptor.Properties.Single(Property => Property.JsonName == Path[0])
            .PropertyType;
        foreach (var Segment in Path.Skip(1))
        {
            var MapValueType = MapEditing.ValueType(Type);
            if (MapValueType is not null)
            {
                Type = MapValueType;
            }
            else
            {
                var ElementType = CollectionEditing.ElementType(Type);
                if (ElementType is not null)
                {
                    _ = int.Parse(Segment, CultureInfo.InvariantCulture);
                    Type = ElementType;
                }
                else
                {
                    Type = GetDataPropertyType(Type, Segment);
                }
            }
        }
        return Type;
    }

    private Type GetDataPropertyType(Type Type, string JsonName)
    {
        Type = Nullable.GetUnderlyingType(Type) ?? Type;
        var MapValueType = MapEditing.ValueType(Type);
        if (MapValueType is not null)
        {
            return MapValueType;
        }
        var ElementType = CollectionEditing.ElementType(Type);
        if (ElementType is not null)
        {
            _ = int.Parse(JsonName, CultureInfo.InvariantCulture);
            return ElementType;
        }
        var Members = DataAssetStructs.Members(Type);
        if (Members.Count != 0)
        {
            return Members.SingleOrDefault(Member => Member.Name == JsonName)?.PropertyType ??
                throw new InvalidDataException("STRUCT_PATH: member was not found: " + JsonName);
        }
        var Properties = Type.GetProperties(System.Reflection.BindingFlags.Instance |
            System.Reflection.BindingFlags.Public);
        var Property = Properties.FirstOrDefault(Property =>
                Property.GetCustomAttributes(typeof(System.Text.Json.Serialization.JsonPropertyNameAttribute), true)
                    .Cast<System.Text.Json.Serialization.JsonPropertyNameAttribute>()
                    .Any(Attribute => Attribute.Name == JsonName)) ??
            Properties.FirstOrDefault(Property => string.Equals(
                char.ToLowerInvariant(Property.Name[0]) + Property.Name[1..],
                JsonName, StringComparison.Ordinal));
        return Property?.PropertyType ??
            throw new InvalidDataException("MAP_PATH: field was not found: " + JsonName);
    }

    private static JsonNode? DefaultMapValue(Type Type)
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
        if (Type == typeof(bool))
        {
            return JsonValue.Create(false);
        }
        if (Type == typeof(Color))
        {
            return new JsonObject
            {
                ["r"] = 0,
                ["g"] = 0,
                ["b"] = 0,
                ["a"] = 1,
            };
        }
        if (Type == typeof(System.Numerics.Vector2))
        {
            return new JsonArray(0, 0);
        }
        if (Type == typeof(System.Numerics.Vector3))
        {
            return new JsonArray(0, 0, 0);
        }
        if (Type == typeof(System.Numerics.Vector4) || Type == typeof(System.Numerics.Quaternion))
        {
            return new JsonArray(0, 0, 0, 0);
        }
        if (Type.IsGenericType && Type.GetGenericTypeDefinition() == typeof(AssetRef<>))
        {
            return null;
        }
        if (CollectionEditing.ElementType(Type) is not null || MapEditing.ValueType(Type) is not null)
        {
            return null;
        }
        if (Type.IsValueType)
        {
            return DataAssetSerializer.SerializeValue(Type, Activator.CreateInstance(Type));
        }
        return null;
    }

    private PanelWidget BuildMapWidget(
        string Label,
        Type Type,
        JsonNode? Value,
        string[] Path,
        JsonObject Root,
        float CumulativeLeftInset,
        bool ReadOnly = false)
    {
        ReadOnly |= IsReadOnly;
        var Map = Value as JsonObject;
        var EntryType = MapEditing.ValueType(Type) ??
            throw new InvalidDataException("MAP_TYPE: unsupported map type");
        var ViewKey = MapEditing.ViewKey(Asset.Id, Path);
        var HasView = MapViews.TryGetValue(ViewKey, out var View);
        if (!HasView || View is null)
        {
            View = new MapEditing.ViewState();
            MapViews.Add(ViewKey, View);
        }
        var Fingerprint = MapEditing.Fingerprint(Value);
        View.ContainerFingerprint = MapEditing.Fingerprint(Root[Path[0]]);
        if (View.Fingerprint != Fingerprint)
        {
            View.Order = MapEditing.ReconcileOrder(Map, View.Order);
            View.Fingerprint = Fingerprint;
        }

        var Id = "dataAsset-map-" + Uri.EscapeDataString(ViewKey);
        var InnerLeftInset = CumulativeLeftInset + GroupCardPaddingLeft;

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
                BackgroundColor = GroupBackgroundColor,
                BorderColor = GroupBorderColor,
                BorderThickness = 1.0f,
                CornerRadius = 4.0f,
                Padding = new UiThickness(GroupCardPaddingLeft, 6.0f, 8.0f, 6.0f),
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
        var FoldAction = MapAction(View, Path, Array.Empty<string>(), "fold", string.Empty);
        var ToggleButton = CreateSectionToggleButton(Id + "-toggle", Label, View.Expanded, FoldAction, InnerLeftInset);
        Header.AddChild(ToggleButton);
        Header.AddChild(CreateBadgeText(Value is null ? "null" : View.Order.Count.ToString(CultureInfo.InvariantCulture)));
        Header.AddChild(new HorizontalStackWidget
        {
            HitTestVisible = false,
            Slot = new UiLayoutSlot
            {
                Width = UiAxisSize.Fill(),
                Height = UiAxisSize.Fixed(1.0f),
            },
        });
        var AddAction = ReadOnly
            ? string.Empty
            : MapAction(View, Path, Array.Empty<string>(), "add", MapEditing.UniqueKey(Map ?? new JsonObject()));
        Header.AddChild(CreateCompactButton(
            Id + "-add",
            "Add",
            () => TryHandleAction(AddAction),
            !ReadOnly,
            AddAction,
            SmallAccentButtonStyle));
        Stack.AddChild(Header);

        UiWidget? Body = null;
        if (View.Expanded)
        {
            Body = BuildMapBodyWidget(View, EntryType, Value, Path, Root, Id, InnerLeftInset, ReadOnly);
            Stack.AddChild(Body);
        }

        Container.AddChild(Stack);
        MountedMaps[ViewKey] = new MountedMapCard(
            Id,
            Container,
            Stack,
            ToggleButton,
            Body,
            EntryType,
            Path,
            InnerLeftInset,
            ReadOnly);
        return Container;
    }

    private UiWidget BuildMapBodyWidget(
        MapEditing.ViewState View,
        Type EntryType,
        JsonNode? Value,
        string[] Path,
        JsonObject Root,
        string Id,
        float InnerLeftInset,
        bool ReadOnly)
    {
        if (Value is null)
        {
            return CreateMutedNoteText("Null map");
        }
        var Map = Value as JsonObject;
        if (View.Order.Count == 0 || Map is null)
        {
            return CreateMutedNoteText("Empty map");
        }

        var EntriesStack = new VerticalStackWidget
        {
            Id = Id + "-entries",
            Gap = 4.0f,
            Padding = new UiThickness(GroupChildrenIndent, 2.0f, 0.0f, 0.0f),
            Slot = new UiLayoutSlot
            {
                Width = UiAxisSize.Fill(),
                Height = UiAxisSize.Auto,
            },
        };
        var EntriesLeftInset = InnerLeftInset + GroupChildrenIndent;
        for (var Index = 0; Index < View.Order.Count; Index++)
        {
            var Key = View.Order[Index];
            var EntryId = Id + "-entry-" + Convert.ToHexString(
                SHA256.HashData(Encoding.UTF8.GetBytes(Key)))[..10];
            var RenameAction = ReadOnly
                ? string.Empty
                : MapAction(View, Path, Array.Empty<string>(), "rename", Key);
            var UpEnabled = Index > 0;
            var DownEnabled = Index + 1 < View.Order.Count;
            var UpAction = UpEnabled
                ? MapAction(View, Path, Array.Empty<string>(), "view-up", Key)
                : string.Empty;
            var DownAction = DownEnabled
                ? MapAction(View, Path, Array.Empty<string>(), "view-down", Key)
                : string.Empty;
            var RemoveAction = ReadOnly
                ? string.Empty
                : MapAction(View, Path, Array.Empty<string>(), "remove", Key);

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
                    BackgroundColor = ItemBackgroundColor,
                    BorderColor = ItemBorderColor,
                    BorderThickness = 1.0f,
                    CornerRadius = 3.0f,
                    Padding = new UiThickness(ItemCardPaddingLeft, 5.0f, 6.0f, 5.0f),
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
                ReadOnly = ReadOnly,
                Enabled = !ReadOnly,
                Focusable = !ReadOnly,
                KeepFocusOnSubmit = true,
                ActionName = RenameAction,
                Style = FieldInputStyle,
                Slot = new UiLayoutSlot
                {
                    Width = UiAxisSize.Fill(),
                    Height = UiAxisSize.Fixed(RowHeight),
                },
            };
            if (!ReadOnly && RenameAction.Length != 0)
            {
                var BoundRenameAction = RenameAction;
                KeyInput.TextCommitted += NextKey =>
                {
                    TryHandleAction(BoundRenameAction + NextKey);
                };
            }
            KeyToolbar.AddChild(KeyInput);
            KeyToolbar.AddChild(CreateCompactButton(
                EntryId + "-up",
                "Up",
                () => TryHandleAction(UpAction),
                UpEnabled,
                UpAction,
                SmallNeutralButtonStyle));
            KeyToolbar.AddChild(CreateCompactButton(
                EntryId + "-down",
                "Down",
                () => TryHandleAction(DownAction),
                DownEnabled,
                DownAction,
                SmallNeutralButtonStyle));
            KeyToolbar.AddChild(CreateCompactButton(
                EntryId + "-remove",
                "Remove",
                () => TryHandleAction(RemoveAction),
                !ReadOnly,
                RemoveAction,
                SmallDangerButtonStyle));
            EntryStack.AddChild(KeyToolbar);

            var EntryInnerLeftInset = EntriesLeftInset + ItemCardPaddingLeft;
            var EntryPath = AppendPath(Path, Key);
            var EntryValue = Map[Key];
            var HasStructure = TryBuildDataStructureWidget(
                "Value",
                EntryType,
                EntryValue,
                EntryPath,
                Root,
                EntryInnerLeftInset,
                out var StructureWidget,
                ReadOnly);
            if (HasStructure && StructureWidget is not null)
            {
                EntryStack.AddChild(StructureWidget);
            }
            else if (MapEditing.ValueType(EntryType) is not null)
            {
                EntryStack.AddChild(BuildMapWidget(
                    "Value",
                    EntryType,
                    EntryValue,
                    EntryPath,
                    Root,
                    EntryInnerLeftInset,
                    ReadOnly));
            }
            else if (CollectionEditing.ElementType(EntryType) is not null)
            {
                EntryStack.AddChild(BuildValueEditorRow(
                    "Value",
                    EntryId + "-value",
                    EntryType,
                    EntryValue,
                    true,
                    EntryInnerLeftInset,
                    string.Empty,
                    _ => string.Empty,
                    string.Empty,
                    Hint: "Nested collection Map values are read-only"));
            }
            else
            {
                var Operation = EntryType == typeof(Color) ? "color" : "value";
                var ValueAction = MapAction(View, Path, Array.Empty<string>(), Operation, Key);
                var BoundKey = Key;
                var BoundView = View;
                EntryStack.AddChild(BuildValueEditorRow(
                    "Value",
                    EntryId + "-value",
                    EntryType,
                    EntryValue,
                    ReadOnly,
                    EntryInnerLeftInset,
                    ValueAction,
                    Axis => MapAction(BoundView, Path, Array.Empty<string>(),
                        "axis," + Axis.ToString(CultureInfo.InvariantCulture), BoundKey),
                    ValueAction));
            }

            EntryPanel.AddChild(EntryStack);
            EntriesStack.AddChild(EntryPanel);
        }
        return EntriesStack;
    }

    private bool TryRefreshMapInPlace(string ViewKey, MapEditing.ViewState View)
    {
        if (!IsDetailsFresh() || CachedDetailsSnapshot is null ||
            CachedDetailsSnapshotRevision != Document.Revision)
        {
            return false;
        }
        var Found = MountedMaps.TryGetValue(ViewKey, out var Card);
        if (!Found || Card is null || Card.Container.Host is null)
        {
            return false;
        }
        Card.ToggleButton.IsExpanded = View.Expanded;
        Card.ToggleButton.ImageAsset = EditorResourceUris.IconSource(View.Expanded ? "chevron-down" : "chevron-right");
        if (Card.Body is not null)
        {
            DetachBodySafely(Card.Stack, Card.Body, Card.ToggleButton);
            Card.Body = null;
        }
        if (View.Expanded)
        {
            var Value = MapAt(CachedDetailsSnapshot, Card.Path);
            Card.Body = BuildMapBodyWidget(
                View,
                Card.EntryType,
                Value,
                Card.Path,
                CachedDetailsSnapshot,
                Card.Id,
                Card.InnerLeftInset,
                Card.ReadOnly);
            Card.Stack.AddChild(Card.Body);
        }
        return true;
    }
}
