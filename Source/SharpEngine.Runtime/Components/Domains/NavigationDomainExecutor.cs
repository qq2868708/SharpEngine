using System.Numerics;
using System.Text.Json.Nodes;
using SharpEngine.Mathematics;
using SharpEngine.Spatial;

namespace SharpEngine.Components.Domains;

/// <summary>Owns runtime pathfinding state, spatial collision/navigation snapshots, and fixed-step navigation execution.</summary>
internal sealed class NavigationDomainExecutor : RuntimeWorldDomainExecutorBase
{
    // Reconstructable path caches belong to this runtime world and never enter scene data.
    private readonly Dictionary<string, AgentPathState> AgentPaths = new(StringComparer.Ordinal);

    public override string DomainId
    {
        get
        {
            return "navigation";
        }
    }

    public NavigationDomainExecutor(IRuntimeWorldDomainHost Host)
        : base(Host)
    {
    }

    public CollisionSnapshot BuildCollisionSnapshot()
    {
        return new CollisionSnapshot(
            new SpatialScene(Host.SnapshotScene(), Host.Registry, Host.Assets),
            Host.Revision,
            Host.PhysicsLayerMatrix);
    }

    public NavigationSnapshot BuildNavigationSnapshot()
    {
        var Scene = new SpatialScene(Host.SnapshotScene(), Host.Registry, Host.Assets);
        var Observations = new List<NavAgentObservation>();
        foreach (var Entity in Scene.Data.Entities)
        {
            var LiveEntity = Host.FindEntity(Entity.EntityId);
            foreach (var Component in Entity.Components.Where(Component => Component.TypeId == "engine.nav-agent"))
            {
                var Position = Scene.Matrices[Entity.EntityId].Translation;
                var Active = Component.Enabled &&
                    Scene.Active.Contains(Entity.EntityId) &&
                    Component.State["HasDestination"]!.GetValue<bool>();
                var BlockedByAuthority = HasBlockingMovementAuthority(Entity, LiveEntity, Host.Registry);
                if (Active && BlockedByAuthority)
                {
                    Observations.Add(new NavAgentObservation(
                        Entity.EntityId,
                        Component.ComponentId,
                        NavAgentStatus.Unavailable,
                        "NAV_MOVEMENT_AUTHORITY",
                        Position,
                        Vector3.Zero,
                        0,
                        Array.Empty<Vector3>()));
                    continue;
                }
                var Found = AgentPaths.TryGetValue(Component.ComponentId, out var State);
                if (Active &&
                    Found &&
                    State!.CommittedConfiguration == Configuration(Component.State) &&
                    Vector3.DistanceSquared(State.Position, Position) <= 1e-8f)
                {
                    Observations.Add(State.Observation(Entity.EntityId, Component.ComponentId, Position));
                }
                else
                {
                    Observations.Add(new NavAgentObservation(
                        Entity.EntityId,
                        Component.ComponentId,
                        Active ? NavAgentStatus.Unavailable : NavAgentStatus.Idle,
                        Active ? "NAV_PATH_PENDING" : "NAV_IDLE",
                        Position,
                        Vector3.Zero,
                        0,
                        Array.Empty<Vector3>()));
                }
            }
        }
        return new NavigationSnapshot(
            Scene,
            Host.Revision,
            Array.AsReadOnly(Observations.OrderBy(Agent => Agent.ComponentId, StringComparer.Ordinal).ToArray()));
    }

    public override void OnFixedPostUpdate(in RuntimeWorldDomainContext Context)
    {
        AdvanceNavigation(Context.DeltaSeconds, Context.ActiveComponents.OfType<NavAgentComponent>());
    }

    public override void OnPostFinalize(in RuntimeWorldDomainContext Context)
    {
        SyncDrivenNavigationPositions();
    }

    public override void OnDispose()
    {
        AgentPaths.Clear();
    }

