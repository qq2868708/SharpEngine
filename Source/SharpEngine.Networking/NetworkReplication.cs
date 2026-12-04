using System.Text;
using System.Text.Json.Nodes;
using SharpEngine.Components;

namespace SharpEngine.Networking;

internal sealed record ReplicatedPropertyValue(
    string PropertyId,
    string RawJson,
    JsonNode? Value);

internal sealed class ReplicatedComponentSnapshot
{
    internal ReplicatedComponentSnapshot(string ComponentId, string TypeId, int SchemaVersion, bool Enabled,
        IReadOnlyList<ReplicatedPropertyValue> Properties,
        IReadOnlyDictionary<string, ReplicatedPropertyValue> PropertiesById,
        string CanonicalSignature)
    {
        this.ComponentId = ComponentId;
        this.TypeId = TypeId;
        this.SchemaVersion = SchemaVersion;
        this.Enabled = Enabled;
        this.Properties = Properties;
        this.PropertiesById = PropertiesById;
        this.CanonicalSignature = CanonicalSignature;
    }

    internal string ComponentId
    {
        get;
    }

    internal string TypeId
    {
        get;
    }

    internal int SchemaVersion
    {
        get;
    }

    internal bool Enabled
    {
        get;
    }

    internal IReadOnlyList<ReplicatedPropertyValue> Properties
    {
        get;
    }

    internal IReadOnlyDictionary<string, ReplicatedPropertyValue> PropertiesById
    {
        get;
    }

    internal string CanonicalSignature
    {
        get;
    }

    internal JsonObject ToJson()
    {
        var State = new JsonObject();
        foreach (var Property in Properties)
        {
            State[Property.PropertyId] = Property.Value?.DeepClone();
        }

        return new JsonObject
        {
            ["componentId"] = ComponentId,
            ["typeId"] = TypeId,
            ["schemaVersion"] = SchemaVersion,
            ["enabled"] = Enabled,
            ["state"] = State,
        };
    }
}

internal sealed class ReplicatedEntitySnapshot
{
    internal ReplicatedEntitySnapshot(string EntityId, string Name, string? ParentId, bool ActiveSelf,
        IReadOnlyList<ReplicatedComponentSnapshot> Components,
        IReadOnlyDictionary<string, ReplicatedComponentSnapshot> ComponentsById,
        string CanonicalSignature)
    {
        this.EntityId = EntityId;
        this.Name = Name;
        this.ParentId = ParentId;
        this.ActiveSelf = ActiveSelf;
        this.Components = Components;
        this.ComponentsById = ComponentsById;
        this.CanonicalSignature = CanonicalSignature;
    }

    internal string EntityId
    {
        get;
    }

    internal string Name
    {
        get;
    }

    internal string? ParentId
    {
        get;
    }

    internal bool ActiveSelf
    {
        get;
    }

    internal IReadOnlyList<ReplicatedComponentSnapshot> Components
    {
        get;
    }

    internal IReadOnlyDictionary<string, ReplicatedComponentSnapshot> ComponentsById
    {
        get;
    }

    internal string CanonicalSignature
    {
        get;
    }

    internal JsonObject ToJson()
    {
        var ComponentArray = new JsonArray();
        foreach (var Component in Components)
        {
            ComponentArray.Add(Component.ToJson());
        }

        return new JsonObject
        {
            ["entityId"] = EntityId,
            ["name"] = Name,
            ["parentId"] = ParentId,
            ["activeSelf"] = ActiveSelf,
            ["components"] = ComponentArray,
        };
    }
}

internal sealed class PreparedReplicationFrame
{
    internal PreparedReplicationFrame(RuntimeFrame SourceFrame, string SchemaFingerprint, ulong Revision,
        IReadOnlyList<ReplicatedEntitySnapshot> Entities,
        IReadOnlyDictionary<string, ReplicatedEntitySnapshot> EntitiesById)
    {
        this.SourceFrame = SourceFrame;
        this.SchemaFingerprint = SchemaFingerprint;
        this.Revision = Revision;
        this.Entities = Entities;
        this.EntitiesById = EntitiesById;
    }

    internal RuntimeFrame SourceFrame
    {
        get;
    }

    internal string SchemaFingerprint
    {
        get;
    }

    internal ulong Revision
    {
        get;
    }

