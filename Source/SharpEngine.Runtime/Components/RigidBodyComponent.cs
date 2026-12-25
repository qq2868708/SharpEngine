using System.Numerics;
using System.Text.Json.Nodes;
using SharpEngine.Physics;

namespace SharpEngine.Components;

public sealed class RigidBodyFrameState : ComponentFrameState
{
    private readonly JsonObject State;

    internal RigidBodyFrameState(JsonObject State)
    {
        this.State = (JsonObject)State.DeepClone();
    }

    public override JsonObject ToJson()
    {
        return (JsonObject)State.DeepClone();
    }
}

[ComponentTypeId("engine.rigid-body"), ComponentSchemaVersion(2), DisallowMultipleComponent,
    AddComponentMenu("Physics/Rigid Body"), RequireComponent(typeof(TransformComponent))]
public sealed partial class RigidBodyComponent : SharpComponent
{
    public RigidBodyType BodyType = RigidBodyType.Dynamic;
    [Range(0.001, 100000)] public float Mass = 1.0f;
    [Range(0, 100)] public float LinearDamping = 0.05f;
    [Range(0, 100)] public float AngularDamping = 0.05f;
    [Range(-10, 10)] public float GravityScale = 1.0f;
    public bool UseGravity = true;
    [Range(0, 1)] public float Restitution = 0.0f;
    [Range(0, 10)] public float Friction = 0.5f;
    public bool FreezePositionX;
    public bool FreezePositionY;
    public bool FreezePositionZ;
    public bool FreezeRotationX;
    public bool FreezeRotationY;
    public bool FreezeRotationZ;
    public bool EnableCcd = false;

    private Vector3 LinearVelocityValue;
    private Vector3 AngularVelocityValue;
    private Vector3 PendingForceValue;
    private Vector3 PendingTorqueValue;
    private bool IsSleepingValue;
    private float SleepTimerValue;
    private bool IsYieldingToAuthorityValue;
    private PhysicsBodyStatus StatusValue;
    private string DiagnosticCodeValue = "PHYSICS_ACTIVE";
    private bool ForceWakeValue;
    private bool HasExplicitKinematicVelocityValue;
    private bool HasExplicitKinematicAngularVelocityValue;

    public Vector3 LinearVelocity
    {
        get
        {
            return LinearVelocityValue;
        }
    }

    public Vector3 AngularVelocity
    {
        get
        {
            return AngularVelocityValue;
        }
    }

    public bool IsSleeping
    {
        get
        {
            return IsSleepingValue;
        }
    }

    public bool IsYieldingToAuthority
    {
        get
        {
            return IsYieldingToAuthorityValue;
        }
    }

    public PhysicsBodyStatus Status
    {
        get
        {
            return StatusValue;
        }
    }

    public string DiagnosticCode
    {
        get
        {
            return DiagnosticCodeValue;
        }
    }

    internal Vector3 PendingForce
    {
        get
        {
            return PendingForceValue;
        }
    }

    internal Vector3 PendingTorque
    {
        get
        {
            return PendingTorqueValue;
        }
    }

    internal float SleepTimer
    {
        get
        {
            return SleepTimerValue;
        }
    }

    internal bool HasExplicitKinematicVelocity
    {
        get
        {
            return HasExplicitKinematicVelocityValue;
        }
    }

    internal bool HasExplicitKinematicAngularVelocity
    {
        get
        {
            return HasExplicitKinematicAngularVelocityValue;
        }
    }

    public static void Validate(in GeneratedState State, ComponentDiagnosticSink Diagnostics)
    {
        if (!float.IsFinite(State.Mass) || State.Mass <= 0f)
        {
            Diagnostics.Error("PHYSICS_MASS_INVALID", nameof(Mass), "RigidBody mass must be finite and positive.");
        }
        if (!float.IsFinite(State.LinearDamping) || State.LinearDamping < 0f)
        {
            Diagnostics.Error("PHYSICS_DAMPING_INVALID", nameof(LinearDamping), "RigidBody linear damping must be finite and non-negative.");
        }
        if (!float.IsFinite(State.AngularDamping) || State.AngularDamping < 0f)
        {
            Diagnostics.Error("PHYSICS_DAMPING_INVALID", nameof(AngularDamping), "RigidBody angular damping must be finite and non-negative.");
        }
        if (!float.IsFinite(State.Restitution) || State.Restitution < 0f || State.Restitution > 1f)
        {
            Diagnostics.Error("PHYSICS_RESTITUTION_INVALID", nameof(Restitution), "RigidBody restitution must be finite and within [0, 1].");
        }
        if (!float.IsFinite(State.Friction) || State.Friction < 0f)
        {
            Diagnostics.Error("PHYSICS_FRICTION_INVALID", nameof(Friction), "RigidBody friction must be finite and non-negative.");
        }
        if (!float.IsFinite(State.GravityScale))
        {
            Diagnostics.Error("PHYSICS_GRAVITY_SCALE_INVALID", nameof(GravityScale), "RigidBody gravity scale must be finite.");
        }
    }