    public void SyncDrivenNavigationPositions()
    {
        foreach (var Pair in AgentPaths)
        {
            var State = Pair.Value;
            if (!State.DrivenByMovementAuthority)
            {
                continue;
            }
            var Component = Host.FindComponent(Pair.Key) as NavAgentComponent;
            if (Component is null || !Component.IsAlive || !Component.EffectiveEnabled)
            {
                continue;
            }
            var Position = LiveMatrix(Component.Entity).Translation;
            State.Position = Position;
            var CornerTolerance = MathF.Max(0.15f, MathF.Max(State.StoppingDistance, Component.Radius * 0.5f));
            while (State.Next < State.Path.Length - 1 &&
                Vector3.Distance(Position, State.Path[State.Next]) <= CornerTolerance)
            {
                State.Next++;
            }
            if (State.Path.Length >= 2)
            {
                var Remaining = State.Distance(Position);
                State.RemainingDistance = Remaining;
                if (Remaining <= State.StoppingDistance + 0.0001f)
                {
                    State.Status = NavAgentStatus.Arrived;
                    State.Code = "NAV_ARRIVED";
                    State.Velocity = Vector3.Zero;
                }
            }
        }
    }

    private static string Configuration(JsonObject State) { return State.ToJsonString(); }

    private void AdvanceNavigation(float DeltaSeconds, IEnumerable<NavAgentComponent> Eligible)
    {
        var Agents = Eligible.OrderBy(Agent => Agent.ComponentId, StringComparer.Ordinal).ToArray();
        if (Agents.Length == 0)
        {
            AgentPaths.Clear();
            return;
        }
        var Scene = new SpatialScene(Host.CaptureScene(), Host.Registry, Host.Assets);
        NavigationSnapshot Navigation;
        try
        {
            Navigation = new NavigationSnapshot(Scene, Host.Revision, Array.Empty<NavAgentObservation>());
        }
        catch (Exception Error)
        {
            Host.ReportDiagnostic("NAVIGATION_GEOMETRY_INVALID", "", "Navigation", Error);
            AgentPaths.Clear();
            return;
        }
        var Changes = new List<(SharpEntity Entity, Vector3 Position)>();
        var LiveIds = Agents.Select(Agent => Agent.ComponentId).ToHashSet(StringComparer.Ordinal);
        foreach (var Id in AgentPaths.Keys.Where(Id => !LiveIds.Contains(Id)).ToArray())
        {
            AgentPaths.Remove(Id);
        }
        foreach (var Agent in Agents)
        {
            var Position = Scene.Matrices[Agent.Entity.EntityId].Translation;
            var State = AgentPaths.GetValueOrDefault(Agent.ComponentId) ?? new AgentPathState();
            AgentPaths[Agent.ComponentId] = State;
            try
            {
                var ConfigurationState = Host.Registry.Read(Agent);
                Host.Registry.ValidateState(Host.Registry.Get(typeof(NavAgentComponent)), ConfigurationState);
                State.CommittedConfiguration = Configuration(ConfigurationState);
                var AcceptsNavigation = TryGetNavigationAuthorities(Agent.Entity, out var NavigationAuthorities, out var HasAnyAuthority);
                if (HasAnyAuthority && !AcceptsNavigation)
                {
                    ClearEntityNavigationAuthorities(Agent.Entity);
                    State.Reset(Position, NavAgentStatus.Unavailable, "NAV_MOVEMENT_AUTHORITY");
                    Host.ReportNoteOnce(
                        "NAV_MOVEMENT_AUTHORITY",
                        Agent.ComponentId,
                        "NavAgent movement is suspended while a movement authority owns this entity.");
                    continue;
                }
                if (AcceptsNavigation)
                {
                    AdvanceDrivenAgent(Agent, State, Position, DeltaSeconds, Navigation, NavigationAuthorities);
                    continue;
                }
                if (State.DrivenByMovementAuthority)
                {
                    // Force replan when transitioning back from authority-driven movement.
                    State.Key = "";
                    State.DrivenByMovementAuthority = false;
                }
                if (!Agent.HasDestination)
                {
                    State.Reset(Position, NavAgentStatus.Idle, "NAV_IDLE");
                    continue;
                }
                var Planner = Navigation.CreatePlanner(Agent.Surface?.ComponentId ?? "", Agent.Radius, Agent.Height, Agent.Entity.EntityId);
                var Key = State.CommittedConfiguration + Planner.Fingerprint;
                if (State.Key != Key || Vector3.DistanceSquared(State.Position, Position) > 1e-8f)
                {
                    var Path = Planner.FindPath(Position, Agent.Destination);
                    var Status = Path.Success
                        ? NavAgentStatus.Moving
                        : Path.Code is "NAV_SURFACE_UNAVAILABLE" or "NAV_SURFACE_MUST_BE_HORIZONTAL" or "NAV_MESH_EMPTY"
                            ? NavAgentStatus.Unavailable
                            : NavAgentStatus.Blocked;
                    State.Reset(Position, Status, Path.Code);
                    State.Key = Key;
                    State.Path = Path.Points.ToArray();
                    State.Next = 1;
                }
                if (State.Path.Length < 2)
                {
                    continue;
                }
                var Remaining = State.Distance(Position);
                var Budget = MathF.Min(Agent.Speed * DeltaSeconds, MathF.Max(0, Remaining - Agent.StoppingDistance));
                var NextPosition = Position;
                while (Budget > 0 && State.Next < State.Path.Length)
                {
                    var Target = State.Path[State.Next];
                    var Distance = Vector3.Distance(NextPosition, Target);
                    if (Distance <= Budget)
                    {
                        NextPosition = Target;
                        State.Next++;
                        // Stop at the corner for this step, so the committed
                        // straight movement segment cannot cut across a bend.
                        Budget = 0;
                    }
                    else
                    {
                        NextPosition += (Target - NextPosition) * (Budget / Distance);
                        Budget = 0;
                    }
                }
                if (Planner.IsNavMesh3D)
                {
                    var SnapRange = MathF.Max(0.5f, Planner.StepHeight + 0.1f);
                    var SurfaceHit = Planner.SampleSurfacePosition(NextPosition, SnapRange);
                    if (SurfaceHit is not null)
                    {
                        var HorizDx = SurfaceHit.Position.X - NextPosition.X;
                        var HorizDz = SurfaceHit.Position.Z - NextPosition.Z;
                        if (HorizDx * HorizDx + HorizDz * HorizDz <= 0.0025f)
                        {
                            NextPosition = new Vector3(NextPosition.X, SurfaceHit.Position.Y, NextPosition.Z);
                        }
                    }
                }
                State.Position = NextPosition;
                State.Velocity = (NextPosition - Position) / DeltaSeconds;
                State.RemainingDistance = State.Distance(NextPosition);
                State.Status = State.RemainingDistance <= Agent.StoppingDistance + 0.0001f
                    ? NavAgentStatus.Arrived
                    : NavAgentStatus.Moving;
                State.Code = State.Status == NavAgentStatus.Arrived ? "NAV_ARRIVED" : "NAV_MOVING";
                Changes.Add((Agent.Entity, NextPosition));
            }
            catch (Exception Error)
            {
                State.Reset(Position, NavAgentStatus.Unavailable, "NAVIGATION_FAILED");
                Host.ReportDiagnostic("NAVIGATION_FAILED", Agent.ComponentId, "Navigation", Error);
            }
        }
        // Every agent observes the same phase input; commit moves only after planning all agents.
        foreach (var Change in Changes.OrderBy(Change => RuntimeWorldDomainHierarchy.GetEntityDepth(Change.Entity)))
        {
            var ParentMatrix = Change.Entity.Parent is null ? Matrix4x4.Identity : LiveMatrix(Change.Entity.Parent);
            var Invertible = Matrix4x4.Invert(ParentMatrix, out var InverseParent);
            if (!Invertible)
            {
                throw new InvalidOperationException("NAV_PARENT_TRANSFORM: parent matrix is singular.");
            }
            Change.Entity.GetComponent<TransformComponent>()!.Position = Vector3.Transform(Change.Position, InverseParent);
        }
    }

