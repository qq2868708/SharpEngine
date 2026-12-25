using System.Numerics;
using System.Text.Json.Nodes;

namespace SharpEngine.Physics;

public enum RigidBodyType
{
    Dynamic = 0,
    Kinematic = 1,
    Static = 2,
}

public enum PhysicsBodyStatus
{
    Active = 0,
    Sleeping = 1,
    Disabled = 2,
    SuspendedAuthority = 3,
    InvalidTransform = 4,
}

public static class PhysicsSettings
{
    public static readonly Vector3 DefaultGravity = new(0f, -9.81f, 0f);
    public const int SolverVelocityIterations = 8;
    public const float PositionalCorrectionFactor = 0.4f;
    public const float PenetrationSlop = 0.005f;
    public const float MaxPositionalCorrection = 0.2f;
    public const float RestitutionVelocityThreshold = 1.0f;
    public const float SleepLinearVelocityThreshold = 0.05f;
    public const float SleepAngularVelocityThreshold = 0.05f;
    public const float SleepTimeThreshold = 0.5f;
    public const float MinimumMass = 0.001f;
    public const float DefaultStaticFriction = 0.5f;
    public const float DefaultStaticRestitution = 0.0f;
}

/// <summary>
/// Delivered contact event from one entity's perspective: <see cref="Normal"/> points from Other toward Self,
/// and <see cref="RelativeVelocity"/> equals SelfVelocity minus OtherVelocity at impact.
/// </summary>
public readonly record struct CollisionEvent(
    string SelfEntityId,
    string SelfColliderId,
    string OtherEntityId,
    string OtherColliderId,
    Vector3 ContactPoint,
    Vector3 Normal,
    float PenetrationDepth,
    Vector3 RelativeVelocity,
    float NormalImpulse);

public readonly record struct TriggerEvent(
    string SelfEntityId,
    string SelfColliderId,
    string OtherEntityId,
    string OtherColliderId,
    bool SelfIsTrigger,
    bool OtherIsTrigger);

public sealed record PhysicsBodyObservation(
    string EntityId,
    string ComponentId,
    RigidBodyType DeclaredBodyType,
    RigidBodyType EffectiveBodyType,
    PhysicsBodyStatus Status,
    string Code,
    Vector3 Position,
    Quaternion Orientation,
    Vector3 LinearVelocity,
    Vector3 AngularVelocity,
    float Mass,
    bool IsSleeping,
    bool IsYieldingToAuthority);

/// <summary>Canonical solid contact observation where <see cref="Normal"/> points from A toward B.</summary>
public sealed record PhysicsContactObservation(
    string EntityIdA,
    string ColliderIdA,
    string EntityIdB,
    string ColliderIdB,
    Vector3 Point,
    Vector3 Normal,
    float PenetrationDepth,
    Vector3 RelativeVelocity,
    float NormalImpulse);

public sealed record PhysicsTriggerObservation(
    string EntityIdA,
    string ColliderIdA,
    string EntityIdB,
    string ColliderIdB,
    bool IsTriggerA,
    bool IsTriggerB);

public sealed record PhysicsDiagnostic(
    string Code,
    string? EntityId,
    string? ComponentId,
    string Message);

/// <summary>Immutable, derived runtime physics view for one committed runtime revision.</summary>
public sealed class PhysicsSnapshot
{
    private readonly PhysicsLayerMatrix LayerMatrixValue;

    public ulong Revision
    {
        get;
    }

    public Vector3 Gravity
    {
        get;
    }

    public PhysicsLayerMatrix LayerMatrix
    {
        get
        {
            return LayerMatrixValue.Clone();
        }
    }

    public IReadOnlyList<PhysicsBodyObservation> Bodies
    {
        get;
    }

    public IReadOnlyList<PhysicsContactObservation> Contacts
    {
        get;
    }

    public IReadOnlyList<PhysicsTriggerObservation> Triggers
    {
        get;
    }

    public IReadOnlyList<PhysicsDiagnostic> Diagnostics
    {
        get;
    }

