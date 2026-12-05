using System.Globalization;
using System.Net;
using System.Numerics;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using SharpEngine.Assets;
using SharpEngine.Components;
using SharpEngine.Editor.Layout;

namespace SharpEngine.Editor;

internal sealed partial class DataAssetEditorInstance : IAssetEditorInstance
{
    private static long NextInstanceId;
    private readonly EditorAssetOpenContext Context;
    private readonly JsonAssetAuthoringDocument Document;
    private readonly DataAssetPropertyTreeSource PropertySource;

    public DataAssetEditorInstance(EditorAssetOpenContext Context)
    {
        this.Context = Context;
        if (!Context.Runtime.RegisteredDataAssetTypes.TryGet(Context.Asset.Type,
                out var DescriptorValue) || DescriptorValue is null)
        {
            throw new InvalidOperationException(
                $"Data asset type is not registered: {Context.Asset.Type}");
        }
        Document = new JsonAssetAuthoringDocument(Context.Asset, Context.Path,
            Validate, Root => MapEditing.CanonicalizeDataAssetMaps(Root, Descriptor.Properties));
        var InstanceId = Interlocked.Increment(ref NextInstanceId);
        PropertySource = new DataAssetPropertyTreeSource(this, Context.Asset.Id, InstanceId);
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
            return "data-asset-editor";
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
            return "details";
        }
    }
    public bool IsDirty
    {
        get
        {
            return Document.IsDirty;
        }
    }
    public bool IsReadOnly
    {
        get
        {
            return Document.IsReadOnly;
        }
    }
    public IReadOnlyList<AssetEditorPaneDefinition> Panes
    {
        get;
    } =
    [
        new("details", "Properties", false),
        new("summary", "Details"),
        new("source", "Source"),
        new("schema", "Schema"),
        new("diagnostics", "Diagnostics"),
    ];
    public IReadOnlyList<AssetEditorCommandDefinition> Commands
    {
        get;
    } =
    [
        new("undo", "Undo", "Edit", 100, "reset", true),
        new("redo", "Redo", "Edit", 110, "reset", true),
    ];
    private DataAssetTypeDescriptor Descriptor
    {
        get
        {
            if (!Context.Runtime.RegisteredDataAssetTypes.TryGet(Asset.Type,
                    out var Value) || Value is null)
            {
                throw new InvalidOperationException(
                    $"Data asset type is no longer registered: {Asset.Type}");
            }
            return Value;
        }
    }

    public EditorLayoutDocument CreateDefaultLayout()
    {
        return AssetEditorInstanceUtilities.CreateDocumentLayout("details", "summary",
            "source", "schema", "diagnostics");
    }

    public bool CanExecuteCommand(string CommandId)
    {
        return CommandId switch
        {
            "undo" => !IsReadOnly && Document.CanUndo,
            "redo" => !IsReadOnly && Document.CanRedo,
            _ => false,
        };
    }

    public void ExecuteCommand(string CommandId)
    {
        if (CommandId == "undo")
        {
            Document.Undo();
        }
        else if (CommandId == "redo")
        {
            Document.Redo();
        }
    }

    public bool TryHandleAction(string Action)
    {
        return Context.Runtime.PropertyInspector.TryHandleAction(PropertySource, Action);
    }

    private bool TryHandleBuiltInAction(string Action)
    {
        if (TryHandleStructureAction(Action))
        {
            return true;
        }
        if (TryHandleMapAction(Action))
        {
            return true;
        }
        if (TryHandleCollectionAction(Action))
        {
            return true;
        }
        const string ColorPrefix = "editor.data-asset-color:";
        if (Action.StartsWith(ColorPrefix, StringComparison.Ordinal))
        {
            var Payload = Action[ColorPrefix.Length..];
            var Separator = Payload.IndexOf(':');
            if (Separator > 0)
            {
                var Name = Payload[..Separator];
                var Changed = Document.Edit("data-asset-color", Root =>
                {
                    var Values = JsonNode.Parse(Payload[(Separator + 1)..]) as JsonArray;
                    if (Values is null || Values.Count != 4 ||
                        Values.Any(Value => Value is null || !float.IsFinite(Value.GetValue<float>())))
                    {
                        throw new InvalidDataException("Color requires four finite RGBA components");
                    }
                    var Type = Descriptor.Properties.Single(Property => Property.JsonName == Name).PropertyType;
                    if (Type != typeof(Color))
                    {
                        throw new InvalidDataException("The selected property is not a Color");
                    }
                    if (Root[Name] is JsonObject Object)
                    {
                        for (var Index = 0; Index < 4; Index++)
                        {
                            Object["rgba"[Index].ToString()] = Values[Index]!.DeepClone();
                        }
                    }
                    else
                    {
                        Root[Name] = Values.DeepClone();
                    }
                }, out var Message);
                if (!Changed && Message.Length != 0)
                {
                    Context.SetStatus(Message);
                }
            }
            return true;
        }
        const string FieldPrefix = "editor.data-asset-field:";
        if (Action.StartsWith(FieldPrefix, StringComparison.Ordinal))
        {
            var Payload = Action[FieldPrefix.Length..];
            var Separator = Payload.IndexOf(':');
            if (Separator > 0)
            {
                SetField(Payload[..Separator], Payload[(Separator + 1)..]);
            }
            return true;
        }

        const string AxisPrefix = "editor.data-asset-axis:";
        if (Action.StartsWith(AxisPrefix, StringComparison.Ordinal))
        {
            var Payload = Action[AxisPrefix.Length..];
            var NameSeparator = Payload.IndexOf(':');
            var AxisSeparator = NameSeparator < 0 ? -1 : Payload.IndexOf(':', NameSeparator + 1);
            if (NameSeparator > 0 && AxisSeparator > NameSeparator)
            {
                SetAxis(Payload[..NameSeparator],
                    int.Parse(Payload[(NameSeparator + 1)..AxisSeparator], CultureInfo.InvariantCulture),
                    Payload[(AxisSeparator + 1)..]);
            }
            return true;
        }

        const string TogglePrefix = "editor.data-asset-toggle:";
        if (Action.StartsWith(TogglePrefix, StringComparison.Ordinal))
        {
            Toggle(Action[TogglePrefix.Length..]);
            return true;
        }
        return false;
    }

    public string BuildPaneMarkup(string PaneId)
    {
        return PaneId switch
        {
            "details" => BuildPropertiesMarkup(),
            "summary" => BuildSummaryMarkup(),
            "source" => AssetEditorInstanceUtilities.Source(Document.Source),
            "schema" => AssetEditorInstanceUtilities.Source(
                Descriptor.Schema().ToJsonString(new JsonSerializerOptions
                    (JsonSerializerOptions.Default)
                {
                    WriteIndented = true,
                })),
            "diagnostics" => AssetEditorInstanceUtilities.Diagnostics([]),
            _ => string.Empty,
        };
    }

    public void Save()
    {
        Document.Save();
    }

    public void Update(float DeltaSeconds)
    {
    }

    public JsonObject Describe()
    {
        return new JsonObject
        {
            ["schemaVersion"] = 1,
            ["assetId"] = Asset.Id,
            ["editorRootId"] = Context.EditorRootId,
            ["typeId"] = Descriptor.TypeId,
            ["assetSchemaVersion"] = Descriptor.SchemaVersion,
            ["runtimeType"] = Descriptor.RuntimeType.FullName,
            ["dirty"] = IsDirty,
            ["readOnly"] = IsReadOnly,
            ["documentRevision"] = Document.Revision,
            ["savepointRevision"] = Document.SavepointRevision,
            ["propertyCount"] = Descriptor.Properties.Count,
            ["document"] = Document.Snapshot,
        };
    }

    public void Dispose()
    {
        InvalidatePropertiesCache();
    }

    private void Validate(JsonObject Root)
    {
        var Registry = Context.Runtime.Assets ?? throw new InvalidOperationException(
            "Asset registry is unavailable");
        _ = DataAssetSerializer.Parse(Root.ToJsonString(), Asset.Id, Descriptor, Registry);
    }

    private void SetField(string JsonName, string Value)
    {
        var Property = Descriptor.Properties.FirstOrDefault(Property =>
            Property.JsonName == JsonName);
        if (Property is null)
        {
            Context.SetStatus($"Unknown data asset property: {JsonName}");
            return;
        }

        var Changed = Document.Edit("data-asset-field", Root =>
        {
            Root[JsonName] = ParseValue(Property.PropertyType, Value);
        }, out var Message);
        if (!Changed && Message.Length != 0)
        {
            Context.SetStatus(Message);
        }
    }

    private void SetAxis(string JsonName, int Axis, string Value)
    {
        var Property = Descriptor.Properties.FirstOrDefault(Property =>
            Property.JsonName == JsonName && VectorSize(Property.PropertyType) > 0);
        if (Property is null)
        {
            Context.SetStatus($"Data asset property is not a vector: {JsonName}");
            return;
        }

        var Changed = Document.Edit("data-asset-axis", Root =>
        {
            var Current = Root[JsonName];
            var Count = VectorSize(Property.PropertyType);
            var Values = ReadAxes(Property.PropertyType, Current);
            if (Axis < 0 || Axis >= Count || Values is null)
            {
                throw new InvalidDataException($"Invalid vector axis {Axis} for {JsonName}");
            }
            var Number = float.Parse(Value, NumberStyles.Float,
                CultureInfo.InvariantCulture);
            if (!float.IsFinite(Number))
            {
                throw new InvalidDataException("Vector value must be finite");
            }
            if (Current is JsonArray Array)
            {
                Array[Axis] = Number;
            }
            else
            {
                var Axes = Property.PropertyType == typeof(Color) ? "rgba" : "xyzw";
                Current!.AsObject()[Axes[Axis].ToString()] = Number;
            }
        }, out var Message);
        if (!Changed && Message.Length != 0)
        {
            Context.SetStatus(Message);
        }
    }

    private void Toggle(string JsonName)
    {
        var Property = Descriptor.Properties.FirstOrDefault(Property =>
            Property.JsonName == JsonName && Property.PropertyType == typeof(bool));
        if (Property is null)
        {
            Context.SetStatus($"Data asset property is not boolean: {JsonName}");
            return;
        }

        var Changed = Document.Edit("data-asset-toggle", Root =>
        {
            Root[JsonName] = !(Root[JsonName]?.GetValue<bool>() ?? false);
        }, out var Message);
        if (!Changed && Message.Length != 0)
        {
            Context.SetStatus(Message);
        }
    }

    private static JsonNode? ParseValue(Type Type, string Value)
    {
        if (Type == typeof(string) || Type.IsEnum || IsAssetReference(Type))
        {
            return Value.Length == 0 && IsAssetReference(Type) ? null : Value;
        }
        if (Type == typeof(bool))
        {
            return bool.Parse(Value);
        }
        if (Type == typeof(byte) || Type == typeof(short) || Type == typeof(int) ||
            Type == typeof(long) || Type == typeof(ushort) || Type == typeof(uint) ||
            Type == typeof(ulong))
        {
            return JsonNode.Parse(Value) ?? throw new InvalidDataException(
                "Integer value is required");
        }
        if (Type == typeof(float) || Type == typeof(double) || Type == typeof(decimal))
        {
            _ = double.Parse(Value, NumberStyles.Float, CultureInfo.InvariantCulture);
            return JsonNode.Parse(Value) ?? throw new InvalidDataException(
                "Numeric value is required");
        }

        return JsonNode.Parse(Value) ?? throw new InvalidDataException(
            "A JSON value is required");
    }

    internal void InvalidatePropertiesCache()
    {
        Context.Runtime.PropertyInspector.InvalidateSource(PropertySource.SourceId);
    }

    private string BuildPropertiesMarkup()
    {
        return Context.Runtime.PropertyInspector.RenderProperties(PropertySource);
    }

    private sealed class DataAssetPropertyTreeSource : IPropertyTreeDataSource
    {
        private readonly DataAssetEditorInstance Owner;
        private readonly string CachedSourceId;
        private JsonObject? ActiveRoot;
        private ulong LastRebuildRevision = ulong.MaxValue;
        private WeakReference<DataAssetTypeDescriptor>? LastRebuildDescriptor;
        private WeakReference<AssetRegistry>? LastRebuildAssets;

        public DataAssetPropertyTreeSource(DataAssetEditorInstance Owner, string AssetId, long InstanceId)
        {
            this.Owner = Owner;
            CachedSourceId = "dataAsset:" + AssetId + ":" + InstanceId.ToString(CultureInfo.InvariantCulture);
        }

        public string SourceId
        {
            get
            {
                return CachedSourceId;
            }
        }

        public ulong Revision
        {
            get
            {
                return Owner.Document.Revision;
            }
        }

        public bool IsReadOnly
        {
            get
            {
                return Owner.IsReadOnly;
            }
        }

        public object? SchemaStamp
        {
            get
            {
                return Owner.Descriptor;
            }
        }

        public object? AssetStamp
        {
            get
            {
                return Owner.Context.Runtime.Assets;
            }
        }

        public string ViewStamp
        {
            get
            {
                return string.Empty;
            }
        }

        public string ContainerPrefix
        {
            get
            {
                return "<div id=\"dataAsset-properties\" class=\"asset-inspector data-asset-properties\">";
            }
        }

        public string ContainerSuffix
        {
            get
            {
                return "</div>";
            }
        }

        public void OnRebuildStarting()
        {
            var CurrentDescriptor = Owner.Descriptor;
            var CurrentAssets = Owner.Context.Runtime.Assets;
            DataAssetTypeDescriptor? PreviousDescriptor = null;
            if (LastRebuildDescriptor is not null)
            {
                LastRebuildDescriptor.TryGetTarget(out PreviousDescriptor);
            }
            AssetRegistry? PreviousAssets = null;
            if (LastRebuildAssets is not null)
            {
                LastRebuildAssets.TryGetTarget(out PreviousAssets);
            }
            var SameAssets = CurrentAssets is null
                ? LastRebuildAssets is null
                : LastRebuildAssets is not null && ReferenceEquals(PreviousAssets, CurrentAssets);
            if (LastRebuildRevision != Owner.Document.Revision ||
                !ReferenceEquals(PreviousDescriptor, CurrentDescriptor) ||
                !SameAssets)
            {
                Owner.CollectionFingerprints.Clear();
                Owner.StructureFingerprints.Clear();
                Owner.StructureMarkup.Clear();
                Owner.CollectionMarkup.Clear();
                LastRebuildRevision = Owner.Document.Revision;
                LastRebuildDescriptor = new WeakReference<DataAssetTypeDescriptor>(CurrentDescriptor);
                LastRebuildAssets = CurrentAssets is null ? null : new WeakReference<AssetRegistry>(CurrentAssets);
            }
            ActiveRoot = Owner.Document.Snapshot;
        }

        public IReadOnlyList<PropertyNodeDescriptor> GetRootProperties()
        {
            var Root = ActiveRoot ?? Owner.Document.Snapshot;
            var Properties = Owner.Descriptor.Properties;
            var Nodes = new List<PropertyNodeDescriptor>(Properties.Count);
            for (var Index = 0; Index < Properties.Count; Index++)
            {
                var Property = Properties[Index];
                var Value = Root[Property.JsonName];
                var Kind = ClassifyKind(Property.PropertyType, Value);
                var ElementId = Kind switch
                {
                    PropertyNodeKind.Struct => StructureId(new[] { Property.JsonName }),
                    PropertyNodeKind.Collection => "dataAsset-collection-" + Uri.EscapeDataString(PathJson(new[] { Property.JsonName }).ToJsonString()),
                    PropertyNodeKind.Map => "dataAsset-map-" + Uri.EscapeDataString(
                        MapEditing.ViewKey(Owner.Asset.Id, new[] { Property.JsonName })),
                    _ => "dataAsset-" + Property.JsonName,
                };
                double? Minimum = Property.Constraints is { } Constraints && !double.IsNaN(Constraints.Minimum)
                    ? Constraints.Minimum
                    : null;
                double? Maximum = Property.Constraints is { } MaxConstraints && !double.IsNaN(MaxConstraints.Maximum)
                    ? MaxConstraints.Maximum
                    : null;
                var Attributes = Property.Property.GetCustomAttributes(true).OfType<Attribute>().ToArray();
                Nodes.Add(new PropertyNodeDescriptor(
                    CachedSourceId,
                    Property.JsonName,
                    Property.JsonName,
                    Property.Name,
                    Property.PropertyType,
                    Kind,
                    ElementId,
                    Value,
                    Owner.IsReadOnly,
                    Description: BuildHint(Property),
                    Minimum: Minimum,
                    Maximum: Maximum,
                    Attributes: Attributes,
                    Tag: Property));
            }
            return Nodes;
        }

        public string RenderDefaultNode(PropertyNodeDescriptor Node)
        {
            if (Node.Tag is not DataAssetPropertyDescriptor Property)
            {
                return string.Empty;
            }
            var Root = ActiveRoot ?? Owner.Document.Snapshot;
            var Value = Root[Property.JsonName];
            var HasStructure = Owner.TryBuildDataStructure(Property.Name, Property.PropertyType, Value,
                new[] { Property.JsonName }, Root, out var Structure);
            if (HasStructure)
            {
                return Structure;
            }
            if (CollectionEditing.ElementType(Property.PropertyType) is not null)
            {
                return Owner.BuildCollection(Property.Name, Property.PropertyType, Value,
                    new[] { Property.JsonName }, Root);
            }
            if (MapEditing.ValueType(Property.PropertyType) is not null)
            {
                return Owner.BuildMap(Property.Name, Property.PropertyType, Value,
                    new[] { Property.JsonName }, Root);
            }
            if (Property.PropertyType == typeof(bool))
            {
                var Checked = Value?.GetValue<bool>() == true;
                return SharpEngine.UI.UiValueEditors.Boolean(Property.Name, "dataAsset-" + Property.JsonName, Checked,
                    "editor.data-asset-toggle:" + Property.JsonName, Owner.IsReadOnly);
            }
            if (Property.PropertyType.IsEnum)
            {
                return SharpEngine.UI.UiValueEditors.Choice(Property.Name, "dataAsset-" + Property.JsonName,
                    Value?.GetValue<string>() ?? string.Empty,
                    Enum.GetNames(Property.PropertyType).Select(Name => (Name, Name)),
                    "editor.data-asset-field:" + Property.JsonName + ":", Owner.IsReadOnly);
            }
            if (IsAssetReference(Property.PropertyType))
            {
                var ReferenceType = Property.PropertyType.GetGenericArguments()[0];
                var Options = new List<(string Id, string Label)>
                {
                    (string.Empty, "None"),
                };
                Options.AddRange(Owner.Context.Runtime.Assets!.Assets.Where(Asset => Asset.Exists && EditorAssetReferenceTypes.Matches(Asset.Type, ReferenceType))
                    .Select(Asset => (Asset.Id, Asset.Name)));
                return SharpEngine.UI.UiValueEditors.Reference(Property.Name, "dataAsset-" + Property.JsonName,
                    Value?.GetValue<string>() ?? string.Empty, Options, "editor.data-asset-field:" + Property.JsonName + ":", Owner.IsReadOnly);
            }
            var VectorCount = VectorSize(Property.PropertyType);
            var Values = ReadAxes(Property.PropertyType, Value);
            if (VectorCount > 0 && Values is not null)
            {
                var Inputs = Enumerable.Range(0, VectorCount).Select(Index =>
                    new SharpEngine.UI.UiValueInput(
                        "dataAsset-" + Property.JsonName + "-" + Index.ToString(CultureInfo.InvariantCulture),
                        SharpEngine.UI.UiValueEditors.Format(Values[Index]),
                        "editor.data-asset-axis:" + Property.JsonName + ":" + Index.ToString(CultureInfo.InvariantCulture) + ":",
                        Owner.IsReadOnly, "number")).ToArray();
                return Property.PropertyType == typeof(Color)
                    ? SharpEngine.UI.UiValueEditors.Color(Property.Name, Inputs,
                        "editor.data-asset-color:" + Property.JsonName + ":")
                    : SharpEngine.UI.UiValueEditors.Vector(Property.Name, Inputs,
                        Property.PropertyType == typeof(Vector2) ? "XY" : "XYZW");
            }
            var Text = FormatValue(Property.PropertyType, Value);
            if (VectorCount > 0)
            {
                return SharpEngine.UI.UiValueEditors.Multiline(Property.Name,
                    new SharpEngine.UI.UiValueInput("dataAsset-" + Property.JsonName, Text,
                        string.Empty, true), 2, "The current serialized value does not expose numeric components");
            }
            var ValueInput = new SharpEngine.UI.UiValueInput("dataAsset-" + Property.JsonName,
                Text, "editor.data-asset-field:" + Property.JsonName + ":", Owner.IsReadOnly,
                IsNumber(Property.PropertyType) ?
                    (IsInteger(Property.PropertyType) ? "integer" : "number") : "text");
            if (IsNumber(Property.PropertyType) && Property.Constraints is { } NumberConstraints &&
                !double.IsNaN(NumberConstraints.Minimum) && !double.IsNaN(NumberConstraints.Maximum))
            {
                return SharpEngine.UI.UiValueEditors.Range(Property.Name, ValueInput,
                    NumberConstraints.Minimum, NumberConstraints.Maximum,
                    IsInteger(Property.PropertyType) ? 1 : 0.01, BuildHint(Property), "asset-field");
            }
            if (IsNumber(Property.PropertyType))
            {
                return SharpEngine.UI.UiValueEditors.Number(Property.Name, ValueInput,
                    BuildHint(Property), "asset-field");
            }
            return AssetEditorInstanceUtilities.Field(Property.Name, Text,
                "editor.data-asset-field:" + Property.JsonName + ":", Owner.IsReadOnly,
                BuildHint(Property), "dataAsset-" + Property.JsonName);
        }

        public bool TryHandleDefaultAction(string Action)
        {
            return Owner.TryHandleBuiltInAction(Action);
        }

        private static PropertyNodeKind ClassifyKind(Type PropertyType, JsonNode? Value)
        {
            if (DataAssetStructs.Members(PropertyType).Count > 0 && Value is JsonObject)
            {
                return PropertyNodeKind.Struct;
            }
            if (CollectionEditing.ElementType(PropertyType) is not null)
            {
                return PropertyNodeKind.Collection;
            }
            if (MapEditing.ValueType(PropertyType) is not null)
            {
                return PropertyNodeKind.Map;
            }
            if (PropertyType == typeof(bool))
            {
                return PropertyNodeKind.Boolean;
            }
            if (PropertyType.IsEnum)
            {
                return PropertyNodeKind.Enum;
            }
            if (IsAssetReference(PropertyType))
            {
                return PropertyNodeKind.AssetReference;
            }
            if (PropertyType == typeof(Color))
            {
                return PropertyNodeKind.Color;
            }
            if (VectorSize(PropertyType) > 0)
            {
                return PropertyNodeKind.Vector;
            }
            if (IsNumber(PropertyType))
            {
                return PropertyNodeKind.Number;
            }
            if (PropertyType == typeof(string))
            {
                return PropertyNodeKind.String;
            }
            return PropertyNodeKind.Custom;
        }
    }

    private string BuildSummaryMarkup()
    {
        return "<div class=\"asset-inspector\">" +
            AssetEditorInstanceUtilities.ReadOnlyField("Asset ID", Asset.Id) +
            AssetEditorInstanceUtilities.ReadOnlyField("Type ID", Descriptor.TypeId) +
            AssetEditorInstanceUtilities.ReadOnlyField("Schema",
                Descriptor.SchemaVersion.ToString()) +
            AssetEditorInstanceUtilities.ReadOnlyField("Runtime Type",
                Descriptor.RuntimeType.FullName ?? Descriptor.RuntimeType.Name) +
            AssetEditorInstanceUtilities.ReadOnlyField("Properties",
                Descriptor.Properties.Count.ToString()) + "</div>";
    }

    private static string FormatValue(Type Type, JsonNode? Value)
    {
        if (Value is null)
        {
            return string.Empty;
        }
        if (Type == typeof(string) || Type.IsEnum || IsAssetReference(Type))
        {
            return Value.GetValue<string>();
        }
        return Value.ToJsonString(new JsonSerializerOptions
        {
            WriteIndented = Type.IsArray || Value is JsonObject || DataAssetSchema.TryMapValue(Type, out _),
        });
    }

    private static string BuildHint(DataAssetPropertyDescriptor Property)
    {
        var Parts = new List<string>
        {
            Property.PropertyType.Name,
        };
        if (Property.PropertyType.IsEnum)
        {
            Parts.Add(string.Join(", ", Enum.GetNames(Property.PropertyType)));
        }
        if (Property.Constraints?.Required == true)
        {
            Parts.Add("required");
        }
        if (Property.Constraints is { } Constraints)
        {
            if (!double.IsNaN(Constraints.Minimum))
            {
                Parts.Add("min " + Constraints.Minimum.ToString(
                    CultureInfo.InvariantCulture));
            }
            if (!double.IsNaN(Constraints.Maximum))
            {
                Parts.Add("max " + Constraints.Maximum.ToString(
                    CultureInfo.InvariantCulture));
            }
        }
        if (IsAssetReference(Property.PropertyType))
        {
            Parts.Add("asset reference");
        }
        return string.Join(" · ", Parts);
    }

    private static bool IsNumber(Type Type)
    {
        return Type == typeof(byte) ||
            Type == typeof(short) || Type == typeof(int) || Type == typeof(long) ||
            Type == typeof(ushort) || Type == typeof(uint) || Type == typeof(ulong) ||
            Type == typeof(float) || Type == typeof(double) || Type == typeof(decimal);
    }

    private static bool IsInteger(Type Type)
    {
        return Type == typeof(byte) ||
            Type == typeof(short) || Type == typeof(int) || Type == typeof(long) ||
            Type == typeof(ushort) || Type == typeof(uint) || Type == typeof(ulong);
    }

    private static int VectorSize(Type Type)
    {
        return Type == typeof(Vector2) ? 2 :
            Type == typeof(Vector3) ? 3 : Type == typeof(Vector4) ||
            Type == typeof(Quaternion) || Type == typeof(Color) ? 4 : 0;
    }

    private static float[]? ReadAxes(Type Type, JsonNode? Value)
    {
        var Count = VectorSize(Type);
        if (Count == 0)
        {
            return null;
        }
        if (Value is JsonArray Array && Array.Count == Count)
        {
            return Array.Select(Node => Node!.Deserialize<float>()).ToArray();
        }
        var Axes = Type == typeof(Color) ? "rgba" : "xyzw";
        var Object = Value as JsonObject;
        if (Object is not null && Enumerable.Range(0, Count).All(Index => Object[Axes[Index].ToString()] is JsonValue))
        {
            return Enumerable.Range(0, Count).Select(Index => Object[Axes[Index].ToString()]!.Deserialize<float>()).ToArray();
        }
        return null;
    }

    private static bool IsAssetReference(Type Type)
    {
        return Type.IsGenericType &&
            Type.GetGenericTypeDefinition() == typeof(AssetRef<>);
    }
}