    private static Matrix4x4 LiveMatrix(SharpEntity Entity)
    {
        var Transform = Entity.GetComponent<TransformComponent>()!;
        var Local = TransformMath.Trs(Transform.Position, Transform.Rotation, Transform.Scale);
        return Entity.Parent is null ? Local : Local * LiveMatrix(Entity.Parent);
    }

    private static bool HasBlockingMovementAuthority(EntityRecord Record, SharpEntity? LiveEntity, ComponentRegistry Registry)
    {
        if (LiveEntity is not null && LiveEntity.IsAlive)
        {
            var Accepts = TryGetNavigationAuthorities(LiveEntity, out _, out var HasAnyAuthority);
            return HasAnyAuthority && !Accepts;
        }
        return Record.Components.Any(Component =>
            Component.Enabled &&
            typeof(IMovementAuthority).IsAssignableFrom(Registry.Find(Component.TypeId)?.RuntimeType ?? typeof(object)));
    }

    private static bool TryGetNavigationAuthorities(
        SharpEntity Entity,
        out INavigationMovementAuthority[] NavigationAuthorities,
        out bool HasAnyAuthority)
    {
        var Authorities = new List<IMovementAuthority>();
        foreach (var Component in Entity.MutableComponents)
        {
            if (Component.IsAlive && Component.EffectiveEnabled)
            {
                var Authority = Component as IMovementAuthority;
                if (Authority is not null)
                {
                    Authorities.Add(Authority);
                }
            }
        }
        HasAnyAuthority = Authorities.Count > 0;
        if (!HasAnyAuthority)
        {
            NavigationAuthorities = Array.Empty<INavigationMovementAuthority>();
            return false;
        }
        var Accepted = new List<INavigationMovementAuthority>(Authorities.Count);
        foreach (var Authority in Authorities)
        {
            var NavAuthority = Authority as INavigationMovementAuthority;
            if (NavAuthority is null || !NavAuthority.CanAcceptNavigationIntent)
            {
                NavigationAuthorities = Array.Empty<INavigationMovementAuthority>();
                return false;
            }
            Accepted.Add(NavAuthority);
        }
        NavigationAuthorities = Accepted.ToArray();
        return true;
    }

