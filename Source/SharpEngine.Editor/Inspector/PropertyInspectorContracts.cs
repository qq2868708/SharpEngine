using System.Text.Json.Nodes;

namespace SharpEngine.Editor;

public enum PropertyNodeKind
{
    Boolean,
    Enum,
    String,
    Number,
    Vector,
    Color,
    AssetReference,
    EntityReference,
    ComponentReference,
    Struct,
    Collection,
    Map,
    Custom,
}

/// <summary>Structured metadata describing one inspectable property across component, data asset, and settings surfaces.</summary>
public sealed class PropertyNodeDescriptor
{
    public PropertyNodeDescriptor(
        string SourceId,
        string Path,
        string JsonName,
        string DisplayName,
        Type PropertyType,
        PropertyNodeKind Kind,
        string ElementId,
        JsonNode? Value,
        bool IsReadOnly,
        string? SectionHeader = null,
        string? Description = null,
        double? Minimum = null,
        double? Maximum = null,
        int Lines = 0,
        IReadOnlyList<Attribute>? Attributes = null,
        object? Tag = null)
    {
        this.SourceId = SourceId;
        this.Path = Path;
        this.JsonName = JsonName;
        this.DisplayName = DisplayName;
        this.PropertyType = PropertyType;
        this.Kind = Kind;
        this.ElementId = ElementId;
        this.Value = Value;
        this.IsReadOnly = IsReadOnly;
        this.SectionHeader = SectionHeader;
        this.Description = Description;
        this.Minimum = Minimum;
        this.Maximum = Maximum;
        this.Lines = Lines;
        this.Attributes = Attributes ?? Array.Empty<Attribute>();
        this.Tag = Tag;
    }

    public string SourceId
    {
        get;
    }

    public string Path
    {
        get;
    }

    public string JsonName
    {
        get;
    }

    public string DisplayName
    {
        get;
    }

    public Type PropertyType
    {
        get;
    }

    public PropertyNodeKind Kind
    {
        get;
    }

    public string ElementId
    {
        get;
    }

    public JsonNode? Value
    {
        get;
    }

    public bool IsReadOnly
    {
        get;
    }

    public string? SectionHeader
    {
        get;
    }

    public string? Description
    {
        get;
    }

    public double? Minimum
    {
        get;
    }

    public double? Maximum
    {
        get;
    }

    public int Lines
    {
        get;
    }

    public IReadOnlyList<Attribute> Attributes
    {
        get;
    }

    internal object? Tag
    {
        get;
    }
}

/// <summary>Data source backing one recursive inspector surface rendered by <see cref="StructuredPropertyInspector"/>.</summary>
public interface IPropertyTreeDataSource
{
    string SourceId
    {
        get;
    }

    ulong Revision
    {
        get;
    }

    bool IsReadOnly
    {
        get;
    }

    object? SchemaStamp
    {
        get;
    }

    object? AssetStamp
    {
        get;
    }

    string ViewStamp
    {
        get;
    }

    string ContainerPrefix
    {
        get;
    }

    string ContainerSuffix
    {
        get;
    }

    void OnRebuildStarting();

    IReadOnlyList<PropertyNodeDescriptor> GetRootProperties();

    string RenderDefaultNode(PropertyNodeDescriptor Node);

    bool TryHandleDefaultAction(string Action);
}

public sealed class PropertyDrawerContext
{
    public PropertyDrawerContext(
        PropertyNodeDescriptor Node,
        IPropertyTreeDataSource Source,
        Func<string> RenderDefault)
    {
        this.Node = Node;
        this.Source = Source;
        this.RenderDefault = RenderDefault;
    }

    public PropertyNodeDescriptor Node
    {
        get;
    }

    public IPropertyTreeDataSource Source
    {
        get;
    }

    public Func<string> RenderDefault
    {
        get;
    }
}

/// <summary>Customizes presentation and action handling for matching property nodes across all engine inspectors.</summary>
public interface IPropertyDrawer
{
    int Order
    {
        get;
    }

    bool CanHandle(PropertyNodeDescriptor Node);

    string BuildMarkup(PropertyDrawerContext Context);

    bool TryHandleAction(PropertyNodeDescriptor Node, string Action);
}

public sealed class ComponentInspectorContext
{
    private readonly Action<JsonObject> PatchCallback;

    public ComponentInspectorContext(
        string EntityId,
        string ComponentId,
        string ComponentTypeId,
        JsonObject ComponentState,
        bool IsReadOnly,
        ulong Revision,
        Action<JsonObject> PatchCallback)
    {
        this.EntityId = EntityId;
        this.ComponentId = ComponentId;
        this.ComponentTypeId = ComponentTypeId;
        this.ComponentState = ComponentState;
        this.IsReadOnly = IsReadOnly;
        this.Revision = Revision;
        this.PatchCallback = PatchCallback;
    }

    public string EntityId
    {
        get;
    }

    public string ComponentId
    {
        get;
    }

    public string ComponentTypeId
    {
        get;
    }

    public JsonObject ComponentState
    {
        get;
    }

    public bool IsReadOnly
    {
        get;
    }

    public ulong Revision
    {
        get;
    }

    public void PatchComponentState(JsonObject Patch)
    {
        ArgumentNullException.ThrowIfNull(Patch);
        PatchCallback(Patch);
    }
}

/// <summary>Appends structured inspector sections and action handlers for a specific component type ID.</summary>
public interface IComponentInspectorExtension
{
    string TargetComponentTypeId
    {
        get;
    }

    string BuildInspectorMarkup(ComponentInspectorContext Context);

    bool TryHandleAction(ComponentInspectorContext Context, string Action);
}