    internal PhysicsSnapshot(
        ulong Revision,
        Vector3 Gravity,
        IReadOnlyList<PhysicsBodyObservation> Bodies,
        IReadOnlyList<PhysicsContactObservation> Contacts,
        IReadOnlyList<PhysicsTriggerObservation> Triggers,
        IReadOnlyList<PhysicsDiagnostic> Diagnostics,
        PhysicsLayerMatrix? LayerMatrix = null)
    {
        this.Revision = Revision;
        this.Gravity = Gravity;
        this.Bodies = Bodies;
        this.Contacts = Contacts;
        this.Triggers = Triggers;
        this.Diagnostics = Diagnostics;
        LayerMatrixValue = LayerMatrix is null ? PhysicsLayerMatrix.CreateDefault() : LayerMatrix.Clone();
    }

    internal static PhysicsSnapshot Empty(ulong Revision, Vector3 Gravity)
    {
        return new PhysicsSnapshot(
            Revision,
            Gravity,
            Array.Empty<PhysicsBodyObservation>(),
            Array.Empty<PhysicsContactObservation>(),
            Array.Empty<PhysicsTriggerObservation>(),
            Array.Empty<PhysicsDiagnostic>(),
            PhysicsLayerMatrix.CreateDefault());
    }

    public JsonObject ToJson()
    {
        var BodyNodes = new JsonArray();
        for (var Index = 0; Index < Bodies.Count; Index++)
        {
            var Body = Bodies[Index];
            BodyNodes.Add(new JsonObject
            {
                ["entityId"] = Body.EntityId,
                ["componentId"] = Body.ComponentId,
                ["declaredBodyType"] = Body.DeclaredBodyType.ToString(),
                ["effectiveBodyType"] = Body.EffectiveBodyType.ToString(),
                ["status"] = Body.Status.ToString(),
                ["code"] = Body.Code,
                ["position"] = VectorToJson(Body.Position),
                ["orientation"] = QuaternionToJson(Body.Orientation),
                ["linearVelocity"] = VectorToJson(Body.LinearVelocity),
                ["angularVelocity"] = VectorToJson(Body.AngularVelocity),
                ["mass"] = Body.Mass,
                ["isSleeping"] = Body.IsSleeping,
                ["isYieldingToAuthority"] = Body.IsYieldingToAuthority,
            });
        }

        var ContactNodes = new JsonArray();
        for (var Index = 0; Index < Contacts.Count; Index++)
        {
            var Contact = Contacts[Index];
            ContactNodes.Add(new JsonObject
            {
                ["entityIdA"] = Contact.EntityIdA,
                ["colliderIdA"] = Contact.ColliderIdA,
                ["entityIdB"] = Contact.EntityIdB,
                ["colliderIdB"] = Contact.ColliderIdB,
                ["point"] = VectorToJson(Contact.Point),
                ["normal"] = VectorToJson(Contact.Normal),
                ["penetrationDepth"] = Contact.PenetrationDepth,
                ["relativeVelocity"] = VectorToJson(Contact.RelativeVelocity),
                ["normalImpulse"] = Contact.NormalImpulse,
            });
        }

        var TriggerNodes = new JsonArray();
        for (var Index = 0; Index < Triggers.Count; Index++)
        {
            var Trigger = Triggers[Index];
            TriggerNodes.Add(new JsonObject
            {
                ["entityIdA"] = Trigger.EntityIdA,
                ["colliderIdA"] = Trigger.ColliderIdA,
                ["entityIdB"] = Trigger.EntityIdB,
                ["colliderIdB"] = Trigger.ColliderIdB,
                ["isTriggerA"] = Trigger.IsTriggerA,
                ["isTriggerB"] = Trigger.IsTriggerB,
            });
        }

        var DiagnosticNodes = new JsonArray();
        for (var Index = 0; Index < Diagnostics.Count; Index++)
        {
            var Diagnostic = Diagnostics[Index];
            DiagnosticNodes.Add(new JsonObject
            {
                ["code"] = Diagnostic.Code,
                ["entityId"] = Diagnostic.EntityId,
                ["componentId"] = Diagnostic.ComponentId,
                ["message"] = Diagnostic.Message,
            });
        }

        return new JsonObject
        {
            ["schemaVersion"] = 1,
            ["context"] = "runtime",
            ["revision"] = Revision,
            ["gravity"] = VectorToJson(Gravity),
            ["layerMatrix"] = LayerMatrixValue.ToJson(),
            ["bodies"] = BodyNodes,
            ["contacts"] = ContactNodes,
            ["triggers"] = TriggerNodes,
            ["diagnostics"] = DiagnosticNodes,
        };
    }

