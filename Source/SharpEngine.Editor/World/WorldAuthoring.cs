using System.Numerics;
using SharpEngine.World;
using SharpEngine.Components;
using System.Text.Json.Nodes;

namespace SharpEngine.World;

public enum WorldHierarchyPlacement : byte
{
    Root,
    Inside,
    Before,
    After,
}

public readonly record struct WorldLocalTransform(
    WorldVector3 Position, WorldVector3 Rotation, WorldVector3 Scale);

public sealed record WorldReparentRequest(
    string SourceEntityId,
    string? NewParentEntityId,
    WorldHierarchyPlacement Placement,
    string? AnchorEntityId,
    ulong ExpectedRevision,
    bool PreserveWorldTransform = true);

public sealed record WorldTransformRequest(
    string EntityId,
    WorldLocalTransform Transform,
    ulong ExpectedRevision,
    string? TransactionGroupId = null);

public sealed record WorldTransactionRecord(
    Guid TransactionId,
    string Kind,
    ulong BeforeRevision,
    ulong AfterRevision,
    IReadOnlyList<string> AffectedEntityIds);

public sealed record WorldEditResult(
    bool Success,
    string Code,
    string Message,
    ulong BeforeRevision,
    ulong AfterRevision,
    bool IsDirty,
    WorldTransactionRecord? Transaction = null)
{
    public static WorldEditResult Failure(string code, string message,
        ulong revision, bool isDirty) =>
        new(false, code, message, revision, revision, isDirty);
}

/// <summary>
/// Owns Authoring mutations for one world document. Call it only from the editor
/// thread. Every successful mutation is revisioned and joins the shared history.
/// </summary>
public sealed class WorldAuthoringSession
{
    private const float MatrixTolerance = 0.0002f;
    private readonly int _ownerThreadId = Environment.CurrentManagedThreadId;
    private readonly List<HistoryEntry> _history = new();
    private string CurrentSerialized;
    private string SavepointSerialized;
    private bool DirtyState;
    private int _historyCursor;
    private bool Editing;

    public WorldAuthoringSession(WorldDocument document, ulong initialRevision = 1)
    {
        Document = document ?? throw new ArgumentNullException(nameof(document));
        Document.BindAuthoring();
        DocumentRevision = initialRevision;
        SavepointRevision = initialRevision;
        CurrentSerialized = Serialize(document);
        SavepointSerialized = CurrentSerialized;
        DirtyState = false;
    }

    public WorldDocument Document { get; }
    public ulong DocumentRevision { get; private set; }
    public ulong SavepointRevision { get; private set; }
    public bool IsDirty
    {
        get
        {
            return DirtyState;
        }
    }
    public bool CanUndo => _historyCursor > 0;
    public bool CanRedo => _historyCursor < _history.Count;
    internal void ValidateRegistry(SharpEngine.Components.ComponentRegistry registry)
    {
        EnsureOwnerThread();
        Validate(SceneData.Parse(Document.Serialize(), registry));
        foreach (var entry in _history)
        {
            Validate(SceneData.Parse(entry.Before.Json, registry));
            Validate(SceneData.Parse(entry.After.Json, registry));
        }
        void Validate(SceneData data)
        {
            foreach (var component in data.Entities.SelectMany(entity => entity.Components))
                if (Document.Registry.Find(component.TypeId) is not null && registry.Find(component.TypeId) is null)
                    throw new InvalidDataException($"Reload would remove component type {component.TypeId} used by {Document.SourcePath} or its history");
            data.Validate(registry);
        }
    }
    internal Action CaptureReloadRestorePoint()
    {
        EnsureOwnerThread();
        var Data = Document.Data.Clone();
        var Registry = Document.Registry;
        var History = _history.ToArray();
        var Cursor = _historyCursor;
        var SavedCurrentSerialized = CurrentSerialized;
        var SavedSavepointSerialized = SavepointSerialized;
        var SavedDirtyState = DirtyState;
        var Revision = DocumentRevision;
        var SavedRevision = SavepointRevision;
        return () =>
        {
            Document.Registry = Registry;
            Document.Replace(Data.Clone());
            _history.Clear();
            _history.AddRange(History);
            _historyCursor = Cursor;
            CurrentSerialized = SavedCurrentSerialized;
            SavepointSerialized = SavedSavepointSerialized;
            DirtyState = SavedDirtyState;
            DocumentRevision = Revision;
            SavepointRevision = SavedRevision;
        };
    }
    public string? UndoDescription => CanUndo ? Describe(_history[_historyCursor - 1].Kind) : null;
    public string? RedoDescription => CanRedo ? Describe(_history[_historyCursor].Kind) : null;