    private static void ClearEntityNavigationAuthorities(SharpEntity Entity)
    {
        foreach (var Component in Entity.MutableComponents)
        {
            if (!Component.IsAlive)
            {
                continue;
            }
            var NavAuthority = Component as INavigationMovementAuthority;
            if (NavAuthority is not null)
            {
                NavAuthority.ClearNavigationIntent();
            }
        }
    }

    private static void AdvanceDrivenAgent(
        NavAgentComponent Agent,
        AgentPathState State,
        Vector3 Position,
        float DeltaSeconds,
        NavigationSnapshot Navigation,
        INavigationMovementAuthority[] Authorities)
    {
        if (!Agent.HasDestination)
        {
            foreach (var Authority in Authorities)
            {
                Authority.ClearNavigationIntent();
            }
            State.Reset(Position, NavAgentStatus.Idle, "NAV_IDLE");
            return;
        }

        var Planner = Navigation.CreatePlanner(Agent.Surface?.ComponentId ?? "", Agent.Radius, Agent.Height, Agent.Entity.EntityId);
        var Key = State.CommittedConfiguration + Planner.Fingerprint;
        var StrayThreshold = MathF.Max(0.25f, Agent.Radius * 2f);
        var NeedsReplan = State.Key != Key ||
            !State.DrivenByMovementAuthority ||
            State.Path.Length == 0 ||
            State.Next <= 0 ||
            State.Next >= State.Path.Length ||
            DistanceToSegment(Position, State.Path[State.Next - 1], State.Path[State.Next]) > StrayThreshold;
        if (NeedsReplan)
        {
            var Path = Planner.FindPath(Position, Agent.Destination);
            var Status = Path.Success
                ? NavAgentStatus.Moving
                : Path.Code is "NAV_SURFACE_UNAVAILABLE" or "NAV_SURFACE_MUST_BE_HORIZONTAL" or "NAV_MESH_EMPTY"
                    ? NavAgentStatus.Unavailable
                    : NavAgentStatus.Blocked;
            State.Reset(Position, Status, Path.Code);
            State.Key = Key;
            State.Path = Path.Points.ToArray();
            State.Next = 1;
            State.DrivenByMovementAuthority = true;
            State.StoppingDistance = Agent.StoppingDistance;
        }

        if (State.Path.Length < 2)
        {
            foreach (var Authority in Authorities)
            {
                Authority.ClearNavigationIntent();
            }
            return;
        }

        var CornerTolerance = MathF.Max(0.15f, MathF.Max(Agent.StoppingDistance, Agent.Radius * 0.5f));
        while (State.Next < State.Path.Length - 1 &&
            Vector3.Distance(Position, State.Path[State.Next]) <= CornerTolerance)
        {
            State.Next++;
        }

        var Remaining = State.Distance(Position);
        var RemainingMove = MathF.Max(0f, Remaining - Agent.StoppingDistance);
        var Arrived = RemainingMove <= 0.0001f;
        var NextWaypoint = State.Next < State.Path.Length ? State.Path[State.Next] : Position;
        var ToTarget = NextWaypoint - Position;
        var TargetDistance = ToTarget.Length();
        var DesiredDirection = !Arrived && TargetDistance > 0.000001f
            ? ToTarget / TargetDistance
            : Vector3.Zero;
        var DesiredSpeed = Arrived
            ? 0f
            : MathF.Min(Agent.Speed, RemainingMove / DeltaSeconds);
        var DesiredVelocity = DesiredDirection * DesiredSpeed;

        State.DrivenByMovementAuthority = true;
        State.StoppingDistance = Agent.StoppingDistance;
        State.Position = Position;
        State.Velocity = DesiredVelocity;
        State.RemainingDistance = Remaining;
        State.Status = Arrived ? NavAgentStatus.Arrived : NavAgentStatus.Moving;
        State.Code = Arrived ? "NAV_ARRIVED" : "NAV_MOVING";

        var Intent = new NavigationMovementIntent(
            Agent.ComponentId,
            Position,
            NextWaypoint,
            DesiredVelocity,
            DesiredDirection,
            DesiredSpeed,
            Agent.Speed,
            Remaining,
            RemainingMove,
            Agent.StoppingDistance,
            Arrived,
            DeltaSeconds);
        foreach (var Authority in Authorities)
        {
            Authority.SubmitNavigationIntent(in Intent);
        }
    }