    internal IReadOnlyList<ReplicatedEntitySnapshot> Entities
    {
        get;
    }

    internal IReadOnlyDictionary<string, ReplicatedEntitySnapshot> EntitiesById
    {
        get;
    }
}

public sealed class NetworkReplicationBaseline
{
    internal NetworkReplicationBaseline(ulong Revision,
        IReadOnlyList<ReplicatedEntitySnapshot> OrderedEntities,
        IReadOnlyDictionary<string, ReplicatedEntitySnapshot> Entities)
    {
        this.Revision = Revision;
        this.OrderedEntities = OrderedEntities;
        this.Entities = Entities;
    }

    public ulong Revision
    {
        get;
    }

    internal IReadOnlyList<ReplicatedEntitySnapshot> OrderedEntities
    {
        get;
    }

    internal IReadOnlyDictionary<string, ReplicatedEntitySnapshot> Entities
    {
        get;
    }
}

public sealed class NetworkSnapshot
{
    internal NetworkSnapshot(ulong Revision, ulong BaselineRevision, bool IsFull,
        JsonObject Body, IReadOnlyList<ReplicatedEntitySnapshot> OrderedEntities,
        IReadOnlyDictionary<string, ReplicatedEntitySnapshot> Entities)
    {
        this.Revision = Revision;
        this.BaselineRevision = BaselineRevision;
        this.IsFull = IsFull;
        this.Body = Body;
        this.OrderedEntities = OrderedEntities;
        this.Entities = Entities;
    }

    public ulong Revision
    {
        get;
    }

    public ulong BaselineRevision
    {
        get;
    }

    public bool IsFull
    {
        get;
    }

    private JsonObject Body
    {
        get;
    }

    private IReadOnlyList<ReplicatedEntitySnapshot> OrderedEntities
    {
        get;
    }

    private IReadOnlyDictionary<string, ReplicatedEntitySnapshot> Entities
    {
        get;
    }

    public NetworkReplicationBaseline CreateBaseline()
    {
        return new NetworkReplicationBaseline(Revision, OrderedEntities, Entities);
    }

    public JsonObject ToJson()
    {
        return (JsonObject)Body.DeepClone();
    }
}

public sealed class NetworkReplicationFrameBuilder
{
    private readonly NetworkSchemaCatalog Catalog;
    private PreparedReplicationFrame? CachedFrame;

    public NetworkReplicationFrameBuilder(NetworkSchemaCatalog Catalog)
    {
        this.Catalog = Catalog ?? throw new ArgumentNullException(nameof(Catalog));
    }

    internal ulong PreparedFrameBuildCount
    {
        get;
        private set;
    }

    public NetworkSnapshot Build(RuntimeFrame Frame, NetworkReplicationBaseline? Baseline = null,
        IReadOnlySet<string>? RelevantEntityIds = null)
    {
        ArgumentNullException.ThrowIfNull(Frame);
        var Prepared = GetOrPrepareFrame(Frame);
        IReadOnlyList<ReplicatedEntitySnapshot> RelevantOrdered;
        IReadOnlyDictionary<string, ReplicatedEntitySnapshot> RelevantById;
        if (RelevantEntityIds is null)
        {
            RelevantOrdered = Prepared.Entities;
            RelevantById = Prepared.EntitiesById;
        }
        else
        {
            var Filtered = new List<ReplicatedEntitySnapshot>(Math.Min(Prepared.Entities.Count, RelevantEntityIds.Count));
            var FilteredMap = new Dictionary<string, ReplicatedEntitySnapshot>(Math.Min(Prepared.Entities.Count, RelevantEntityIds.Count), StringComparer.Ordinal);
            foreach (var Entity in Prepared.Entities)
            {
                if (RelevantEntityIds.Contains(Entity.EntityId))
                {
                    Filtered.Add(Entity);
                    FilteredMap.Add(Entity.EntityId, Entity);
                }
            }

            RelevantOrdered = Filtered;
            RelevantById = FilteredMap;
        }

        if (Baseline is null)
        {
            var EntitiesArray = new JsonArray();
            foreach (var Entity in RelevantOrdered)
            {
                EntitiesArray.Add(Entity.ToJson());
            }

            var FullBody = new JsonObject
            {
                ["schemaVersion"] = NetworkProtocol.SchemaVersion,
                ["mode"] = "full",
                ["revision"] = Prepared.Revision,
                ["baselineRevision"] = 0,
                ["entities"] = EntitiesArray,
            };
            return new NetworkSnapshot(Prepared.Revision, 0, true, FullBody, RelevantOrdered, RelevantById);
        }

        var Delta = BuildDelta(Baseline, RelevantOrdered);
        var DeltaBody = new JsonObject
        {
            ["schemaVersion"] = NetworkProtocol.SchemaVersion,
            ["mode"] = "delta",
            ["revision"] = Prepared.Revision,
            ["baselineRevision"] = Baseline.Revision,
            ["spawned"] = Delta.Spawned,
            ["destroyed"] = Delta.Destroyed,
            ["updated"] = Delta.Updated,
        };
        return new NetworkSnapshot(Prepared.Revision, Baseline.Revision, false, DeltaBody, RelevantOrdered, RelevantById);
    }