    public void Save(string path)
    {
        EnsureOwnerThread();
        EnsureIdle();
        Document.Save(path);
        MarkSavepoint();
    }

    public void MarkSavepoint()
    {
        EnsureOwnerThread();
        EnsureIdle();
        SavepointSerialized = CurrentSerialized;
        SavepointRevision = DocumentRevision;
        DirtyState = false;
    }

    public WorldEditResult Reparent(WorldReparentRequest request)
    {
        ArgumentNullException.ThrowIfNull(request);
        if (!IsOwnerThread()) return WrongThread();
        if (request.ExpectedRevision != DocumentRevision) return RevisionConflict(request.ExpectedRevision);

        var source = Find(request.SourceEntityId);
        if (source is null) return Failure("ENTITY_NOT_FOUND",
            $"Source entity '{request.SourceEntityId}' does not exist");

        var destination = ResolveDestination(request, source);
        if (!destination.Success) return Failure(destination.Code, destination.Message);
        var newParentId = destination.ParentId;
        if (CreatesCycle(source.Id, newParentId)) return Failure("PARENT_CYCLE",
            $"Entity '{source.Id}' cannot be parented to itself or one of its descendants");

        var oldWorld = Document.WorldMatrix(source);
        var newTransform = CurrentTransform(source);
        if (request.PreserveWorldTransform && !SameId(source.ParentId, newParentId) &&
            !TryGetLocalTransform(oldWorld, newParentId, out newTransform, out var transformError))
            return Failure("TRANSFORM_NOT_DECOMPOSABLE", transformError);

        var order = BuildOrder(source, newParentId, request.Placement, destination.Anchor);
        return Edit("reparent", request.ExpectedRevision, Candidate =>
        {
            var Entity = Candidate.Entities.Single(Entity => Entity.EntityId == source.Id);
            Entity.ParentId = newParentId.Length == 0 ? null : newParentId;
            ApplyTransform(Entity, newTransform);
            var Records = Candidate.Entities.ToDictionary(Entity => Entity.EntityId, StringComparer.Ordinal);
            Candidate.Entities.Clear();
            Candidate.Entities.AddRange(order.Select(Entity => Records[Entity.Id]));
        }, [source.Id]);
    }

    public WorldEditResult SetTransform(WorldTransformRequest request)
    {
        ArgumentNullException.ThrowIfNull(request);
        if (!IsOwnerThread()) return WrongThread();
        if (request.ExpectedRevision != DocumentRevision) return RevisionConflict(request.ExpectedRevision);
        var entity = Find(request.EntityId);
        if (entity is null) return Failure("ENTITY_NOT_FOUND",
            $"Entity '{request.EntityId}' does not exist");
        if (!IsValid(request.Transform)) return Failure("INVALID_TRANSFORM",
            "Transform values must be finite and scale must be positive");

        return Edit("transform", request.ExpectedRevision, Candidate =>
        {
            ApplyTransform(Candidate.Entities.Single(Entity => Entity.EntityId == entity.Id), request.Transform);
        }, [entity.Id], request.TransactionGroupId);
    }