    private static float DistanceToSegment(Vector3 Point, Vector3 Start, Vector3 End)
    {
        var Segment = End - Start;
        var LengthSquared = Segment.LengthSquared();
        if (LengthSquared <= 0.000001f)
        {
            return Vector3.Distance(Point, Start);
        }
        var T = Math.Clamp(Vector3.Dot(Point - Start, Segment) / LengthSquared, 0f, 1f);
        return Vector3.Distance(Point, Start + Segment * T);
    }

    private sealed class AgentPathState
    {
        internal string Key = "";
        internal string CommittedConfiguration = "";
        internal bool DrivenByMovementAuthority;
        internal float StoppingDistance;
        internal Vector3 Position;
        internal Vector3 Velocity;
        internal float RemainingDistance;
        internal NavAgentStatus Status;
        internal string Code = "NAV_IDLE";
        internal Vector3[] Path = [];
        internal int Next;

        internal void Reset(Vector3 Position, NavAgentStatus Status, string Code)
        {
            this.Position = Position;
            this.Status = Status;
            this.Code = Code;
            DrivenByMovementAuthority = false;
            StoppingDistance = 0;
            Key = "";
            Velocity = Vector3.Zero;
            RemainingDistance = 0;
            Path = [];
            Next = 0;
        }

        internal float Distance(Vector3 Position)
        {
            var Result = Next < Path.Length ? Vector3.Distance(Position, Path[Next]) : 0;
            for (var Index = Next; Index < Path.Length - 1; Index++)
            {
                Result += Vector3.Distance(Path[Index], Path[Index + 1]);
            }
            return Result;
        }

        internal NavAgentObservation Observation(string EntityId, string ComponentId, Vector3 Position)
        {
            var ComputedRemaining = Distance(Position);
            if (DrivenByMovementAuthority && Path.Length >= 2 && ComputedRemaining <= StoppingDistance + 0.0001f)
            {
                return new NavAgentObservation(
                    EntityId,
                    ComponentId,
                    NavAgentStatus.Arrived,
                    "NAV_ARRIVED",
                    Position,
                    Vector3.Zero,
                    ComputedRemaining,
                    Array.AsReadOnly(Path.ToArray()));
            }
            return new NavAgentObservation(
                EntityId,
                ComponentId,
                Status,
                Code,
                Position,
                Velocity,
                ComputedRemaining,
                Array.AsReadOnly(Path.ToArray()));
        }
    }
}