    public static JsonObject Migrate(int FromVersion, JsonObject State, IReadOnlyList<ComponentRecord> Components)
    {
        var HasAllV1Fields = State.ContainsKey("BodyType") &&
            State.ContainsKey("Mass") &&
            State.ContainsKey("LinearDamping") &&
            State.ContainsKey("AngularDamping") &&
            State.ContainsKey("GravityScale") &&
            State.ContainsKey("UseGravity") &&
            State.ContainsKey("Restitution") &&
            State.ContainsKey("Friction") &&
            State.ContainsKey("FreezePositionX") &&
            State.ContainsKey("FreezePositionY") &&
            State.ContainsKey("FreezePositionZ") &&
            State.ContainsKey("FreezeRotationX") &&
            State.ContainsKey("FreezeRotationY") &&
            State.ContainsKey("FreezeRotationZ");
        if (FromVersion != 1 || State.Count != 14 || !HasAllV1Fields)
        {
            throw new ComponentValidationException(
                "RIGID_BODY_MIGRATION",
                "state",
                "Only complete RigidBody v1 state can migrate to v2.");
        }
        State["EnableCcd"] = false;
        return State;
    }

    public void SetVelocity(Vector3 Velocity)
    {
        EnsureReady();
        EnsureFinite(Velocity, nameof(Velocity));
        if (BodyType == RigidBodyType.Static)
        {
            return;
        }
        if (BodyType == RigidBodyType.Dynamic)
        {
            LinearVelocityValue = ApplyFreezePosition(Velocity);
        }
        else
        {
            LinearVelocityValue = Velocity;
            HasExplicitKinematicVelocityValue = true;
        }
        if (Velocity != Vector3.Zero)
        {
            IsSleepingValue = false;
            SleepTimerValue = 0f;
            ForceWakeValue = true;
        }
    }

    public void SetAngularVelocity(Vector3 AngularVelocity)
    {
        EnsureReady();
        EnsureFinite(AngularVelocity, nameof(AngularVelocity));
        if (BodyType == RigidBodyType.Static)
        {
            return;
        }
        if (BodyType == RigidBodyType.Dynamic)
        {
            AngularVelocityValue = ApplyFreezeRotation(AngularVelocity);
        }
        else
        {
            AngularVelocityValue = AngularVelocity;
            HasExplicitKinematicAngularVelocityValue = true;
        }
        if (AngularVelocity != Vector3.Zero)
        {
            IsSleepingValue = false;
            SleepTimerValue = 0f;
            ForceWakeValue = true;
        }
    }

    public void AddForce(Vector3 Force)
    {
        EnsureReady();
        EnsureFinite(Force, nameof(Force));
        if (BodyType != RigidBodyType.Dynamic)
        {
            return;
        }
        PendingForceValue += Force;
        if (Force != Vector3.Zero)
        {
            IsSleepingValue = false;
            SleepTimerValue = 0f;
            ForceWakeValue = true;
        }
    }

    public void AddImpulse(Vector3 Impulse)
    {
        EnsureReady();
        EnsureFinite(Impulse, nameof(Impulse));
        if (BodyType != RigidBodyType.Dynamic)
        {
            return;
        }
        var SafeMass = MathF.Max(Mass, 0.001f);
        LinearVelocityValue += ApplyFreezePosition(Impulse / SafeMass);
        if (Impulse != Vector3.Zero)
        {
            IsSleepingValue = false;
            SleepTimerValue = 0f;
            ForceWakeValue = true;
        }
    }

    public void AddTorque(Vector3 Torque)
    {
        EnsureReady();
        EnsureFinite(Torque, nameof(Torque));
        if (BodyType != RigidBodyType.Dynamic)
        {
            return;
        }
        PendingTorqueValue += Torque;
        if (Torque != Vector3.Zero)
        {
            IsSleepingValue = false;
            SleepTimerValue = 0f;
            ForceWakeValue = true;
        }
    }

    public void WakeUp()
    {
        EnsureReady();
        IsSleepingValue = false;
        SleepTimerValue = 0f;
        ForceWakeValue = true;
    }

    protected override void OnInitialize()
    {
        ResetStatusForBodyType();
    }

    protected override void OnEnable()
    {
        ResetStatusForBodyType();
    }

    protected override void OnDisable()
    {
        ResetDisabledTransientState();
    }

    protected override void OnUninitialize()
    {
        ResetDisabledTransientState();
    }