    public WorldEditResult Undo(ulong expectedRevision)
    {
        if (!IsOwnerThread()) return WrongThread();
        if (Editing)
        {
            return Failure("TRANSACTION_IN_PROGRESS", "An Authoring transaction is already being prepared");
        }
        if (expectedRevision != DocumentRevision) return RevisionConflict(expectedRevision);
        if (!CanUndo) return Failure("NOTHING_TO_UNDO", "There is no Authoring transaction to undo");
        var Entry = _history[_historyCursor - 1];
        var BeforeRevision = DocumentRevision;
        Apply(Entry.Before);
        CurrentSerialized = Entry.Before.Json;
        DirtyState = !string.Equals(SavepointSerialized, CurrentSerialized, StringComparison.Ordinal);
        _historyCursor--;
        DocumentRevision++;
        var Record = new WorldTransactionRecord(Guid.NewGuid(), "undo", BeforeRevision,
            DocumentRevision, Entry.AffectedEntityIds);
        return Success("UNDO_APPLIED", "Authoring transaction undone", Record);
    }

    public WorldEditResult Redo(ulong expectedRevision)
    {
        if (!IsOwnerThread()) return WrongThread();
        if (Editing)
        {
            return Failure("TRANSACTION_IN_PROGRESS", "An Authoring transaction is already being prepared");
        }
        if (expectedRevision != DocumentRevision) return RevisionConflict(expectedRevision);
        if (!CanRedo) return Failure("NOTHING_TO_REDO", "There is no Authoring transaction to redo");
        var Entry = _history[_historyCursor];
        var BeforeRevision = DocumentRevision;
        Apply(Entry.After);
        CurrentSerialized = Entry.After.Json;
        DirtyState = !string.Equals(SavepointSerialized, CurrentSerialized, StringComparison.Ordinal);
        _historyCursor++;
        DocumentRevision++;
        var Record = new WorldTransactionRecord(Guid.NewGuid(), "redo", BeforeRevision,
            DocumentRevision, Entry.AffectedEntityIds);
        return Success("REDO_APPLIED", "Authoring transaction redone", Record);
    }

    private Destination ResolveDestination(WorldReparentRequest request, WorldEntity source)
    {
        var requestedParent = NormalizeId(request.NewParentEntityId);
        var anchorId = NormalizeId(request.AnchorEntityId);
        switch (request.Placement)
        {
            case WorldHierarchyPlacement.Root:
                if (requestedParent.Length != 0 || anchorId.Length != 0)
                    return Destination.Fail("INVALID_PLACEMENT",
                        "Root placement does not accept a parent or anchor");
                return Destination.Ok(string.Empty, null);
            case WorldHierarchyPlacement.Inside:
                if (requestedParent.Length == 0 || anchorId.Length != 0)
                    return Destination.Fail("INVALID_PLACEMENT",
                        "Inside placement requires a parent and no anchor");
                var parent = Find(requestedParent);
                if (parent is null) return Destination.Fail("PARENT_NOT_FOUND",
                    $"Parent entity '{requestedParent}' does not exist");
                return Destination.Ok(parent.Id, null);
            case WorldHierarchyPlacement.Before:
            case WorldHierarchyPlacement.After:
                if (anchorId.Length == 0)
                    return Destination.Fail("INVALID_PLACEMENT",
                        "Before/after placement requires an anchor entity");
                var anchor = Find(anchorId);
                if (anchor is null) return Destination.Fail("ANCHOR_NOT_FOUND",
                    $"Anchor entity '{anchorId}' does not exist");
                if (ReferenceEquals(anchor, source)) return Destination.Fail("INVALID_ANCHOR",
                    "An entity cannot be ordered relative to itself");
                if (requestedParent.Length != 0 && !SameId(requestedParent, anchor.ParentId))
                    return Destination.Fail("PARENT_ANCHOR_MISMATCH",
                        "Requested parent does not match the anchor's parent");
                return Destination.Ok(anchor.ParentId, anchor);
            default:
                return Destination.Fail("INVALID_PLACEMENT", "Unknown hierarchy placement");
        }
    }

    private IReadOnlyList<WorldEntity> BuildOrder(WorldEntity source, string newParentId,
        WorldHierarchyPlacement placement, WorldEntity? anchor)
    {
        var order = Document.Entities.Where(entity => !ReferenceEquals(entity, source)).ToList();
        if (anchor is not null)
        {
            var anchorIndex = order.IndexOf(anchor);
            order.Insert(placement == WorldHierarchyPlacement.After ? anchorIndex + 1 : anchorIndex, source);
            return order;
        }

        var lastSibling = order.FindLastIndex(entity => SameId(entity.ParentId, newParentId));
        if (lastSibling >= 0)
        {
            order.Insert(lastSibling + 1, source);
            return order;
        }
        if (newParentId.Length != 0)
        {
            var parentIndex = order.FindIndex(entity => SameId(entity.Id, newParentId));
            order.Insert(parentIndex + 1, source);
            return order;
        }
        order.Add(source);
        return order;
    }

