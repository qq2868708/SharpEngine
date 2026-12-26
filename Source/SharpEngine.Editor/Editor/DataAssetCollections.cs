using System.Globalization;
using System.Text.Json.Nodes;
using SharpEngine.Components;
using SharpEngine.UI;

namespace SharpEngine.Editor;

internal sealed partial class DataAssetEditorInstance
{
    private sealed class MountedCollectionCard
    {
        public MountedCollectionCard(
            string Id,
            PanelWidget Container,
            VerticalStackWidget Stack,
            ButtonWidget ToggleButton,
            UiWidget? Body,
            Type ElementType,
            string[] Path,
            string[] GuardPath,
            float InnerLeftInset,
            bool ReadOnly)
        {
            this.Id = Id;
            this.Container = Container;
            this.Stack = Stack;
            this.ToggleButton = ToggleButton;
            this.Body = Body;
            this.ElementType = ElementType;
            this.Path = Path;
            this.GuardPath = GuardPath;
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

        public Type ElementType
        {
            get;
        }

        public string[] Path
        {
            get;
        }

        public string[] GuardPath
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

    private readonly HashSet<string> CollapsedCollections = new(StringComparer.Ordinal);
    private readonly Dictionary<string, string> CollectionFingerprints = new(StringComparer.Ordinal);
    private readonly Dictionary<string, MountedCollectionCard> MountedCollections = new(StringComparer.Ordinal);

    private static JsonArray PathJson(IEnumerable<string> Path)
    {
        var Result = new JsonArray();
        foreach (var Segment in Path)
        {
            Result.Add(JsonValue.Create(Segment));
        }
        return Result;
    }

    private static JsonNode? AtPath(JsonNode Root, IEnumerable<string> Path)
    {
        JsonNode? Current = Root;
        foreach (var Segment in Path)
        {
            var ArrayValue = Current as JsonArray;
            if (ArrayValue is not null)
            {
                Current = ArrayValue[int.Parse(Segment, CultureInfo.InvariantCulture)];
            }
            else
            {
                Current = Current?[Segment];
            }
        }
        return Current;
    }

    private static void SetPath(JsonObject Root, string[] Path, JsonNode? Value)
    {
        var Parent = AtPath(Root, Path.SkipLast(1));
        var ArrayValue = Parent as JsonArray;
        if (ArrayValue is not null)
        {
            ArrayValue[int.Parse(Path[^1], CultureInfo.InvariantCulture)] = Value;
        }
        else
        {
            Parent!.AsObject()[Path[^1]] = Value;
        }
    }

    private string CollectionBinding(JsonObject Root, string[] CollectionPath, string[] Path,
        string Operation, string Kind = "json")
    {
        var Key = PathJson(CollectionPath).ToJsonString();
        var Found = CollectionFingerprints.TryGetValue(Key, out var Expected);
        if (!Found || Expected is null)
        {
            Expected = CollectionEditing.Fingerprint(AtPath(Root, CollectionPath));
            CollectionFingerprints[Key] = Expected;
        }
        var Payload = new JsonObject
        {
            ["collection"] = PathJson(CollectionPath),
            ["path"] = PathJson(Path),
            ["expected"] = Expected,
            ["operation"] = Operation,
            ["kind"] = Kind,
        };
        return "editor.data-asset-collection:" + Uri.EscapeDataString(Payload.ToJsonString()) + ":";
    }

    private bool TryHandleCollectionAction(string Action)
    {
        const string FoldPrefix = "editor.data-asset-collection-fold:";
        if (Action.StartsWith(FoldPrefix, StringComparison.Ordinal))
        {
            var Key = Action[FoldPrefix.Length..];
            if (!CollapsedCollections.Add(Key))
            {
                CollapsedCollections.Remove(Key);
            }
            if (!TryToggleCollectionInPlace(Key))
            {
                BumpViewRevision();
            }
            return true;
        }
        const string Prefix = "editor.data-asset-collection:";
        if (!Action.StartsWith(Prefix, StringComparison.Ordinal))
        {
            return false;
        }
        var Changed = Document.Edit("data-asset-collection", Root =>
        {
            var Parts = Action[Prefix.Length..].Split(':', 2);
            var Payload = JsonNode.Parse(Uri.UnescapeDataString(Parts[0]))!.AsObject();
            var CollectionPath = Payload["collection"]!.AsArray().Select(Node => Node!.GetValue<string>()).ToArray();
            var Path = Payload["path"]!.AsArray().Select(Node => Node!.GetValue<string>()).ToArray();
            EnsureDataPathEditable(Path);
            var Current = AtPath(Root, CollectionPath);
            if (CollectionEditing.Fingerprint(Current) != Payload["expected"]!.GetValue<string>())
            {
                throw new InvalidDataException("REVISION_CONFLICT: collection changed while editing");
            }
            if (!Path.Take(CollectionPath.Length).SequenceEqual(CollectionPath))
            {
                throw new InvalidDataException("COLLECTION_PATH: target must belong to the collection");
            }
            var Operation = Payload["operation"]!.GetValue<string>();
            if (Operation is "value" or "color")
            {
                var Text = Parts.Length > 1 ? Parts[1] : string.Empty;
                var Kind = Payload["kind"]!.GetValue<string>();
                JsonNode? Value = Kind is "text" or "reference" ?
                    Kind == "reference" && Text.Length == 0 ? null : JsonValue.Create(Text) : JsonNode.Parse(Text);
                var TargetObject = Operation == "color" ? AtPath(Root, Path) as JsonObject : null;
                if (TargetObject is not null)
                {
                    var Channels = Value as JsonArray;
                    if (Channels is null || Channels.Count != 4 ||
                        Channels.Any(Channel => Channel is null || !float.IsFinite(Channel.GetValue<float>())))
                    {
                        throw new InvalidDataException("Color requires four finite RGBA components");
                    }
                    for (var Index = 0; Index < 4; Index++)
                    {
                        TargetObject["rgba"[Index].ToString()] = Channels[Index]!.DeepClone();
                    }
                    return;
                }
                SetPath(Root, Path, Value);
            }
            else
            {
                var Type = MapContainerType(Path);
                var ElementType = CollectionEditing.ElementType(Type) ?? throw new InvalidDataException("COLLECTION_TYPE: unsupported type");
                var Value = AtPath(Root, Path);
                var Items = CollectionEditing.Apply(Value, Operation, () => DefaultCollectionElement(ElementType));
                if (Value is null)
                {
                    SetPath(Root, Path, Items);
                }
            }
        }, out var Message);
        if (!Changed)
        {
            if (Message.Length != 0)
            {
                Context.SetStatus(Message);
            }
            BumpViewRevision();
        }
        return true;
    }

    private static JsonNode? DefaultCollectionElement(Type Type)
    {
        if (Type == typeof(string))
        {
            return JsonValue.Create(string.Empty);
        }
        if (Type.IsEnum)
        {
            return JsonValue.Create(Enum.GetNames(Type)[0]);
        }
        if (IsAssetReference(Type) || !Type.IsValueType)
        {
            return null;
        }
        return SharpEngine.Assets.DataAssetSerializer.SerializeValue(Type, Activator.CreateInstance(Type));
    }

    private PanelWidget BuildCollectionWidget(
        string Label,
        Type Type,
        JsonNode? Value,
        string[] Path,
        JsonObject Root,
        float CumulativeLeftInset,
        string[]? GuardPath = null,
        bool ReadOnly = false)
    {
        ReadOnly |= IsReadOnly;
        GuardPath ??= Path;
        var ElementType = CollectionEditing.ElementType(Type)!;
        var Items = Value as JsonArray ?? new JsonArray();
        var Key = Uri.EscapeDataString(PathJson(Path).ToJsonString());
        var Id = "dataAsset-collection-" + Key;
        var Expanded = !CollapsedCollections.Contains(Key);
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
        var FoldAction = "editor.data-asset-collection-fold:" + Key;
        var ToggleButton = CreateSectionToggleButton(Id + "-toggle", Label, Expanded, FoldAction, InnerLeftInset);
        Header.AddChild(ToggleButton);
        Header.AddChild(CreateBadgeText(Value is null ? "null" : Items.Count.ToString(CultureInfo.InvariantCulture)));
        Header.AddChild(new HorizontalStackWidget
        {
            HitTestVisible = false,
            Slot = new UiLayoutSlot
            {
                Width = UiAxisSize.Fill(),
                Height = UiAxisSize.Fixed(1.0f),
            },
        });
        var AddAction = ReadOnly ? string.Empty : CollectionBinding(Root, GuardPath, Path, "add");
        Header.AddChild(CreateCompactButton(
            Id + "-add",
            "Add",
            () => TryHandleAction(AddAction),
            !ReadOnly,
            AddAction,
            SmallAccentButtonStyle));
        Stack.AddChild(Header);

        UiWidget? Body = null;
        if (Expanded)
        {
            Body = BuildCollectionBodyWidget(ElementType, Value, Path, Root, GuardPath, Id, InnerLeftInset, ReadOnly);
            Stack.AddChild(Body);
        }

        Container.AddChild(Stack);
        MountedCollections[Key] = new MountedCollectionCard(
            Id,
            Container,
            Stack,
            ToggleButton,
            Body,
            ElementType,
            Path,
            GuardPath,
            InnerLeftInset,
            ReadOnly);
        return Container;
    }

    private UiWidget BuildCollectionBodyWidget(
        Type ElementType,
        JsonNode? Value,
        string[] Path,
        JsonObject Root,
        string[] GuardPath,
        string Id,
        float InnerLeftInset,
        bool ReadOnly)
    {
        if (Value is null)
        {
            return CreateMutedNoteText("Null collection");
        }
        var Items = Value as JsonArray ?? new JsonArray();
        if (Items.Count == 0)
        {
            return CreateMutedNoteText("Empty collection");
        }

        var ItemsStack = new VerticalStackWidget
        {
            Id = Id + "-items",
            Gap = 4.0f,
            Padding = new UiThickness(GroupChildrenIndent, 2.0f, 0.0f, 0.0f),
            Slot = new UiLayoutSlot
            {
                Width = UiAxisSize.Fill(),
                Height = UiAxisSize.Auto,
            },
        };
        var ItemsLeftInset = InnerLeftInset + GroupChildrenIndent;
        for (var Index = 0; Index < Items.Count; Index++)
        {
            var IndexText = Index.ToString(CultureInfo.InvariantCulture);
            var ItemPath = AppendPath(Path, IndexText);
            var ItemId = Id + "-item-" + IndexText;
            var UpEnabled = !ReadOnly && Index > 0;
            var DownEnabled = !ReadOnly && Index + 1 < Items.Count;
            var UpAction = UpEnabled ? CollectionBinding(Root, GuardPath, Path, "up," + IndexText) : string.Empty;
            var DownAction = DownEnabled ? CollectionBinding(Root, GuardPath, Path, "down," + IndexText) : string.Empty;
            var RemoveAction = ReadOnly ? string.Empty : CollectionBinding(Root, GuardPath, Path, "remove," + IndexText);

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
                    BackgroundColor = ItemBackgroundColor,
                    BorderColor = ItemBorderColor,
                    BorderThickness = 1.0f,
                    CornerRadius = 3.0f,
                    Padding = new UiThickness(ItemCardPaddingLeft, 5.0f, 6.0f, 5.0f),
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
            ItemToolbar.AddChild(CreateCompactButton(
                ItemId + "-up",
                "Up",
                () => TryHandleAction(UpAction),
                UpEnabled,
                UpAction,
                SmallNeutralButtonStyle));
            ItemToolbar.AddChild(CreateCompactButton(
                ItemId + "-down",
                "Down",
                () => TryHandleAction(DownAction),
                DownEnabled,
                DownAction,
                SmallNeutralButtonStyle));
            ItemToolbar.AddChild(CreateCompactButton(
                ItemId + "-remove",
                "Remove",
                () => TryHandleAction(RemoveAction),
                !ReadOnly,
                RemoveAction,
                SmallDangerButtonStyle));
            ItemStack.AddChild(ItemToolbar);

            var ItemInnerLeftInset = ItemsLeftInset + ItemCardPaddingLeft;
            ItemStack.AddChild(BuildCollectionValueWidget(
                ElementType,
                Items[Index],
                ItemPath,
                Root,
                GuardPath,
                ItemId + "-value",
                ItemInnerLeftInset,
                ReadOnly));
            ItemPanel.AddChild(ItemStack);
            ItemsStack.AddChild(ItemPanel);
        }
        return ItemsStack;
    }

    private bool TryToggleCollectionInPlace(string Key)
    {
        if (!IsDetailsFresh() || CachedDetailsSnapshot is null ||
            CachedDetailsSnapshotRevision != Document.Revision)
        {
            return false;
        }
        var Found = MountedCollections.TryGetValue(Key, out var Card);
        if (!Found || Card is null || Card.Container.Host is null)
        {
            return false;
        }
        var Expanded = !CollapsedCollections.Contains(Key);
        Card.ToggleButton.IsExpanded = Expanded;
        Card.ToggleButton.ImageAsset = EditorResourceUris.IconSource(Expanded ? "chevron-down" : "chevron-right");
        if (!Expanded)
        {
            if (Card.Body is not null)
            {
                DetachBodySafely(Card.Stack, Card.Body, Card.ToggleButton);
                Card.Body = null;
            }
            return true;
        }
        if (Card.Body is null)
        {
            var Value = AtPath(CachedDetailsSnapshot, Card.Path);
            Card.Body = BuildCollectionBodyWidget(
                Card.ElementType,
                Value,
                Card.Path,
                CachedDetailsSnapshot,
                Card.GuardPath,
                Card.Id,
                Card.InnerLeftInset,
                Card.ReadOnly);
            Card.Stack.AddChild(Card.Body);
        }
        return true;
    }

    private UiWidget BuildCollectionValueWidget(
        Type Type,
        JsonNode? Value,
        string[] Path,
        JsonObject Root,
        string[] GuardPath,
        string Id,
        float CumulativeLeftInset,
        bool ReadOnly = false)
    {
        ReadOnly |= IsReadOnly;
        var HasStructure = TryBuildDataStructureWidget(
            "Value",
            Type,
            Value,
            Path,
            Root,
            CumulativeLeftInset,
            out var StructureWidget,
            ReadOnly);
        if (HasStructure && StructureWidget is not null)
        {
            return StructureWidget;
        }
        if (MapEditing.ValueType(Type) is not null)
        {
            return BuildMapWidget("Value", Type, Value, Path, Root, CumulativeLeftInset, ReadOnly);
        }
        if (CollectionEditing.ElementType(Type) is not null)
        {
            return BuildCollectionWidget("Items", Type, Value, Path, Root, CumulativeLeftInset, GuardPath, ReadOnly);
        }

        var Kind = IsAssetReference(Type)
            ? "reference"
            : Type == typeof(string) || Type.IsEnum
                ? "text"
                : "json";
        var Operation = Type == typeof(Color) ? "color" : "value";
        var Binding = CollectionBinding(Root, GuardPath, Path, Operation, Kind);
        return BuildValueEditorRow(
            "Value",
            Id,
            Type,
            Value,
            ReadOnly,
            CumulativeLeftInset,
            Binding,
            Axis =>
            {
                var AxisSegment = Value is JsonArray
                    ? Axis.ToString(CultureInfo.InvariantCulture)
                    : (Type == typeof(Color) ? "rgba" : "xyzw")[Axis].ToString();
                return CollectionBinding(Root, GuardPath, AppendPath(Path, AxisSegment), "value");
            },
            Binding);
    }
}