    protected internal override ComponentFrameState CaptureFrameState()
    {
        return new RigidBodyFrameState(new JsonObject
        {
            ["schemaVersion"] = 1,
            ["entityId"] = Entity.EntityId,
            ["componentId"] = ComponentId,
            ["bodyType"] = BodyType.ToString(),
            ["status"] = StatusValue.ToString(),
            ["code"] = DiagnosticCodeValue,
            ["linearVelocity"] = new JsonArray(LinearVelocityValue.X, LinearVelocityValue.Y, LinearVelocityValue.Z),
            ["angularVelocity"] = new JsonArray(AngularVelocityValue.X, AngularVelocityValue.Y, AngularVelocityValue.Z),
            ["isSleeping"] = IsSleepingValue,
        });
    }

    internal bool ConsumeForceWake()
    {
        var Result = ForceWakeValue;
        ForceWakeValue = false;
        return Result;
    }

    internal void ClearAccumulatedForces()
    {
        PendingForceValue = Vector3.Zero;
        PendingTorqueValue = Vector3.Zero;
    }

    internal void ClearExplicitKinematicVelocity()
    {
        HasExplicitKinematicVelocityValue = false;
    }

    internal void ClearExplicitKinematicAngularVelocity()
    {
        HasExplicitKinematicAngularVelocityValue = false;
    }

    internal void ApplyStepOutput(
        Vector3 LinearVelocity,
        Vector3 AngularVelocity,
        bool IsSleeping,
        float SleepTimer,
        PhysicsBodyStatus Status,
        string Code,
        bool IsYielding)
    {
        LinearVelocityValue = LinearVelocity;
        AngularVelocityValue = AngularVelocity;
        IsSleepingValue = IsSleeping;
        SleepTimerValue = SleepTimer;
        StatusValue = Status;
        DiagnosticCodeValue = Code;
        IsYieldingToAuthorityValue = IsYielding;
    }

    internal void ApplyInvalidState(PhysicsBodyStatus Status, string Code)
    {
        LinearVelocityValue = Vector3.Zero;
        AngularVelocityValue = Vector3.Zero;
        PendingForceValue = Vector3.Zero;
        PendingTorqueValue = Vector3.Zero;
        IsSleepingValue = false;
        SleepTimerValue = 0f;
        StatusValue = Status;
        DiagnosticCodeValue = Code;
    }

    private void ResetStatusForBodyType()
    {
        StatusValue = DefaultStatusForBodyType(BodyType);
        DiagnosticCodeValue = DefaultCodeForBodyType(BodyType);
        IsYieldingToAuthorityValue = false;
    }

    private void ResetDisabledTransientState()
    {
        LinearVelocityValue = Vector3.Zero;
        AngularVelocityValue = Vector3.Zero;
        PendingForceValue = Vector3.Zero;
        PendingTorqueValue = Vector3.Zero;
        SleepTimerValue = 0f;
        IsSleepingValue = false;
        IsYieldingToAuthorityValue = false;
        ForceWakeValue = false;
        HasExplicitKinematicVelocityValue = false;
        HasExplicitKinematicAngularVelocityValue = false;
        StatusValue = PhysicsBodyStatus.Disabled;
        DiagnosticCodeValue = "PHYSICS_DISABLED";
    }

    private Vector3 ApplyFreezePosition(Vector3 Value)
    {
        return new Vector3(
            FreezePositionX ? 0f : Value.X,
            FreezePositionY ? 0f : Value.Y,
            FreezePositionZ ? 0f : Value.Z);
    }

    private Vector3 ApplyFreezeRotation(Vector3 Value)
    {
        return new Vector3(
            FreezeRotationX ? 0f : Value.X,
            FreezeRotationY ? 0f : Value.Y,
            FreezeRotationZ ? 0f : Value.Z);
    }

    private void EnsureReady()
    {
        if (!IsAlive)
        {
            throw new InvalidOperationException("RigidBodyComponent is not alive.");
        }
        World.CheckThread();
    }

    private static void EnsureFinite(Vector3 Value, string ParameterName)
    {
        if (!float.IsFinite(Value.X) || !float.IsFinite(Value.Y) || !float.IsFinite(Value.Z))
        {
            throw new ArgumentOutOfRangeException(ParameterName, "Physics vector values must be finite.");
        }
    }

    internal static PhysicsBodyStatus DefaultStatusForBodyType(RigidBodyType Type)
    {
        return PhysicsBodyStatus.Active;
    }

    internal static string DefaultCodeForBodyType(RigidBodyType Type)
    {
        return Type switch
        {
            RigidBodyType.Dynamic => "PHYSICS_ACTIVE",
            RigidBodyType.Kinematic => "PHYSICS_KINEMATIC",
            RigidBodyType.Static => "PHYSICS_STATIC",
            _ => "PHYSICS_ACTIVE",
        };
    }
}