    private PreparedReplicationFrame GetOrPrepareFrame(RuntimeFrame Frame)
    {
        var Fingerprint = Catalog.Fingerprint();
        if (CachedFrame is not null &&
            ReferenceEquals(CachedFrame.SourceFrame, Frame) &&
            string.Equals(CachedFrame.SchemaFingerprint, Fingerprint, StringComparison.Ordinal))
        {
            return CachedFrame;
        }

        var Prepared = PrepareFrame(Frame, Fingerprint);
        CachedFrame = Prepared;
        PreparedFrameBuildCount++;
        return Prepared;
    }

    private PreparedReplicationFrame PrepareFrame(RuntimeFrame Frame, string SchemaFingerprint)
    {
        var Scene = Frame.AuthoritativeScene;
        var Entities = new List<ReplicatedEntitySnapshot>(Scene.Entities.Count);
        var SignatureBuilder = new StringBuilder(256);
        foreach (var Entity in Scene.Entities)
        {
            var ComponentList = new List<ReplicatedComponentSnapshot>(Entity.Components.Count);
            foreach (var Component in Entity.Components)
            {
                var Descriptor = Catalog.FindComponent(Component.TypeId);
                if (Descriptor is null)
                {
                    continue;
                }

                ComponentList.Add(PrepareComponent(Component, Descriptor, SignatureBuilder));
            }

            ComponentList.Sort((Left, Right) => string.CompareOrdinal(Left.ComponentId, Right.ComponentId));
            var ComponentsById = new Dictionary<string, ReplicatedComponentSnapshot>(ComponentList.Count, StringComparer.Ordinal);
            foreach (var Component in ComponentList)
            {
                ComponentsById.Add(Component.ComponentId, Component);
            }

            SignatureBuilder.Clear();
            AppendSegment(SignatureBuilder, Entity.Name);
            if (Entity.ParentId is null)
            {
                SignatureBuilder.Append('0');
            }
            else
            {
                SignatureBuilder.Append('1');
                AppendSegment(SignatureBuilder, Entity.ParentId);
            }
            SignatureBuilder.Append(Entity.ActiveSelf ? '1' : '0');
            SignatureBuilder.Append(ComponentList.Count);
            SignatureBuilder.Append('|');
            foreach (var Component in ComponentList)
            {
                AppendSegment(SignatureBuilder, Component.ComponentId);
                AppendSegment(SignatureBuilder, Component.CanonicalSignature);
            }

            Entities.Add(new ReplicatedEntitySnapshot(Entity.EntityId, Entity.Name, Entity.ParentId, Entity.ActiveSelf,
                ComponentList, ComponentsById, SignatureBuilder.ToString()));
        }

        Entities.Sort((Left, Right) => string.CompareOrdinal(Left.EntityId, Right.EntityId));
        var EntitiesById = new Dictionary<string, ReplicatedEntitySnapshot>(Entities.Count, StringComparer.Ordinal);
        foreach (var Entity in Entities)
        {
            EntitiesById.Add(Entity.EntityId, Entity);
        }

        return new PreparedReplicationFrame(Frame, SchemaFingerprint, Frame.Revision, Entities, EntitiesById);
    }

