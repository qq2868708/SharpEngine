using System.Numerics;
using System.Text.Json.Nodes;
using SharpEngine.Assets;

namespace SharpEngine.Components;

public abstract partial class ColliderComponent : SharpComponent
{
    public Vector3 Center = Vector3.Zero;
    [Range(0, 31)] public int Layer;
    public uint CollisionMask = uint.MaxValue;
    public bool IsTrigger;
    public bool BlocksNavigation = true;

    protected static JsonObject MigrateV1ToV2(
        int FromVersion,
        JsonObject State,
        string ComponentName,
        params string[] ExtraRequiredFields)
    {
        var ExpectedCount = 4 + ExtraRequiredFields.Length;
        var HasBaseFields = State.ContainsKey("Center") &&
            State.ContainsKey("Layer") &&
            State.ContainsKey("IsTrigger") &&
            State.ContainsKey("BlocksNavigation");
        var HasExtraFields = true;
        for (var Index = 0; Index < ExtraRequiredFields.Length; Index++)
        {
            if (!State.ContainsKey(ExtraRequiredFields[Index]))
            {
                HasExtraFields = false;
                break;
            }
        }
        if (FromVersion != 1 || State.Count != ExpectedCount || !HasBaseFields || !HasExtraFields)
        {
            throw new ComponentValidationException(
                "COLLIDER_MIGRATION",
                "state",
                $"Only complete {ComponentName} v1 state can migrate to v2.");
        }
        State["CollisionMask"] = uint.MaxValue;
        return State;
    }
}

[ComponentTypeId("engine.box-collider"), ComponentSchemaVersion(2),
    AddComponentMenu("Collision/Box"), RequireComponent(typeof(TransformComponent))]
public sealed partial class BoxColliderComponent : ColliderComponent
{
    public Vector3 Size = Vector3.One;

    public static void Validate(in GeneratedState State, ComponentDiagnosticSink Diagnostics)
    {
        if (State.Size.X <= 0 || State.Size.Y <= 0 || State.Size.Z <= 0)
        {
            Diagnostics.Error("COLLIDER_SIZE", nameof(Size), "Box dimensions must be positive.");
        }
    }

    public static JsonObject Migrate(int FromVersion, JsonObject State, IReadOnlyList<ComponentRecord> Components)
    {
        return MigrateV1ToV2(FromVersion, State, "BoxCollider", "Size");
    }
}

[ComponentTypeId("engine.sphere-collider"), ComponentSchemaVersion(2),
    AddComponentMenu("Collision/Sphere"), RequireComponent(typeof(TransformComponent))]
public sealed partial class SphereColliderComponent : ColliderComponent
{
    public float Radius = 0.5f;

    public static void Validate(in GeneratedState State, ComponentDiagnosticSink Diagnostics)
    {
        if (State.Radius <= 0)
        {
            Diagnostics.Error("COLLIDER_RADIUS", nameof(Radius), "Sphere radius must be positive.");
        }
    }

    public static JsonObject Migrate(int FromVersion, JsonObject State, IReadOnlyList<ComponentRecord> Components)
    {
        return MigrateV1ToV2(FromVersion, State, "SphereCollider", "Radius");
    }
}

[ComponentTypeId("engine.capsule-collider"), ComponentSchemaVersion(2),
    AddComponentMenu("Collision/Capsule"), RequireComponent(typeof(TransformComponent))]
public sealed partial class CapsuleColliderComponent : ColliderComponent
{
    public float Radius = 0.5f;
    [Tooltip("Total local Y height, including both hemispheres.")]
    public float Height = 2;

    public static void Validate(in GeneratedState State, ComponentDiagnosticSink Diagnostics)
    {
        if (State.Radius <= 0)
        {
            Diagnostics.Error("COLLIDER_RADIUS", nameof(Radius), "Capsule radius must be positive.");
        }
        if (State.Height < 2 * State.Radius)
        {
            Diagnostics.Error("COLLIDER_HEIGHT", nameof(Height), "Capsule height must be at least twice its radius.");
        }
    }

    public static JsonObject Migrate(int FromVersion, JsonObject State, IReadOnlyList<ComponentRecord> Components)
    {
        return MigrateV1ToV2(FromVersion, State, "CapsuleCollider", "Radius", "Height");
    }
}

[ComponentTypeId("engine.mesh-collider"), ComponentSchemaVersion(1),
    AddComponentMenu("Collision/Mesh"), RequireComponent(typeof(TransformComponent))]
public sealed partial class MeshColliderComponent : ColliderComponent
{
    public AssetRef<StaticMeshAsset> Mesh;
    public bool DoubleSided = false;
}
