using System.Numerics;
using System.Text.Json.Nodes;

namespace SharpEngine.Components;

public enum NavSurfaceMode
{
    PlanarGrid = 0,
    NavMesh3D = 1,
}

[ComponentTypeId("engine.nav-surface"), ComponentSchemaVersion(2), DisallowMultipleComponent,
    AddComponentMenu("Navigation/Surface"), RequireComponent(typeof(TransformComponent))]
public sealed partial class NavSurfaceComponent : SharpComponent
{
    [Tooltip("Walkable rectangle on the local XZ plane, centered on the entity origin.")]
    public Vector2 Size = new(20, 20);
    public float CellSize = 1;
    public uint ObstacleMask = uint.MaxValue;
    [Tooltip("Navigation surface baking and query mode.")]
    public NavSurfaceMode Mode = NavSurfaceMode.PlanarGrid;
    [Tooltip("Maximum walkable surface slope in degrees (0, 85].")]
    public float MaxSlopeDegrees = 45f;
    [Tooltip("Default agent capsule radius used when baking 3D NavMesh clearance.")]
    public float AgentRadius = 0.3f;
    [Tooltip("Default agent capsule height used when baking 3D NavMesh headroom clearance.")]
    public float AgentHeight = 1.8f;
    [Tooltip("Maximum vertical step height traversable between adjacent spans.")]
    public float StepHeight = 0.4f;
    [Tooltip("Vertical extent of the 3D NavMesh baking volume centered on the entity origin.")]
    public float VolumeHeight = 20f;
    [Tooltip("Physics layer bitmask of static colliders contributing walkable 3D NavMesh surfaces.")]
    public uint WalkableMask = uint.MaxValue;

    public static void Validate(in GeneratedState State, ComponentDiagnosticSink Diagnostics)
    {
        if (!float.IsFinite(State.Size.X) || !float.IsFinite(State.Size.Y) || !float.IsFinite(State.CellSize) ||
            State.Size.X <= 0 || State.Size.Y <= 0 || State.CellSize <= 0)
        {
            Diagnostics.Error("NAV_GRID_SIZE", nameof(CellSize), "Surface dimensions and cell size must be positive.");
        }
        else if (Math.Ceiling(State.Size.X / State.CellSize) * Math.Ceiling(State.Size.Y / State.CellSize) > 16384)
        {
            Diagnostics.Error("NAV_GRID_BUDGET", nameof(CellSize), "A navigation surface supports at most 16384 cells.");
        }
        if (!float.IsFinite(State.MaxSlopeDegrees) || State.MaxSlopeDegrees <= 0f || State.MaxSlopeDegrees > 85f)
        {
            Diagnostics.Error("NAV_SURFACE_SLOPE", nameof(MaxSlopeDegrees), "MaxSlopeDegrees must be finite and within (0, 85].");
        }
        if (!float.IsFinite(State.AgentRadius) || State.AgentRadius <= 0f)
        {
            Diagnostics.Error("NAV_SURFACE_AGENT_SHAPE", nameof(AgentRadius), "AgentRadius must be finite and positive.");
        }
        if (!float.IsFinite(State.AgentHeight) || State.AgentHeight < 2f * State.AgentRadius)
        {
            Diagnostics.Error("NAV_SURFACE_AGENT_SHAPE", nameof(AgentHeight), "AgentHeight must be finite and at least twice AgentRadius.");
        }
        if (!float.IsFinite(State.StepHeight) || State.StepHeight < 0f)
        {
            Diagnostics.Error("NAV_SURFACE_STEP_HEIGHT", nameof(StepHeight), "StepHeight must be finite and nonnegative.");
        }
        if (!float.IsFinite(State.VolumeHeight) || State.VolumeHeight <= 0f)
        {
            Diagnostics.Error("NAV_SURFACE_VOLUME_HEIGHT", nameof(VolumeHeight), "VolumeHeight must be finite and positive.");
        }
    }

    public static JsonObject Migrate(int FromVersion, JsonObject State, IReadOnlyList<ComponentRecord> Components)
    {
        var HasV1Fields = State.ContainsKey("Size") &&
            State.ContainsKey("CellSize") &&
            State.ContainsKey("ObstacleMask");
        if (FromVersion != 1 || State.Count != 3 || !HasV1Fields)
        {
            throw new ComponentValidationException(
                "NAV_SURFACE_MIGRATION",
                "state",
                "Only complete NavSurface v1 state can migrate to v2.");
        }
        State["Mode"] = NavSurfaceMode.PlanarGrid.ToString();
        State["MaxSlopeDegrees"] = 45f;
        State["AgentRadius"] = 0.3f;
        State["AgentHeight"] = 1.8f;
        State["StepHeight"] = 0.4f;
        State["VolumeHeight"] = 20f;
        State["WalkableMask"] = uint.MaxValue;
        return State;
    }
}

public enum NavAgentStatus
{
    Idle,
    Moving,
    Arrived,
    Blocked,
    Unavailable,
}

[ComponentTypeId("engine.nav-agent"), ComponentSchemaVersion(1), DisallowMultipleComponent,
    AddComponentMenu("Navigation/Agent"), RequireComponent(typeof(TransformComponent))]
public sealed partial class NavAgentComponent : SharpComponent
{
    public NavSurfaceComponent? Surface;
    [Tooltip("World-space capsule radius; the entity origin is at its feet.")]
    public float Radius = 0.3f;
    public float Height = 1.8f;
    public float Speed = 3;
    public float StoppingDistance = 0.05f;
    public Vector3 Destination = Vector3.Zero;
    public bool HasDestination;

    public static void Validate(in GeneratedState State, ComponentDiagnosticSink Diagnostics)
    {
        if (State.Radius <= 0 || State.Height < 2 * State.Radius)
        {
            Diagnostics.Error("NAV_AGENT_SHAPE", nameof(Height), "Agent requires a positive radius and height >= 2 * radius.");
        }
        if (State.Speed < 0 || State.StoppingDistance < 0)
        {
            Diagnostics.Error("NAV_AGENT_MOVEMENT", nameof(Speed), "Speed and stopping distance must be nonnegative.");
        }
    }
}