    private static ReplicatedComponentSnapshot PrepareComponent(ComponentRecord Component,
        NetworkComponentDescriptor Descriptor, StringBuilder SignatureBuilder)
    {
        var Properties = new ReplicatedPropertyValue[Descriptor.Properties.Count];
        var PropertiesById = new Dictionary<string, ReplicatedPropertyValue>(Descriptor.Properties.Count, StringComparer.Ordinal);
        SignatureBuilder.Clear();
        AppendSegment(SignatureBuilder, Component.TypeId);
        SignatureBuilder.Append(Component.SchemaVersion);
        SignatureBuilder.Append(Component.Enabled ? '1' : '0');
        SignatureBuilder.Append(Descriptor.Properties.Count);
        SignatureBuilder.Append('|');
        for (var Index = 0; Index < Descriptor.Properties.Count; Index++)
        {
            var Property = Descriptor.Properties[Index];
            var Value = Component.State[Property.FieldName];
            var RawJson = Value is null ? "null" : Value.ToJsonString();
            var Replicated = new ReplicatedPropertyValue(Property.PropertyId, RawJson, Value);
            Properties[Index] = Replicated;
            PropertiesById.Add(Property.PropertyId, Replicated);
            AppendSegment(SignatureBuilder, Property.PropertyId);
            AppendSegment(SignatureBuilder, RawJson);
        }

        return new ReplicatedComponentSnapshot(Component.ComponentId, Component.TypeId, Component.SchemaVersion,
            Component.Enabled, Properties, PropertiesById, SignatureBuilder.ToString());
    }

    private static void AppendSegment(StringBuilder Builder, string Value)
    {
        Builder.Append(Value.Length);
        Builder.Append(':');
        Builder.Append(Value);
        Builder.Append('|');
    }

    private static (JsonArray Spawned, JsonArray Destroyed, JsonArray Updated) BuildDelta(
        NetworkReplicationBaseline Baseline, IReadOnlyList<ReplicatedEntitySnapshot> CurrentEntities)
    {
        var PreviousEntities = Baseline.Entities;
        var Spawned = new JsonArray();
        var Destroyed = new JsonArray();
        var Updated = new JsonArray();
        var MatchedExisting = 0;

        foreach (var CurrentEntity in CurrentEntities)
        {
            var Exists = PreviousEntities.TryGetValue(CurrentEntity.EntityId, out var PreviousEntity);
            if (!Exists)
            {
                Spawned.Add(CurrentEntity.ToJson());
                continue;
            }

            MatchedExisting++;
            if (ReferenceEquals(PreviousEntity, CurrentEntity) ||
                string.Equals(PreviousEntity!.CanonicalSignature, CurrentEntity.CanonicalSignature, StringComparison.Ordinal))
            {
                continue;
            }

            var Change = BuildEntityDelta(PreviousEntity, CurrentEntity);
            if (Change is not null)
            {
                Updated.Add(Change);
            }
        }

        if (MatchedExisting < Baseline.OrderedEntities.Count)
        {
            var CurrentSet = new HashSet<string>(CurrentEntities.Count, StringComparer.Ordinal);
            foreach (var CurrentEntity in CurrentEntities)
            {
                CurrentSet.Add(CurrentEntity.EntityId);
            }

            foreach (var PreviousEntity in Baseline.OrderedEntities)
            {
                if (!CurrentSet.Contains(PreviousEntity.EntityId))
                {
                    Destroyed.Add(PreviousEntity.EntityId);
                }
            }
        }

        return (Spawned, Destroyed, Updated);
    }