    private static JsonArray VectorToJson(Vector3 Value)
    {
        return new JsonArray(Value.X, Value.Y, Value.Z);
    }

    private static JsonArray QuaternionToJson(Quaternion Value)
    {
        return new JsonArray(Value.X, Value.Y, Value.Z, Value.W);
    }
}

internal readonly record struct PhysicsPairKey(string ColliderIdA, string ColliderIdB) : IComparable<PhysicsPairKey>
{
    public static PhysicsPairKey Create(string FirstColliderId, string SecondColliderId)
    {
        var Order = string.CompareOrdinal(FirstColliderId, SecondColliderId);
        if (Order <= 0)
        {
            return new PhysicsPairKey(FirstColliderId, SecondColliderId);
        }
        return new PhysicsPairKey(SecondColliderId, FirstColliderId);
    }

    public int CompareTo(PhysicsPairKey Other)
    {
        var FirstComparison = string.CompareOrdinal(ColliderIdA, Other.ColliderIdA);
        if (FirstComparison != 0)
        {
            return FirstComparison;
        }
        return string.CompareOrdinal(ColliderIdB, Other.ColliderIdB);
    }
}

internal sealed record PhysicsBodyInput(
    string EntityId,
    string? ComponentId,
    RigidBodyType EffectiveBodyType,
    RigidBodyType DeclaredBodyType,
    PhysicsBodyStatus InitialStatus,
    string InitialCode,
    Vector3 Position,
    Quaternion Orientation,
    Vector3 LinearVelocity,
    Vector3 AngularVelocity,
    Vector3 PendingForce,
    Vector3 PendingTorque,
    float Mass,
    float LinearDamping,
    float AngularDamping,
    float GravityScale,
    bool UseGravity,
    float Restitution,
    float Friction,
    bool FreezePositionX,
    bool FreezePositionY,
    bool FreezePositionZ,
    bool FreezeRotationX,
    bool FreezeRotationY,
    bool FreezeRotationZ,
    bool IsSleeping,
    float SleepTimer,
    bool ForceWake,
    bool EnableCcd = false);

internal sealed record PhysicsColliderInput(
    string EntityId,
    string ColliderId,
    string TypeId,
    Matrix4x4 WorldMatrix,
    Vector3 Center,
    Vector3 Size,
    float Radius,
    float Height,
    int Layer,
    bool IsTrigger,
    uint CollisionMask = uint.MaxValue,
    PhysicsMeshBvh? MeshBvh = null,
    bool DoubleSided = false);

internal sealed record PhysicsStepInput(
    float DeltaSeconds,
    Vector3 Gravity,
    IReadOnlyList<PhysicsBodyInput> Bodies,
    IReadOnlyList<PhysicsColliderInput> Colliders,
    PhysicsLayerMatrix? LayerMatrix = null);

internal sealed record PhysicsBodyOutput(
    string EntityId,
    string? ComponentId,
    Vector3 Position,
    Quaternion Orientation,
    bool OrientationChanged,
    Vector3 LinearVelocity,
    Vector3 AngularVelocity,
    bool IsSleeping,
    float SleepTimer,
    PhysicsBodyStatus Status,
    string Code);

/// <summary>
/// Canonical solid contact output for one collider pair.
/// <see cref="Normal"/> points from A toward B, and <see cref="RelativeVelocityAtoB"/> is pre-solve VelB minus VelA at contact.
/// </summary>
internal sealed record PhysicsContactOutput(
    PhysicsPairKey Pair,
    string EntityIdA,
    string EntityIdB,
    Vector3 Point,
    Vector3 Normal,
    float PenetrationDepth,
    Vector3 RelativeVelocityAtoB,
    float NormalImpulse);

internal sealed record PhysicsTriggerOutput(
    PhysicsPairKey Pair,
    string EntityIdA,
    string EntityIdB,
    bool IsTriggerA,
    bool IsTriggerB);

internal sealed record PhysicsStepOutput(
    IReadOnlyList<PhysicsBodyOutput> Bodies,
    IReadOnlyList<PhysicsContactOutput> Contacts,
    IReadOnlyList<PhysicsTriggerOutput> Triggers,
    IReadOnlyList<PhysicsDiagnostic> Diagnostics);
