using System.Globalization;
using System.Text.Json.Nodes;
using SharpEngine.Assets;
using SharpEngine.Components;
using SharpEngine.UI;

namespace SharpEngine.Editor;

internal sealed partial class DataAssetEditorInstance
{
    private sealed class MountedStructCard
    {
        public MountedStructCard(
            string Id,
            PanelWidget Container,
            VerticalStackWidget Stack,
            ButtonWidget ToggleButton,
            VerticalStackWidget? Body,
            Type Type,
            string[] Path,
            float InnerLeftInset,
            bool ReadOnly)
        {
            this.Id = Id;
            this.Container = Container;
            this.Stack = Stack;
            this.ToggleButton = ToggleButton;
            this.Body = Body;
            this.Type = Type;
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

        public VerticalStackWidget? Body;

        public Type Type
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

    private readonly HashSet<string> CollapsedStructures = new(StringComparer.Ordinal);
    private readonly Dictionary<string, string> StructureFingerprints = new(StringComparer.Ordinal);
    private readonly Dictionary<string, MountedStructCard> MountedStructures = new(StringComparer.Ordinal);

    private static string StructureId(IEnumerable<string> Path)
    {
        return "dataAsset-struct-" + Uri.EscapeDataString(PathJson(Path).ToJsonString());
    }

    private bool TryBuildDataStructureWidget(
        string Label,
        Type Type,
        JsonNode? Value,
        string[] Path,
        JsonObject Root,
        float CumulativeLeftInset,
        out PanelWidget? Widget,
        bool ReadOnly = false)
    {
        Widget = null;
        var Members = DataAssetStructs.Members(Type);
        var Object = Value as JsonObject;
        if (Members.Count == 0 || Object is null)
        {
            return false;
        }

        var Id = StructureId(Path);
        var Expanded = !CollapsedStructures.Contains(Id);
        var FoldAction = "editor.data-asset-structure-fold:" + Uri.EscapeDataString(Id);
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
        var ToggleButton = CreateSectionToggleButton(Id + "-toggle", Label, Expanded, FoldAction, InnerLeftInset);
        Header.AddChild(ToggleButton);
        Stack.AddChild(Header);

        VerticalStackWidget? Body = null;
        if (Expanded)
        {
            Body = BuildDataStructureMembersStack(
                Type,
                Object,
                Path,
                Root,
                Id,
                InnerLeftInset + GroupChildrenIndent,
                ReadOnly);
            Stack.AddChild(Body);
        }

        Container.AddChild(Stack);
        MountedStructures[Id] = new MountedStructCard(
            Id,
            Container,
            Stack,
            ToggleButton,
            Body,
            Type,
            Path,
            InnerLeftInset,
            ReadOnly);
        Widget = Container;
        return true;
    }

    private VerticalStackWidget BuildDataStructureMembersStack(
        Type Type,
        JsonObject Object,
        string[] Path,
        JsonObject Root,
        string Id,
        float ChildLeftInset,
        bool ReadOnly)
    {
        var Members = DataAssetStructs.Members(Type);
        var MembersStack = new VerticalStackWidget
        {
            Gap = 5.0f,
            Padding = new UiThickness(GroupChildrenIndent, 2.0f, 0.0f, 0.0f),
            Slot = new UiLayoutSlot
            {
                Width = UiAxisSize.Fill(),
                Height = UiAxisSize.Auto,
            },
        };
        object? TypedValue = null;
        for (var Index = 0; Index < Members.Count; Index++)
        {
            var Member = Members[Index];
            var MemberPath = AppendPath(Path, Member.Name);
            var MemberId = Id + "-" + Uri.EscapeDataString(Member.Name);
            var MemberReadOnly = ReadOnly || IsReadOnly || Member.Set is null;
            var MemberValue = Object[Member.Name];
            if (Member.Set is null || !Object.ContainsKey(Member.Name))
            {
                TypedValue ??= DataAssetSerializer.DeserializeValue(Type, Object);
                MemberValue = DataAssetSerializer.SerializeValue(Member.PropertyType,
                    Member.Get!(TypedValue!));
            }
            MembersStack.AddChild(BuildDataStructureMemberWidget(
                DataAssetStructs.DisplayName(Member),
                Member.PropertyType,
                MemberValue,
                MemberPath,
                Root,
                MemberId,
                MemberReadOnly,
                DataAssetStructs.Constraints(Member),
                ChildLeftInset));
        }
        return MembersStack;
    }

    private bool TryToggleStructureInPlace(string Id)
    {
        if (!IsDetailsFresh() || CachedDetailsSnapshot is null ||
            CachedDetailsSnapshotRevision != Document.Revision)
        {
            return false;
        }
        var Found = MountedStructures.TryGetValue(Id, out var Card);
        if (!Found || Card is null || Card.Container.Host is null)
        {
            return false;
        }
        var Expanded = !CollapsedStructures.Contains(Id);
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
            var Object = AtPath(CachedDetailsSnapshot, Card.Path) as JsonObject;
            if (Object is null)
            {
                return false;
            }
            Card.Body = BuildDataStructureMembersStack(
                Card.Type,
                Object,
                Card.Path,
                CachedDetailsSnapshot,
                Card.Id,
                Card.InnerLeftInset + GroupChildrenIndent,
                Card.ReadOnly);
            Card.Stack.AddChild(Card.Body);
        }
        return true;
    }