    private static JsonObject? BuildEntityDelta(ReplicatedEntitySnapshot Previous, ReplicatedEntitySnapshot Current)
    {
        var Changes = new JsonObject();
        if (!string.Equals(Previous.Name, Current.Name, StringComparison.Ordinal))
        {
            Changes["name"] = JsonValue.Create(Current.Name);
        }
        if (!string.Equals(Previous.ParentId, Current.ParentId, StringComparison.Ordinal))
        {
            Changes["parentId"] = Current.ParentId is null ? null : JsonValue.Create(Current.ParentId);
        }
        if (Previous.ActiveSelf != Current.ActiveSelf)
        {
            Changes["activeSelf"] = JsonValue.Create(Current.ActiveSelf);
        }

        var PreviousComponents = Previous.ComponentsById;
        var Added = new JsonArray();
        var Removed = new JsonArray();
        var Changed = new JsonArray();
        var MatchedExisting = 0;
        foreach (var CurrentComponent in Current.Components)
        {
            var Exists = PreviousComponents.TryGetValue(CurrentComponent.ComponentId, out var PreviousComponent);
            if (!Exists)
            {
                Added.Add(CurrentComponent.ToJson());
                continue;
            }

            MatchedExisting++;
            if (ReferenceEquals(PreviousComponent, CurrentComponent) ||
                string.Equals(PreviousComponent!.CanonicalSignature, CurrentComponent.CanonicalSignature, StringComparison.Ordinal))
            {
                continue;
            }

            var ComponentChange = BuildComponentDelta(PreviousComponent, CurrentComponent);
            if (ComponentChange is not null)
            {
                Changed.Add(ComponentChange);
            }
        }

        if (MatchedExisting < Previous.Components.Count)
        {
            foreach (var PreviousComponent in Previous.Components)
            {
                if (!Current.ComponentsById.ContainsKey(PreviousComponent.ComponentId))
                {
                    Removed.Add(PreviousComponent.ComponentId);
                }
            }
        }

        if (Changes.Count == 0 && Added.Count == 0 && Removed.Count == 0 && Changed.Count == 0)
        {
            return null;
        }

        Changes["entityId"] = Current.EntityId;
        if (Added.Count != 0)
        {
            Changes["addedComponents"] = Added;
        }

        if (Removed.Count != 0)
        {
            Changes["removedComponentIds"] = Removed;
        }

        if (Changed.Count != 0)
        {
            Changes["changedComponents"] = Changed;
        }

        return Changes;
    }

    private static JsonObject? BuildComponentDelta(ReplicatedComponentSnapshot Previous, ReplicatedComponentSnapshot Current)
    {
        var Changes = new JsonObject();
        if (Previous.Enabled != Current.Enabled)
        {
            Changes["enabled"] = Current.Enabled;
        }

        if (!string.Equals(Previous.TypeId, Current.TypeId, StringComparison.Ordinal) ||
            Previous.SchemaVersion != Current.SchemaVersion)
        {
            Changes["replacement"] = Current.ToJson();
        }
        else
        {
            var PropertyChanges = new JsonObject();
            var SameSchemaLayout = Previous.Properties.Count == Current.Properties.Count;
            if (SameSchemaLayout)
            {
                for (var Index = 0; Index < Current.Properties.Count; Index++)
                {
                    var PreviousProperty = Previous.Properties[Index];
                    var CurrentProperty = Current.Properties[Index];
                    if (!string.Equals(PreviousProperty.PropertyId, CurrentProperty.PropertyId, StringComparison.Ordinal))
                    {
                        SameSchemaLayout = false;
                        break;
                    }
                }
            }

            if (SameSchemaLayout)
            {
                for (var Index = 0; Index < Current.Properties.Count; Index++)
                {
                    var PreviousProperty = Previous.Properties[Index];
                    var CurrentProperty = Current.Properties[Index];
                    if (string.Equals(PreviousProperty.RawJson, CurrentProperty.RawJson, StringComparison.Ordinal))
                    {
                        continue;
                    }
                    if (!JsonNode.DeepEquals(PreviousProperty.Value, CurrentProperty.Value))
                    {
                        PropertyChanges[CurrentProperty.PropertyId] = CurrentProperty.Value?.DeepClone();
                    }
                }
            }
            else
            {
                foreach (var CurrentProperty in Current.Properties)
                {
                    var Exists = Previous.PropertiesById.TryGetValue(CurrentProperty.PropertyId, out var PreviousProperty);
                    if (!Exists ||
                        (!string.Equals(PreviousProperty!.RawJson, CurrentProperty.RawJson, StringComparison.Ordinal) &&
                         !JsonNode.DeepEquals(PreviousProperty.Value, CurrentProperty.Value)))
                    {
                        PropertyChanges[CurrentProperty.PropertyId] = CurrentProperty.Value?.DeepClone();
                    }
                }

                foreach (var PreviousProperty in Previous.Properties)
                {
                    if (!Current.PropertiesById.ContainsKey(PreviousProperty.PropertyId) && PreviousProperty.Value is not null)
                    {
                        PropertyChanges[PreviousProperty.PropertyId] = null;
                    }
                }
            }

            if (PropertyChanges.Count != 0)
            {
                Changes["properties"] = PropertyChanges;
            }
        }

        if (Changes.Count == 0)
        {
            return null;
        }

        Changes["componentId"] = Current.ComponentId;
        return Changes;
    }
}