    private bool TryGetLocalTransform(Matrix4x4 oldWorld, string newParentId,
        out WorldLocalTransform transform, out string error)
    {
        var local = oldWorld;
        if (newParentId.Length != 0)
        {
            var parent = Find(newParentId)!;
            if (!Matrix4x4.Invert(Document.WorldMatrix(parent), out var inverseParent))
            {
                transform = default;
                error = $"Parent entity '{newParentId}' has a non-invertible world transform";
                return false;
            }
            local = oldWorld * inverseParent;
        }
        return TryDecompose(local, out transform, out error);
    }

    private static bool TryDecompose(Matrix4x4 matrix, out WorldLocalTransform transform,
        out string error)
    {
        if (!Matrix4x4.Decompose(matrix, out var scale, out var rotation, out var position) ||
            !IsFinite(scale) || !IsFinite(rotation) || !IsFinite(position) ||
            scale.X <= 0 || scale.Y <= 0 || scale.Z <= 0)
        {
            transform = default;
            error = "The preserved world transform cannot be represented by positive local TRS";
            return false;
        }

        rotation = Quaternion.Normalize(rotation);
        var euler = QuaternionToEuler(rotation);
        transform = new WorldLocalTransform(ToWorld(position), euler, ToWorld(scale));
        var recomposed = Compose(transform);
        if (!NearlyEqual(matrix, recomposed))
        {
            transform = default;
            error = "The preserved world transform would introduce shear or lose rotation precision";
            return false;
        }
        error = string.Empty;
        return true;
    }

    private WorldEditResult Commit(string Kind, DocumentState Before, DocumentState After,
        IReadOnlyList<string> Affected, string? TransactionGroupId = null)
    {
        var BeforeRevision = DocumentRevision;
        if (Before.Equals(After))
        {
            return new WorldEditResult(true, "NO_CHANGE",
                "The requested edit did not change the world", BeforeRevision, BeforeRevision, DirtyState);
        }

        DocumentRevision++;
        CurrentSerialized = After.Json;
        DirtyState = !string.Equals(SavepointSerialized, CurrentSerialized, StringComparison.Ordinal);
        if (_historyCursor < _history.Count)
        {
            _history.RemoveRange(_historyCursor, _history.Count - _historyCursor);
        }

        HistoryEntry Entry;
        if (!string.IsNullOrWhiteSpace(TransactionGroupId) && _historyCursor > 0 &&
            _history[^1].Kind == Kind && _history[^1].TransactionGroupId == TransactionGroupId &&
            _history[^1].AffectedEntityIds.SequenceEqual(Affected, StringComparer.OrdinalIgnoreCase))
        {
            Entry = _history[^1] with
            {
                After = After,
                AfterRevision = DocumentRevision,
            };
            _history[^1] = Entry;
        }
        else
        {
            Entry = new HistoryEntry(Guid.NewGuid(), Kind, TransactionGroupId, Before, After,
                BeforeRevision, DocumentRevision, Affected.ToArray());
            _history.Add(Entry);
            _historyCursor++;
        }

        var Record = new WorldTransactionRecord(Entry.TransactionId, Kind,
            Entry.BeforeRevision, DocumentRevision, Entry.AffectedEntityIds);
        return new WorldEditResult(true, "EDIT_COMMITTED", "Authoring edit committed",
            BeforeRevision, DocumentRevision, DirtyState, Record);
    }

    private DocumentState Capture() { return new(CurrentSerialized); }

    private void Apply(DocumentState state)
    {
        Document.Replace(SceneData.Parse(state.Json, Document.Registry));
    }