    private UiWidget BuildDataStructureMemberWidget(
        string Label,
        Type Type,
        JsonNode? Value,
        string[] Path,
        JsonObject Root,
        string Id,
        bool ReadOnly,
        DataPropertyAttribute? Constraints,
        float CumulativeLeftInset)
    {
        var HasStructure = TryBuildDataStructureWidget(
            Label,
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
        if (CollectionEditing.ElementType(Type) is not null)
        {
            return BuildCollectionWidget(
                Label,
                Type,
                Value,
                Path,
                Root,
                CumulativeLeftInset,
                new[]
                {
                    Path[0],
                },
                ReadOnly);
        }
        if (MapEditing.ValueType(Type) is not null)
        {
            return BuildMapWidget(Label, Type, Value, Path, Root, CumulativeLeftInset, ReadOnly);
        }

        var Operation = Type == typeof(Color) ? "color" : "value";
        var Action = StructureBinding(Root, Path, Operation);
        return BuildValueEditorRow(
            Label,
            Id,
            Type,
            Value,
            ReadOnly,
            CumulativeLeftInset,
            Action,
            Axis => StructureBinding(Root, Path, "axis," + Axis.ToString(CultureInfo.InvariantCulture)),
            Action,
            Constraints);
    }

    private string StructureBinding(JsonObject Root, string[] Path, string Operation)
    {
        var Found = StructureFingerprints.TryGetValue(Path[0], out var Fingerprint);
        if (!Found || Fingerprint is null)
        {
            Fingerprint = MapEditing.Fingerprint(Root[Path[0]]);
            StructureFingerprints[Path[0]] = Fingerprint;
        }
        return "editor.data-asset-structure:" + Uri.EscapeDataString(new JsonObject
        {
            ["path"] = PathJson(Path),
            ["expected"] = Fingerprint,
            ["operation"] = Operation,
        }.ToJsonString()) + ":";
    }

    private bool TryHandleStructureAction(string Action)
    {
        const string FoldPrefix = "editor.data-asset-structure-fold:";
        if (Action.StartsWith(FoldPrefix, StringComparison.Ordinal))
        {
            var Id = Uri.UnescapeDataString(Action[FoldPrefix.Length..]);
            if (!CollapsedStructures.Add(Id))
            {
                CollapsedStructures.Remove(Id);
            }
            if (!TryToggleStructureInPlace(Id))
            {
                BumpViewRevision();
            }
            return true;
        }
        const string Prefix = "editor.data-asset-structure:";
        if (!Action.StartsWith(Prefix, StringComparison.Ordinal))
        {
            return false;
        }
        var Changed = Document.Edit("data-asset-structure", Root =>
        {
            var Parts = Action[Prefix.Length..].Split(':', 2);
            var Payload = JsonNode.Parse(Uri.UnescapeDataString(Parts[0]))!.AsObject();
            var Path = Payload["path"]!.AsArray().Select(Node => Node!.GetValue<string>()).ToArray();
            if (Path.Length == 0 || MapEditing.Fingerprint(Root[Path[0]]) !=
                Payload["expected"]!.GetValue<string>())
            {
                throw new InvalidDataException("REVISION_CONFLICT: structure changed while editing");
            }
            EnsureDataPathEditable(Path);
            var Type = Descriptor.Properties.Single(Property => Property.JsonName == Path[0]).PropertyType;
            MapEditing.SetValue(Root, Path, Payload["operation"]!.GetValue<string>(),
                Parts.Length > 1 ? Parts[1] : string.Empty, Type, GetDataPropertyType);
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

    private void EnsureDataPathEditable(string[] Path)
    {
        var Type = Descriptor.Properties.Single(Property => Property.JsonName == Path[0]).PropertyType;
        foreach (var Segment in Path.Skip(1))
        {
            var Members = DataAssetStructs.Members(Type);
            if (Members.Count != 0)
            {
                var Member = Members.SingleOrDefault(Member => Member.Name == Segment) ??
                    throw new InvalidDataException("STRUCT_PATH: unknown serialized member");
                if (Member.Set is null)
                {
                    throw new InvalidDataException("STRUCT_READ_ONLY: this member is read only");
                }
                Type = Member.PropertyType;
            }
            else
            {
                Type = GetDataPropertyType(Type, Segment);
            }
        }
    }
}