    public WorldEditResult Edit(string kind, ulong expectedRevision, Action<SceneData> edit,
        string[] affected, string? transactionGroupId = null)
    {
        if (!IsOwnerThread())
        {
            return WrongThread();
        }
        if (Editing)
        {
            return Failure("TRANSACTION_IN_PROGRESS", "An Authoring transaction is already being prepared");
        }
        if (expectedRevision != DocumentRevision)
        {
            return RevisionConflict(expectedRevision);
        }
        var Before = Capture();
        var Staging = Document.Data;
        Editing = true;
        try
        {
            ArgumentNullException.ThrowIfNull(edit);
            ArgumentNullException.ThrowIfNull(affected);
            var Affected = affected.ToArray();
            edit(Staging);
            Staging.Validate(Document.Registry);
            var After = new DocumentState(Staging.Serialize());
            Document.Replace(Staging);
            return Commit(kind, Before, After, Affected, transactionGroupId);
        }
        catch (Exception Error)
        {
            return Failure("EDIT_REJECTED", Error.Message);
        }
        finally
        {
            Editing = false;
        }
    }

    public WorldEditResult PatchComponent(string entityId, string componentId, JsonObject patch,
        ulong expectedRevision, string? transactionGroupId = null) => Edit("component.patch", expectedRevision, data =>
    {
        var component = data.Entities.Single(e => e.EntityId == entityId).Components.Single(c => c.ComponentId == componentId);
        if (Document.Registry.Find(component.TypeId) is null) throw new InvalidOperationException("Unknown component cannot be edited");
        foreach (var (field, value) in patch) component.State[field] = value?.DeepClone();
    }, [entityId], transactionGroupId);

    private bool CreatesCycle(string sourceId, string parentId)
    {
        for (var currentId = parentId; currentId.Length != 0;)
        {
            if (SameId(sourceId, currentId)) return true;
            var current = Find(currentId);
            if (current is null) return false;
            currentId = current.ParentId;
        }
        return false;
    }

    private WorldEntity? Find(string? Id)
    {
        var Normalized = NormalizeId(Id);
        if (Normalized.Length == 0)
        {
            return null;
        }
        var Exact = Document.FindEntity(Normalized);
        if (Exact is not null)
        {
            return Exact;
        }
        return Document.Entities.FirstOrDefault(Entity => SameId(Entity.Id, Normalized));
    }

    private WorldEditResult Success(string code, string message, WorldTransactionRecord record) =>
        new(true, code, message, record.BeforeRevision, record.AfterRevision, IsDirty, record);

    private WorldEditResult Failure(string code, string message) =>
        WorldEditResult.Failure(code, message, DocumentRevision, IsDirty);

    private WorldEditResult RevisionConflict(ulong actualExpected) => Failure("REVISION_CONFLICT",
        $"Expected document revision {actualExpected}, current revision is {DocumentRevision}");

    private WorldEditResult WrongThread() => Failure("WRONG_THREAD",
        "Authoring mutations must run on the session's editor thread");

    private bool IsOwnerThread() => Environment.CurrentManagedThreadId == _ownerThreadId;

    private void EnsureOwnerThread()
    {
        if (!IsOwnerThread()) throw new InvalidOperationException(
            "Authoring mutations must run on the session's editor thread");
    }

    private void EnsureIdle()
    {
        if (Editing)
        {
            throw new InvalidOperationException("TRANSACTION_IN_PROGRESS: Finish the current edit before saving.");
        }
    }

    private static string Serialize(WorldDocument document) =>
        document.Serialize();

    private static string NormalizeId(string? id) => id?.Trim() ?? string.Empty;
    private static string Describe(string kind) => kind switch
    {
        "reparent" => "Reparent Entity",
        "transform" => "Transform Entity",
        _ => kind,
    };
    private static bool SameId(string left, string right) =>
        string.Equals(left, right, StringComparison.OrdinalIgnoreCase);
    private static WorldLocalTransform CurrentTransform(WorldEntity entity) =>
        new(entity.Position, entity.Rotation, entity.Scale);

    private static bool IsValid(WorldLocalTransform transform) =>
        IsFinite(transform.Position) && IsFinite(transform.Rotation) && IsFinite(transform.Scale) &&
        transform.Scale.X > 0 && transform.Scale.Y > 0 && transform.Scale.Z > 0;

    private static void ApplyTransform(EntityRecord Entity, WorldLocalTransform Transform)
    {
        var State = Entity.Components.Single(Component => Component.TypeId == "engine.transform").State;
        State["Position"] = new JsonArray(Transform.Position.X, Transform.Position.Y, Transform.Position.Z);
        State["Rotation"] = new JsonArray(Transform.Rotation.X, Transform.Rotation.Y, Transform.Rotation.Z);
        State["Scale"] = new JsonArray(Transform.Scale.X, Transform.Scale.Y, Transform.Scale.Z);
    }

    private static Matrix4x4 Compose(WorldLocalTransform transform) =>
        Matrix4x4.CreateScale(transform.Scale.X, transform.Scale.Y, transform.Scale.Z) *
        Matrix4x4.CreateFromQuaternion(Quaternion.CreateFromYawPitchRoll(
            Degrees(transform.Rotation.Y), Degrees(transform.Rotation.X), Degrees(transform.Rotation.Z))) *
        Matrix4x4.CreateTranslation(transform.Position.X, transform.Position.Y, transform.Position.Z);

    private static WorldVector3 QuaternionToEuler(Quaternion value)
    {
        var sinPitch = 2 * (value.W * value.X - value.Y * value.Z);
        var pitch = MathF.Asin(Math.Clamp(sinPitch, -1, 1));
        var yaw = MathF.Atan2(2 * (value.W * value.Y + value.X * value.Z),
            1 - 2 * (value.X * value.X + value.Y * value.Y));
        var roll = MathF.Atan2(2 * (value.W * value.Z + value.X * value.Y),
            1 - 2 * (value.X * value.X + value.Z * value.Z));
        return new WorldVector3(Radians(pitch), Radians(yaw), Radians(roll));
    }

    private static bool NearlyEqual(Matrix4x4 left, Matrix4x4 right)
    {
        var a = new[] { left.M11, left.M12, left.M13, left.M14, left.M21, left.M22,
            left.M23, left.M24, left.M31, left.M32, left.M33, left.M34,
            left.M41, left.M42, left.M43, left.M44 };
        var b = new[] { right.M11, right.M12, right.M13, right.M14, right.M21, right.M22,
            right.M23, right.M24, right.M31, right.M32, right.M33, right.M34,
            right.M41, right.M42, right.M43, right.M44 };
        return a.Zip(b).All(pair => MathF.Abs(pair.First - pair.Second) <=
            MatrixTolerance * MathF.Max(1, MathF.Max(MathF.Abs(pair.First), MathF.Abs(pair.Second))));
    }

    private static bool IsFinite(WorldVector3 value) =>
        float.IsFinite(value.X) && float.IsFinite(value.Y) && float.IsFinite(value.Z);
    private static bool IsFinite(Vector3 value) =>
        float.IsFinite(value.X) && float.IsFinite(value.Y) && float.IsFinite(value.Z);
    private static bool IsFinite(Quaternion value) =>
        float.IsFinite(value.X) && float.IsFinite(value.Y) && float.IsFinite(value.Z) && float.IsFinite(value.W);
    private static float Degrees(float value) => value * MathF.PI / 180;
    private static float Radians(float value) => value * 180 / MathF.PI;
    private static WorldVector3 ToWorld(Vector3 value) => new(value.X, value.Y, value.Z);

    private sealed record DocumentState(string Json);

    private sealed record HistoryEntry(Guid TransactionId, string Kind, string? TransactionGroupId,
        DocumentState Before, DocumentState After, ulong BeforeRevision, ulong AfterRevision,
        string[] AffectedEntityIds);

    private sealed record Destination(bool Success, string ParentId, WorldEntity? Anchor,
        string Code, string Message)
    {
        public static Destination Ok(string parentId, WorldEntity? anchor) =>
            new(true, parentId, anchor, string.Empty, string.Empty);
        public static Destination Fail(string code, string message) =>
            new(false, string.Empty, null, code, message);
    }
}
